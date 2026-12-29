using Haruspex.Cli;
using Haruspex.Diagnostics;
using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>
/// The warning HAR2113, for a statement that fails whenever it runs in a module the server creates (decision 0263). What the server does with each is observed in
/// <c>FailingStatementObservationTests</c>.
/// </summary>
public class FailingStatementTests
{
    private const string Tables = """
        CREATE TABLE shop.orders (id int NOT NULL PRIMARY KEY, qty int NOT NULL);
        GO
        CREATE SYNONYM shop.sales FOR shop.orders;
        GO
        CREATE PROCEDURE shop.sends AS SELECT 1 AS a FOR JSON PATH;
        GO
        """;

    private static Outcome<IrDocument> Run(params string[] modules) =>
        InferProcedure.Inferred("*.*", [("tables.sql", Tables), .. modules.Select((m, i) => ($"p{i}.sql", m))]);

    private static List<string> Said(params string[] modules) =>
        [.. Run(modules).Diagnostics.Where(d => d.Code.ToString() == "HAR2113").Select(d => d.Message)];

    [Fact]
    public void A_procedure_with_no_result_for_it_says_why_and_its_results_stay_as_they_are()
    {
        var run = Run("CREATE PROCEDURE shop.p AS CREATE TABLE #d (a int, a int); SELECT 1 AS z;");
        var warning = Assert.Single(run.Diagnostics, d => d.Code.ToString() == "HAR2113");
        Assert.Equal(DiagnosticSeverity.Warning, warning.Code.Severity);
        Assert.Equal(
            "p0.sql:1:28: Every call of shop.p fails, whether or not it reaches this statement: it makes #d with two columns named a, which SQL Server refuses (error 2705, unless it finds another error first).",
            $"{warning.At}: {warning.Message}");
        Assert.Empty(run.Expected().Objects.Single(o => o.Id == "shop.p").Results!);
    }

    [Theory]
    [InlineData("SELECT id, id INTO #d FROM shop.orders;", "Every call of shop.p fails")]
    [InlineData("RETURN; SELECT id, id INTO #d FROM shop.orders;", "Every call of shop.p fails")]
    [InlineData("SELECT id, id INTO #d FROM shop.orders OPTION (RECOMPILE);", "Each call of shop.p that reaches this statement fails")]
    [InlineData("DECLARE @x int; SELECT @x = 1 FOR JSON PATH OPTION (HASH JOIN, RECOMPILE);", "Each call of shop.p that reaches this statement fails")]
    [InlineData("SELECT id, id INTO #d FROM shop.orders OPTION (HASH JOIN);", "Every call of shop.p fails")]
    [InlineData("SELECT id, id INTO #d FROM shop.sales;", "Each call of shop.p that reaches this statement fails")]
    [InlineData("SELECT id, id INTO #d FROM shop.missing;", "Each call of shop.p that reaches this statement fails")]
    [InlineData("WITH c AS (SELECT * FROM shop.missing) SELECT 1 AS a, 2 AS a INTO #d;", "Each call of shop.p that reaches this statement fails")]
    [InlineData("SELECT 1 AS a, 2 AS a INTO #d FROM (VALUES (1)) AS v (n);", "Every call of shop.p fails")]
    [InlineData("SELECT 1 AS a, 2 AS a INTO #d FROM OPENJSON(N'[]');", "Each call of shop.p that reaches this statement fails")]
    [InlineData("DECLARE @x int; SELECT @x = id FROM shop.orders FOR XML PATH;", "Every call of shop.p fails")]
    [InlineData("CREATE TABLE #t (a int); INSERT INTO #t (a, a) VALUES (1, 2);", "Each call of shop.p that reaches this statement fails")]
    [InlineData("CREATE TABLE #t (a int); RETURN; UPDATE #t SET a = 1, a = 2;", "Each call of shop.p that reaches this statement fails")]
    [InlineData("CREATE TABLE #t (a int); MERGE #t AS t USING shop.orders AS o ON o.id = t.a WHEN MATCHED THEN UPDATE SET a = 1, a = 2;", "Each call of shop.p that reaches this statement fails")]
    [InlineData("CREATE TABLE #t (a int); DECLARE @i tinyint; UPDATE #t SET @i = a = 5;", "Each call of shop.p that reaches this statement fails")]
    [InlineData("CREATE TABLE #t (a nvarchar(max)); INSERT INTO #t EXEC shop.sends;", "This statement of shop.p fails whenever it runs")]
    public void It_is_every_call_only_where_nothing_the_statement_names_may_have_it_wait(string body, string says) =>
        Assert.StartsWith(says, Assert.Single(Said($"CREATE PROCEDURE shop.p AS {body}")), StringComparison.Ordinal);

