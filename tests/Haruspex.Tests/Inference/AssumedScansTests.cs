using Haruspex.Cli;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;

namespace Haruspex.Tests.Inference;

/// <summary>
/// What <c>assume.scansFindEachKeyOnce</c> gives back, and what it doesn't (docs/decisions/0245-a-team-can-accept-a-rare-race-by-name.md): each form that
/// loses a claim since a scan may meet a row twice or miss it (docs/decisions/0242-a-scan-can-repeat-or-miss-a-row.md), read with the setting and without it, and the same over rows read uncommitted or as they were,
/// itself or in whatever it reads, of which nothing is assumed.
/// </summary>
public class AssumedScansTests
{
    private static readonly Assumptions Once = Assumptions.None with { ScansFindEachKeyOnce = true };

    // {h} is a hint on dbo.stock wherever an object below reads it.
    private const string Tables = """
        CREATE TABLE dbo.stock (id int NOT NULL CONSTRAINT pk_stock PRIMARY KEY, code int NOT NULL CONSTRAINT uq_stock UNIQUE, kind int NOT NULL, qty int NOT NULL, INDEX ix_qty (qty));
        CREATE TABLE dbo.link (id int NOT NULL PRIMARY KEY, ref int NOT NULL, n int NOT NULL);
        CREATE TABLE dbo.packed (id int NOT NULL PRIMARY KEY, code int NOT NULL CONSTRAINT uq_packed UNIQUE, qty int NOT NULL, INDEX cs NONCLUSTERED COLUMNSTORE (id));
        CREATE TABLE dbo.kept (id int NOT NULL PRIMARY KEY, code int NOT NULL CONSTRAINT uq_kept UNIQUE, qty int NOT NULL,
            since datetime2 GENERATED ALWAYS AS ROW START NOT NULL, until datetime2 GENERATED ALWAYS AS ROW END NOT NULL, PERIOD FOR SYSTEM_TIME (since, until)) WITH (SYSTEM_VERSIONING = ON);
        GO
        CREATE VIEW dbo.every AS SELECT s.code, s.kind, s.qty FROM dbo.stock AS s{h};
        GO
        CREATE VIEW dbo.every_twice AS SELECT e.code, e.kind, e.qty FROM dbo.every AS e;
        GO
        CREATE VIEW dbo.first_thousand AS SELECT TOP (1000) s.code, s.qty FROM dbo.stock AS s{h} ORDER BY s.qty;
        GO
        CREATE VIEW dbo.counted AS SELECT s.code, s.qty, COUNT(*) OVER () AS n FROM dbo.stock AS s{h};
        GO
        CREATE VIEW dbo.with_stock AS SELECT l.id, (SELECT s.qty FROM dbo.stock AS s{h} WHERE s.code = l.ref) AS qty FROM dbo.link AS l;
        GO
        CREATE VIEW dbo.where_stocked AS SELECT l.id, l.n AS code, l.n AS qty FROM dbo.link AS l WHERE EXISTS (SELECT 1 FROM dbo.stock AS s{h} WHERE s.code = l.ref);
        GO
        CREATE SYNONYM dbo.same FOR dbo.every;
        GO
        CREATE FUNCTION dbo.one (@c int) RETURNS TABLE AS RETURN SELECT s.qty FROM dbo.stock AS s{h} WHERE s.code = @c;
        GO
        CREATE FUNCTION dbo.one_through (@c int) RETURNS TABLE AS RETURN SELECT o.qty FROM dbo.one(@c) AS o;
        GO
        CREATE FUNCTION dbo.qty_of (@c int) RETURNS int AS BEGIN RETURN (SELECT s.qty FROM dbo.stock AS s{h} WHERE s.code = @c); END;
        GO
        CREATE FUNCTION dbo.qty_through (@c int) RETURNS int AS BEGIN RETURN dbo.qty_of(@c); END;
        GO
        CREATE FUNCTION dbo.qty_viewed (@c int) RETURNS int AS BEGIN RETURN (SELECT e.qty FROM dbo.every_twice AS e WHERE e.code = @c); END;
        GO
        CREATE FUNCTION dbo.qty_named (@c int) RETURNS int AS BEGIN DECLARE @q int; WITH c AS (SELECT e.qty FROM dbo.same AS e WHERE e.code = @c) SELECT @q = c.qty FROM c; RETURN @q; END;
        GO
        CREATE FUNCTION dbo.qty_counted (@c int) RETURNS int AS BEGIN RETURN (SELECT COUNT(*) FROM dbo.stock AS s{h} WHERE s.kind = @c); END;
        GO
        CREATE FUNCTION dbo.is_stocked (@c int) RETURNS int AS BEGIN IF EXISTS (SELECT 1 FROM dbo.every AS e WHERE e.code = @c) RETURN 1; RETURN 0; END;
        GO
        CREATE FUNCTION dbo.stored (@c int) RETURNS @t TABLE (code int NOT NULL PRIMARY KEY, qty int NOT NULL) AS BEGIN INSERT @t SELECT s.code, s.qty FROM dbo.stock AS s{h} WHERE s.code = @c; RETURN; END;
        GO
        CREATE FUNCTION dbo.unread (@c int) RETURNS int AS BEGIN RETURN (SELECT x.qty FROM dbo.not_here AS x WHERE x.code = @c); END;
        GO
        CREATE FUNCTION dbo.computes (@c int) RETURNS int AS BEGIN RETURN (SELECT COUNT(*) FROM dbo.stock AS s{h} WHERE s.kind = @c); END;
        GO
        CREATE TABLE dbo.computed (id int NOT NULL PRIMARY KEY, code int NOT NULL CONSTRAINT uq_computed UNIQUE, qty AS dbo.computes(id));
        GO
        """;

