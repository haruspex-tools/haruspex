namespace Haruspex.DifferentialTests;

// A column SQL Server can't find refuses the module at CREATE (207, or 209 when two sources have it) wherever it is, unless the
// statement is deferred: the server binds a statement in order, the CTEs first, then FROM left to right, WHERE left to right,
// then the select list, an INSERT's source before its target, and the first thing it can't find decides. A table that isn't
// there (one the project lacks, the procedure's own #t, a caller's #t) defers the statement to when it runs; a column refuses
// the module. Each statement is bound alone, and a deferred one that never runs fails nothing. NotFoundColumns words HAR2110
// by these (decision 0230).
public partial class BindingObservationTests
{
    /// <summary>Two tables of the project, and a table that records which statements ran.</summary>
    private static readonly string[] NotFoundTables =
    [
        "CREATE SCHEMA obs_shop;",
        """
        CREATE TABLE obs_shop.orders (id int NOT NULL PRIMARY KEY, qty int NOT NULL);
        CREATE TABLE obs_shop.lines (id int NOT NULL PRIMARY KEY, order_id int NOT NULL, qty int NOT NULL);
        CREATE TABLE dbo.ran (n int NOT NULL);
        INSERT INTO obs_shop.orders VALUES (1, 2);
        INSERT INTO obs_shop.lines VALUES (1, 1, 3);
        """,
    ];

    /// <summary>The call's error as <c>! n</c>, or its rows, in a session rolled back: each set's rows, without its column names.</summary>
    private async Task<string> NotFound(string query, params string[] setup)
    {
        var outcome = await Run([.. NotFoundTables, .. setup], query);
        return outcome.Error is { } error ? $"! {error}" : string.Join(";", outcome.Sets.Select(set => set[(set.IndexOf(": ", StringComparison.Ordinal) + 2)..]));
    }

    [Theory]
    [InlineData("SELECT id FROM obs_shop.orders WHERE missing = 1;")]
    [InlineData("SELECT o.id FROM obs_shop.orders AS o WHERE o.missing = 1;")]
    [InlineData("SELECT id FROM obs_shop.orders ORDER BY missing;")]
    [InlineData("SELECT COUNT(*) AS n FROM obs_shop.orders GROUP BY missing;")]
    [InlineData("SELECT o.id FROM obs_shop.orders AS o WHERE EXISTS (SELECT 1 FROM obs_shop.lines AS l WHERE l.missing = o.id);")]
    [InlineData("IF EXISTS (SELECT 1 FROM obs_shop.orders WHERE missing = 1) SELECT 1 AS one;")]
    [InlineData("SELECT CASE WHEN missing = 1 THEN 1 ELSE 0 END AS c FROM obs_shop.orders;")]
    [InlineData("SELECT COUNT(missing) AS n FROM obs_shop.orders;")]
    [InlineData("SELECT JSON_VALUE(missing, '$.a') AS j FROM obs_shop.orders;")]
    [InlineData("BEGIN CREATE TABLE #t (n int); INSERT INTO #t (n) SELECT missing FROM obs_shop.orders; END;")]
    [InlineData("BEGIN DECLARE @t TABLE (n int); INSERT INTO @t (n) SELECT missing FROM obs_shop.orders; END;")]
    [InlineData("BEGIN DECLARE @t TABLE (n int); SELECT t.missing FROM @t AS t; END;")]
    [InlineData("UPDATE obs_shop.orders SET qty = missing;")]
    [InlineData("UPDATE obs_shop.orders SET qty = 1 WHERE missing = 1;")]
    [InlineData("DELETE FROM obs_shop.orders WHERE missing = 1;")]
    [InlineData("RETURN (SELECT MAX(missing) FROM obs_shop.orders);")]
    [InlineData("SELECT @n = missing FROM obs_shop.orders;")]
    [InlineData("BEGIN DECLARE @a int; SELECT @a = missing FROM obs_shop.orders; SELECT ISNULL(@a, 0) AS a; END;")]
    [InlineData("WITH c AS (SELECT id FROM obs_shop.orders) SELECT id FROM c WHERE missing = 1;")]
    [InlineData("SELECT d.id FROM (SELECT id FROM obs_shop.orders) AS d WHERE d.missing = 1;")]
    [InlineData("BEGIN RETURN; SELECT id FROM obs_shop.orders WHERE missing = 1; END;")]
    [InlineData("BEGIN SELECT 1 AS one FROM obs_shop.nowhere; SELECT id FROM obs_shop.orders WHERE missing = 1; END;")]
    // The binding order: the missing column comes before the table that isn't there.
    [InlineData("SELECT o.id FROM obs_shop.orders AS o WHERE o.missing = 1 AND EXISTS (SELECT 1 FROM obs_shop.nowhere);")]
    [InlineData("SELECT id FROM obs_shop.orders WHERE missing = 1 UNION ALL SELECT id FROM obs_shop.nowhere;")]
    [InlineData("INSERT INTO obs_shop.nowhere (a) SELECT missing FROM obs_shop.orders;")]
    [InlineData("SELECT d.id FROM (SELECT id FROM obs_shop.orders WHERE missing = 1) AS d JOIN obs_shop.nowhere AS x ON x.id = d.id;")]
    [InlineData("BEGIN CREATE TABLE #t (n int); SELECT id FROM obs_shop.orders WHERE missing = 1 AND EXISTS (SELECT 1 FROM #t); END;")]
    // A function it can't find, met after the column, defers nothing; a sequence it can't find, or an EXEC of a procedure it
    // can't find, defers nothing either.
    [InlineData("SELECT id FROM obs_shop.orders WHERE missing = 1 AND obs_shop.no_such_fn(id) = 1;")]
    [InlineData("SELECT NEXT VALUE FOR obs_shop.no_such_sequence AS n, missing AS m FROM obs_shop.orders;")]
    [InlineData("UPDATE obs_shop.orders SET qty = NEXT VALUE FOR obs_shop.no_such_sequence, id = missing;")]
    [InlineData("BEGIN EXEC obs_shop.no_such_proc; SELECT id FROM obs_shop.orders WHERE missing = 1; END;")]
    public async Task A_procedure_reading_a_column_its_table_lacks_is_refused_at_create(string body) =>
        Assert.Equal("! 207", await NotFound($"CREATE PROCEDURE obs_shop.p @n int = NULL OUTPUT AS {body}"));

