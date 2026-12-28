using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

public partial class ExecTests
{
    [Fact]
    public void A_procedure_that_calls_itself_reaches_a_fixed_point()
    {
        var doc = Infer(("p", """
            CREATE PROCEDURE dbo.p @n int AS
            IF @n <= 0 SELECT t.id FROM dbo.t AS t;
            ELSE BEGIN DECLARE @m int = @n - 1; EXEC dbo.p @m; END
            """));

        Assert.Equal(["id"], Names(doc, Assert.Single(Results(doc)).Type));
        Assert.False(Results(doc)[0].MayBeAbsentOrMissing);
    }

    [Fact]
    public void Procedures_that_call_each_other_reach_a_fixed_point()
    {
        var doc = Infer(
            ("even", """
                CREATE PROCEDURE dbo.even @n int AS
                IF @n = 0 SELECT t.id FROM dbo.t AS t;
                ELSE BEGIN DECLARE @m int = @n - 1; EXEC dbo.odd @m; END
                """),
            ("odd", """
                CREATE PROCEDURE dbo.odd @n int AS
                IF @n = 0 SELECT t.name FROM dbo.t AS t;
                ELSE BEGIN DECLARE @m int = @n - 1; EXEC dbo.even @m; END
                """));

        foreach (var id in new[] { "dbo.even", "dbo.odd" })
        {
            var result = Assert.Single(Results(doc, id));
            var union = Assert.IsType<IrUnion>(result.Type);
            Assert.Equal(["id", "name"], union.Variants.SelectMany(v => Names(doc, v)).Order(StringComparer.Ordinal));
        }
    }

    [Fact]
    public void A_recursion_that_returns_more_at_each_depth_is_unknown()
    {
        var why = ResultsUnknown(Infer(("p", """
            CREATE PROCEDURE dbo.p @n int AS
            SELECT t.id FROM dbo.t AS t;
            IF @n > 0 BEGIN DECLARE @m int = @n - 1; EXEC dbo.p @m; END
            """)));

        Assert.Equal(IrUnknownReason.UnresolvedRecursion, why.Reason);
    }

    [Fact]
    public void A_recursive_call_makes_the_tables_it_writes_unknown()
    {
        var doc = Infer(("p", """
            CREATE PROCEDURE dbo.p @n int AS
            IF @n > 0 BEGIN INSERT INTO #acc (a) VALUES (@n); DECLARE @m int = @n - 1; EXEC dbo.p @m; END
            """),
            ("outer_p", """
                CREATE PROCEDURE dbo.outer_p AS
                SELECT t.id AS a INTO #acc FROM dbo.t AS t;
                EXEC dbo.p 3;
                SELECT c.a FROM #acc AS c;
                """));

        Assert.Contains(doc.Unknowns, u => u.Object == "dbo.outer_p" && u.Path == "results[0][].a");
    }

    /// <summary>Which body of a procedure that another statement alters runs isn't known, so it may change any table the recursion reads.</summary>
    [Theory]
    [InlineData("ALTER PROCEDURE dbo.h AS ALTER TABLE #t ALTER COLUMN x nvarchar(9)", true)]
    [InlineData("CREATE PROCEDURE dbo.other AS SELECT 1 AS n", false)]
    public void A_recursive_call_may_change_a_table_by_a_procedure_defined_again(string script, bool isDoubted)
    {
        var doc = Infer(
            ("h", "CREATE PROCEDURE dbo.h AS SET NOCOUNT ON; DECLARE @i int = 1"),
            ("b", """
                CREATE PROCEDURE dbo.b @n int AS
                SET NOCOUNT ON;
                IF @n > 0 BEGIN DECLARE @m int = @n - 1; EXEC dbo.b @m WITH RESULT SETS NONE; SELECT t.x FROM #t AS t; END
                ELSE EXEC dbo.h WITH RESULT SETS NONE;
                """),
            ("p", "CREATE PROCEDURE dbo.p AS SET NOCOUNT ON; CREATE TABLE #t (x int NOT NULL); INSERT #t VALUES (1); EXEC dbo.b 1;"),
            ("z", script));

        Assert.Equal(isDoubted, doc.Unknowns.Any(u => u.Object == "dbo.p"));
    }

