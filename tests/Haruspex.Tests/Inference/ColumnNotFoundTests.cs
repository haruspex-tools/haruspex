using System.Globalization;
using Haruspex.Diagnostics;
using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A column SQL Server can't find that reaches no output is a warning, HAR2110, worded by when the server refuses it (decision
/// 0230): at CREATE; when the statement runs, for a temporary table the module creates or its caller's; or either, where the
/// statement also names a table that may not be there. A column that reaches the output is HAR2009's unknown, and warned of no
/// more. Each outcome is observed in <c>BindingObservationTests.ColumnsNotFound</c>.
/// </summary>
public partial class ColumnNotFoundTests
{
    private const string Tables = """
        CREATE TABLE shop.orders (id int NOT NULL PRIMARY KEY, qty int NOT NULL, note nvarchar(50) NULL, placed datetime2(0) NOT NULL, doc xml NULL);
        GO
        CREATE TABLE shop.lines (id int NOT NULL PRIMARY KEY, order_id int NOT NULL, qty int NOT NULL);
        GO
        CREATE VIEW shop.open_orders AS SELECT id, qty FROM shop.orders;
        GO
        CREATE FUNCTION shop.lines_of (@order_id int) RETURNS TABLE AS RETURN SELECT l.id, l.qty FROM shop.lines AS l WHERE l.order_id = @order_id;
        GO
        CREATE SYNONYM shop.order_lines FOR shop.lines;
        GO
        CREATE TABLE shop.sites (id int NOT NULL PRIMARY KEY, geo geography NULL);
        GO
        """;

    private static Outcome<IrDocument> Run(params string[] procedures) =>
        InferProcedure.Inferred("*.*", [("tables.sql", Tables), .. procedures.Select((p, i) => ($"p{i}.sql", p))]);

    private static IReadOnlyList<Diagnostic> Warnings(Outcome<IrDocument> run) =>
        [.. run.Diagnostics.Where(d => d.Code.ToString() == "HAR2110")];

    /// <summary>The one HAR2110 of a procedure, by its place and message.</summary>
    private static string Warned(string procedure) => Single(Run(procedure));

    private static string Single(Outcome<IrDocument> run)
    {
        var warning = Assert.Single(Warnings(run));
        Assert.Equal(DiagnosticSeverity.Warning, warning.Code.Severity);
        return $"{warning.At}: {warning.Message}";
    }

    /// <summary>Where <paramref name="marker"/>'s <paramref name="nth"/> occurrence starts in a one-line <paramref name="sql"/>, as a diagnostic gives it.</summary>
    private static string At(string sql, string marker, int nth = 1, string file = "p0.sql")
    {
        var index = -1;
        for (var i = 0; i < nth; i++)
            index = sql.IndexOf(marker, index + 1, StringComparison.Ordinal);
        return string.Create(CultureInfo.InvariantCulture, $"{file}:1:{index + 1}");
    }

    // ---- refused at CREATE -----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("CREATE PROCEDURE shop.p AS SELECT id FROM shop.orders WHERE missing = 1;")]
    [InlineData("CREATE PROCEDURE shop.p AS SELECT id FROM shop.orders ORDER BY missing;")]
    [InlineData("CREATE PROCEDURE shop.p AS SELECT COUNT(*) AS n FROM shop.orders GROUP BY missing;")]
    [InlineData("CREATE PROCEDURE shop.p AS SELECT COUNT(*) AS n FROM shop.orders GROUP BY qty HAVING MAX(missing) > 1;")]
    [InlineData("CREATE PROCEDURE shop.p AS IF EXISTS (SELECT 1 FROM shop.orders WHERE missing = 1) SELECT 1 AS one;")]
    [InlineData("CREATE PROCEDURE shop.p AS WHILE EXISTS (SELECT 1 FROM shop.orders WHERE missing = 1) BREAK;")]
    [InlineData("CREATE PROCEDURE shop.p AS SELECT CASE WHEN missing = 1 THEN 1 ELSE 0 END AS c FROM shop.orders;")]
    [InlineData("CREATE PROCEDURE shop.p AS SELECT COUNT(missing) AS n FROM shop.orders;")]
    [InlineData("CREATE PROCEDURE shop.p AS SELECT JSON_VALUE(missing, '$.a') AS j FROM shop.orders;")]
    [InlineData("CREATE PROCEDURE shop.p AS BEGIN CREATE TABLE #t (n int); INSERT INTO #t (n) SELECT missing FROM shop.orders; SELECT COUNT(*) AS c FROM #t; END;")]
    [InlineData("CREATE PROCEDURE shop.p AS BEGIN DECLARE @t TABLE (n int); INSERT INTO @t (n) SELECT missing FROM shop.orders; SELECT COUNT(*) AS c FROM @t; END;")]
    [InlineData("CREATE PROCEDURE shop.p AS UPDATE shop.orders SET qty = missing;")]
    [InlineData("CREATE PROCEDURE shop.p AS UPDATE shop.orders SET qty = 1 WHERE missing = 1;")]
    [InlineData("CREATE PROCEDURE shop.p AS DELETE FROM shop.orders WHERE missing = 1;")]
    [InlineData("CREATE PROCEDURE shop.p @n int OUTPUT AS SELECT @n = missing FROM shop.orders;")]
    [InlineData("CREATE PROCEDURE shop.p AS RETURN (SELECT MAX(missing) FROM shop.orders);")]
    [InlineData("CREATE PROCEDURE shop.p AS BEGIN DECLARE @a int; SELECT @a = missing FROM shop.orders; SELECT 1 AS one; END;")]
    [InlineData("CREATE PROCEDURE shop.p AS BEGIN DECLARE @a int; SELECT @a = missing FROM shop.orders; SELECT ISNULL(@a, 0) AS a; END;")]
    [InlineData("CREATE PROCEDURE shop.p AS BEGIN DECLARE @a int; SET @a = (SELECT MAX(missing) FROM shop.orders); SELECT 1 AS one; END;")]
    [InlineData("CREATE PROCEDURE shop.p AS WITH c AS (SELECT id FROM shop.orders) SELECT id FROM c WHERE missing = 1;")]
    [InlineData("CREATE PROCEDURE shop.p AS SELECT id FROM shop.open_orders WHERE missing = 1;")]
    [InlineData("CREATE PROCEDURE shop.p AS BEGIN SELECT 1 AS one FROM shop.nowhere; SELECT id FROM shop.orders WHERE missing = 1; END;")]
    [InlineData("CREATE PROCEDURE shop.p AS SELECT o.id FROM shop.orders AS o WHERE NOT EXISTS (SELECT 1 FROM shop.lines AS l WHERE l.order_id = o.id AND missing = 1);")]
    [InlineData("CREATE PROCEDURE shop.p AS SELECT id FROM shop.orders WHERE id IN (SELECT missing FROM shop.lines);")]
    [InlineData("CREATE PROCEDURE shop.p AS SELECT id, ROW_NUMBER() OVER (PARTITION BY missing ORDER BY id) AS n FROM shop.orders;")]
    // Beside a keyword argument, the other arguments are still columns.
    [InlineData("CREATE PROCEDURE shop.p AS SELECT id FROM shop.orders WHERE ISJSON(missing, ARRAY) = 1;")]
    [InlineData("CREATE PROCEDURE shop.p AS SELECT id FROM shop.orders WHERE DATEADD(day, missing, placed) IS NOT NULL;")]
    [InlineData("CREATE PROCEDURE shop.p AS SELECT id FROM shop.orders WHERE JSON_OBJECT('a': missing ABSENT ON NULL) IS NOT NULL;")]
    public void A_column_no_table_in_scope_has_refuses_the_procedure_at_create(string procedure) =>
        Assert.Equal(
            $"{At(procedure, "missing")}: SQL Server refuses to create the procedure shop.p: no table in scope has the column missing (error 207).",
            Warned(procedure));

