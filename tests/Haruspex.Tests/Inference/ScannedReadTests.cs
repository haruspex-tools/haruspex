using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A read that a hint, or a view's <c>TOP</c>, has SQL Server make by a scan (docs/decisions/0242-a-scan-can-repeat-or-miss-a-row.md): another session that
/// moves a row meanwhile makes it return twice, or not at all, so no key bounds the rows. What the server does is observed in the
/// differential tests' <c>GuaranteeObservationTests</c>.
/// </summary>
public class ScannedReadTests
{
    private const string Tables = """
        CREATE TABLE dbo.stock (id int NOT NULL CONSTRAINT pk_stock PRIMARY KEY, code int NOT NULL CONSTRAINT uq_stock UNIQUE, qty int NOT NULL, INDEX ix_qty (qty) INCLUDE (code));
        GO
        CREATE TABLE dbo.pick (id int NOT NULL PRIMARY KEY, code int NOT NULL);
        GO
        CREATE VIEW dbo.every AS SELECT s.code, s.qty FROM dbo.stock AS s;
        GO
        CREATE VIEW dbo.first_thousand AS SELECT TOP (1000) s.code, s.qty FROM dbo.stock AS s ORDER BY s.qty;
        GO
        CREATE VIEW dbo.first_thousand_held AS SELECT TOP (1000) s.code, s.qty FROM dbo.stock AS s WITH (HOLDLOCK) ORDER BY s.qty;
        GO
        CREATE VIEW dbo.from_the_first AS SELECT s.code, s.qty FROM dbo.stock AS s ORDER BY s.qty OFFSET 0 ROWS;
        GO
        CREATE VIEW dbo.all_percent AS SELECT TOP (100) PERCENT s.code, s.qty FROM dbo.stock AS s ORDER BY s.qty;
        GO
        CREATE VIEW dbo.half AS SELECT TOP (50) PERCENT s.code, s.qty FROM dbo.stock AS s ORDER BY s.qty;
        GO
        CREATE VIEW dbo.hinted AS SELECT s.code, s.qty FROM dbo.stock AS s WITH (INDEX(ix_qty));
        GO
        CREATE VIEW dbo.hinted_own AS SELECT s.code, s.qty FROM dbo.stock AS s WITH (INDEX(uq_stock));
        GO
        CREATE VIEW dbo.counted AS SELECT s.code, s.qty, COUNT(*) OVER () AS n FROM dbo.stock AS s;
        GO
        CREATE VIEW dbo.numbered AS SELECT s.code, s.qty + ROW_NUMBER() OVER (ORDER BY s.qty) AS qty FROM dbo.stock AS s;
        GO
        CREATE VIEW dbo.named_window AS SELECT s.code, s.qty, SUM(s.qty) OVER w AS n FROM dbo.stock AS s WINDOW w AS (PARTITION BY s.qty);
        GO
        CREATE FUNCTION dbo.counted_inline () RETURNS TABLE AS RETURN SELECT s.code, s.qty, COUNT(*) OVER () AS n FROM dbo.stock AS s;
        GO
        CREATE VIEW dbo.not_held AS SELECT s.code, s.qty FROM dbo.stock AS s WITH (READCOMMITTEDLOCK);
        GO
        CREATE FUNCTION dbo.one (@code int) RETURNS TABLE AS RETURN SELECT s.qty FROM dbo.stock AS s WHERE s.code = @code;
        GO
        """;

    private static IrDocument Infer(string body) =>
        InferProcedure.Infer("dbo.p", ("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE dbo.p @code int AS\n{body}"));

    private static IrCardinality Rows(string body)
    {
        var rows = (Infer(body).Objects[0].Results ?? throw new InvalidOperationException("Unknown results."))[^1].Cardinality;
        AssumedScans.ComesBack(rows, ("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE dbo.p @code int AS\n{body}"));
        return rows;
    }

    private static void Bounded(bool bounded, string body) => Assert.Equal(bounded ? IrCardinality.AtMostOne : IrCardinality.Many, Rows(body));