    private static IrResult Last(string body, string hint, Assumptions assumed) =>
        (InferProcedure.Infer("dbo.p", assumed, ("tables.sql", Tables.Replace("{h}", hint, StringComparison.Ordinal)), ("p.sql", $"CREATE PROCEDURE dbo.p @id int AS BEGIN\n{body.Replace("{h}", hint, StringComparison.Ordinal)}\nEND")).Objects[0].Results
            ?? throw new InvalidOperationException("Unknown results."))[^1];

    private static void Are(IrCardinality without, IrCardinality with, string body, string hint = "") =>
        Assert.Equal((without, with), (Last(body, hint, Assumptions.None).Cardinality, Last(body, hint, Once).Cardinality));

    /// <summary>Lookups that a scan may repeat or miss, one row at most where none does.</summary>
    public static TheoryData<string> Lookups =>
    [
        "SELECT l.id, s.qty FROM dbo.link AS l LEFT JOIN dbo.stock AS s{h} ON s.code = l.ref WHERE l.id = @id;",
        "SELECT l.id, s.qty FROM dbo.link AS l JOIN dbo.stock AS s{h} ON s.code = l.ref WHERE l.id = @id;",
        "SELECT l.id, x.qty FROM dbo.link AS l OUTER APPLY (SELECT s.qty FROM dbo.stock AS s{h} WHERE s.code = l.ref) AS x WHERE l.id = @id;",
        "SELECT l.id, x.qty FROM dbo.link AS l CROSS APPLY dbo.one(l.ref) AS x WHERE l.id = @id;",
        "SELECT l.id, x.qty FROM dbo.link AS l CROSS APPLY dbo.one_through(l.ref) AS x WHERE l.id = @id;",
        "SELECT l.id, (SELECT s.qty FROM dbo.stock AS s{h} WHERE s.code = l.ref) AS v FROM dbo.link AS l WHERE l.id = @id;",
        "SELECT l.id, (SELECT x.qty FROM dbo.one(l.ref) AS x) AS v FROM dbo.link AS l WHERE l.id = @id;",
        "SELECT l.id, (SELECT x.qty FROM dbo.one_through(l.ref) AS x) AS v FROM dbo.link AS l WHERE l.id = @id;",
        "SELECT l.id, (SELECT e.qty FROM dbo.every AS e WHERE e.code = l.ref) AS v FROM dbo.link AS l WHERE l.id = @id;",
        "SELECT l.id, (SELECT e.qty FROM dbo.every_twice AS e WHERE e.code = l.ref) AS v FROM dbo.link AS l WHERE l.id = @id;",
        "SELECT l.id, (SELECT e.qty FROM dbo.same AS e WHERE e.code = l.ref) AS v FROM dbo.link AS l WHERE l.id = @id;",
        "SELECT l.id, (SELECT w.qty FROM dbo.where_stocked AS w WHERE w.id = l.ref) AS v FROM dbo.link AS l WHERE l.id = @id;",
        "SELECT l.id, (SELECT d.qty FROM (SELECT s.code, s.qty FROM dbo.stock AS s{h}) AS d WHERE d.code = l.ref) AS v FROM dbo.link AS l WHERE l.id = @id;",
        "SELECT l.id, (SELECT d.qty FROM (SELECT e.code, e.qty FROM dbo.every AS e) AS d WHERE d.code = l.ref) AS v FROM dbo.link AS l WHERE l.id = @id;",
        "WITH c AS (SELECT s.code, s.qty FROM dbo.stock AS s{h}) SELECT l.id, (SELECT c.qty FROM c WHERE c.code = l.ref) AS v FROM dbo.link AS l WHERE l.id = @id;",
        "WITH b AS (SELECT s.code, s.qty FROM dbo.stock AS s{h}), c AS (SELECT b.code, b.qty FROM b) SELECT l.id, (SELECT d.qty FROM (SELECT c.code, c.qty FROM c) AS d WHERE d.code = l.ref) AS v FROM dbo.link AS l WHERE l.id = @id;",
        "SELECT l.id, (SELECT t.qty FROM dbo.stored(l.ref) AS t WHERE t.code = l.ref) AS v FROM dbo.link AS l WHERE l.id = @id;",
        "SELECT w.id, w.qty FROM dbo.with_stock AS w WHERE w.id = @id;",
        "SELECT l.id, dbo.qty_of(l.ref) AS v FROM dbo.link AS l WHERE l.id = @id;",
        "SELECT l.id, dbo.qty_through(l.ref) AS v FROM dbo.link AS l WHERE l.id = @id;",
        "SELECT l.id, dbo.qty_viewed(l.ref) AS v FROM dbo.link AS l WHERE l.id = @id;",
        "SELECT l.id, dbo.qty_named(l.ref) AS v FROM dbo.link AS l WHERE l.id = @id;",
        "SELECT l.id, dbo.qty_counted(l.ref) AS v FROM dbo.link AS l WHERE l.id = @id;",
        "SELECT l.id, dbo.is_stocked(l.ref) AS v FROM dbo.link AS l WHERE l.id = @id;",
        "SELECT l.id FROM dbo.link AS l WHERE l.id = @id AND dbo.qty_of(l.ref) > 0;",
        "SELECT l.id, (SELECT c.qty FROM dbo.computed AS c WHERE c.code = l.ref) AS v FROM dbo.link AS l WHERE l.id = @id;",
        "SELECT l.id, c.qty FROM dbo.link AS l JOIN dbo.computed AS c ON c.code = l.ref WHERE l.id = @id;",
        "SELECT t.qty FROM dbo.first_thousand AS t WHERE t.code = @id;",
        "SELECT t.qty FROM dbo.counted AS t WHERE t.code = @id;",
    ];