    [Theory]
    [InlineData("THROW 50001, N'no', 1;")]
    [InlineData("CREATE TABLE #t (a int); INSERT INTO #t (a, A) VALUES (1, 2);")]
    [InlineData("CREATE TABLE #t (g geometry, h geometry); SELECT g.STX, h.STX INTO #d FROM #t;")]
    [InlineData("CREATE TABLE #t (a int); UPDATE #t SET a = 1;")]
    [InlineData("EXEC (N'CREATE TABLE #d (a int, a int)');")]
    [InlineData("EXEC (N'CREATE TABLE #t (g geometry, STSrid int)'); UPDATE t SET g.STSrid = 1, STSrid = 2 FROM #t AS t JOIN shop.orders AS g ON g.id = t.STSrid;")]
    [InlineData("DECLARE @i tinyint, @n int = 0; CREATE TABLE #t (a int); WHILE @n < 2 BEGIN IF @n = 1 UPDATE #t SET @i = a = 5; ALTER TABLE #t ALTER COLUMN a tinyint; SET @n += 1 END;")]
    [InlineData("DECLARE @i tinyint, @n int = 0; CREATE TABLE #t (a int); IF @n = 0 GOTO alt; upd: UPDATE #t SET @i = a = 5; GOTO done; alt: ALTER TABLE #t ALTER COLUMN a tinyint; GOTO upd; done: SELECT 2 AS y;")]
    [InlineData("EXEC shop.sends;")]
    [InlineData("CREATE TABLE #d (a int, a int); DECLARE @v TABLE (b int, b int);")]
    [InlineData("SELECT qty FROM shop.orders WHERE missing = 1; CREATE TABLE #d (a int, a int);")]
    public void Nothing_is_said_where_it_may_run_or_another_warning_says_the_module_is_not_created(string body) =>
        Assert.Empty(Said($"CREATE PROCEDURE shop.p AS {body}"));

    [Theory]
    [InlineData("a int", "@v tinyint", "whose values @v can't hold, which SQL Server refuses (error 425,")]
    [InlineData("a varchar(10)", "@v varchar(5)", "whose values @v can't hold, which SQL Server refuses (error 426,")]
    [InlineData("a decimal(9,2)", "@v decimal(5,2)", "whose values @v can't hold, which SQL Server refuses (error 4187,")]
    [InlineData("a nvarchar(max)", "@v json", "whose values @v can't hold, which SQL Server refuses (error 425,")]
    [InlineData("a json", "@v nvarchar(max)", "whose values @v can't hold, which SQL Server refuses (error 425,")]
    [InlineData("a vector(3)", "@v int", "whose values @v can't hold, which SQL Server refuses (error 425,")]
    [InlineData("a json", "@v vector(3)", "whose values @v can't hold, which SQL Server refuses (error 425,")]
    [InlineData("a vector(4)", "@v vector(3)", "whose values @v can't hold, which SQL Server refuses (error 42204,")]
    [InlineData("a xml", "@v json", "whose values @v can't hold, which SQL Server refuses (error 425,")]
    [InlineData("a sql_variant", "@v int", "whose values @v can't hold, which SQL Server refuses (error 425,")]
    [InlineData("a geometry", "@v geography", "whose values @v can't hold, which SQL Server refuses (error 425,")]
    [InlineData("a varchar(10), b int", "@v varchar(5)", "whose values @v can't hold, which SQL Server refuses (error 426,")]
    public void A_variable_beside_a_column_it_is_refused_with_is_given_the_error_of_that_pair(string column, string variable, string says) =>
        Assert.Contains($"it sets @v beside the column a of #t, {says}", Assert.Single(Said($"CREATE PROCEDURE shop.p AS CREATE TABLE #t ({column}); DECLARE {variable}; UPDATE #t SET @v = a = NULL;")), StringComparison.Ordinal);