    [Theory]
    [InlineData("INDEX(ix_qty)", false)]
    [InlineData("INDEX = ix_qty", false)]
    [InlineData("INDEX(1)", false)]
    [InlineData("INDEX(0)", false)]
    [InlineData("INDEX(uq_stock, ix_qty)", false)]
    [InlineData("INDEX(pk_stock)", false)]
    [InlineData("FORCESCAN", false)]
    [InlineData("FORCESEEK(ix_qty (qty))", false)]
    [InlineData("INDEX(uq_stock)", true)]
    [InlineData("FORCESEEK(uq_stock (code))", true)]
    [InlineData("FORCESEEK, INDEX(uq_stock)", true)]
    [InlineData("FORCESEEK", true)]
    [InlineData("ROWLOCK", true)]
    [InlineData("UPDLOCK, READPAST", true)]
    [InlineData("READCOMMITTEDLOCK", true)]
    [InlineData("INDEX(ix_qty), HOLDLOCK", true)]
    [InlineData("FORCESCAN, SERIALIZABLE", true)]
    [InlineData("INDEX(ix_qty), READCOMMITTEDLOCK", false)]
    public void A_hint_on_the_table_that_scans_it_leaves_no_key(string hint, bool bounded) => Bounded(bounded, $"SELECT s.qty FROM dbo.stock AS s WITH ({hint}) WHERE s.code = @code;");

    /// <summary>Where case counts, the index a hint names in another case is another index, here one that a scan reads.</summary>
    [Theory]
    [InlineData("Latin1_General_100_CI_AS", "uq_stock", true)]
    [InlineData("Latin1_General_100_CI_AS", "UQ_Stock", true)]
    [InlineData("Latin1_General_100_CS_AS", "uq_stock", true)]
    [InlineData("Latin1_General_100_CS_AS", "UQ_Stock", false)]
    [InlineData(null, "uq_stock", true)]
    [InlineData(null, "UQ_Stock", false)]
    public void A_hint_names_a_key_s_index_only_as_the_collation_compares_the_two(string? collation, string index, bool bounded)
    {
        foreach (var body in new[]
        {
            "SELECT s.qty FROM dbo.stock AS s WITH (INDEX({0})) WHERE s.code = @code;",
            "SELECT h.qty FROM dbo.hinted_here AS h WHERE h.code = @code;",
            "SELECT p.id, (SELECT s.qty FROM dbo.stock AS s WITH (INDEX({0})) WHERE s.code = @code) AS qty FROM dbo.pick AS p WHERE p.id = 1;",
            "SELECT p.id, s.qty FROM dbo.pick AS p LEFT JOIN dbo.stock AS s WITH (INDEX({0})) ON s.code = p.code WHERE p.id = 1;",
        })
        {
            var document = InferProcedure.InferUnder(collation, "dbo.p", ("tables.sql", Tables), ("view.sql", $"CREATE VIEW dbo.hinted_here AS SELECT s.code, s.qty FROM dbo.stock AS s WITH (INDEX({index}));"), ("p.sql", "CREATE PROCEDURE dbo.p @code int AS\n" + body.Replace("{0}", index, StringComparison.Ordinal)));

            Assert.True((bounded ? IrCardinality.AtMostOne : IrCardinality.Many) == document.Objects[0].Results![^1].Cardinality, body);
        }
    }

    [Theory]
    [InlineData("INNER HASH JOIN", "", false)]
    [InlineData("INNER MERGE JOIN", "", false)]
    [InlineData("INNER REMOTE JOIN", "", false)]
    [InlineData("INNER LOOP JOIN", "", false)]
    [InlineData("JOIN", "", true)]
    [InlineData("JOIN", "OPTION (HASH JOIN)", false)]
    [InlineData("JOIN", "OPTION (LOOP JOIN, MERGE JOIN)", false)]
    [InlineData("JOIN", "OPTION (RECOMPILE, TABLE HINT(s, INDEX(ix_qty)))", false)]
    [InlineData("JOIN", "OPTION (TABLE HINT(s, FORCESCAN))", false)]
    [InlineData("JOIN", "OPTION (KEEP PLAN)", false)]
    [InlineData("JOIN", "OPTION (FORCE ORDER)", false)]
    [InlineData("JOIN", "OPTION (USE HINT ('SOMETHING_NEW'))", false)]
    // cspell:disable-next-line
    [InlineData("JOIN", "OPTION (USE HINT ('DISABLE_OPTIMIZER_ROWGOAL'))", true)]
    [InlineData("JOIN", "OPTION (TABLE HINT(s, FORCESEEK))", true)]
    [InlineData("JOIN", "OPTION (LOOP JOIN, FAST 1, RECOMPILE, MAXDOP 1, HASH GROUP)", true)]
    // cspell:disable-next-line
    [InlineData("JOIN", "OPTION (OPTIMIZE FOR UNKNOWN)", true)]
    public void A_hint_on_a_join_or_the_statement_that_scans_leaves_no_key(string join, string option, bool bounded) =>
        Bounded(bounded, $"SELECT p.id, s.qty FROM dbo.pick AS p {join} dbo.stock AS s ON s.code = @code WHERE p.id = @code {option};");