    [Theory]
    [MemberData(nameof(Lookups))]
    public void A_lookup_that_a_scan_may_repeat_is_one_row_at_most_again(string body) => Are(IrCardinality.Many, IrCardinality.AtMostOne, body);

    [Theory]
    [MemberData(nameof(Lookups))]
    public void The_same_over_rows_read_uncommitted_anywhere_stays_any_number(string body)
    {
        foreach (var hint in (string[])[" WITH (NOLOCK)", " WITH (READUNCOMMITTED, INDEX(uq_stock))"])
            Are(IrCardinality.Many, IrCardinality.Many, body, hint);
    }

    [Theory]
    [MemberData(nameof(Lookups))]
    public void The_same_in_a_statement_that_reads_uncommitted_stays_any_number(string body) =>
        Are(IrCardinality.Many, IrCardinality.Many, $"SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED; {body}");

    [Theory]
    [InlineData("SELECT s.qty FROM dbo.stock AS s WITH (INDEX(ix_qty)) WHERE s.code = @id;")]
    [InlineData("SELECT s.qty FROM dbo.stock AS s WITH (FORCESCAN) WHERE s.code = @id;")]
    [InlineData("SELECT e.qty FROM dbo.every AS e WITH (FORCESCAN) WHERE e.code = @id;")]
    [InlineData("SELECT s.qty FROM dbo.stock AS s WHERE s.code = @id OPTION (TABLE HINT (s, FORCESCAN));")]
    [InlineData("SELECT l.id, s.qty FROM dbo.link AS l JOIN dbo.stock AS s ON s.code = l.ref WHERE l.id = @id OPTION (HASH JOIN);")]
    [InlineData("SELECT l.id, (SELECT s.qty FROM dbo.stock AS s WITH (FORCESCAN) WHERE s.code = 7) AS v FROM dbo.link AS l WHERE l.id = @id;")]
    [InlineData("SELECT p.qty, l.n FROM dbo.packed AS p CROSS JOIN dbo.link AS l WHERE p.code = @id AND l.id = @id;")]
    [InlineData("SELECT p.qty, (SELECT COUNT(*) FROM dbo.link) AS n FROM dbo.packed AS p WHERE p.code = @id;")]
    public void A_table_that_a_hint_or_an_index_has_scanned_keeps_its_key_again(string body) => Are(IrCardinality.Many, IrCardinality.AtMostOne, body);