    [Fact]
    public void A_recursive_call_from_changed_tables_is_read_from_those_tables()
    {
        // The recursive call reads #r after its caller wrote a null into it, so its result may be null.
        var doc = Infer(
            ("rec", """
                CREATE PROCEDURE dbo.rec @n int AS
                IF @n <= 0 SELECT r.x FROM #r AS r;
                ELSE BEGIN INSERT INTO #r (x) SELECT i.qty FROM dbo.item AS i; DECLARE @m int = @n - 1; EXEC dbo.rec @m; END
                """),
            ("rec_caller", """
                CREATE PROCEDURE dbo.rec_caller @n int AS
                DECLARE @v int = 1;
                SELECT @v AS x INTO #r;
                EXEC dbo.rec @n;
                """));

        var result = Assert.Single(Results(doc, "dbo.rec_caller"));
        var variants = result.Type is IrUnion union ? union.Variants : [result.Type];
        Assert.All(variants, v => Assert.True(ClaimsNothingNonNull(Assert.Single(Fields(doc, v), f => f.Name == "x"))));
    }

    [Theory]
    [InlineData("ROLLBACK; BEGIN TRANSACTION;", "PRINT N'x';", false)]
    [InlineData("EXEC dbo.undo;", "PRINT N'x';", false)]
    [InlineData("INSERT INTO dbo.kept (id) VALUES (1);", "ALTER TABLE #seen ALTER COLUMN id int NULL;", false)]
    [InlineData("DELETE FROM dbo.kept;", "EXEC dbo.undo;", false)]
    [InlineData("INSERT INTO dbo.kept (id) VALUES (1);", "PRINT N'x';", true)]
    [InlineData("DELETE FROM #seen;", "ALTER TABLE #seen ALTER COLUMN id int NULL;", true)]
    public void A_recursive_call_may_change_a_table_by_a_rollback_or_a_trigger(string last, string trigger, bool known)
    {
        // The innermost call does it, after which each call above reads the table. The calls between return nothing themselves, as
        // WITH RESULT SETS NONE says, so the results settle. Observed: A_trigger_that_rolls_back_undoes_what_the_procedure_did_to_its_temporary_table,
        // A_trigger_changes_the_temporary_table_of_the_procedure_whose_write_fires_it.
        var doc = Infer(
            ("kept", "CREATE TABLE dbo.kept (id int NOT NULL);"),
            ("kept_set", $"CREATE TRIGGER dbo.kept_set ON dbo.kept AFTER INSERT, DELETE AS {trigger}"),
            ("undo", "CREATE PROCEDURE dbo.undo AS ROLLBACK; BEGIN TRANSACTION;"),
            ("deep", $"CREATE PROCEDURE dbo.deep @n int AS IF @n = 0 BEGIN {last} RETURN; END; SET @n = @n - 1; EXEC dbo.deep @n WITH RESULT SETS NONE; SELECT s.id FROM #seen AS s;"),
            ("p", "CREATE PROCEDURE dbo.p AS CREATE TABLE #seen (id int NULL); BEGIN TRANSACTION; ALTER TABLE #seen ALTER COLUMN id int NOT NULL; EXEC dbo.deep 1;"));

        Assert.Equal(known, !doc.Unknowns.Any(u => u.Object == "dbo.p"));
        if (known)
            Assert.False(Field(doc, "id").Nullable);
    }

    [Theory]
    [InlineData("a", "b")]
    [InlineData("b", "a")]
    public void Procedures_that_call_each_other_are_read_whole_whichever_is_first(string first, string second)
    {
        // Read from either, what the other may do to the table counts. Each is inferred on its own before dbo.p is.
        var doc = Infer(
            (first, $"CREATE PROCEDURE dbo.{first} @n int AS EXEC dbo.{second} @n WITH RESULT SETS NONE; IF @n = 1 SELECT s.id FROM #seen AS s;"),
            (second, $"CREATE PROCEDURE dbo.{second} @n int AS IF @n = 0 BEGIN ALTER TABLE #seen ALTER COLUMN id int NULL; RETURN; END; SET @n = @n - 1; EXEC dbo.{first} @n WITH RESULT SETS NONE;"),
            ("p", $"CREATE PROCEDURE dbo.p AS CREATE TABLE #seen (id int NOT NULL); EXEC dbo.{first} 1;"));

        Assert.Contains(doc.Unknowns, u => u.Object == "dbo.p" && u.Path == "results[0][].id");
    }