    [Theory]
    [InlineData("SELECT s.qty FROM dbo.stock AS s WHERE s.code = @code AND EXISTS (SELECT 1 FROM dbo.pick AS a INNER LOOP JOIN dbo.pick AS b ON b.id = a.id);")]
    [InlineData("IF 1 = 1 BEGIN SELECT s.qty FROM dbo.stock AS s WHERE s.code = @code AND EXISTS (SELECT 1 FROM dbo.pick AS a INNER LOOP JOIN dbo.pick AS b ON b.id = a.id); END")]
    [InlineData("WITH c AS (SELECT a.id FROM dbo.pick AS a INNER LOOP JOIN dbo.pick AS b ON b.id = a.id WHERE a.id = 1) SELECT s.qty FROM dbo.stock AS s WHERE s.code = @code AND EXISTS (SELECT 1 FROM c);")]
    public void A_hint_on_one_join_reaches_the_whole_statement(string body) => Bounded(false, body);

    [Fact]
    public void A_hint_on_a_join_reaches_no_other_statement() =>
        Bounded(true, "IF EXISTS (SELECT 1 FROM dbo.pick AS a INNER LOOP JOIN dbo.pick AS b ON b.id = a.id) SELECT s.qty FROM dbo.stock AS s WHERE s.code = @code;");

    [Fact]
    public void An_option_reaches_only_its_own_statement() =>
        Bounded(true, "SELECT s.id FROM dbo.stock AS s OPTION (HASH JOIN); SELECT s.qty FROM dbo.stock AS s WHERE s.code = @code;");

    [Theory]
    [InlineData("SELECT x.qty FROM dbo.one(@code) AS x OPTION (HASH JOIN);", false)]
    [InlineData("SELECT x.qty FROM dbo.pick AS p INNER HASH JOIN dbo.one(@code) AS x ON 1 = 1 WHERE p.id = 1;", false)]
    [InlineData("SELECT x.qty FROM dbo.every AS x WHERE x.code = @code OPTION (MERGE JOIN);", false)]
    [InlineData("SELECT x.qty FROM (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @code) AS x OPTION (HASH JOIN);", false)]
    [InlineData("SELECT x.qty FROM (SELECT MAX(s.qty) AS qty FROM dbo.stock AS s WHERE s.code = @code) AS x WHERE x.qty > 1 OPTION (HASH JOIN);", true)]
    [InlineData("SELECT x.qty FROM dbo.one(@code) AS x;", true)]
    public void An_option_reaches_what_the_statement_reads_through(string body, bool bounded) => Bounded(bounded, body);

    [Theory]
    [InlineData("every", true)]
    [InlineData("first_thousand", false)]
    [InlineData("counted", false)]
    [InlineData("numbered", false)]
    [InlineData("named_window", false)]
    [InlineData("counted_inline()", false)]
    [InlineData("first_thousand_held", true)]
    [InlineData("from_the_first", false)]
    [InlineData("half", false)]
    [InlineData("all_percent", true)]
    [InlineData("hinted", false)]
    [InlineData("hinted_own", true)]
    public void A_view_read_by_a_scan_has_no_key(string view, bool bounded) => Bounded(bounded, $"SELECT x.qty FROM dbo.{view} AS x WHERE x.code = @code;");

    [Fact]
    public void A_view_read_by_an_index_of_its_own_has_no_key() => Bounded(false, "SELECT x.qty FROM dbo.every AS x WITH (NOEXPAND) WHERE x.code = @code;");

    [Theory]
    [InlineData("SERIALIZABLE", "", true)]
    [InlineData("SNAPSHOT", "", true)]
    [InlineData("REPEATABLE READ", "", false)]
    [InlineData("READ COMMITTED", "", false)]
    [InlineData("SERIALIZABLE", ", READCOMMITTED", false)]
    [InlineData("SNAPSHOT", ", READCOMMITTEDLOCK", false)]
    public void A_level_the_body_sets_that_holds_what_it_reads_keeps_the_key(string level, string hint, bool bounded) =>
        Bounded(bounded, $"SET TRANSACTION ISOLATION LEVEL {level}; SELECT s.qty FROM dbo.stock AS s WITH (INDEX(ix_qty){hint}) WHERE s.code = @code;");