    [Theory]
    [InlineData("SELECT k.qty FROM dbo.kept FOR SYSTEM_TIME AS OF '2020-01-01' AS k WHERE k.code = @id;")]
    [InlineData("SELECT l.id, k.qty FROM dbo.link AS l JOIN dbo.kept FOR SYSTEM_TIME ALL AS k ON k.code = l.ref WHERE l.id = @id;")]
    [InlineData("SELECT l.id, (SELECT k.qty FROM dbo.kept FOR SYSTEM_TIME AS OF '2020-01-01' AS k WHERE k.code = l.ref) AS v FROM dbo.link AS l WHERE l.id = @id;")]
    [InlineData("SELECT l.id, (SELECT d.qty FROM (SELECT k.code, k.qty FROM dbo.kept FOR SYSTEM_TIME AS OF '2020-01-01' AS k) AS d WHERE d.code = l.ref) AS v FROM dbo.link AS l WHERE l.id = @id;")]
    [InlineData("WITH c AS (SELECT k.code, k.qty FROM dbo.kept FOR SYSTEM_TIME AS OF '2020-01-01' AS k) SELECT l.id, (SELECT c.qty FROM c WHERE c.code = l.ref) AS v FROM dbo.link AS l WHERE l.id = @id;")]
    [InlineData("SELECT l.id, (SELECT k.qty FROM dbo.kept_then AS k WHERE k.code = l.ref) AS v FROM dbo.link AS l WHERE l.id = @id;")]
    [InlineData("SELECT l.id, (SELECT k.qty FROM dbo.kept_every FOR SYSTEM_TIME AS OF '2020-01-01' AS k WHERE k.code = l.ref) AS v FROM dbo.link AS l WHERE l.id = @id;")]
    [InlineData("SELECT l.id, dbo.kept_of(l.ref) AS v FROM dbo.link AS l WHERE l.id = @id;")]
    public void Rows_as_they_were_stay_any_number(string body)
    {
        const string Objects = """
            CREATE VIEW dbo.kept_then AS SELECT k.code, k.qty FROM dbo.kept FOR SYSTEM_TIME AS OF '2020-01-01' AS k;
            GO
            CREATE VIEW dbo.kept_every AS SELECT k.code, k.qty FROM dbo.kept AS k;
            GO
            CREATE FUNCTION dbo.kept_of (@c int) RETURNS int AS BEGIN RETURN (SELECT k.qty FROM dbo.kept FOR SYSTEM_TIME AS OF '2020-01-01' AS k WHERE k.code = @c); END;
            """;
        foreach (var assumed in (Assumptions[])[Assumptions.None, Once])
        {
            var document = InferProcedure.Infer("dbo.p", assumed, ("tables.sql", Tables.Replace("{h}", "", StringComparison.Ordinal)), ("kept.sql", Objects), ("p.sql", $"CREATE PROCEDURE dbo.p @id int AS BEGIN {body} END"));
            Assert.Equal(IrCardinality.Many, document.Objects[0].Results![0].Cardinality);
        }
    }

    [Theory]
    [InlineData("SELECT l.id, dbo.unread(l.ref) AS v FROM dbo.link AS l WHERE l.id = @id;")]
    [InlineData("SELECT l.id, dbo.not_in_the_project(l.ref) AS v FROM dbo.link AS l WHERE l.id = @id;")]
    [InlineData("SELECT l.id, (SELECT x.qty FROM dbo.not_here AS x WHERE x.code = l.ref) AS v FROM dbo.link AS l WHERE l.id = @id;")]
    [InlineData("SELECT l.id, (SELECT o.schema_id FROM sys.objects AS o WHERE o.object_id = l.ref) AS v FROM dbo.link AS l WHERE l.id = @id;")]
    [InlineData("WITH c AS (SELECT x.code, x.qty FROM dbo.not_here AS x) SELECT l.id, (SELECT c.qty FROM c WHERE c.code = l.ref) AS v FROM dbo.link AS l WHERE l.id = @id;")]
    public void What_can_t_be_read_stays_any_number(string body) => Are(IrCardinality.Many, IrCardinality.Many, body);

    /// <summary>A function comes back only where all it reads is known: not where it reads a system view or function or a full-text index, nor where a script changes it.</summary>
    [Theory]
    [InlineData("SELECT s.qty FROM dbo.stock AS s WHERE s.code = @c", "", IrCardinality.AtMostOne)]
    [InlineData("SELECT s.qty FROM dbo.stock AS s WHERE s.code = @c", "EXEC ('ALTER FUNCTION {f}');", IrCardinality.Many)]
    [InlineData("SELECT o.schema_id FROM sys.objects AS o WHERE o.object_id = @c", "", IrCardinality.Many)]
    [InlineData("SELECT COUNT(*) FROM sys.dm_db_index_physical_stats(@c, NULL, NULL, NULL, NULL) AS o", "", IrCardinality.Many)]
    [InlineData("SELECT COUNT(*) FROM CONTAINSTABLE(dbo.stock, *, 'word') AS o WHERE o.[KEY] = @c", "", IrCardinality.Many)]
    public void A_function_comes_back_only_where_all_it_reads_is_known(string query, string script, IrCardinality with)
    {
        const string Scalar = "dbo.f (@c int) RETURNS int AS BEGIN RETURN ({0}); END;";
        const string Stored = "dbo.f (@c int) RETURNS @t TABLE (code int NOT NULL PRIMARY KEY, qty int NULL) AS BEGIN INSERT @t SELECT @c, ({0}); RETURN; END;";
        foreach (var (function, value) in ((string, string)[])[(Scalar, "dbo.f(l.ref)"), (Stored, "(SELECT t.qty FROM dbo.f(l.ref) AS t WHERE t.code = l.ref)")])
        {
            var text = function.Replace("{0}", query, StringComparison.Ordinal);
            (string, string)[] files =
            [
                ("tables.sql", Tables.Replace("{h}", "", StringComparison.Ordinal)), ("f.sql", $"CREATE FUNCTION {text}"),
                ("script.sql", script.Replace("{f}", text.Replace("'", "''", StringComparison.Ordinal), StringComparison.Ordinal)),
                ("p.sql", $"CREATE PROCEDURE dbo.p @id int AS SELECT l.id, {value} AS v FROM dbo.link AS l WHERE l.id = @id;"),
            ];
            Assert.Equal((function, with), (function, InferProcedure.Infer("dbo.p", Once, files).Objects[0].Results![0].Cardinality));
        }
    }