    [Theory]
    [InlineData("ROLLBACK; BEGIN TRANSACTION;", false, "abc")]
    [InlineData("ROLLBACK; BEGIN TRANSACTION;", false, "acb")]
    [InlineData("ROLLBACK; BEGIN TRANSACTION;", false, "bac")]
    [InlineData("ROLLBACK; BEGIN TRANSACTION;", false, "bca")]
    [InlineData("ROLLBACK; BEGIN TRANSACTION;", false, "cab")]
    [InlineData("ROLLBACK; BEGIN TRANSACTION;", false, "cba")]
    [InlineData("INSERT INTO dbo.kept (id) VALUES (1);", false, "abc")]
    [InlineData("INSERT INTO dbo.kept (id) VALUES (1);", false, "acb")]
    [InlineData("INSERT INTO dbo.kept (id) VALUES (1);", false, "bac")]
    [InlineData("INSERT INTO dbo.kept (id) VALUES (1);", false, "bca")]
    [InlineData("INSERT INTO dbo.kept (id) VALUES (1);", false, "cab")]
    [InlineData("INSERT INTO dbo.kept (id) VALUES (1);", false, "cba")]
    [InlineData("ALTER TABLE #seen ALTER COLUMN id int NULL;", false, "abc")]
    [InlineData("ALTER TABLE #seen ALTER COLUMN id int NULL;", false, "acb")]
    [InlineData("ALTER TABLE #seen ALTER COLUMN id int NULL;", false, "bac")]
    [InlineData("ALTER TABLE #seen ALTER COLUMN id int NULL;", false, "bca")]
    [InlineData("ALTER TABLE #seen ALTER COLUMN id int NULL;", false, "cab")]
    [InlineData("ALTER TABLE #seen ALTER COLUMN id int NULL;", false, "cba")]
    [InlineData("PRINT N'x';", true, "abc")]
    [InlineData("PRINT N'x';", true, "acb")]
    [InlineData("PRINT N'x';", true, "bac")]
    [InlineData("PRINT N'x';", true, "bca")]
    [InlineData("PRINT N'x';", true, "cab")]
    [InlineData("PRINT N'x';", true, "cba")]
    public void Three_procedures_that_call_each_other_are_read_whole_in_any_order(string last, bool known, string order)
    {
        // a calls b, b calls c, and c, the last reached, does it at its deepest, or calls a again and then reads the table: only what the
        // recursive call is taken to change says whether the column may be NULL there. Each has a caller of its own, and the callers
        // are inferred in each order (by name, before the three), so what is kept of one procedure is asked for by the others.
        var callers = order.Select((name, i) => ($"from_{i}", $"""
            CREATE PROCEDURE dbo.from_{i} AS
            CREATE TABLE #seen (id int NULL); BEGIN TRANSACTION; ALTER TABLE #seen ALTER COLUMN id int NOT NULL; EXEC dbo.loop_{name} 3;
            """));
        var doc = Infer([
            ("kept", "CREATE TABLE dbo.kept (id int NOT NULL);"),
            ("kept_set", "CREATE TRIGGER dbo.kept_set ON dbo.kept AFTER INSERT AS ALTER TABLE #seen ALTER COLUMN id int NULL;"),
            .. callers,
            ("loop_a", "CREATE PROCEDURE dbo.loop_a @n int AS EXEC dbo.loop_b @n;"),
            ("loop_b", "CREATE PROCEDURE dbo.loop_b @n int AS EXEC dbo.loop_c @n;"),
            ("loop_c", $"CREATE PROCEDURE dbo.loop_c @n int AS IF @n = 0 BEGIN {last} RETURN; END; SET @n = @n - 1; EXEC dbo.loop_a @n WITH RESULT SETS NONE; SELECT s.id FROM #seen AS s;")]);

        for (var i = 0; i < order.Length; i++)
            Assert.Equal(known, !doc.Unknowns.Any(u => u.Object == $"dbo.from_{i}"));
    }
}