    // A name that is the whole of an ORDER BY's expression, in parentheses or after a plus sign or not, is the select list's. Under a COLLATE, or in a longer expression, it is a source's.
    [Theory]
    [InlineData("SELECT CAST(o.qty AS nvarchar(9)) AS r FROM obs_shop.orders AS o ORDER BY r", "ok")]
    [InlineData("SELECT CAST(o.qty AS nvarchar(9)) AS r FROM obs_shop.orders AS o ORDER BY (r)", "ok")]
    [InlineData("SELECT CAST(o.qty AS nvarchar(9)) AS r FROM obs_shop.orders AS o ORDER BY ((r)) DESC", "ok")]
    [InlineData("SELECT TOP (1) CAST(o.qty AS nvarchar(9)) AS r FROM obs_shop.orders AS o ORDER BY (r)", "ok")]
    [InlineData("SELECT TOP (1) CAST(o.qty AS nvarchar(9)) AS r FROM obs_shop.orders AS o ORDER BY ((r)) DESC", "ok")]
    [InlineData("SELECT DISTINCT CAST(o.qty AS nvarchar(9)) AS r FROM obs_shop.orders AS o ORDER BY (r)", "ok")]
    [InlineData("SELECT DISTINCT CAST(o.qty AS nvarchar(9)) AS r FROM obs_shop.orders AS o ORDER BY ((r)) DESC", "ok")]
    [InlineData("SELECT CAST(o.qty AS nvarchar(9)) AS r FROM obs_shop.orders AS o ORDER BY +r", "ok")]
    [InlineData("SELECT DISTINCT CAST(o.qty AS nvarchar(9)) AS r FROM obs_shop.orders AS o ORDER BY (+(r))", "ok")]
    [InlineData("SELECT CAST(o.qty AS nvarchar(9)) AS r FROM obs_shop.orders AS o ORDER BY r COLLATE Latin1_General_BIN2", "207")]
    [InlineData("SELECT CAST(o.qty AS nvarchar(9)) AS r FROM obs_shop.orders AS o ORDER BY (r COLLATE Latin1_General_BIN2)", "207")]
    [InlineData("SELECT CAST(o.qty AS nvarchar(9)) AS r FROM obs_shop.orders AS o ORDER BY ((r)) COLLATE Latin1_General_BIN2 DESC", "207")]
    [InlineData("SELECT TOP (1) CAST(o.qty AS nvarchar(9)) AS r FROM obs_shop.orders AS o ORDER BY r COLLATE Latin1_General_BIN2", "207")]
    [InlineData("SELECT DISTINCT CAST(o.qty AS nvarchar(9)) AS r FROM obs_shop.orders AS o ORDER BY r COLLATE Latin1_General_BIN2", "207 145")]
    [InlineData("SELECT CAST(o.qty AS nvarchar(9)) AS r FROM obs_shop.orders AS o ORDER BY -(r)", "207")]
    [InlineData("SELECT CAST(o.qty AS nvarchar(9)) AS r FROM obs_shop.orders AS o ORDER BY (missing)", "207")]
    [InlineData("SELECT CAST(o.qty AS nvarchar(9)) AS r FROM obs_shop.orders AS o UNION SELECT N'z' ORDER BY (r)", "ok")]
    [InlineData("SELECT CAST(o.qty AS nvarchar(9)) AS r FROM obs_shop.orders AS o UNION ALL SELECT N'z' ORDER BY ((r)) DESC", "ok")]
    [InlineData("SELECT CAST(o.qty AS nvarchar(9)) AS r FROM obs_shop.orders AS o UNION SELECT N'z' ORDER BY r COLLATE Latin1_General_BIN2", "207 104")]
    // A source has the column.
    [InlineData("SELECT CAST(o.id AS nvarchar(9)) AS note FROM (SELECT x.id, CAST(x.qty AS nvarchar(9)) AS note FROM obs_shop.orders AS x) AS o ORDER BY note COLLATE Latin1_General_BIN2", "ok")]
    [InlineData("SELECT DISTINCT CAST(o.id AS nvarchar(9)) AS note FROM (SELECT x.id, CAST(x.qty AS nvarchar(9)) AS note FROM obs_shop.orders AS x) AS o ORDER BY note COLLATE Latin1_General_BIN2", "145")]
    [InlineData("SELECT CAST('<a/>' AS xml) AS note FROM (SELECT x.id, CAST(x.qty AS nvarchar(9)) AS note FROM obs_shop.orders AS x) AS o ORDER BY (note) COLLATE Latin1_General_BIN2", "ok")]
    [InlineData("SELECT CAST('<a/>' AS xml) AS note FROM (SELECT x.id, CAST(x.qty AS nvarchar(9)) AS note FROM obs_shop.orders AS x) AS o ORDER BY (note)", "305")]
    [InlineData("SELECT CAST('<a/>' AS xml) AS note FROM (SELECT x.id, CAST(x.qty AS nvarchar(9)) AS note FROM obs_shop.orders AS x) AS o ORDER BY +note", "305")]
    [InlineData("SELECT o.id AS note FROM (SELECT x.id, CAST(x.qty AS nvarchar(9)) AS note FROM obs_shop.orders AS x) AS o GROUP BY o.id ORDER BY note COLLATE Latin1_General_BIN2", "8127")]
    public async Task A_query_is_sorted_by_a_name_of_its_select_list_only_where_it_stands_alone(string query, string answer)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        foreach (var batch in NotFoundTables)
            await scratch.ExecuteAsync(batch, token);
        Assert.Equal(answer, await Created(() => scratch.ExecuteAsync($"CREATE PROCEDURE obs_shop.p AS {query};", token)));
    }

    [Fact]
    public async Task A_procedure_reading_a_name_two_tables_have_unqualified_is_refused_at_create() =>
        Assert.Equal("! 209", await NotFound("CREATE PROCEDURE obs_shop.p AS SELECT o.id FROM obs_shop.orders AS o JOIN obs_shop.lines AS l ON l.order_id = o.id WHERE qty = 1;"));

    [Theory]
    [InlineData("CREATE VIEW obs_shop.v AS SELECT id FROM obs_shop.orders WHERE missing = 1;")]
    [InlineData("CREATE VIEW obs_shop.v AS SELECT o.id FROM obs_shop.orders AS o JOIN obs_shop.nowhere AS x ON x.id = o.id WHERE o.missing = 1;")]
    [InlineData("CREATE FUNCTION obs_shop.f () RETURNS TABLE AS RETURN SELECT id FROM obs_shop.orders WHERE missing = 1;")]
    [InlineData("CREATE FUNCTION obs_shop.f () RETURNS int AS BEGIN RETURN (SELECT COUNT(*) FROM obs_shop.orders WHERE missing = 1); END;")]
    [InlineData("CREATE FUNCTION obs_shop.f () RETURNS @r TABLE (id int) AS BEGIN INSERT INTO @r SELECT id FROM obs_shop.orders WHERE missing = 1; RETURN; END;")]
    [InlineData("CREATE TRIGGER obs_shop.t ON obs_shop.lines AFTER INSERT AS UPDATE obs_shop.orders SET qty = 0 WHERE missing = 1;")]
    // A view is never deferred: over a table that isn't there it is refused too, for the table (208) where it comes first.
    public async Task A_view_function_or_trigger_reading_a_column_its_table_lacks_is_refused_at_create(string definition) =>
        Assert.StartsWith("! 20", await NotFound(definition), StringComparison.Ordinal);

    [Theory]
    // The table that isn't there comes first: the statement is deferred, and fails when it runs.
    [InlineData("SELECT o.id FROM obs_shop.orders AS o JOIN obs_shop.nowhere AS x ON x.id = o.id WHERE o.missing = 1;", "! 208")]
    [InlineData("SELECT o.id FROM obs_shop.orders AS o JOIN (SELECT id FROM obs_shop.nowhere) AS d ON d.id = o.id WHERE o.missing = 1;", "! 208")]
    [InlineData("WITH c AS (SELECT id FROM obs_shop.nowhere) SELECT id FROM obs_shop.orders WHERE missing = 1 AND EXISTS (SELECT 1 FROM c);", "! 208")]
    [InlineData("SELECT o.id FROM obs_shop.orders AS o WHERE EXISTS (SELECT 1 FROM obs_shop.nowhere AS x WHERE x.id = o.missing);", "! 208")]
    [InlineData("SELECT x.id FROM obs_shop.nowhere AS x WHERE EXISTS (SELECT 1 FROM obs_shop.orders AS o WHERE o.missing = 1);", "! 208")]
    [InlineData("SELECT o.id FROM obs_shop.orders AS o JOIN elsewhere.dbo.t AS x ON x.id = o.id WHERE o.missing = 1;", "! 208")]
    // So does a scalar function it can't find, in any schema or another database (4121), and a table-valued one (208).
    [InlineData("SELECT id FROM obs_shop.orders WHERE obs_shop.no_such_fn(id) = 1 AND missing = 1;", "! 4121")]
    [InlineData("SELECT id FROM obs_shop.orders WHERE dbo.no_such_fn(id) = 1 AND missing = 1;", "! 4121")]
    [InlineData("SELECT id FROM obs_shop.orders WHERE elsewhere.dbo.no_such_fn(id) = 1 AND missing = 1;", "! 4121")]
    [InlineData("SELECT o.id FROM obs_shop.no_such_tvf() AS f JOIN obs_shop.orders AS o ON o.id = f.id WHERE o.missing = 1;", "! 208")]
    // The procedure's own #t: its missing column fails when the statement runs, and a statement never run fails nothing.
    [InlineData("BEGIN CREATE TABLE #t (n int); SELECT 1 AS one FROM #t WHERE missing = 1; END;", "! 207")]
    [InlineData("BEGIN CREATE TABLE #t (n int); SELECT n FROM #t ORDER BY missing; END;", "! 207")]
    [InlineData("BEGIN CREATE TABLE #t (n int); UPDATE #t SET n = missing; END;", "! 207")]
    [InlineData("BEGIN SELECT id INTO #i FROM obs_shop.orders; SELECT 1 AS one FROM #i WHERE missing = 1; END;", "! 207")]
    [InlineData("BEGIN CREATE TABLE #t (n int); SELECT o.id FROM obs_shop.orders AS o JOIN #t AS t ON t.n = o.id WHERE o.missing = 1; END;", "! 207")]
    [InlineData("BEGIN CREATE TABLE #t (n int); IF 1 = 0 SELECT 1 AS one FROM #t WHERE missing = 1; END;", "")]
    [InlineData("IF 1 = 0 SELECT o.id FROM obs_shop.orders AS o JOIN obs_shop.nowhere AS x ON x.id = o.id WHERE o.missing = 1;", "")]
    public async Task A_procedure_whose_statement_first_names_a_table_not_there_is_created_and_fails_when_it_runs(string body, string run)
    {
        Assert.Equal("", await NotFound("SELECT 1 AS created WHERE 1 = 0;", $"CREATE PROCEDURE obs_shop.p AS {body}"));
        Assert.Equal(run, await NotFound("EXEC obs_shop.p;", $"CREATE PROCEDURE obs_shop.p AS {body}"));
    }

    [Theory]
    [InlineData("CREATE TRIGGER obs_shop.t ON obs_shop.lines AFTER INSERT AS UPDATE o SET qty = 0 FROM obs_shop.orders AS o JOIN obs_shop.nowhere AS x ON x.id = o.id WHERE o.missing = 1;", "INSERT INTO obs_shop.lines VALUES (2, 1, 1);")]
    [InlineData("CREATE FUNCTION obs_shop.f () RETURNS int AS BEGIN RETURN (SELECT COUNT(*) FROM obs_shop.orders AS o JOIN obs_shop.nowhere AS x ON x.id = o.id WHERE o.missing = 1); END;", "SELECT obs_shop.f();")]
    public async Task A_trigger_or_function_whose_statement_first_names_a_table_not_there_is_created_and_fails_when_it_runs(string definition, string use) =>
        Assert.Equal("! 208", await NotFound(use, definition));

    [Theory]
    // A caller's #caller: the procedure is created, and what it does depends on the caller's table.
    [InlineData("", "! 208")]
    [InlineData("CREATE TABLE #caller (id int);", "! 207")]
    [InlineData("CREATE TABLE #caller (id int, missing int);", "")]
    public async Task A_procedure_reading_a_callers_temporary_table_fails_or_runs_by_the_callers_table(string caller, string run)
    {
        const string Reads = "CREATE PROCEDURE obs_shop.p AS SELECT 1 AS one FROM #caller WHERE missing = 1;";

        Assert.Equal("", await NotFound("SELECT 1 AS created WHERE 1 = 0;", Reads));
        Assert.Equal(run, await NotFound($"{caller} EXEC obs_shop.p;", Reads));
    }

    [Theory]
    // A query file runs through sp_executesql, which compiles the whole batch first: a column its table lacks refuses all of it,
    // even in a branch never taken, before its first statement runs. A deferred statement fails when it runs, after those before it.
    [InlineData("SELECT id FROM obs_shop.orders WHERE missing = 1;", "207,0")]
    [InlineData("IF 1 = 0 SELECT id FROM obs_shop.orders WHERE missing = 1;", "207,0")]
    [InlineData("CREATE TABLE #t (n int); SELECT n FROM #t WHERE missing = 1;", "207,1")]
    [InlineData("SELECT o.id FROM obs_shop.orders AS o JOIN obs_shop.nowhere AS x ON x.id = o.id WHERE o.missing = 1;", "208,1")]
    public async Task A_query_file_reading_a_column_its_table_lacks_is_refused_before_it_runs_unless_deferred(string file, string outcome)
    {
        var batch = $"INSERT INTO dbo.ran VALUES (1); {file}".Replace("'", "''", StringComparison.Ordinal);
        Assert.Equal(outcome, await NotFound($"""
            SET NOCOUNT ON;
            DECLARE @error int;
            BEGIN TRY EXEC sp_executesql N'{batch}'; END TRY BEGIN CATCH SET @error = ERROR_NUMBER(); END CATCH;
            SELECT @error, COUNT(*) FROM dbo.ran;
            """));
    }

    [Theory]
    // ISJSON's kind is a keyword ScriptDom parses as a column's name: the server creates the procedure, binding no column of it,
    // and tests the text for that kind. ColumnNotFoundTests holds that it gets no warning.
    [InlineData("ARRAY", "1")]
    [InlineData("OBJECT", "0")]
    [InlineData("SCALAR", "0")]
    [InlineData("VALUE", "1")]
    public async Task Isjson_takes_its_kind_as_a_keyword_not_a_column(string kind, string rows) =>
        Assert.Equal(rows, await NotFound("EXEC obs_shop.p;", $"CREATE PROCEDURE obs_shop.p AS SELECT ISJSON(CONCAT(N'[', o.qty, N']'), {kind}) AS j FROM obs_shop.orders AS o;"));

    [Fact]
    // So is an ODBC function's interval, which the function catalogue doesn't list.
    public async Task An_odbc_functions_interval_is_a_keyword_not_a_column() =>
        Assert.Equal("3", await NotFound("EXEC obs_shop.p;", "CREATE PROCEDURE obs_shop.p AS SELECT {fn TIMESTAMPDIFF(SQL_TSI_DAY, CAST('2026-01-01' AS date), DATEADD(day, o.qty + 1, CAST('2026-01-01' AS date)))} AS d FROM obs_shop.orders AS o;"));

    [Theory]
    // A type, an XML schema collection or a linked server it can't find refuses the procedure at CREATE for itself, met before
    // the column, and in a DECLARE of another statement too; the column's 207 is then not given. NotFoundColumns says nothing.
    [InlineData("SELECT id FROM obs_shop.orders WHERE CAST(id AS obs_shop.no_such_type) = 1 AND missing = 1;", "! 243")]
    [InlineData("BEGIN DECLARE @x obs_shop.no_such_type; SELECT id FROM obs_shop.orders WHERE missing = 1; END;", "! 2715")]
    [InlineData("SELECT id FROM obs_shop.orders WHERE CAST(N'<a/>' AS xml(obs_shop.no_such_collection)) IS NULL AND missing = 1;", "! 6314")]
    [InlineData("SELECT o.id FROM no_such_server.elsewhere.dbo.t AS q JOIN obs_shop.orders AS o ON o.id = q.id WHERE o.missing = 1;", "! 7202")]
    [InlineData("SELECT o.id FROM OPENQUERY(no_such_server, 'SELECT 1 AS id') AS q JOIN obs_shop.orders AS o ON o.id = q.id WHERE o.missing = 1;", "! 7202")]
    public async Task A_missing_type_schema_collection_or_linked_server_refuses_the_module_for_itself(string body, string error) =>
        Assert.Equal(error, await NotFound($"CREATE PROCEDURE obs_shop.p AS {body}"));

    [Fact]
    // A view is never deferred: one that calls a function it can't find before the column is refused at CREATE for the function.
    public async Task A_view_calling_a_function_not_there_before_the_column_is_refused_for_the_function() =>
        Assert.Equal("! 4121", await NotFound("CREATE VIEW obs_shop.v AS SELECT o.id FROM obs_shop.orders AS o WHERE obs_shop.no_such_fn(o.id) = 1 AND o.missing = 1;"));

    [Theory]
    // A scalar or multi-statement function that names a function or table SQL Server can't find is created all the same: the
    // name waits until it runs (deferred name resolution). So a statement that calls it before a column it can't find is
    // refused at CREATE for the column. A view that calls such a function is refused itself (4121, observed above).
    [InlineData("CREATE FUNCTION obs_shop.fa (@x int) RETURNS int AS BEGIN RETURN obs_shop.no_such_fn(@x); END;", "SELECT id FROM obs_shop.orders WHERE obs_shop.fa(id) = 1 AND missing = 1;")]
    [InlineData("CREATE FUNCTION obs_shop.fa (@x int) RETURNS int AS BEGIN RETURN (SELECT COUNT(*) FROM obs_shop.no_such_table); END;", "SELECT id FROM obs_shop.orders WHERE obs_shop.fa(id) = 1 AND missing = 1;")]
    [InlineData("CREATE FUNCTION obs_shop.ta () RETURNS @t TABLE (id int) AS BEGIN INSERT @t SELECT n FROM obs_shop.no_such_tvf(); RETURN; END;", "SELECT o.id FROM obs_shop.ta() AS t JOIN obs_shop.orders AS o ON o.id = t.id WHERE o.missing = 1;")]
    public async Task A_function_naming_one_not_there_is_created_so_a_statement_calling_it_is_refused_at_create(string function, string body) =>
        Assert.Equal("! 207", await NotFound($"CREATE PROCEDURE obs_shop.p AS {body}", function));

    [Theory]
    // An UPDATE's or DELETE's target that is an alias of its own FROM is that source, whether or not a table has the name.
    [InlineData("UPDATE t SET qty = 1 FROM obs_shop.orders AS t WHERE missing = 1;", null)]
    [InlineData("UPDATE T SET qty = 1 FROM obs_shop.orders AS t WHERE missing = 1;", null)]
    [InlineData("UPDATE lines SET qty = 1 FROM obs_shop.orders AS lines WHERE order_id = 1;", null)]
    [InlineData("DELETE t FROM obs_shop.orders AS t WHERE missing = 1;", null)]
    [InlineData("DELETE FROM t FROM obs_shop.orders AS t WHERE missing = 1;", null)]
    [InlineData("BEGIN CREATE TABLE #t (n int); UPDATE t SET n = 1 FROM #t AS t WHERE missing = 1; END;", "! 207")]
    [InlineData("BEGIN CREATE TABLE #t (n int); DELETE t FROM #t AS t WHERE missing = 1; END;", "! 207")]
    // Any other target is a table's name, and one that isn't there defers the statement.
    [InlineData("UPDATE t SET qty = 1 FROM obs_shop.orders AS o WHERE missing = 1;", "! 208")]
    [InlineData("UPDATE t SET qty = missing FROM obs_shop.orders AS o WHERE EXISTS (SELECT 1 FROM obs_shop.lines AS t);", "! 208")]
    [InlineData("DELETE obs_shop.t FROM obs_shop.orders AS t WHERE missing = 1;", "! 208")]
    // A MERGE's target is never an alias of its USING.
    [InlineData("MERGE t USING obs_shop.orders AS t ON t.missing = 1 WHEN MATCHED THEN DELETE;", "! 208")]
    public async Task A_target_that_is_an_alias_of_its_from_names_no_table(string body, string? run)
    {
        var procedure = $"CREATE PROCEDURE obs_shop.p AS {body}";
        if (run is null)
        {
            Assert.Equal("! 207", await NotFound(procedure));
            return;
        }

        Assert.Equal("", await NotFound("SELECT 1 AS created WHERE 1 = 0;", procedure));
        Assert.Equal(run, await NotFound("EXEC obs_shop.p;", procedure));
    }

    /// <summary>A table SQL Server refuses for its two primary keys (8110), and a table type and an alias type it refuses (8110, 131).</summary>
    private static readonly string[] NotCreatedBeside =
    [
        "BEGIN TRY EXEC (N'CREATE TABLE obs_shop.twice (id int NOT NULL PRIMARY KEY, n int NOT NULL, PRIMARY KEY (n));'); END TRY BEGIN CATCH IF ERROR_NUMBER() NOT IN (8110, 1750) THROW; END CATCH;",
        "BEGIN TRY EXEC (N'CREATE TYPE obs_shop.pairs AS TABLE (id int NOT NULL PRIMARY KEY, n int NOT NULL, PRIMARY KEY (n));'); END TRY BEGIN CATCH IF ERROR_NUMBER() NOT IN (8110, 1750) THROW; END CATCH;",
        "BEGIN TRY EXEC (N'CREATE TYPE obs_shop.wide FROM varchar(9000);'); END TRY BEGIN CATCH IF ERROR_NUMBER() <> 131 THROW; END CATCH;",
    ];

    [Theory]
    // A table the server refuses is one that isn't there: met before the column it defers the statement, and met after it, or in
    // another statement, it changes nothing.
    [InlineData("SELECT t.id FROM obs_shop.twice AS t WHERE t.missing = 1;", "! 208")]
    [InlineData("SELECT o.id FROM obs_shop.twice AS t JOIN obs_shop.orders AS o ON o.id = t.id WHERE o.missing = 1;", "! 208")]
    [InlineData("UPDATE obs_shop.twice SET n = 1 WHERE missing = 1;", "! 208")]
    [InlineData("DELETE FROM obs_shop.twice WHERE missing = 1;", "! 208")]
    [InlineData("CREATE TABLE #t (n int); SELECT t.n FROM #t AS t JOIN obs_shop.twice AS w ON w.id = t.n WHERE t.missing = 1;", "! 208")]
    [InlineData("SELECT o.id FROM obs_shop.orders AS o WHERE o.missing = 1 AND EXISTS (SELECT 1 FROM obs_shop.twice);", null)]
    [InlineData("SELECT id FROM obs_shop.twice; SELECT id FROM obs_shop.orders WHERE missing = 1;", null)]
    public async Task A_statement_that_first_names_a_table_the_server_refused_is_deferred(string body, string? run)
    {
        var procedure = $"CREATE PROCEDURE obs_shop.p AS {body}";
        if (run is null)
        {
            Assert.Equal("! 207", await NotFound(procedure, NotCreatedBeside));
            return;
        }

        Assert.Equal("", await NotFound("SELECT 1 AS created WHERE 1 = 0;", [.. NotCreatedBeside, procedure]));
        Assert.Equal(run, await NotFound("EXEC obs_shop.p;", [.. NotCreatedBeside, procedure]));
    }

    [Theory]
    // A view or inline function waits for nothing, so the first of the two names refuses it. A type refuses any module, in its
    // declaration or in another statement. NotFoundColumns says it is one or the other.
    [InlineData("CREATE VIEW obs_shop.v AS SELECT id FROM obs_shop.twice WHERE missing = 1;", "! 208")]
    [InlineData("CREATE FUNCTION obs_shop.f () RETURNS TABLE AS RETURN SELECT id FROM obs_shop.twice WHERE missing = 1;", "! 208")]
    [InlineData("CREATE VIEW obs_shop.v AS SELECT id FROM obs_shop.orders WHERE missing = 1 AND EXISTS (SELECT 1 FROM obs_shop.twice);", "! 207")]
    [InlineData("CREATE PROCEDURE obs_shop.p AS SELECT id FROM obs_shop.orders WHERE missing = 1; DECLARE @t obs_shop.pairs;", "! 2715")]
    [InlineData("CREATE PROCEDURE obs_shop.p AS DECLARE @w wide; SELECT id FROM obs_shop.orders WHERE missing = 1;", "! 2715")]
    [InlineData("CREATE PROCEDURE obs_shop.p AS DECLARE @t TABLE (a wide); SELECT id FROM obs_shop.orders WHERE missing = 1;", "! 2715")]
    [InlineData("CREATE PROCEDURE obs_shop.p @t obs_shop.pairs READONLY AS SELECT id FROM obs_shop.orders WHERE missing = 1;", "! 2715")]
    [InlineData("CREATE PROCEDURE obs_shop.p @w obs_shop.wide AS SELECT id FROM obs_shop.orders WHERE missing = 1;", "! 2715")]
    [InlineData("CREATE PROCEDURE obs_shop.p @w obs_shop.no_such_type AS SELECT id FROM obs_shop.orders WHERE missing = 1;", "! 2715")]
    [InlineData("CREATE FUNCTION obs_shop.f (@w obs_shop.wide) RETURNS TABLE AS RETURN SELECT id FROM obs_shop.orders WHERE missing = 1;", "! 2715")]
    [InlineData("CREATE PROCEDURE obs_shop.p AS SELECT id FROM obs_shop.orders WHERE CAST(id AS obs_shop.wide) = '1' AND missing = 1;", "! 243")]
    public async Task A_module_may_be_refused_for_what_the_server_did_not_create_before_the_column(string definition, string error) =>
        Assert.Equal(error, await NotFound(definition, NotCreatedBeside));

    [Theory]
    // Beside a sound table and table type, whose CHECKs haruspex doesn't know to be accepted, a later one the server refused decides, so
    // NotFoundColumns names each.
    [InlineData("CREATE VIEW obs_shop.p AS SELECT o.id FROM obs_shop.odd AS a JOIN obs_shop.twice AS b ON b.id = a.id JOIN obs_shop.orders AS o ON o.missing = a.id;", "! 208")]
    [InlineData("CREATE PROCEDURE obs_shop.p AS SELECT o.id FROM obs_shop.odd AS a JOIN obs_shop.twice AS b ON b.id = a.id JOIN obs_shop.orders AS o ON o.missing = a.id;", "")]
    [InlineData("CREATE PROCEDURE obs_shop.p @a obs_shop.odds READONLY, @b obs_shop.wide AS SELECT o.id FROM obs_shop.orders AS o WHERE o.missing = 1;", "! 2715")]
    [InlineData("CREATE FUNCTION obs_shop.p (@a obs_shop.odds READONLY) RETURNS TABLE AS RETURN SELECT o.id FROM obs_shop.twice AS b JOIN obs_shop.orders AS o ON o.missing = b.id;", "! 208")]
    // With none refused, the column does.
    [InlineData("CREATE PROCEDURE obs_shop.p @a obs_shop.odds READONLY AS SELECT o.id FROM obs_shop.odd AS a JOIN obs_shop.orders AS o ON o.missing = a.id;", "! 207")]
    public async Task Any_of_several_names_the_server_did_not_create_may_decide(string definition, string outcome) =>
        Assert.Equal(outcome, await NotFound(definition,
        [
            .. NotCreatedBeside,
            "CREATE TABLE obs_shop.odd (id int NOT NULL, v varchar(9) NOT NULL CHECK (SOUNDEX(v) = 'x'));",
            "CREATE TYPE obs_shop.odds AS TABLE (id int NOT NULL, v varchar(9) NOT NULL CHECK (SOUNDEX(v) = 'x'));",
        ]));
}