    [Theory]
    [InlineData("SELECT s.qty FROM dbo.stock AS s WHERE s.kind = @id;", IrCardinality.Many)]
    [InlineData("SELECT l.id, s.qty FROM dbo.link AS l JOIN dbo.stock AS s ON s.kind = l.ref WHERE l.id = @id;", IrCardinality.Many)]
    [InlineData("SELECT l.id, dbo.qty_of(l.ref) AS v FROM dbo.link AS l;", IrCardinality.Many)]
    [InlineData("SELECT s.qty FROM dbo.stock AS s WHERE s.code = @id;", IrCardinality.AtMostOne)]
    [InlineData("SELECT MAX(s.qty) AS qty FROM dbo.stock AS s;", IrCardinality.One)]
    [InlineData("CREATE TABLE ##t (id int NOT NULL PRIMARY KEY, n int NOT NULL); SELECT t.n FROM ##t AS t WHERE t.id = @id;", IrCardinality.Many)]
    public void What_no_scan_decided_is_as_it_was(string body, IrCardinality rows) => Are(rows, rows, body);

    [Theory]
    [InlineData("SELECT s.id, s.qty FROM dbo.stock AS s WITH (FORCESCAN) WHERE s.id = @id;", IrCardinality.One)]
    [InlineData("SELECT s.id, s.qty FROM dbo.stock AS s WITH (NOLOCK) WHERE s.id = @id;", IrCardinality.Many)]
    public void After_a_guard_that_holds_the_row_a_scan_finds_it_again(string body, IrCardinality with)
    {
        var guarded = $"BEGIN TRANSACTION; IF NOT EXISTS (SELECT 1 FROM dbo.stock WITH (UPDLOCK, HOLDLOCK, READCOMMITTEDLOCK) WHERE id = @id) THROW 50000, 'No such row.', 1; {body.Replace("FORCESCAN", "FORCESCAN, READCOMMITTEDLOCK", StringComparison.Ordinal)} COMMIT;";
        Are(IrCardinality.Many, with, guarded);
    }

    [Fact]
    public void The_json_of_a_lookup_by_a_column_has_one_item_again()
    {
        const string Body = "SELECT l.id, (SELECT s.qty FROM dbo.stock AS s{h} WHERE s.code = l.ref FOR JSON PATH) AS j FROM dbo.link AS l;";
        static int? Most(string hint, Assumptions assumed)
        {
            var document = InferProcedure.Infer("dbo.p", assumed, ("tables.sql", Tables.Replace("{h}", "", StringComparison.Ordinal)), ("p.sql", $"CREATE PROCEDURE dbo.p AS {Body.Replace("{h}", hint, StringComparison.Ordinal)}"));
            var row = (IrRef)((IrArray)document.Objects[0].Results![0].Type).Items;
            var type = document.Types[row.Name].Fields.Single(f => f.Name == "j").Type;
            return ((IrArray)(type is IrJsonText { Content: { } content } ? content : type)).MaxItems;
        }

        Assert.Null(Most("", Assumptions.None));
        Assert.Equal(1, Most("", Once));
        Assert.Null(Most(" WITH (NOLOCK)", Once));
    }