    [Fact]
    public void A_column_its_table_lacks_names_the_table()
    {
        const string Procedure = "CREATE PROCEDURE shop.p AS SELECT o.id FROM shop.orders AS o WHERE o.missing = 1;";
        Assert.Equal(
            $"{At(Procedure, "o.missing")}: SQL Server refuses to create the procedure shop.p: the table shop.orders has no column missing (error 207).",
            Warned(Procedure));
    }

    [Fact]
    public void A_column_two_tables_have_unqualified_is_ambiguous()
    {
        const string Procedure = "CREATE PROCEDURE shop.p AS SELECT o.id FROM shop.orders AS o JOIN shop.lines AS l ON l.order_id = o.id WHERE qty = 1;";
        Assert.Equal(
            $"{At(Procedure, "qty")}: SQL Server refuses to create the procedure shop.p: the column qty is ambiguous: more than one table in scope has it (error 209).",
            Warned(Procedure));
    }

    [Fact]
    public void A_column_a_table_variable_lacks_refuses_the_procedure_at_create()
    {
        const string Procedure = "CREATE PROCEDURE shop.p AS BEGIN DECLARE @t TABLE (n int); SELECT 1 AS one FROM @t AS t WHERE t.missing = 1; END;";
        Assert.Matches(@"^p0\.sql:1:\d+: SQL Server refuses to create the procedure shop\.p: .*missing \(error 207\)\.$", Warned(Procedure));
    }

    [Theory]
    [InlineData("CREATE VIEW shop.v AS SELECT id FROM shop.orders WHERE missing = 1;\nGO\nCREATE PROCEDURE shop.p AS SELECT id FROM shop.v;", "view shop.v")]
    [InlineData("CREATE FUNCTION shop.f () RETURNS TABLE AS RETURN SELECT id FROM shop.orders WHERE missing = 1;\nGO\nCREATE PROCEDURE shop.p AS SELECT id FROM shop.f();", "function shop.f")]
    public void A_view_or_function_is_refused_at_create_whoever_reads_it(string definitions, string named)
    {
        var warning = Single(Run(definitions));
        Assert.EndsWith($"SQL Server refuses to create the {named}: no table in scope has the column missing (error 207).", warning, StringComparison.Ordinal);
        Assert.StartsWith(At(definitions, "missing"), warning, StringComparison.Ordinal);
    }

    // ---- refused when the statement runs ---------------------------------------------------------------------------------