    [Theory]
    [InlineData("SERIALIZABLE", "dbo.not_held AS x WHERE x.code = @code OPTION (HASH JOIN)", false)]
    [InlineData("SNAPSHOT", "dbo.not_held AS x WHERE x.code = @code OPTION (HASH JOIN)", false)]
    [InlineData("SERIALIZABLE", "(SELECT s.qty FROM dbo.stock AS s WITH (READCOMMITTEDLOCK) WHERE s.code = @code) AS x OPTION (HASH JOIN)", false)]
    [InlineData("SERIALIZABLE", "dbo.not_held AS x WHERE x.code = @code", true)]
    [InlineData("SERIALIZABLE", "dbo.stock AS x WHERE x.code = @code OPTION (HASH JOIN)", true)]
    public void A_level_the_body_sets_does_not_hold_what_a_view_reads_with_a_hint_of_its_own(string level, string from, bool bounded) =>
        Bounded(bounded, $"SET TRANSACTION ISOLATION LEVEL {level}; SELECT x.qty FROM {from};");

    [Theory]
    [InlineData("CREATE TABLE #t (id int NOT NULL PRIMARY KEY, n int NOT NULL, INDEX ix_n (n)); SELECT t.n FROM #t AS t WITH (INDEX(ix_n)) WHERE t.id = @code;")]
    [InlineData("DECLARE @t TABLE (id int NOT NULL PRIMARY KEY, n int NOT NULL); SELECT t.n FROM @t AS t WHERE t.id = @code OPTION (HASH JOIN);")]
    public void A_table_of_the_sessions_own_keeps_its_key(string body) => Bounded(true, body);

    [Fact]
    public void A_global_temporary_table_is_any_sessions() =>
        Bounded(false, "CREATE TABLE ##t (id int NOT NULL PRIMARY KEY, n int NOT NULL, INDEX ix_n (n)); SELECT t.n FROM ##t AS t WITH (INDEX(ix_n)) WHERE t.id = @code;");

    [Theory]
    [InlineData("", IrCardinality.One, false)]
    [InlineData("WITH (INDEX(uq_stock))", IrCardinality.One, false)]
    [InlineData("WITH (INDEX(ix_qty))", IrCardinality.Many, true)]
    [InlineData("WITH (INDEX(ix_qty), UPDLOCK)", IrCardinality.Many, true)]
    [InlineData("WITH (INDEX(ix_qty), HOLDLOCK)", IrCardinality.One, false)]
    public void A_scan_may_miss_the_row_a_guard_holds(string hint, IrCardinality rows, bool nullable)
    {
        static string Guarded(string read) => $"""
            SET XACT_ABORT ON; SET TRANSACTION ISOLATION LEVEL READ COMMITTED; BEGIN TRAN;
            IF NOT EXISTS (SELECT 1 FROM dbo.stock WITH (HOLDLOCK) WHERE code = @code) THROW 50000, 'none', 1;
            {read}; COMMIT;
            """;

        Assert.Equal(rows, Rows(Guarded($"SELECT s.qty FROM dbo.stock AS s {hint} WHERE s.code = @code")));
        foreach (var read in new[]
        {
            $"SELECT (SELECT s.qty FROM dbo.stock AS s {hint} WHERE s.code = @code) AS qty",
            $"DECLARE @qty int; SELECT @qty = s.qty FROM dbo.stock AS s {hint} WHERE s.code = @code; SELECT @qty AS qty",
        })
        {
            Assert.Equal(nullable, Infer(Guarded(read)).Types.Values.Single().Fields.Single().NullableBecause.Count > 0);
        }
    }

    [Fact]
    public void A_scan_of_a_whole_key_gets_no_warning_of_several_objects() =>
        Assert.DoesNotContain(
            InferProcedure.Inferred("dbo.p", [("tables.sql", Tables), ("p.sql", "CREATE PROCEDURE dbo.p @code int AS SELECT s.qty FROM dbo.stock AS s WITH (FORCESCAN) WHERE s.code = @code FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]).Diagnostics,
            d => d.Code.ToString() == "HAR2111");
}