    /// <summary>With a policy, the server adds an inline function that the model doesn't name to every read of the table, so nothing that reads it comes back, whatever the project has.</summary>
    [Theory]
    [InlineData("dbo.stock")]
    [InlineData("dbo.v")]
    [InlineData("dbo.vv")]
    [InlineData("dbo.syn")]
    [InlineData("dbo.one()")]
    [InlineData("dbo.many()")]
    [InlineData("c")]
    [InlineData("dbo.f")]
    [InlineData("dbo.g")]
    public void What_reads_a_table_with_a_security_policy_stays_any_number(string source)
    {
        const string Objects = """
            GO
            CREATE VIEW dbo.v AS SELECT s.id, s.code, s.qty FROM dbo.stock AS s;
            GO
            CREATE VIEW dbo.vv AS SELECT s.id, s.code, s.qty FROM dbo.v AS s;
            GO
            CREATE SYNONYM dbo.syn FOR dbo.v;
            GO
            CREATE FUNCTION dbo.one () RETURNS TABLE AS RETURN SELECT s.code, s.qty FROM dbo.stock AS s;
            GO
            CREATE FUNCTION dbo.many () RETURNS @r TABLE (code int NOT NULL PRIMARY KEY, qty int NOT NULL) AS BEGIN INSERT @r SELECT s.code, s.qty FROM dbo.stock AS s; RETURN; END;
            GO
            CREATE FUNCTION dbo.f (@c int) RETURNS int AS BEGIN RETURN (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @c); END;
            GO
            CREATE FUNCTION dbo.g (@c int) RETURNS int AS BEGIN RETURN (SELECT s.qty FROM dbo.v AS s WHERE s.code = @c); END;
            """;
        const string Tables = "CREATE TABLE dbo.stock (id int NOT NULL PRIMARY KEY, code int NOT NULL UNIQUE, qty int NOT NULL);\nCREATE TABLE dbo.link (id int NOT NULL PRIMARY KEY, ref int NOT NULL);\n";
        const string Policy = "GO\nCREATE SECURITY POLICY dbo.only_seen ADD FILTER PREDICATE dbo.sees(id) ON dbo.stock WITH (STATE = ON);\n";
        var value = source is "dbo.f" or "dbo.g" ? $"{source}(l.ref)" : $"(SELECT s.qty FROM {source} AS s WHERE s.code = l.ref)";
        var body = $"{(source == "c" ? "WITH c AS (SELECT s.code, s.qty FROM dbo.stock AS s) " : "")}SELECT l.id, {value} AS v FROM dbo.link AS l WHERE l.id = @id;";
        IrCardinality Rows(string before) =>
            InferProcedure.Infer("dbo.p", Once, ("tables.sql", Tables + before + Objects), ("p.sql", $"CREATE PROCEDURE dbo.p @id int AS {body}")).Objects[0].Results![0].Cardinality;

        // The predicate reads uncommitted, or isn't in the project, or is one that reads nothing, which can't be told from the others.
        Assert.Equal(IrCardinality.AtMostOne, Rows(""));
        string?[] predicates = ["SELECT 1 AS ok FROM dbo.link AS k WITH (NOLOCK) WHERE k.id = @i", null, "SELECT 1 AS ok WHERE @i > 0"];
        Assert.All(predicates, predicate =>
            Assert.Equal(IrCardinality.Many, Rows((predicate is null ? "" : $"GO\nCREATE FUNCTION dbo.sees (@i int) RETURNS TABLE WITH SCHEMABINDING AS RETURN {predicate};\n") + Policy)));
    }