    [Fact]
    public void A_variable_the_column_can_t_be_set_beside_is_named_before_a_column_set_twice() =>
        Assert.Contains("(error 426,", Assert.Single(Said("CREATE PROCEDURE shop.p AS CREATE TABLE #t (a varchar(10)); DECLARE @v varchar(5); UPDATE #t SET a = NULL, @v = a = NULL;")), StringComparison.Ordinal);

    [Theory]
    [InlineData("a vector(3)", "@v vector(3)")]
    [InlineData("a json", "@v json")]
    [InlineData("a xml", "@v xml")]
    [InlineData("a geometry", "@v geometry")]
    [InlineData("a vector(3, float16)", "@v vector(3)")]
    [InlineData("a vector(3, float16)", "@v int")]
    public void Nothing_is_said_of_a_variable_of_the_column_s_type_or_beside_a_type_not_read(string column, string variable) =>
        Assert.Empty(Said($"CREATE PROCEDURE shop.p AS CREATE TABLE #t ({column}); DECLARE {variable}; UPDATE #t SET @v = a = NULL; SELECT 1 AS z;"));

    [Fact]
    public void A_variable_beside_a_column_of_another_collation_is_given_error_549()
    {
        using var dir = new TempDirectory();
        dir.File("p.sql", "CREATE PROCEDURE dbo.p AS CREATE TABLE #t (a varchar(10) COLLATE Latin1_General_BIN2); DECLARE @v varchar(10); UPDATE #t SET @v = a = NULL;");
        var project = SqlProject.Load(dir.Path, "Latin1_General_100_CI_AS");
        Assert.Contains(
            "it sets @v beside the column a of #t, whose collation is not @v's, which SQL Server refuses (error 549,",
            Assert.Single(project.Infer(project.Procedures).Diagnostics, d => d.Code.ToString() == "HAR2113").Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_callee_s_write_to_its_caller_s_table_is_not_judged_by_one_caller() =>
        Assert.Empty(Said(
            "CREATE PROCEDURE shop.fills AS DECLARE @i tinyint; UPDATE #t SET @i = a = 5;",
            "CREATE PROCEDURE shop.p AS CREATE TABLE #t (a int); EXEC shop.fills;"));

    /// <summary>What the callers in the run give it is not all that may call it: another's <c>#c</c> may be one it runs over.</summary>
    [Theory]
    [InlineData("DECLARE @v varchar(5); UPDATE #c SET @v = a = NULL;")]
    [InlineData("DECLARE @v varchar(5); SELECT a INTO #t FROM #c; UPDATE #t SET @v = a = NULL;")]
    [InlineData("DECLARE @v varchar(5); CREATE TABLE #t (b int); INSERT INTO #t SELECT 1 FROM #c; SELECT c.a INTO #u FROM #c AS c JOIN #t AS t ON t.b = 1; UPDATE #u SET @v = a = NULL;")]
    [InlineData("SELECT a INTO #t FROM #c; UPDATE #t SET a = NULL, a.STSrid = 1;")]
    public void Nothing_is_said_that_rests_on_the_table_of_the_callers_in_the_run(string body)
    {
        (string, string)[] callee = [("tables.sql", Tables), ("q.sql", $"CREATE PROCEDURE shop.q AS {body}")];
        foreach (var include in new[] { "shop.calls1", "shop.calls*", "*.*" })
        {
            foreach (var type in new[] { "varchar(20)", "geometry" })
            {
                var run = InferProcedure.Inferred(include, [.. callee, ("one.sql", $"CREATE PROCEDURE shop.calls1 AS CREATE TABLE #c (a {type}); EXEC shop.q;"), ("two.sql", $"CREATE PROCEDURE shop.calls2 AS CREATE TABLE #c (a {type}); EXEC shop.q;")]);
                Assert.DoesNotContain(run.Diagnostics, d => d.Code.ToString() == "HAR2113");
            }
        }
    }

    [Theory]
    [InlineData("DECLARE @i tinyint; CREATE TABLE #t (a int); UPDATE #t SET @i = a = 5;", "*.*")]
    [InlineData("UPDATE #c SET a = 1, a = 2;", "*.*")]
    [InlineData("UPDATE #c SET a = 1, a = 2;", "shop.calls")]
    [InlineData("SELECT a, a INTO #d FROM #c;", "shop.calls")]
    [InlineData("DECLARE @x int; SELECT @x = 1 FROM #c FOR XML PATH;", "shop.calls")]
    public void What_fails_whatever_table_a_caller_makes_is_said(string body, string include) =>
        Assert.StartsWith(
            "Each call of shop.q that reaches this statement fails",
            Assert.Single(
                InferProcedure.Inferred(
                    include,
                    ("tables.sql", Tables),
                    ("q.sql", $"CREATE PROCEDURE shop.q AS {body}"),
                    ("calls.sql", "CREATE PROCEDURE shop.calls AS CREATE TABLE #c (a int); EXEC shop.q;")).Diagnostics,
                d => d.Code.ToString() == "HAR2113").Message,
            StringComparison.Ordinal);

    /// <summary>What a callee does before the statement may rest on the caller's table too: here it alters the table, unless its own write to <c>#c</c> fails.</summary>
    [Fact]
    public void Nothing_is_said_where_a_callee_that_reads_the_caller_s_table_may_alter_the_one_written()
    {
        foreach (var include in new[] { "shop.calls", "*.*" })
        {
            var run = InferProcedure.Inferred(
                include,
                ("tables.sql", Tables),
                ("s.sql", "CREATE PROCEDURE shop.s AS DECLARE @w varchar(5); UPDATE #c SET @w = a = NULL; ALTER TABLE #t ALTER COLUMN a varchar(5);"),
                ("q.sql", "CREATE PROCEDURE shop.q AS DECLARE @v varchar(5), @n int = 1; CREATE TABLE #t (a char(9)); IF @n = 1 EXEC shop.s; UPDATE #t SET @v = a = NULL;"),
                ("calls.sql", "CREATE PROCEDURE shop.calls AS CREATE TABLE #c (a varchar(20)); EXEC shop.q;"));
            Assert.DoesNotContain(run.Diagnostics, d => d.Code.ToString() == "HAR2113" && d.Message.Contains("shop.q", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void A_callee_that_sets_a_variable_with_for_json_is_not_said_to_send_a_document() =>
        Assert.StartsWith(
            "Every call of shop.assigns fails",
            Assert.Single(Said(
                "CREATE PROCEDURE shop.assigns AS DECLARE @x int; SELECT @x = 1 FOR JSON PATH;",
                "CREATE PROCEDURE shop.p AS CREATE TABLE #t (a nvarchar(max)); INSERT INTO #t EXEC shop.assigns;")),
            StringComparison.Ordinal);

    [Fact]
    public void A_trigger_s_names_the_write_that_fires_it() =>
        Assert.StartsWith(
            "Every write that fires shop.fires fails, whether or not it reaches this statement: it makes #d",
            Assert.Single(Said(
                "CREATE TRIGGER shop.fires ON shop.orders AFTER INSERT AS CREATE TABLE #d (a int, a int);",
                "CREATE PROCEDURE shop.p AS INSERT INTO shop.orders VALUES (1, 2);")),
            StringComparison.Ordinal);

    [Fact]
    public void A_statement_two_procedures_reach_is_warned_of_once() =>
        Assert.Single(Said(
            "CREATE PROCEDURE shop.q AS CREATE TABLE #d (a int, a int);",
            "CREATE PROCEDURE shop.p AS EXEC shop.q; EXEC shop.q;"));
}