    [Theory]
    [InlineData("CREATE PROCEDURE shop.p AS BEGIN CREATE TABLE #t (n int); SELECT 1 AS one FROM #t WHERE missing = 1; END;", "missing")]
    [InlineData("CREATE PROCEDURE shop.p AS BEGIN CREATE TABLE #t (n int); SELECT n FROM #t ORDER BY missing; END;", "missing")]
    [InlineData("CREATE PROCEDURE shop.p AS BEGIN CREATE TABLE #t (n int); UPDATE #t SET n = 1 WHERE missing = 1; END;", "missing")]
    [InlineData("CREATE PROCEDURE shop.p AS BEGIN CREATE TABLE #t (n int); SELECT o.id FROM shop.orders AS o JOIN #t AS t ON t.n = o.id WHERE t.missing = 1; END;", "t.missing")]
    public void A_column_the_procedures_own_temporary_table_lacks_fails_when_the_statement_runs(string procedure, string column)
    {
        var warning = Warned(procedure);
        Assert.StartsWith(At(procedure, column), warning, StringComparison.Ordinal);
        Assert.EndsWith(
            ": SQL Server refuses this statement of the procedure shop.p when it runs: #t has no column missing (error 207). The procedure creates #t itself, so the statement is bound only when it runs.",
            warning,
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_column_a_callers_temporary_table_lacks_names_the_caller_and_fails_when_it_calls()
    {
        const string Inner = "CREATE PROCEDURE shop.c_inner AS SELECT 1 AS one FROM #caller AS c WHERE c.missing = 1;";
        const string Outer = "CREATE PROCEDURE shop.c_outer AS BEGIN CREATE TABLE #caller (id int); EXEC shop.c_inner; END;";

        var warning = Single(Run(Inner, Outer));
        Assert.Equal(
            $"{At(Inner, "c.missing")}: When shop.c_outer calls the procedure shop.c_inner, SQL Server refuses this statement as it runs: the #caller shop.c_outer creates has no column missing (error 207).",
            warning);
        Assert.DoesNotContain("creates #caller itself", warning, StringComparison.Ordinal);
    }

    [Fact]
    public void A_callers_temporary_table_with_the_column_gives_no_warning() =>
        Assert.Empty(Warnings(Run(
            "CREATE PROCEDURE shop.c_inner AS SELECT 1 AS one FROM #caller AS c WHERE c.missing = 1;",
            "CREATE PROCEDURE shop.c_outer AS BEGIN CREATE TABLE #caller (id int, missing int); EXEC shop.c_inner; END;")));

    [Fact]
    public void A_temporary_table_created_only_after_the_statement_is_the_callers()
    {
        const string Inner = "CREATE PROCEDURE shop.c_inner AS BEGIN SELECT 1 AS one FROM #caller WHERE missing = 1; CREATE TABLE #caller (id int); END;";
        const string Outer = "CREATE PROCEDURE shop.c_outer AS BEGIN CREATE TABLE #caller (id int); EXEC shop.c_inner; END;";

        Assert.Equal(
            $"{At(Inner, "missing")}: When shop.c_outer calls the procedure shop.c_inner, SQL Server refuses this statement as it runs: the #caller shop.c_outer creates has no column missing (error 207).",
            Single(Run(Inner, Outer)));
    }

    [Theory]
    // Created before the statement only in a branch, the table may be the caller's.
    [InlineData("CREATE PROCEDURE shop.c_inner @n int AS BEGIN IF @n = 1 CREATE TABLE #caller (id int); SELECT 1 AS one FROM #caller WHERE missing = 1; END;")]
    // Beside another source, an unqualified name may be the caller's column: one caller's table may have it.
    [InlineData("CREATE PROCEDURE shop.c_inner AS SELECT o.id FROM shop.orders AS o JOIN #caller AS c ON c.id = o.id WHERE missing = 1;")]
    [InlineData("CREATE PROCEDURE shop.c_inner AS SELECT c.id FROM #caller AS c WHERE EXISTS (SELECT 1 FROM shop.lines AS l WHERE l.id = c.id AND missing = 1);")]
    public void A_name_a_callers_temporary_table_may_have_gives_no_warning(string inner) =>
        Assert.Empty(Warnings(Run(inner, "CREATE PROCEDURE shop.c_outer AS BEGIN CREATE TABLE #caller (id int); EXEC shop.c_inner; END;")));

    [Fact]
    public void A_name_a_project_table_and_a_callers_temporary_table_both_have_gives_no_warning() =>
        Assert.Empty(Warnings(Run(
            "CREATE PROCEDURE shop.c_inner AS SELECT o.id FROM shop.orders AS o JOIN #caller AS c ON c.id = o.id WHERE qty = 1;",
            "CREATE PROCEDURE shop.c_outer AS BEGIN CREATE TABLE #caller (id int, qty int); EXEC shop.c_inner; END;")));

    // ---- refused at CREATE or when it runs: the hedge --------------------------------------------------------------------

    [Theory]
    [InlineData("CREATE PROCEDURE shop.p AS SELECT o.id FROM shop.orders AS o JOIN shop.nowhere AS x ON x.id = o.id WHERE o.missing = 1;", "shop.nowhere, which the project doesn't define,")]
    [InlineData("CREATE PROCEDURE shop.p AS SELECT o.id FROM shop.orders AS o WHERE o.missing = 1 AND EXISTS (SELECT 1 FROM shop.nowhere);", "shop.nowhere, which the project doesn't define,")]
    [InlineData("CREATE PROCEDURE shop.p AS SELECT o.id FROM shop.orders AS o JOIN elsewhere.dbo.t AS x ON x.id = o.id WHERE o.missing = 1;", "elsewhere.dbo.t, which the project doesn't define,")]
    [InlineData("CREATE PROCEDURE shop.p AS BEGIN CREATE TABLE #t (n int); SELECT o.id FROM shop.orders AS o JOIN #t AS t ON t.n = o.id WHERE o.missing = 1; END;", "the temporary table #t")]
    [InlineData("CREATE PROCEDURE shop.p AS SELECT o.id FROM shop.orders AS o JOIN shop.order_lines AS l ON l.order_id = o.id WHERE o.missing = 1;", "the synonym shop.order_lines")]
    [InlineData("CREATE VIEW shop.v AS SELECT id FROM shop.orders WHERE missing = 1;\nGO\nCREATE PROCEDURE shop.p AS SELECT o.id FROM shop.orders AS o JOIN shop.v AS v ON v.id = o.id WHERE o.missing = 1;", "shop.v, which SQL Server may not have created,")]
    // A view SQL Server refuses for a table it can't find, which no HAR2110 of its own reports.
    [InlineData("CREATE VIEW shop.v AS SELECT id FROM shop.nowhere;\nGO\nCREATE PROCEDURE shop.p AS SELECT o.id FROM shop.orders AS o JOIN shop.v AS v ON v.id = o.id WHERE o.missing = 1;", "shop.v, which SQL Server may not have created,")]
    // A view or function SQL Server refuses for another reason, which HAR2109 reports: two columns of one name (4506), a CTE
    // named twice (239).
    [InlineData("CREATE VIEW shop.v AS SELECT id, id FROM shop.orders;\nGO\nCREATE PROCEDURE shop.p AS SELECT o.id FROM shop.v AS v JOIN shop.orders AS o ON o.id = v.id WHERE o.missing = 1;", "shop.v, which SQL Server may not have created,")]
    [InlineData("CREATE VIEW shop.v AS WITH c AS (SELECT id FROM shop.orders), c AS (SELECT id FROM shop.orders) SELECT id FROM c;\nGO\nCREATE PROCEDURE shop.p AS SELECT o.id FROM shop.v AS v JOIN shop.orders AS o ON o.id = v.id WHERE o.missing = 1;", "shop.v, which SQL Server may not have created,")]
    [InlineData("CREATE FUNCTION shop.f () RETURNS TABLE AS RETURN SELECT id, id AS id FROM shop.orders;\nGO\nCREATE PROCEDURE shop.p AS SELECT o.id FROM shop.f() AS f JOIN shop.orders AS o ON o.id = f.id WHERE o.missing = 1;", "shop.f, which SQL Server may not have created,")]
    // A scalar or table-valued function SQL Server can't find, in any schema or another database, defers the statement where it
    // comes first (4121, 208), as a table does (observed: A_procedure_whose_statement_first_names_a_table_not_there_is_created_and_fails_when_it_runs).
    [InlineData("CREATE PROCEDURE shop.p AS SELECT o.id FROM shop.orders AS o WHERE shop.no_such_fn(o.id) = 1 AND o.missing = 1;", "shop.no_such_fn, which the project doesn't define,")]
    [InlineData("CREATE PROCEDURE shop.p AS SELECT o.id FROM shop.orders AS o WHERE dbo.no_such_fn(o.id) = 1 AND o.missing = 1;", "dbo.no_such_fn, which the project doesn't define,")]
    [InlineData("CREATE PROCEDURE shop.p AS SELECT o.id FROM shop.orders AS o WHERE elsewhere.dbo.no_such_fn(o.id) = 1 AND o.missing = 1;", "elsewhere.dbo.no_such_fn, which the project doesn't define,")]
    [InlineData("CREATE PROCEDURE shop.p AS SELECT o.id FROM shop.no_such_tvf() AS f JOIN shop.orders AS o ON o.id = f.id WHERE o.missing = 1;", "shop.no_such_tvf, which the project doesn't define,")]
    // A scalar function HAR2109 says SQL Server refuses (a CTE named twice, 239).
    [InlineData("CREATE FUNCTION shop.sf_bad (@n int) RETURNS int AS BEGIN DECLARE @r int; WITH c AS (SELECT id FROM shop.orders), c AS (SELECT id FROM shop.orders) SELECT @r = MAX(id) FROM c; RETURN @r; END;\nGO\nCREATE PROCEDURE shop.p AS SELECT o.id FROM shop.orders AS o WHERE shop.sf_bad(o.id) = 1 AND o.missing = 1;", "shop.sf_bad, which SQL Server may not have created,")]
    // A scalar or multi-statement function SQL Server refuses for a column it can't find: the server can't find it either, so it
    // defers the statement (4121, 208). Their bodies are not all read here, so any of them that names a column counts, one
    // whose columns are all there included: hedged, which is true.
    [InlineData("CREATE FUNCTION shop.sf_miss (@x int) RETURNS int AS BEGIN DECLARE @r int = 0; IF EXISTS (SELECT 1 FROM shop.orders WHERE missing = 1) SET @r = 1; RETURN @r; END;\nGO\nCREATE PROCEDURE shop.p AS SELECT o.id FROM shop.orders AS o WHERE shop.sf_miss(o.id) = 1 AND o.missing = 1;", "shop.sf_miss, which SQL Server may not have created,")]
    [InlineData("CREATE FUNCTION shop.tvf_miss () RETURNS @t TABLE (id int) AS BEGIN INSERT @t SELECT id FROM shop.orders WHERE missing = 1; RETURN; END;\nGO\nCREATE PROCEDURE shop.p AS SELECT o.id FROM shop.tvf_miss() AS t JOIN shop.orders AS o ON o.id = t.id WHERE o.missing = 1;", "shop.tvf_miss, which SQL Server may not have created,")]
    [InlineData("CREATE FUNCTION shop.sf_reads (@x int) RETURNS int AS BEGIN RETURN (SELECT MAX(id) FROM shop.orders); END;\nGO\nCREATE PROCEDURE shop.p AS SELECT o.id FROM shop.orders AS o WHERE shop.sf_reads(o.id) = 1 AND o.missing = 1;", "shop.sf_reads, which SQL Server may not have created,")]
    // A view that calls such a function is refused itself (4121), so it may not be there either.
    [InlineData("CREATE FUNCTION shop.sf_miss (@x int) RETURNS int AS BEGIN DECLARE @r int = 0; IF EXISTS (SELECT 1 FROM shop.orders WHERE missing = 1) SET @r = 1; RETURN @r; END;\nGO\nCREATE VIEW shop.vf AS SELECT id FROM shop.orders WHERE shop.sf_miss(id) = 1;\nGO\nCREATE PROCEDURE shop.p AS SELECT o.id FROM shop.vf AS v JOIN shop.orders AS o ON o.id = v.id WHERE o.missing = 1;", "shop.vf, which SQL Server may not have created,")]
    // A view whose missing column reaches a result through another procedure, so HAR2009 reports it and not HAR2110.
    [InlineData("CREATE VIEW shop.v AS SELECT id, missing FROM shop.orders;\nGO\nCREATE PROCEDURE shop.q AS SELECT missing FROM shop.v;\nGO\nCREATE PROCEDURE shop.p AS SELECT o.id FROM shop.orders AS o JOIN shop.v AS v ON v.id = o.id WHERE o.missing = 1;", "shop.v, which SQL Server may not have created,")]
    // FROM is bound before the select list, so the temporary table is met before the subquery's table.
    [InlineData("CREATE PROCEDURE shop.p AS BEGIN CREATE TABLE #t (n int); SELECT (SELECT TOP (1) 1 FROM shop.nowhere) AS s, o.id FROM shop.orders AS o JOIN #t AS t ON t.n = o.id WHERE o.missing = 1; END;", "the temporary table #t or shop.nowhere, which the project doesn't define,")]
    public void A_statement_that_also_names_a_table_that_may_not_be_there_is_never_said_to_be_refused_at_create(string procedure, string names)
    {
        var warning = Warnings(Run(procedure)).Single(w => w.Message.Contains("shop.p", StringComparison.Ordinal));
        Assert.Equal(
            $"SQL Server refuses the procedure shop.p: the table shop.orders has no column missing (error 207). It does so at CREATE, or, if it meets {names} first in the statement and can't find it, only when the statement runs.",
            warning.Message);
        Assert.DoesNotContain("refuses to create", warning.Message, StringComparison.Ordinal);
    }

    [Theory]
    // A write's target that is an alias of its own FROM is the source of that alias, so it names no table that may not be there.
    [InlineData("UPDATE t SET qty = 1 FROM shop.orders AS t WHERE t.missing = 1;")]
    [InlineData("UPDATE t SET qty = 1 FROM shop.lines AS l JOIN shop.orders AS t ON t.id = l.order_id WHERE t.missing = 1;")]
    [InlineData("DELETE t FROM shop.orders AS t WHERE t.missing = 1;")]
    [InlineData("DELETE FROM t FROM shop.orders AS t WHERE t.missing = 1;")]
    public void A_target_that_is_an_alias_of_its_from_is_no_reason_to_hedge(string body) =>
        Assert.Equal("SQL Server refuses to create the procedure shop.p: the table shop.orders has no column missing (error 207).", Assert.Single(Warnings(Run($"CREATE PROCEDURE shop.p AS {body}"))).Message);

    [Theory]
    // Or its own name, where it has no alias, though the procedure's schema has no such table.
    [InlineData("UPDATE orders SET qty = 1 FROM shop.orders WHERE orders.missing = 1;")]
    [InlineData("DELETE orders FROM shop.orders WHERE orders.missing = 1;")]
    [InlineData("DELETE orders FROM shop.lines AS l JOIN shop.orders ON orders.missing = l.id;")]
    [InlineData("DELETE of_orders FROM shop.of_orders() CROSS JOIN shop.orders AS o WHERE o.missing = 1;")]
    public void Nor_is_one_that_is_a_source_of_its_from_in_another_schema(string body) =>
        Assert.Equal(
            "SQL Server refuses to create the procedure dbo.p: the table shop.orders has no column missing (error 207).",
            Assert.Single(Warnings(Run("CREATE SCHEMA shop;", "CREATE FUNCTION shop.of_orders() RETURNS TABLE AS RETURN SELECT id, qty FROM shop.orders;", $"CREATE PROCEDURE dbo.p AS {body}"))).Message);

    [Theory]
    // A source with an alias isn't known by its own name.
    [InlineData("DELETE orders FROM shop.orders AS o WHERE o.missing = 1;")]
    [InlineData("UPDATE orders SET qty = 1 FROM shop.orders AS o WHERE o.missing = 1;")]
    public void One_that_is_the_name_of_a_source_with_an_alias_may_not_be_there(string body) =>
        Assert.Contains(
            "if it meets orders, which the project doesn't define, first",
            Assert.Single(Warnings(Run("CREATE SCHEMA shop;", $"CREATE PROCEDURE dbo.p AS {body}"))).Message,
            StringComparison.Ordinal);

    [Fact]
    public void So_a_statement_over_a_temporary_table_that_writes_a_source_by_its_own_name_fails_when_it_runs() =>
        Assert.StartsWith(
            "SQL Server refuses this statement of the procedure dbo.p when it runs: #h has no column missing (error 207).",
            Assert.Single(Warnings(Run("CREATE SCHEMA shop;", "CREATE PROCEDURE dbo.p AS BEGIN CREATE TABLE #h (id int); DELETE orders FROM shop.orders JOIN #h AS h ON h.missing = orders.id; END;"))).Message,
            StringComparison.Ordinal);

    [Theory]
    [InlineData("UPDATE t SET n = 1 FROM #t AS t WHERE missing = 1;")]
    [InlineData("DELETE t FROM #t AS t WHERE missing = 1;")]
    [InlineData("DELETE t FROM shop.orders AS o JOIN #t AS t ON t.missing = o.id;")]
    public void So_where_the_alias_is_a_temporary_tables_the_statement_fails_when_it_runs(string body) =>
        Assert.Equal(
            "SQL Server refuses this statement of the procedure shop.p when it runs: #t has no column missing (error 207). The procedure creates #t itself, so the statement is bound only when it runs.",
            Assert.Single(Warnings(Run($"CREATE PROCEDURE shop.p AS BEGIN CREATE TABLE #t (n int); {body} END;"))).Message);

    [Theory]
    // No source of its own FROM has the name: an alias inside a subquery isn't one, a name with a schema is never an alias.
    [InlineData("UPDATE t SET qty = 1 FROM shop.orders AS o WHERE o.missing = 1;", "t")]
    [InlineData("UPDATE t SET qty = 1 FROM shop.orders AS o WHERE o.missing = 1 AND EXISTS (SELECT 1 FROM shop.lines AS t);", "t")]
    [InlineData("DELETE shop.t FROM shop.orders AS t WHERE t.missing = 1;", "shop.t")]
    // It may be the alias or not, as the collation isn't known.
    [InlineData("UPDATE T SET qty = 1 FROM shop.orders AS t WHERE t.missing = 1;", "T")]
    public void A_target_that_is_no_alias_of_its_from_may_not_be_there(string body, string target) =>
        Assert.Equal(
            $"SQL Server refuses the procedure shop.p: the table shop.orders has no column missing (error 207). It does so at CREATE, or, if it meets {target}, which the project doesn't define, first in the statement and can't find it, only when the statement runs.",
            Assert.Single(Warnings(Run($"CREATE PROCEDURE shop.p AS {body}"))).Message);

    [Theory]
    // An inline function of the project, and a method called on a column, which names no object: nothing to hedge for.
    [InlineData("SELECT o.id FROM shop.orders AS o CROSS JOIN shop.if_ok(1) AS f WHERE o.missing = 1;", "the table shop.orders has no column missing")]
    [InlineData("SELECT o.id FROM shop.orders AS o WHERE o.doc.value('(/a)[1]', 'int') = 1 AND o.missing = 1;", "the table shop.orders has no column missing")]
    public void A_function_the_project_defines_or_a_columns_method_is_no_reason_to_hedge(string body, string detail) =>
        Assert.Equal(
            $"SQL Server refuses to create the procedure shop.p: {detail} (error 207).",
            Assert.Single(Warnings(Run("CREATE FUNCTION shop.if_ok (@n int) RETURNS TABLE AS RETURN SELECT @n AS n;", $"CREATE PROCEDURE shop.p AS {body}"))).Message);

    [Fact]
    public void A_scalar_function_the_project_defines_is_never_sure_to_be_there()
    {
        // SQL Server creates this one, but what a function's statements may not do isn't looked at (decision 0260), so both outcomes are given.
        var run = Run("CREATE FUNCTION shop.sf_ok (@n int) RETURNS int AS BEGIN RETURN @n; END;", "CREATE PROCEDURE shop.p AS SELECT id FROM shop.orders WHERE shop.sf_ok(id) = 1 AND missing = 1;");

        Assert.StartsWith(
            "SQL Server refuses the procedure shop.p: no table in scope has the column missing (error 207). It does so at CREATE, or, if ",
            Assert.Single(Warnings(run)).Message,
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_function_that_calls_one_that_may_not_be_there_may_not_be_there_either()
    {
        // Two levels: shop.fa calls shop.sf_miss, which SQL Server refuses for its own column. A scalar function's call of one it
        // can't find waits until it runs, so shop.fa is created, and the statement calling it is refused at CREATE for its column
        // (observed: A_function_naming_one_not_there_is_created_so_a_statement_calling_it_is_refused_at_create). CreatedModules
        // doesn't count such a function as surely created, so both outcomes are given, one of which is that.
        var run = Run(
            "CREATE FUNCTION shop.sf_miss (@x int) RETURNS int AS BEGIN DECLARE @r int = 0; IF EXISTS (SELECT 1 FROM shop.orders WHERE missing = 1) SET @r = 1; RETURN @r; END;\nGO\nCREATE FUNCTION shop.fa (@x int) RETURNS int AS BEGIN RETURN shop.sf_miss(@x); END;",
            "CREATE PROCEDURE shop.p AS SELECT o.id FROM shop.orders AS o WHERE shop.fa(o.id) = 1 AND o.missing = 1;");
        Assert.Equal(
            HedgedFor("shop.fa, which SQL Server may not have created,"),
            Assert.Single(Warnings(run), w => w.Message.Contains("shop.p", StringComparison.Ordinal)).Message);
    }

    [Fact]
    public void A_view_that_also_names_a_function_that_may_not_be_there_is_refused_for_one_or_the_other()
    {
        // A view is never deferred: SQL Server refuses it at CREATE, but for the function it can't find where it meets that first
        // (observed: A_view_calling_a_function_not_there_before_the_column_is_refused_for_the_function).
        var run = Run("CREATE VIEW shop.v AS SELECT o.id FROM shop.orders AS o WHERE shop.no_such_fn(o.id) = 1 AND o.missing = 1;", "CREATE PROCEDURE shop.p AS SELECT id FROM shop.v;");
        Assert.Equal(
            "SQL Server refuses to create the view shop.v: the table shop.orders has no column missing (error 207), or, if it meets shop.no_such_fn, which the project doesn't define, first and can't find it, for that.",
            Assert.Single(Warnings(run)).Message);
    }

    [Theory]
    // A type, XML schema collection or linked server SQL Server can't find refuses the module for itself (243, 2715, 6314,
    // 7202), and its error may come first, in the statement or another: nothing is said (observed:
    // A_missing_type_schema_collection_or_linked_server_refuses_the_module_for_itself).
    [InlineData("SELECT id FROM shop.orders WHERE CAST(id AS shop.no_such_type) = 1 AND missing = 1;")]
    [InlineData("BEGIN DECLARE @x shop.no_such_type; SELECT id FROM shop.orders WHERE missing = 1; END;")]
    [InlineData("SELECT id FROM shop.orders WHERE CAST(N'<a/>' AS xml(shop.no_such_collection)) IS NULL AND missing = 1;")]
    [InlineData("SELECT o.id FROM no_such_server.elsewhere.dbo.t AS q JOIN shop.orders AS o ON o.id = q.id WHERE o.missing = 1;")]
    [InlineData("SELECT o.id FROM OPENQUERY(no_such_server, 'SELECT 1 AS id') AS q JOIN shop.orders AS o ON o.id = q.id WHERE o.missing = 1;")]
    // Beside a temporary table, a function SQL Server can't find may be met first when the statement runs (4121).
    [InlineData("BEGIN CREATE TABLE #t (n int); SELECT n FROM #t WHERE shop.no_such_fn(n) = 1 AND missing = 1; END;")]
    public void A_name_that_may_give_another_error_first_gives_no_warning(string body) =>
        Assert.Empty(Warnings(Run($"CREATE PROCEDURE shop.p AS {body}")));

    [Fact]
    public void A_type_the_project_defines_is_no_reason_for_silence() =>
        Assert.Equal(
            "SQL Server refuses to create the procedure shop.p: no table in scope has the column missing (error 207).",
            Assert.Single(Warnings(Run("CREATE TYPE shop.code FROM int NOT NULL;", "CREATE PROCEDURE shop.p AS SELECT id FROM shop.orders WHERE CAST(id AS shop.code) = 1 AND missing = 1;"))).Message);

    [Theory]
    // The server creates both views. JSON_QUERY isn't of the forms looked for in a view, so the second may not be there (decision 0260).
    [InlineData("id + 1 AS j", "SQL Server refuses to create the procedure shop.p: the table shop.orders has no column missing (error 207).")]
    [InlineData("JSON_QUERY(note, '$.a') AS j", "SQL Server refuses the procedure shop.p: the table shop.orders has no column missing (error 207). It does so at CREATE, or, if ")]
    public void A_view_is_a_reason_to_hedge_only_where_its_form_is_not_known(string column, string warning)
    {
        var run = Run(
            $"CREATE VIEW shop.vj AS SELECT id, {column} FROM shop.orders;",
            "CREATE PROCEDURE shop.p AS SELECT o.id FROM shop.orders AS o JOIN shop.vj AS v ON v.id = o.id WHERE o.missing = 1;");

        Assert.StartsWith(warning, Assert.Single(Warnings(run)).Message, StringComparison.Ordinal);
    }

    // ---- at a declared compatibility level -------------------------------------------------------------------------------

    private static Outcome<IrDocument> RunAtLevel(int level, string procedure) =>
        InferProcedure.InferredAtLevel(level, ("tables.sql", Tables), ("p0.sql", procedure));

    private const string Series = "CREATE PROCEDURE shop.p AS SELECT o.id FROM shop.orders AS o JOIN GENERATE_SERIES(1, 3) AS g ON g.value = o.id WHERE o.missing = 1;";
    private const string Matches = "CREATE PROCEDURE shop.p AS SELECT o.id FROM shop.orders AS o JOIN REGEXP_MATCHES(N'ab', N'a') AS m ON m.match_id = o.id WHERE o.missing = 1;";
    private const string Trimmed = "CREATE PROCEDURE shop.p AS SELECT o.id, TRIM(BOTH N'x' FROM o.note) AS t FROM shop.orders AS o WHERE o.missing = 1;";
    private const string ColumnFirst = "CREATE PROCEDURE shop.p AS SELECT o.id FROM shop.orders AS o WHERE o.missing = 1 AND o.note IN (SELECT value FROM STRING_SPLIT(N'a,b', N','));";
    private const string Refused = "SQL Server refuses to create the procedure shop.p: the table shop.orders has no column missing (error 207).";

    private static string Hedged(string function, int level) => HedgedFor($"{function}, which compatibility level {level} doesn't have,");

    private static string HedgedFor(string absent) =>
        $"SQL Server refuses the procedure shop.p: the table shop.orders has no column missing (error 207). It does so at CREATE, or, if it meets {absent} first in the statement and can't find it, only when the statement runs.";

    [Theory]
    [InlineData(Series, "GENERATE_SERIES", 150)]
    [InlineData(Series, "GENERATE_SERIES", 120)]
    [InlineData(Matches, "REGEXP_MATCHES", 160)]
    [InlineData(Matches, "REGEXP_MATCHES", 120)]
    [InlineData(ColumnFirst, "STRING_SPLIT", 120)]
    // Named in any case, as the server takes it (208, "Invalid object name 'generate_series'").
    [InlineData("CREATE PROCEDURE shop.p AS SELECT o.id FROM generate_series(1, 3) AS g JOIN shop.orders AS o ON o.id = g.value WHERE o.missing = 1;", "GENERATE_SERIES", 150)]
    // OPENJSON without WITH is not found below 130 (208); with WITH it is refused at CREATE (319 or 102, depending on the text),
    // which says nothing.
    [InlineData("CREATE PROCEDURE shop.p AS SELECT o.id FROM OPENJSON(N'[1]') AS j JOIN shop.orders AS o ON o.note = j.[value] WHERE o.missing = 1;", "OPENJSON", 120)]
    public void A_rowset_function_the_declared_level_does_not_have_may_defer_the_statement_as_one_the_project_lacks(string procedure, string function, int level)
    {
        // At a level that lacks it, SQL Server takes the function for an object it can't find: met before the column, it defers
        // the statement, so the procedure is created and fails when it runs (208); met after it, the column's 207 refuses the
        // procedure at CREATE. The order isn't modelled (decision 0230), so both are said.
        var warning = Assert.Single(Warnings(RunAtLevel(level, procedure)));
        Assert.Equal(Hedged(function, level), warning.Message);
    }

    [Theory]
    [InlineData(Series, 160)]
    [InlineData(Matches, 170)]
    [InlineData(ColumnFirst, 130)]
    [InlineData(Trimmed, 160)]
    [InlineData("CREATE PROCEDURE shop.p AS SELECT o.id FROM OPENJSON(N'[1]') AS j JOIN shop.orders AS o ON o.note = j.[value] WHERE o.missing = 1;", 150)]
    public void At_a_declared_level_that_has_the_construct_the_column_is_refused_at_create(string procedure, int level) =>
        Assert.Equal(Refused, Assert.Single(Warnings(RunAtLevel(level, procedure))).Message);

    [Theory]
    [InlineData(Series)]
    [InlineData(Matches)]
    [InlineData(Trimmed)]
    [InlineData(ColumnFirst)]
    public void Where_the_level_is_not_known_the_column_is_refused_at_create(string procedure) =>
        Assert.Equal(Refused, Assert.Single(Warnings(Run(procedure))).Message);

    // Refused at CREATE for the construct (102, 195, 319), the module may never be refused for the column: nothing is said, as
    // for a type the project lacks (decision 0230).
    [Theory]
    [InlineData(Trimmed, 150)]
    [InlineData(Trimmed, 100)]
    [InlineData("CREATE PROCEDURE shop.p AS SELECT o.id FROM shop.orders AS o WHERE o.missing = 1 AND TRY_CONVERT(int, o.note) = 1;", 100)]
    [InlineData("CREATE PROCEDURE shop.p AS SELECT o.id FROM shop.orders AS o WHERE o.missing = 1; SELECT o.id FROM shop.orders AS o WHERE REGEXP_LIKE(o.note, N'a');", 160)]
    [InlineData("CREATE PROCEDURE shop.p AS SELECT o.id FROM shop.orders AS o CROSS APPLY OPENJSON(o.note) WITH (a int) AS j WHERE o.missing = 1;", 120)]
    [InlineData("CREATE PROCEDURE shop.p AS SELECT o.id, SUM(o.qty) OVER w AS s FROM shop.orders AS o WHERE o.missing = 1 WINDOW w AS (ORDER BY o.id);", 150)]
    // A WINDOW clause no OVER names is refused below 160 too (102).
    [InlineData("CREATE PROCEDURE shop.p AS SELECT o.id FROM shop.orders AS o WHERE o.missing = 1 WINDOW w AS (ORDER BY o.id);", 150)]
    public void A_construct_the_declared_level_refuses_with_an_error_of_its_own_anywhere_in_the_module_leaves_the_column_unsaid(string procedure, int level) =>
        Assert.Empty(Warnings(RunAtLevel(level, procedure)));

    // A view or function the declared level refuses (102) is never created, so a statement that names it may be deferred: the
    // procedure is created and fails when it runs (208 for a view or inline function, 4121 for a scalar function).
    [Theory]
    [InlineData("CREATE VIEW shop.v_trim AS SELECT o.id, TRIM(BOTH N'x' FROM o.note) AS t FROM shop.orders AS o;", "shop.v_trim AS v", "shop.v_trim")]
    [InlineData("CREATE FUNCTION shop.f_trim () RETURNS TABLE AS RETURN SELECT o.id, TRIM(BOTH N'x' FROM o.note) AS t FROM shop.orders AS o;", "shop.f_trim() AS v", "shop.f_trim")]
    public void A_view_or_inline_function_the_declared_level_refuses_may_not_be_there(string module, string source, string name)
    {
        var run = InferProcedure.InferredAtLevel(150, ("tables.sql", Tables), ("m.sql", module),
            ("p0.sql", $"CREATE PROCEDURE shop.p AS SELECT v.id FROM {source} JOIN shop.orders AS o ON o.id = v.id WHERE o.missing = 1;"));
        Assert.Equal(HedgedFor($"{name}, which SQL Server may not have created,"), Assert.Single(Warnings(run)).Message);
    }

    [Theory]
    [InlineData(120)]
    [InlineData(150)]
    public void A_scalar_function_the_declared_level_refuses_may_not_be_there(int level)
    {
        var run = InferProcedure.InferredAtLevel(level, ("tables.sql", Tables),
            ("m.sql", "CREATE FUNCTION shop.s_trim () RETURNS nvarchar(10) AS BEGIN RETURN TRIM(BOTH N'x' FROM N'xax'); END;"),
            ("p0.sql", "CREATE PROCEDURE shop.p AS SELECT o.id FROM shop.orders AS o WHERE shop.s_trim() = N'a' AND o.missing = 1;"));
        Assert.Equal(HedgedFor("shop.s_trim, which SQL Server may not have created,"), Assert.Single(Warnings(run)).Message);
    }

    // ---- query files -----------------------------------------------------------------------------------------------------

    /// <summary>The tables with their schema: a file is in none, so a table of one the project doesn't create may not be there for it.</summary>
    private const string FileTables = "CREATE SCHEMA shop;\nGO\n" + InferQuery.Shop;

    [Fact]
    public void A_table_whose_schema_the_project_does_not_create_may_not_be_there_for_a_query_file() =>
        Assert.Contains(
            "before any of it runs, or, if it meets shop.orders, which SQL Server may not have created, first in the statement",
            Assert.Single(Warnings(InferQuery.Inferred(InferQuery.Shop, "SELECT order_id FROM shop.orders WHERE missing = 1;"))).Message,
            StringComparison.Ordinal);

    [Fact]
    public void A_query_file_is_refused_before_any_of_it_runs()
    {
        var run = InferQuery.Inferred(FileTables, "SELECT 1 AS one; SELECT order_id FROM shop.orders WHERE missing = 1;");
        var warning = Assert.Single(Warnings(run));
        Assert.Equal("SQL Server refuses the file queries/q.sql before any of it runs: no table in scope has the column missing (error 207).", warning.Message);
    }

    [Fact]
    public void A_query_files_own_temporary_table_fails_when_the_statement_runs()
    {
        var run = InferQuery.Inferred(InferQuery.Shop, "CREATE TABLE #t (n int); SELECT n FROM #t WHERE missing = 1;");
        var warning = Assert.Single(Warnings(run));
        Assert.Equal(
            "SQL Server refuses this statement of the file queries/q.sql when it runs: #t has no column missing (error 207). The file creates #t itself, so the statement is bound only when it runs.",
            warning.Message);
    }

    [Fact]
    public void A_query_file_statement_that_also_names_a_table_the_project_lacks_is_hedged()
    {
        var run = InferQuery.Inferred(FileTables, "SELECT o.order_id FROM shop.orders AS o JOIN shop.nowhere AS x ON x.id = o.order_id WHERE o.missing = 1;");
        var warning = Assert.Single(Warnings(run));
        Assert.Equal(
            "SQL Server refuses the file queries/q.sql: the table shop.orders has no column missing (error 207). It does so before any of it runs, or, if it meets shop.nowhere, which the project doesn't define, first in the statement and can't find it, only when the statement runs.",
            warning.Message);
    }

    // ---- no warning --------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_column_that_reaches_a_result_is_the_unknowns_and_warned_of_no_more()
    {
        var run = Run("CREATE PROCEDURE shop.p AS SELECT missing FROM shop.orders WHERE missing = 1;");

        // The select list's missing is HAR2009's unknown; the WHERE's is a place of its own, warned of once.
        var unknown = Assert.Single(run.Expected().Unknowns);
        Assert.Equal(IrUnknownReason.UnresolvedColumn, unknown.Reason);
        var warning = Assert.Single(Warnings(run));
        Assert.NotEqual(unknown.At, warning.At?.ToString());
        Assert.Empty(Warnings(Run("CREATE PROCEDURE shop.p AS SELECT missing FROM shop.orders;")));
    }

    [Fact]
    public void A_second_column_in_an_expression_whose_first_is_the_unknown_is_warned_of()
    {
        const string Procedure = "CREATE PROCEDURE shop.p AS SELECT missing + also_missing AS x FROM shop.orders;";
        var run = Run(Procedure);

        // The unknown names the first column the server can't find; the second, at a place of its own, is this warning's.
        Assert.Equal($"{At(Procedure, "missing")}", Assert.Single(run.Expected().Unknowns).At);
        Assert.StartsWith(At(Procedure, "also_missing"), Single(run), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("CREATE PROCEDURE shop.p AS BEGIN CREATE TABLE #t (n int); INSERT INTO #t (n) SELECT missing FROM shop.orders; SELECT n FROM #t; END;")]
    [InlineData("CREATE PROCEDURE shop.p AS BEGIN DECLARE @t TABLE (n int); INSERT INTO @t (n) SELECT missing FROM shop.orders; SELECT n FROM @t; END;")]
    public void A_column_whose_unknown_reaches_a_result_through_a_table_it_is_written_to_is_warned_of_no_more(string procedure)
    {
        // The result's column n may be null because of the unknown the INSERT writes there, so the unknown reports the place.
        var run = Run(procedure);
        Assert.Equal(At(procedure, "missing"), Assert.Single(run.Expected().Unknowns).At);
        Assert.Empty(Warnings(run));
    }

    [Fact]
    public void A_column_whose_unknown_reaches_a_result_through_a_variable_is_warned_of_no_more()
    {
        var run = Run("CREATE PROCEDURE shop.p AS BEGIN DECLARE @a int; SELECT @a = missing FROM shop.orders; SELECT @a AS a; END;");
        Assert.Single(run.Expected().Unknowns);
        Assert.Empty(Warnings(run));
    }

    [Theory]
    // A name no scope has, in a correlated subquery over a table of the project, may be a column of an enclosing scope's source
    // whose columns aren't certain here: nothing is said. With every scope certain it is refused at CREATE (in the theory above).
    [InlineData("SELECT f.id FROM shop.lines_of(1) AS f WHERE EXISTS (SELECT 1 FROM shop.lines AS l WHERE l.id = f.id AND missing = 1);")]
    [InlineData("SELECT s.id FROM shop.order_lines AS s WHERE EXISTS (SELECT 1 FROM shop.lines AS l WHERE l.id = s.id AND missing = 1);")]
    [InlineData("SELECT t.id FROM elsewhere.dbo.t AS t WHERE EXISTS (SELECT 1 FROM shop.lines AS l WHERE l.id = t.id AND missing = 1);")]
    [InlineData("SELECT j.id FROM OPENJSON(N'[]') WITH (id int) AS j WHERE EXISTS (SELECT 1 FROM shop.lines AS l WHERE l.id = j.id AND missing = 1);")]
    public void A_name_an_enclosing_scopes_uncertain_source_may_have_gives_no_warning(string body) =>
        Assert.Empty(Warnings(Run($"CREATE PROCEDURE shop.p AS {body}")));

    [Theory]
    // SQL Server binds each of these, or can't be followed with certainty here, so nothing is said.
    [InlineData("SELECT id, qty AS amount FROM shop.orders ORDER BY amount;")]
    [InlineData("SELECT id AS ref FROM shop.orders AS o ORDER BY ref;")]
    [InlineData("SELECT o.id FROM shop.orders AS o WHERE EXISTS (SELECT 1 FROM shop.lines AS l WHERE l.order_id = o.id AND qty > o.qty);")]
    [InlineData("SELECT o.id FROM shop.orders AS o WHERE EXISTS (SELECT 1 FROM shop.lines AS l WHERE l.order_id = id);")]
    [InlineData("SELECT DATEADD(day, 1, placed) AS d, DATEDIFF(month, placed, placed) AS m, DATEPART(year, placed) AS y, DATENAME(weekday, placed) AS w, DATETRUNC(hour, placed) AS h FROM shop.orders;")]
    [InlineData("SELECT o.doc.value('(/a)[1]', 'int') AS a FROM shop.orders AS o;")]
    [InlineData("SELECT x.missing FROM shop.orders AS o CROSS APPLY (SELECT o.id AS n) AS x;")]
    [InlineData("SELECT o.id FROM shop.orders AS o OUTER APPLY shop.lines_of(o.id) AS l WHERE l.missing = 1;")]
    [InlineData("SELECT f.missing FROM shop.lines_of(1) AS f;")]
    [InlineData("SELECT f.id FROM shop.lines_of(1) AS f WHERE f.missing = 1;")]
    [InlineData("SELECT f.id FROM shop.lines_of(1) AS f WHERE missing = 1;")]
    [InlineData("SELECT j.a FROM OPENJSON(N'[]') WITH (a int) AS j WHERE j.missing = 1;")]
    [InlineData("SELECT s.value FROM STRING_SPLIT(N'a,b', N',') AS s WHERE s.missing = 1;")]
    [InlineData("SELECT id FROM shop.sites WHERE geo.Lat > 1;")]
    [InlineData("SELECT s.id FROM shop.sites AS s WHERE s.geo.Lat > 1;")]
    [InlineData("SELECT l.missing FROM shop.order_lines AS l;")]
    // Through a synonym, with an alias and without, in WHERE, where no unknown hides the column: the synonym's target in the
    // database may not be the one the model has.
    [InlineData("SELECT l.id FROM shop.order_lines AS l WHERE l.missing = 1;")]
    [InlineData("SELECT id FROM shop.order_lines WHERE missing = 1;")]
    [InlineData("SELECT x.missing FROM shop.nowhere AS x;")]
    [InlineData("SELECT missing FROM shop.nowhere;")]
    [InlineData("SELECT o.id FROM shop.orders AS o JOIN shop.nowhere AS x ON x.id = o.id WHERE missing = 1;")]
    [InlineData("SELECT t.missing FROM elsewhere.dbo.t AS t;")]
    [InlineData("SELECT 1 AS one FROM #caller WHERE missing = 1;")]
    [InlineData("UPDATE shop.orders SET qty = 1 OUTPUT inserted.missing;")]
    [InlineData("MERGE shop.orders AS t USING shop.lines AS s ON s.id = t.id WHEN MATCHED AND s.missing = 1 THEN UPDATE SET qty = s.qty;")]
    [InlineData("EXEC (N'SELECT missing FROM shop.orders');")]
    public void Nothing_is_said_where_sql_server_binds_the_name_or_it_cant_be_told(string body) =>
        Assert.Empty(Warnings(Run($"CREATE PROCEDURE shop.p AS {body}")));

    [Fact]
    public void Inserted_and_deleted_in_a_trigger_give_no_warning() =>
        Assert.Empty(Warnings(Run("CREATE TRIGGER shop.t ON shop.lines AFTER UPDATE AS UPDATE o SET qty = i.qty FROM shop.orders AS o JOIN inserted AS i ON i.order_id = o.id JOIN deleted AS d ON d.id = i.id;\nGO\nCREATE PROCEDURE shop.p AS UPDATE shop.lines SET qty = 1;")));

    [Theory]
    // A keyword the function catalogue says an argument is, which ScriptDom parses as a column's name: SQL Server creates each
    // (observed: Isjson_takes_its_kind_as_a_keyword_not_a_column), and each ODBC case below
    // (An_odbc_functions_interval_is_a_keyword_not_a_column).
    [InlineData("SELECT id FROM shop.orders WHERE ISJSON(note, ARRAY) = 1;")]
    [InlineData("SELECT id FROM shop.orders WHERE ISJSON(note, OBJECT) = 1;")]
    [InlineData("SELECT id FROM shop.orders WHERE ISJSON(note, SCALAR) = 1;")]
    [InlineData("SELECT id FROM shop.orders WHERE ISJSON(note, VALUE) = 1;")]
    [InlineData("SELECT JSON_QUERY(CASE WHEN ISJSON(o.note, ARRAY) = 1 THEN o.note ELSE N'[]' END) AS items FROM shop.orders AS o FOR JSON PATH;")]
    [InlineData("SELECT id FROM shop.orders WHERE DATETRUNC(iso_week, placed) IS NOT NULL AND DATE_BUCKET(week, 1, placed) IS NOT NULL;")]
    [InlineData("SELECT id FROM shop.orders WHERE DATEADD(dd, 1, placed) IS NOT NULL AND DATEDIFF_BIG(mcs, placed, placed) > 0 AND DATEDIFF(y, placed, placed) = 0;")]
    [InlineData("SELECT id FROM shop.orders WHERE DATEPART(tzoffset, placed) = 0 AND DATEPART(isowk, placed) = 1 AND DATENAME(dw, placed) = N'Monday';")]
    // An ODBC function the catalogue doesn't list: which argument is a keyword can't be told (SQL_TSI_DAY is one).
    [InlineData("SELECT id FROM shop.orders WHERE {fn TIMESTAMPADD(SQL_TSI_DAY, 1, placed)} IS NOT NULL;")]
    [InlineData("SELECT id FROM shop.orders WHERE {fn TIMESTAMPDIFF(SQL_TSI_DAY, placed, placed)} = 0;")]
    // A function the catalogue lacks (no built-in has this name): which argument is a keyword can't be told either. SQL Server
    // refuses this one for the name (error 195), not for a column.
    [InlineData("SELECT id FROM shop.orders WHERE NO_SUCH_FUNCTION(missing) = 1;")]
    public void A_keyword_argument_gives_no_warning(string body) =>
        Assert.Empty(Warnings(Run($"CREATE PROCEDURE shop.p AS {body}")));

    private const string Kinds = """
        CREATE SEQUENCE shop.counter AS int;
        GO
        CREATE TABLE shop.tagged (id int IDENTITY NOT NULL PRIMARY KEY, tag uniqueidentifier ROWGUIDCOL NOT NULL);
        GO
        CREATE TABLE shop.person (id int NOT NULL) AS NODE;
        GO
        CREATE TABLE shop.knows (since date NULL) AS EDGE;
        GO
        """;

    [Theory]
    // Every other keyword or pseudo-column an expression may hold, each where no unknown would hide a warning: none is taken
    // for a column.
    [InlineData("SELECT id FROM shop.orders WHERE JSON_OBJECT('a': note NULL ON NULL) IS NOT NULL AND JSON_OBJECT('a': note ABSENT ON NULL) IS NOT NULL;")]
    [InlineData("SELECT id FROM shop.orders WHERE JSON_ARRAY(note NULL ON NULL) IS NOT NULL AND JSON_ARRAY(note ABSENT ON NULL) IS NOT NULL;")]
    [InlineData("SELECT COUNT(*) AS n FROM shop.orders HAVING JSON_OBJECTAGG('a': qty NULL ON NULL) IS NOT NULL AND JSON_ARRAYAGG(note ABSENT ON NULL) IS NOT NULL;")]
    [InlineData("SELECT id FROM shop.orders WHERE JSON_QUERY(note, '$.a' WITH ARRAY WRAPPER) IS NOT NULL;")]
    [InlineData("SELECT id FROM shop.orders WHERE TRIM(BOTH N'x' FROM note) = N'' AND TRIM(LEADING N'x' FROM note) = N'' AND TRIM(TRAILING N'x' FROM note) = N'' AND TRIM(N'x' FROM note) = N'';")]
    [InlineData("SELECT id FROM shop.orders WHERE PARSE(note AS int USING 'en-GB') = 1 AND TRY_PARSE(note AS date USING 'en-GB') IS NOT NULL;")]
    [InlineData("UPDATE shop.orders SET qty = NEXT VALUE FOR shop.counter;")]
    [InlineData("INSERT shop.lines (id, order_id, qty) SELECT NEXT VALUE FOR shop.counter, id, qty FROM shop.orders;")]
    [InlineData("SELECT FIRST_VALUE(qty) IGNORE NULLS OVER (ORDER BY id) AS f, LAST_VALUE(qty) RESPECT NULLS OVER (ORDER BY id) AS l FROM shop.orders;")]
    [InlineData("SELECT id FROM shop.orders AS o WHERE EXISTS (SELECT 1 FROM shop.tagged WHERE $identity = o.id AND $rowguid IS NOT NULL);")]
    [InlineData("SELECT id FROM shop.orders AS o WHERE EXISTS (SELECT 1 FROM shop.tagged AS t WHERE t.$identity = o.id AND t.$rowguid IS NOT NULL);")]
    [InlineData("SELECT id FROM shop.orders WHERE EXISTS (SELECT 1 FROM shop.person AS p WHERE $node_id IS NOT NULL AND p.$node_id IS NOT NULL);")]
    [InlineData("SELECT id FROM shop.orders WHERE EXISTS (SELECT 1 FROM shop.knows AS k WHERE $edge_id IS NOT NULL AND k.$from_id IS NOT NULL AND $to_id IS NOT NULL);")]
    [InlineData("SELECT id FROM shop.orders WHERE EXISTS (SELECT 1 FROM shop.person AS a, shop.knows AS k, shop.person AS b WHERE MATCH(a-(k)->b));")]
    [InlineData("SELECT id FROM shop.orders WHERE CHECKSUM(*) <> 0 AND BINARY_CHECKSUM(*) <> 0;")]
    [InlineData("SELECT COUNT(*) AS n FROM shop.orders HAVING COUNT_BIG(*) > 0 AND CHECKSUM_AGG(CHECKSUM(*)) <> 0;")]
    [InlineData("SELECT id FROM shop.orders WHERE CURRENT_TIMESTAMP > placed AND CURRENT_DATE > placed AND CURRENT_USER IS NOT NULL AND SESSION_USER IS NOT NULL AND SYSTEM_USER IS NOT NULL AND USER IS NOT NULL;")]
    [InlineData("SELECT id FROM shop.orders WHERE placed AT TIME ZONE 'UTC' IS NOT NULL AND note COLLATE Latin1_General_BIN2 = N'a';")]
    [InlineData("MERGE shop.orders AS t USING shop.lines AS s ON s.id = t.id WHEN MATCHED THEN UPDATE SET qty = s.qty OUTPUT $action;")]
    public void A_keyword_or_pseudo_column_gives_no_warning(string body) =>
        Assert.Empty(Warnings(Run(Kinds, $"CREATE PROCEDURE shop.p AS {body}")));

    [Theory]
    // No collation is declared, so QTY may or may not be qty: 209 under one that ignores case, 207 under one that doesn't. The
    // error can't be told, so nothing is said.
    [InlineData("SELECT o.id FROM shop.orders AS o WHERE o.QTY = 1;")]
    [InlineData("SELECT o.id FROM shop.orders AS o JOIN shop.lines AS l ON l.order_id = o.id WHERE QTY = 1;")]
    public void A_name_the_collation_may_take_for_one_gives_no_warning(string body) =>
        Assert.Empty(Warnings(Run($"CREATE PROCEDURE shop.p AS {body}")));

    [Fact]
    public void A_place_walked_more_than_once_is_warned_of_once()
    {
        // The loop is walked until it settles, and the view is read by two procedures.
        var run = Run(
            "CREATE VIEW shop.v AS SELECT id FROM shop.orders WHERE missing = 1;",
            "CREATE PROCEDURE shop.p AS BEGIN DECLARE @i int = 0; WHILE @i < 3 BEGIN SELECT @i = @i + 1 FROM shop.orders WHERE also_missing = 1; END; SELECT id FROM shop.v; END;",
            "CREATE PROCEDURE shop.q AS SELECT id FROM shop.v;");
        Assert.Equal(2, Warnings(run).Count);
    }

    [Fact]
    public void The_warning_changes_no_claim()
    {
        // With the WHERE's column there or not, the document is the same.
        var missing = Run("CREATE PROCEDURE shop.p AS SELECT id, qty FROM shop.orders WHERE missing = 1 ORDER BY also_missing;").Expected();
        var found = Run("CREATE PROCEDURE shop.p AS SELECT id, qty FROM shop.orders WHERE note = N'' ORDER BY placed;").Expected();
        Assert.Equal(found.Objects, missing.Objects);
        Assert.Equal(found.Types, missing.Types);
        Assert.Empty(missing.Unknowns);
    }
}