    /// <summary>Which database <c>far.dbo.f</c> names isn't known, so neither is what the function reads, and nothing that calls it comes back.</summary>
    [Theory]
    [InlineData("SELECT l.id, far.dbo.qty_of(l.ref) AS v FROM dbo.link AS l WHERE l.id = @id;")]
    [InlineData("SELECT l.id FROM dbo.link AS l WHERE l.id = @id AND far.dbo.qty_of(l.ref) > 0;")]
    [InlineData("SELECT l.id, far.dbo.qty_of(1) AS v FROM dbo.link AS l WHERE l.id = @id;")]
    [InlineData("SELECT l.id, (SELECT MAX(s.qty) FROM dbo.stock AS s WHERE s.kind = far.dbo.qty_of(l.ref)) AS v FROM dbo.link AS l WHERE l.id = @id;")]
    [InlineData("SELECT l.id, (SELECT s.qty FROM dbo.stock AS s WHERE s.code = far.dbo.qty_of(l.ref)) AS v FROM dbo.link AS l WHERE l.id = @id;")]
    [InlineData("SELECT l.id, x.v FROM dbo.link AS l CROSS APPLY (SELECT far.dbo.qty_of(l.ref) AS v) AS x WHERE l.id = @id;")]
    [InlineData("SELECT l.id, x.v FROM dbo.link AS l CROSS APPLY dbo.far_row(l.ref) AS x WHERE l.id = @id;")]
    [InlineData("SELECT l.id, dbo.far_qty(l.ref) AS v FROM dbo.link AS l WHERE l.id = @id;")]
    [InlineData("SELECT l.id, dbo.far_named(l.ref) AS v FROM dbo.link AS l WHERE l.id = @id;")]
    [InlineData("SELECT v.id, v.qty FROM dbo.far_links AS v WHERE v.id = @id;")]
    [InlineData("SELECT d.id, d.qty FROM (SELECT l.id, far.dbo.qty_of(l.ref) AS qty FROM dbo.link AS l) AS d WHERE d.id = @id;")]
    [InlineData("WITH c AS (SELECT l.id, far.dbo.qty_of(l.ref) AS qty FROM dbo.link AS l) SELECT c.id, c.qty FROM c WHERE c.id = @id;")]
    [InlineData("SELECT l.id, (SELECT v.qty FROM dbo.far_links AS v WHERE v.id = l.ref) AS v FROM dbo.link AS l WHERE l.id = @id;")]
    [InlineData("SELECT l.id, (SELECT c.qty FROM dbo.far_computed AS c WHERE c.code = l.ref) AS v FROM dbo.link AS l WHERE l.id = @id;")]
    public void What_calls_a_function_by_a_databases_name_stays_any_number(string body)
    {
        const string Far = """
            CREATE FUNCTION dbo.far_qty (@c int) RETURNS int AS BEGIN RETURN far.dbo.qty_of(@c); END;
            GO
            CREATE FUNCTION dbo.far_row (@c int) RETURNS TABLE AS RETURN SELECT far.dbo.qty_of(@c) AS v;
            GO
            CREATE VIEW dbo.far_links AS SELECT l.id, far.dbo.qty_of(l.ref) AS qty FROM dbo.link AS l;
            GO
            CREATE SYNONYM dbo.far_named FOR far.dbo.qty_of;
            GO
            CREATE TABLE dbo.far_computed (id int NOT NULL PRIMARY KEY, code int NOT NULL CONSTRAINT uq_far UNIQUE, qty AS far.dbo.qty_of(id));
            """;
        Assert.All((Assumptions[])[Assumptions.None, Once], assumed => Assert.Equal(IrCardinality.Many, InferProcedure.Infer(
            "dbo.p", assumed, ("tables.sql", Tables.Replace("{h}", "", StringComparison.Ordinal)), ("far.sql", Far), ("p.sql", $"CREATE PROCEDURE dbo.p @id int AS {body}")).Objects[0].Results![0].Cardinality));
    }

    // Reads of a table of another database, by its full name or by a synonym, directly or in what a body here names.
    private static readonly string[] Elsewhere =
    [
        "SELECT l.id, (SELECT s.qty FROM held.dbo.stock AS s WHERE s.code = l.ref) AS v FROM dbo.link AS l WHERE l.id = @id",
        "SELECT l.id, (SELECT s.qty FROM dbo.stock_here AS s WHERE s.code = l.ref) AS v FROM dbo.link AS l WHERE l.id = @id",
        "SELECT l.id, (SELECT s.qty FROM dbo.v AS s WHERE s.code = l.ref) AS v FROM dbo.link AS l WHERE l.id = @id",
        "SELECT l.id, (SELECT s.qty FROM dbo.w AS s WHERE s.code = l.ref) AS v FROM dbo.link AS l WHERE l.id = @id",
        "WITH c AS (SELECT s.code, s.qty FROM held.dbo.stock AS s) SELECT l.id, (SELECT c.qty FROM c WHERE c.code = l.ref) AS v FROM dbo.link AS l WHERE l.id = @id",
        "WITH b AS (SELECT s.code, s.qty FROM held.dbo.stock AS s), c AS (SELECT b.code, b.qty FROM b) SELECT l.id, (SELECT c.qty FROM c WHERE c.code = l.ref) AS v FROM dbo.link AS l WHERE l.id = @id",
        "WITH c AS (SELECT k.id, k.ref FROM dbo.link AS k WHERE EXISTS (SELECT 1 FROM held.dbo.stock AS s WHERE s.code = k.ref AND s.qty > 0)) SELECT l.id, (SELECT c.ref FROM c WHERE c.id = l.ref) AS v FROM dbo.link AS l WHERE l.id = @id",
        "SELECT l.id, (SELECT d.ref FROM (SELECT k.id, k.ref FROM dbo.link AS k WHERE EXISTS (SELECT 1 FROM held.dbo.stock AS s WHERE s.code = k.ref AND s.qty > 0)) AS d WHERE d.id = l.ref) AS v FROM dbo.link AS l WHERE l.id = @id",
    ];

    // Those of them that name the table in full, reading another object in its place.
    private static IEnumerable<string> ByName(string source) =>
        Elsewhere.Where(q => q.Contains("held.dbo.stock", StringComparison.Ordinal)).Select(q => q.Replace("held.dbo.stock", source, StringComparison.Ordinal));

    /// <summary>The rows of <paramref name="query"/>, read with the setting in a project that names a database made of <paramref name="held"/>.</summary>
    private static IrCardinality OverAnother(string held, string query)
    {
        using var dir = new TempDirectory();
        const string Project = """<Project Sdk="Microsoft.Build.Sql/2.3.0">""";
        dir.File("held/held.sqlproj", $"{Project}</Project>");
        dir.File("held/all.sql", held);
        dir.File("here/all.sql", $"""
            CREATE TABLE dbo.link (id int NOT NULL PRIMARY KEY, ref int NOT NULL);
            GO
            CREATE SYNONYM dbo.stock_here FOR held.dbo.stock;
            GO
            CREATE VIEW dbo.v AS SELECT s.code, s.qty FROM held.dbo.stock AS s;
            GO
            CREATE VIEW dbo.w AS SELECT s.code, s.qty FROM dbo.stock_here AS s;
            GO
            CREATE PROCEDURE dbo.p @id int AS {query};
            """);
        var project = SqlProject.LoadProject(dir.File("here/here.sqlproj", $"""{Project}<ItemGroup><ProjectReference Include="../held/held.sqlproj" DatabaseVariableLiteralValue="held" /></ItemGroup></Project>"""), []);
        return project.Infer(project.Procedures, HaruspexConfig.None(dir.Path) with { Assume = Once }).Expected().Objects[0].Results![0].Cardinality;
    }

    /// <summary>What such a table's security policy or computed column reads isn't asked, so nothing that reads it comes back.</summary>
    [Theory]
    [InlineData("qty int NOT NULL", "", IrCardinality.AtMostOne)]
    [InlineData("qty int NOT NULL", "CREATE SECURITY POLICY dbo.only_seen ADD FILTER PREDICATE dbo.sees(id) ON dbo.stock WITH (STATE = ON);", IrCardinality.Many)]
    [InlineData("qty AS dbo.counts(id)", "", IrCardinality.Many)]
    public void What_reads_a_table_of_another_database_comes_back_only_where_the_table_reads_nothing_else(string column, string policy, IrCardinality with)
    {
        var held = $"""
            CREATE TABLE dbo.other (id int NOT NULL PRIMARY KEY, n int NOT NULL);
            GO
            CREATE FUNCTION dbo.counts (@i int) RETURNS int AS BEGIN RETURN (SELECT COUNT(*) FROM dbo.other AS o WITH (NOLOCK) WHERE o.n = @i); END;
            GO
            CREATE FUNCTION dbo.sees (@i int) RETURNS TABLE WITH SCHEMABINDING AS RETURN SELECT 1 AS ok WHERE @i > 0;
            GO
            CREATE TABLE dbo.stock (id int NOT NULL PRIMARY KEY, code int NOT NULL UNIQUE, {column});
            GO
            CREATE SYNONYM dbo.renamed FOR dbo.stock;
            GO
            {policy}
            """;
        Assert.All(Elsewhere, query => Assert.Equal(with, OverAnother(held, query)));
        Assert.All(ByName("held.dbo.renamed"), query => Assert.Equal(with, OverAnother(held, query)));
    }

    /// <summary>A view or a function of another database isn't asked what it reads, nor is a synonym there for anything but a table of its own.</summary>
    [Theory]
    [InlineData("held.dbo.seen")]
    [InlineData("held.dbo.listed()")]
    [InlineData("held.dbo.seen_too")]
    [InlineData("held.dbo.listed_too()")]
    [InlineData("held.dbo.missing")]
    public void What_another_database_has_besides_tables_stays_any_number(string source) =>
        Assert.All(ByName(source), query => Assert.Equal(IrCardinality.Many, OverAnother(
            """
            CREATE TABLE dbo.stock (id int NOT NULL PRIMARY KEY, code int NOT NULL UNIQUE, qty int NOT NULL);
            GO
            CREATE VIEW dbo.seen AS SELECT s.code, s.qty FROM dbo.stock AS s WITH (NOLOCK);
            GO
            CREATE FUNCTION dbo.listed () RETURNS TABLE AS RETURN SELECT s.code, s.qty FROM dbo.stock AS s WITH (NOLOCK);
            GO
            CREATE SYNONYM dbo.seen_too FOR dbo.seen;
            GO
            CREATE SYNONYM dbo.listed_too FOR dbo.listed;
            GO
            CREATE SYNONYM dbo.missing FOR dbo.not_here;
            """,
            query)));

    [Fact]
    public void The_document_names_the_assumption_only_where_it_is_declared()
    {
        (string, string)[] files = [("t.sql", "CREATE TABLE dbo.t (id int NOT NULL);"), ("p.sql", "CREATE PROCEDURE dbo.p AS SELECT id FROM dbo.t;")];
        Assert.Empty(InferProcedure.Infer("dbo.p", files).Source.Assumptions);
        Assert.Equal(["scansFindEachKeyOnce"], InferProcedure.Infer("dbo.p", Once, files).Source.Assumptions);
    }
}
