using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Haruspex.DifferentialTests.Validation;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Which values SQL Server computes again after a filter tested them, observed and kept as tests: what haruspex's mark of a value
/// the server may compute again rests on (Haruspex.SqlServer.Inference's README.md, "CLR functions"; decision 0150). A CLR scalar
/// function marked <c>IsDeterministic = true</c> is copied into the filter and the select list and run for each; every function
/// here returns NULL or 1 at random, so of 2,000 rows about half come back NULL where it is, and none where it isn't. Each count
/// is of rows kept in a temporary table first, so that counting doesn't change the plan. Observed on SQL Server 2025 RTM-CU10.
/// </summary>
public class ComputedAgainObservationTests(SqlServerFixture server)
{
    private const string Items = "CREATE TABLE dbo.item (id int NOT NULL PRIMARY KEY); INSERT dbo.item SELECT value FROM GENERATE_SERIES(1, 2000);";

    /// <summary>The database with <c>dbo.item</c>, <c>dbo.marked</c> and <c>dbo.unmarked</c>, a view and an inline function of each.</summary>
    private async Task<ClrDatabase> Database()
    {
        var clr = await server.ClrAsync();
        try
        {
            foreach (var batch in Schema)
                await clr.ExecuteAsync(batch);
            return clr;
        }
        catch
        {
            // Or no other test is given the database again.
            await clr.DisposeAsync();
            throw;
        }
    }

    private static readonly string[] Schema =
    [
        Items,
        "CREATE FUNCTION dbo.marked(@a int) RETURNS int AS EXTERNAL NAME Shelf.Shelf.Marked;",
        "CREATE FUNCTION dbo.unmarked(@a int) RETURNS int AS EXTERNAL NAME Shelf.Shelf.Unmarked;",
        "CREATE VIEW dbo.v_marked AS SELECT i.id, dbo.marked(i.id) AS v FROM dbo.item AS i;",
        "CREATE VIEW dbo.v_unmarked AS SELECT i.id, dbo.unmarked(i.id) AS v FROM dbo.item AS i;",
        "CREATE FUNCTION dbo.t_marked() RETURNS TABLE AS RETURN SELECT i.id, dbo.marked(i.id) AS v FROM dbo.item AS i;",
        "CREATE FUNCTION dbo.t_unmarked() RETURNS TABLE AS RETURN SELECT i.id, dbo.unmarked(i.id) AS v FROM dbo.item AS i;",
        "CREATE FUNCTION dbo.echo(@v int) RETURNS TABLE AS RETURN SELECT @v AS v;",
    ];

    /// <summary>Whether the rows a query returns, kept in a table first, hold a NULL, as <c>nulls: 1</c> or <c>nulls: 0</c>.</summary>
    private static async Task<string> AnyNull(ClrDatabase clr, string query) => (await clr.CallAsync($"""
        CREATE TABLE #seen (v int NULL);
        INSERT #seen EXEC (N'{query.Replace("'", "''", StringComparison.Ordinal)}');
        SELECT IIF(COUNT(*) > COUNT(v), 1, 0) AS nulls FROM #seen;
        DROP TABLE #seen;
        """)).ToString();

    // {0} is the function, {1} its view, {2} its inline function.
    [Theory]
    [InlineData("SELECT x.v FROM (SELECT {0}(i.id) AS v FROM dbo.item AS i) AS x WHERE x.v IS NOT NULL")]
    [InlineData("WITH x AS (SELECT {0}(i.id) AS v FROM dbo.item AS i) SELECT x.v FROM x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT y.v FROM (SELECT x.v FROM (SELECT {0}(i.id) AS v FROM dbo.item AS i) AS x) AS y WHERE y.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM (SELECT {0}(i.id) + 0 AS v FROM dbo.item AS i) AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM {1} AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM {2} AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT t.v FROM dbo.item AS i CROSS APPLY dbo.echo({0}(i.id)) AS t WHERE t.v IS NOT NULL")]
    [InlineData("SELECT a.v FROM dbo.item AS i CROSS APPLY (SELECT {0}(i.id) AS v) AS a WHERE a.v IS NOT NULL")]
    [InlineData("SELECT a.v FROM dbo.item AS i OUTER APPLY (SELECT {0}(i.id) AS v) AS a WHERE a.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM dbo.item AS j JOIN (SELECT i.id, {0}(i.id) AS v FROM dbo.item AS i) AS x ON x.id = j.id AND x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM (SELECT i.id AS v FROM dbo.item AS i WHERE i.id < 0 UNION ALL SELECT {0}(i.id) FROM dbo.item AS i) AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM (SELECT TOP (100000) {0}(i.id) AS v FROM dbo.item AS i) AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM (SELECT i.id, {0}(i.id) AS v FROM dbo.item AS i GROUP BY i.id) AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM (SELECT {0}(i.id) AS v FROM dbo.item AS i) AS x GROUP BY x.v HAVING x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM (SELECT (SELECT {0}(i.id)) AS v FROM dbo.item AS i) AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM (SELECT CASE WHEN {0}(i.id) > 0 THEN 1 END AS v FROM dbo.item AS i) AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT CASE WHEN x.v IS NOT NULL THEN x.v ELSE -1 END AS v FROM (SELECT {0}(i.id) AS v FROM dbo.item AS i) AS x")]
    [InlineData("SELECT IIF(x.v IS NULL, -1, x.v) AS v FROM (SELECT {0}(i.id) AS v FROM dbo.item AS i) AS x")]
    public async Task A_filter_proves_nothing_of_a_column_a_marked_clr_function_computes(string query)
    {
        await using var clr = await Database();

        Assert.Equal("nulls: 1", await AnyNull(clr, string.Format(CultureInfo.InvariantCulture, query, "dbo.marked", "dbo.v_marked", "dbo.t_marked()")));
        Assert.Equal("nulls: 0", await AnyNull(clr, string.Format(CultureInfo.InvariantCulture, query, "dbo.unmarked", "dbo.v_unmarked", "dbo.t_unmarked()")));
    }

    [Fact]
    public async Task Coalesce_of_a_column_a_marked_clr_function_computes_can_be_null()
    {
        // COALESCE(v, -1) is CASE WHEN v IS NOT NULL THEN v ELSE -1 END, so v is copied twice.
        await using var clr = await Database();

        Assert.Equal("nulls: 1", await AnyNull(clr, "SELECT COALESCE(x.v, -1) AS v FROM (SELECT dbo.marked(i.id) AS v FROM dbo.item AS i) AS x"));
        Assert.Equal("nulls: 1", await AnyNull(clr, "SELECT COALESCE(x.v, -1) AS v FROM dbo.v_marked AS x"));
        Assert.Equal("nulls: 0", await AnyNull(clr, "SELECT COALESCE(x.v, -1) AS v FROM (SELECT dbo.unmarked(i.id) AS v FROM dbo.item AS i) AS x"));
    }

    [Fact]
    public async Task A_filter_proves_nothing_of_a_t_sql_scalar_function_that_calls_a_marked_clr_function()
    {
        // Copied as the call is when the server may inline it (sys.sql_modules says so) or calls it deterministic (schema-bound). With
        // INLINE = OFF it held here, whether schema-bound or not; haruspex can't tell which a function the server inlines, so it
        // marks each.
        await using var clr = await Database();
        await clr.ExecuteAsync("CREATE FUNCTION dbo.wrap(@a int) RETURNS int AS BEGIN RETURN dbo.marked(@a); END;");
        await clr.ExecuteAsync("CREATE FUNCTION dbo.wrap_bound(@a int) RETURNS int WITH SCHEMABINDING AS BEGIN RETURN dbo.marked(@a); END;");
        await clr.ExecuteAsync("CREATE FUNCTION dbo.wrap_off(@a int) RETURNS int WITH INLINE = OFF AS BEGIN RETURN dbo.marked(@a); END;");
        await clr.ExecuteAsync("CREATE FUNCTION dbo.wrap_bound_off(@a int) RETURNS int WITH SCHEMABINDING, INLINE = OFF AS BEGIN RETURN dbo.marked(@a); END;");
        await clr.ExecuteAsync("CREATE FUNCTION dbo.wrap_unmarked(@a int) RETURNS int WITH SCHEMABINDING AS BEGIN RETURN dbo.unmarked(@a); END;");
        const string query = "SELECT x.v FROM (SELECT {0}(i.id) AS v FROM dbo.item AS i) AS x WHERE x.v IS NOT NULL";
        static string Over(string function) => string.Format(CultureInfo.InvariantCulture, query, function);

        Assert.Equal("nulls: 1", await AnyNull(clr, Over("dbo.wrap")));
        Assert.Equal("nulls: 1", await AnyNull(clr, Over("dbo.wrap_bound")));
        Assert.Equal("nulls: 0", await AnyNull(clr, Over("dbo.wrap_off")));
        Assert.Equal("nulls: 0", await AnyNull(clr, Over("dbo.wrap_bound_off")));
        Assert.Equal("nulls: 0", await AnyNull(clr, Over("dbo.wrap_unmarked")));
    }

    [Fact]
    public async Task A_filter_proves_nothing_of_a_computed_column_over_a_marked_clr_function_persisted_or_not()
    {
        // The server computes a persisted column again from its definition, as it does one that isn't persisted.
        await using var clr = await Database();
        await clr.ExecuteAsync("CREATE TABLE dbo.dial (id int NOT NULL PRIMARY KEY, c AS dbo.marked(id), cp AS dbo.marked(id) PERSISTED); INSERT dbo.dial (id) SELECT i.id FROM dbo.item AS i;");

        Assert.Equal("nulls: 1", await AnyNull(clr, "SELECT d.c AS v FROM dbo.dial AS d WHERE d.c IS NOT NULL"));
        Assert.Equal("nulls: 1", await AnyNull(clr, "SELECT d.cp AS v FROM dbo.dial AS d WHERE d.cp IS NOT NULL"));
        Assert.Equal("nulls: 1", await AnyNull(clr, "SELECT COALESCE(d.cp, -1) AS v FROM dbo.dial AS d"));
    }

    [Fact]
    public async Task An_indexed_view_over_a_marked_clr_function_computes_it_again_unless_read_by_its_index()
    {
        // A view read without NOEXPAND is expanded into the query, so the call is copied as any view's is; with NOEXPAND the
        // index's stored values are read. haruspex marks both, since a query's hints don't say which the plan reads.
        await using var clr = await Database();
        await clr.ExecuteAsync("CREATE VIEW dbo.v_indexed WITH SCHEMABINDING AS SELECT i.id, dbo.marked(i.id) AS v FROM dbo.item AS i;");
        await clr.ExecuteAsync("CREATE UNIQUE CLUSTERED INDEX ix_v_indexed ON dbo.v_indexed (id);");

        Assert.Equal("nulls: 1", await AnyNull(clr, "SELECT x.v FROM dbo.v_indexed AS x WHERE x.v IS NOT NULL"));
        Assert.Equal("nulls: 0", await AnyNull(clr, "SELECT x.v FROM dbo.v_indexed AS x WITH (NOEXPAND) WHERE x.v IS NOT NULL"));
    }

    [Fact]
    public async Task A_persisted_not_null_computed_column_over_a_marked_clr_function_reads_what_was_stored()
    {
        // A row whose value is NULL is refused when it is written (here about half), and what was stored is read. The rows are written
        // one by one, each refusal by itself, in one transaction, since a transaction each is 2,000 waits for the log to reach the disk
        // (27 seconds on a busy server, 12 Dec 2026).
        await using var clr = await Database();
        await clr.ExecuteAsync("""
            CREATE TABLE dbo.dial (id int NOT NULL PRIMARY KEY, c AS dbo.marked(id) PERSISTED NOT NULL);
            BEGIN TRANSACTION;
            DECLARE @i int = 1;
            WHILE @i <= 2000
            BEGIN
                BEGIN TRY INSERT dbo.dial (id) VALUES (@i); END TRY BEGIN CATCH END CATCH;
                SET @i += 1;
            END;
            COMMIT TRANSACTION;
            """);

        Assert.Equal("kept: 1", (await clr.CallAsync("SELECT IIF(COUNT(*) BETWEEN 1 AND 1999, 1, 0) AS kept FROM dbo.dial;")).ToString());
        Assert.Equal("nulls: 0", await AnyNull(clr, "SELECT d.c AS v FROM dbo.dial AS d"));
        Assert.Equal("nulls: 0", await AnyNull(clr, "SELECT d.c AS v FROM dbo.dial AS d WHERE d.c IS NOT NULL"));
        Assert.Equal("nulls: 0", await AnyNull(clr, "SELECT x.v FROM (SELECT d.c AS v FROM dbo.dial AS d) AS x WHERE x.v IS NOT NULL"));
        Assert.Equal("nulls: 0", await AnyNull(clr, "SELECT COALESCE(d.c, -1) AS v FROM dbo.dial AS d"));
    }

    [Theory]
    [InlineData("CASE WHEN ABS(CHECKSUM(NEWID())) % 2 = 0 THEN NULL ELSE 1 END")]
    [InlineData("IIF(CAST(CRYPT_GEN_RANDOM(1) AS int) % 2 = 0, NULL, 1)")]
    [InlineData("IIF(RAND(CHECKSUM(NEWID())) < 0.5, NULL, 1)")]
    [InlineData("IIF(RAND(i.id * 7919) < 0.5, NULL, 1)")]
    [InlineData("IIF(DATEPART(microsecond, SYSDATETIME()) % 2 = 0, NULL, 1)")]
    [InlineData("IIF(RAND() < 0.5, NULL, 1)")]
    [InlineData("(SELECT c.v FROM dbo.coin AS c)")]
    [InlineData("dbo.coin_of(i.id)")]
    [InlineData("dbo.marked(1)")]
    public async Task A_filter_holds_of_a_value_no_marked_clr_function_computes_again(string expression)
    {
        // NEWID, CRYPT_GEN_RANDOM and RAND differ between evaluations, but are never copied past the filter; a runtime constant and a
        // marked function of a constant argument are computed once for the query.
        await using var clr = await Database();
        await clr.ExecuteAsync("CREATE VIEW dbo.coin AS SELECT IIF(ABS(CHECKSUM(NEWID())) % 2 = 0, NULL, 1) AS v;");
        await clr.ExecuteAsync("CREATE FUNCTION dbo.coin_of(@a int) RETURNS int AS BEGIN RETURN (SELECT c.v FROM dbo.coin AS c); END;");
        string[] shapes =
        [
            "SELECT x.v FROM (SELECT {0} AS v FROM dbo.item AS i) AS x WHERE x.v IS NOT NULL",
            "WITH x AS (SELECT {0} AS v FROM dbo.item AS i) SELECT x.v FROM x WHERE x.v IS NOT NULL",
            "SELECT a.v FROM dbo.item AS i CROSS APPLY (SELECT {0} AS v) AS a WHERE a.v IS NOT NULL",
            "SELECT CASE WHEN x.v IS NOT NULL THEN x.v ELSE -1 END AS v FROM (SELECT {0} AS v FROM dbo.item AS i) AS x",
            "SELECT COALESCE(x.v, -1) AS v FROM (SELECT {0} AS v FROM dbo.item AS i) AS x",
        ];

        foreach (var shape in shapes)
            Assert.Equal("nulls: 0", await AnyNull(clr, string.Format(CultureInfo.InvariantCulture, shape, expression)));
    }

    [Fact]
    public async Task A_filter_holds_of_rows_a_marked_clr_function_computed_and_stored_first()
    {
        await using var clr = await Database();
        await clr.ExecuteAsync("CREATE PROCEDURE dbo.give AS SELECT dbo.marked(i.id) AS v FROM dbo.item AS i;");
        await clr.ExecuteAsync("CREATE FUNCTION dbo.kept(@a int) RETURNS @t TABLE (v int NULL) AS BEGIN INSERT @t SELECT dbo.marked(@a); RETURN; END;");

        Assert.Equal("nulls: 0", await AnyNull(clr, "SELECT dbo.marked(i.id) AS v INTO #s FROM dbo.item AS i; SELECT s.v FROM #s AS s WHERE s.v IS NOT NULL"));
        Assert.Equal("nulls: 0", await AnyNull(clr, "DECLARE @s TABLE (v int NULL); INSERT @s SELECT dbo.marked(i.id) FROM dbo.item AS i; SELECT s.v FROM @s AS s WHERE s.v IS NOT NULL"));
        // INSERT … EXEC can't be nested in AnyNull's own, so the stored rows are counted where they are.
        Assert.Equal(
            "nulls: 0",
            (await clr.CallAsync("CREATE TABLE #g (v int NULL); INSERT #g EXEC dbo.give; SELECT IIF(COUNT(*) > COUNT(g.v), 1, 0) AS nulls FROM #g AS g WHERE g.v IS NOT NULL;")).ToString());
        Assert.Equal("nulls: 0", await AnyNull(clr, "SELECT t.v FROM dbo.item AS i CROSS APPLY dbo.kept(i.id) AS t WHERE t.v IS NOT NULL"));
    }

    /// <summary>
    /// Objects that reach <c>dbo.marked</c> only by name: a synonym of its view, a table's computed column, and a T-SQL function
    /// reading that column. The table's rows are written apart, so that haruspex reads the same definitions.
    /// </summary>
    private static readonly string[] ByName =
    [
        "CREATE SYNONYM dbo.s_marked FOR dbo.v_marked;",
        "CREATE TABLE dbo.dial (id int NOT NULL PRIMARY KEY, c AS dbo.marked(id));",
        "CREATE FUNCTION dbo.dial_of(@a int) RETURNS int AS BEGIN RETURN (SELECT d.c FROM dbo.dial AS d WHERE d.id = @a); END;",
    ];

    /// <summary>
    /// Procedures over <see cref="ByName"/>, each a path the mark takes with a shape the server computes again through: a name read
    /// in a scalar subquery (a view, a synonym of it, a table by its computed column), a VALUES list, and a union whose first
    /// branch calls the function.
    /// </summary>
    private static readonly string[] ReadByName =
    [
        "CREATE PROCEDURE dbo.sub_view AS SELECT x.v FROM (SELECT (SELECT TOP (1) m.v FROM dbo.v_marked AS m WHERE m.id = i.id) AS v FROM dbo.item AS i) AS x WHERE x.v IS NOT NULL;",
        "CREATE PROCEDURE dbo.sub_synonym AS SELECT x.v FROM (SELECT (SELECT TOP (1) m.v FROM dbo.s_marked AS m WHERE m.id = i.id) AS v FROM dbo.item AS i) AS x WHERE x.v IS NOT NULL;",
        "CREATE PROCEDURE dbo.sub_column AS SELECT x.v FROM (SELECT (SELECT TOP (1) d.c FROM dbo.dial AS d WHERE d.id = i.id) AS v FROM dbo.item AS i) AS x WHERE x.v IS NOT NULL;",
        "CREATE PROCEDURE dbo.column_function AS SELECT x.v FROM (SELECT dbo.dial_of(i.id) AS v FROM dbo.item AS i) AS x WHERE x.v IS NOT NULL;",
        "CREATE PROCEDURE dbo.values_applied AS SELECT a.v FROM dbo.item AS i CROSS APPLY (VALUES (dbo.marked(i.id))) AS a(v) WHERE a.v IS NOT NULL;",
        "CREATE PROCEDURE dbo.union_first AS SELECT x.v FROM (SELECT dbo.marked(i.id) AS v FROM dbo.item AS i UNION ALL SELECT i.id FROM dbo.item AS i) AS x WHERE x.v IS NOT NULL;",
    ];

    [Fact]
    public async Task A_filter_proves_nothing_of_a_value_reached_by_name_held_in_values_or_in_a_unions_first_branch()
    {
        await using var clr = await Database();
        foreach (var batch in ByName)
            await clr.ExecuteAsync(batch);
        await clr.ExecuteAsync("INSERT dbo.dial (id) SELECT i.id FROM dbo.item AS i;");
        foreach (var procedure in ReadByName)
            await clr.ExecuteAsync(procedure);

        foreach (var procedure in ReadByName)
            Assert.Equal("nulls: 1", await AnyNull(clr, $"EXEC {procedure.Split(' ')[2]}"));
    }

    [Fact]
    public async Task What_haruspex_infers_of_values_the_server_may_compute_again_holds_for_what_it_returns()
    {
        // Each procedure reads 2,000 rows, so that a column claimed never null and computed again is NULL in some of them.
        string[] procedures =
        [
            "CREATE PROCEDURE dbo.derived AS SELECT x.v FROM (SELECT dbo.marked(i.id) AS v FROM dbo.item AS i) AS x WHERE x.v IS NOT NULL;",
            "CREATE PROCEDURE dbo.through_view AS SELECT x.v, COALESCE(x.v, -1) AS c FROM dbo.v_marked AS x WHERE x.v IS NOT NULL;",
            "CREATE PROCEDURE dbo.branch AS SELECT CASE WHEN x.v IS NOT NULL THEN x.v ELSE -1 END AS v, ISNULL(x.v, -1) AS i FROM (SELECT dbo.marked(i.id) AS v FROM dbo.item AS i) AS x;",
            "CREATE PROCEDURE dbo.stored AS SELECT dbo.marked(i.id) AS v INTO #s FROM dbo.item AS i; SELECT s.v FROM #s AS s WHERE s.v IS NOT NULL;",
            "CREATE PROCEDURE dbo.unmarked_filtered AS SELECT x.v FROM (SELECT dbo.unmarked(i.id) AS v FROM dbo.item AS i) AS x WHERE x.v IS NOT NULL;",
            "CREATE PROCEDURE dbo.newid_filtered AS SELECT x.v FROM (SELECT CASE WHEN i.id > 0 THEN NEWID() END AS v FROM dbo.item AS i) AS x WHERE x.v IS NOT NULL;",
            .. ReadByName,
        ];
        await using var clr = await Database();
        foreach (var batch in ByName)
            await clr.ExecuteAsync(batch);
        await clr.ExecuteAsync("INSERT dbo.dial (id) SELECT i.id FROM dbo.item AS i;");
        foreach (var procedure in procedures)
            await clr.ExecuteAsync(procedure);

        foreach (var (procedure, i) in procedures.Select((p, i) => (p, i)))
        {
            var name = procedure.Split(' ')[2];
            var observed = await clr.RunAsync(name);
            var ir = InferProcedure.Infer(name, [.. Schema.Skip(1).Concat(ByName).Select((s, k) => ($"s{k}.sql", s)), ("item.sql", "CREATE TABLE dbo.item (id int NOT NULL PRIMARY KEY);"), ($"p{i}.sql", procedure)]);

            Assert.Empty(ir.Unknowns);
            Assert.Empty(IrValidator.Validate(ir, name, observed).Violations);
        }
    }

    /// <summary>The function is computed again, and an aggregate makes the query one row, where the call names its database too.</summary>
    [Fact]
    public async Task A_clr_function_or_aggregate_called_with_its_databases_name_is_as_one_called_without_it()
    {
        await using var clr = await Database();
        foreach (var schema in new[] { "dbo", $"[{clr.Name}].dbo" })
        {
            Assert.Equal("nulls: 1", await AnyNull(clr, $"SELECT x.v FROM (SELECT {schema}.marked(i.id) AS v FROM dbo.item AS i) AS x WHERE x.v IS NOT NULL"));
            Assert.Equal("nulls: 0", await AnyNull(clr, $"SELECT x.v FROM (SELECT {schema}.unmarked(i.id) AS v FROM dbo.item AS i) AS x WHERE x.v IS NOT NULL"));
        }

        // So is one called by a synonym, and a T-SQL function that calls one with its database's name.
        await clr.ExecuteAsync($"CREATE SYNONYM dbo.marked_named FOR [{clr.Name}].dbo.marked;");
        await clr.ExecuteAsync($"CREATE FUNCTION dbo.wrap_named(@a int) RETURNS int AS BEGIN RETURN [{clr.Name}].dbo.marked(@a); END;");
        foreach (var function in new[] { "dbo.marked_named", "dbo.wrap_named" })
            Assert.Equal("nulls: 1", await AnyNull(clr, $"SELECT x.v FROM (SELECT {function}(i.id) AS v FROM dbo.item AS i) AS x WHERE x.v IS NOT NULL"));

        // The one row is there though the filter keeps none, so it proves nothing of the variable.
        await clr.ExecuteAsync("CREATE AGGREGATE dbo.tally(@a int) RETURNS int EXTERNAL NAME Shelf.Tally;");
        foreach (var schema in new[] { "dbo", $"[{clr.Name}].dbo" })
        {
            Assert.Equal("x,n: null,0", (await clr.CallAsync($"DECLARE @x int; SELECT @x AS x, {schema}.tally(i.id) AS n FROM dbo.item AS i WHERE @x IS NOT NULL;")).ToString());
            Assert.Equal("x: null", (await clr.CallAsync($"DECLARE @x int; SELECT @x AS x FROM dbo.item AS i WHERE @x IS NOT NULL ORDER BY {schema}.tally(i.id);")).ToString());
        }
    }

    /// <summary>A CLR function and an aggregate of another schema, named as methods of xml are: computed again inside a subquery and in a computed column, and one row for a guard that finds none.</summary>
    [Fact]
    public async Task A_clr_function_or_aggregate_named_as_a_method_is_as_any_other()
    {
        await using var clr = await Database();
        await clr.ExecuteAsync("CREATE SCHEMA rep;");
        await clr.ExecuteAsync("CREATE FUNCTION rep.query(@a int) RETURNS int AS EXTERNAL NAME Shelf.Shelf.Marked;");
        await clr.ExecuteAsync("CREATE AGGREGATE rep.value(@a int) RETURNS int EXTERNAL NAME Shelf.Tally;");
        await clr.ExecuteAsync("CREATE TABLE dbo.dial (id int NOT NULL PRIMARY KEY, c AS rep.query(id)); INSERT dbo.dial (id) SELECT i.id FROM dbo.item AS i;");

        Assert.Equal("nulls: 1", await AnyNull(clr, "SELECT x.v FROM (SELECT (SELECT rep.query(i.id)) AS v FROM dbo.item AS i) AS x WHERE x.v IS NOT NULL"));
        Assert.Equal("nulls: 1", await AnyNull(clr, "SELECT x.v FROM (SELECT d.c AS v FROM dbo.dial AS d) AS x WHERE x.v IS NOT NULL"));
        foreach (var (selected, found) in new[] { ("i.id", 0), ("rep.value(i.id)", 1) })
            Assert.Equal($"found: {found}", (await clr.CallAsync($"SELECT IIF(EXISTS (SELECT {selected} FROM dbo.item AS i WHERE i.id = -1), 1, 0) AS found;")).ToString());
    }

    /// <summary>However a T-SQL function comes to a CLR function of another database: by its name, a synonym, a view, an inline function, another function or a body that can't be read, or by a view, inline function or table there. A computed column can call only one of its own database.</summary>
    [Fact]
    public async Task A_function_that_calls_a_clr_function_of_another_database_is_computed_again()
    {
        await using var clr = await Database();
        await using var far = await ClrDatabase.CreateAsync(server);
        await far.ExecuteAsync("CREATE FUNCTION dbo.marked(@a int) RETURNS int AS EXTERNAL NAME Shelf.Shelf.Marked;");
        await far.ExecuteAsync("CREATE FUNCTION dbo.twice(@a int) RETURNS int AS BEGIN RETURN @a * 2; END;");
        await clr.ExecuteAsync($"CREATE SYNONYM dbo.far_named FOR [{far.Name}].dbo.marked;");
        await clr.ExecuteAsync($"CREATE VIEW dbo.far_view AS SELECT i.id, [{far.Name}].dbo.marked(i.id) AS g FROM dbo.item AS i;");
        await clr.ExecuteAsync($"CREATE FUNCTION dbo.far_rows(@a int) RETURNS TABLE AS RETURN SELECT [{far.Name}].dbo.marked(@a) AS g;");
        await far.ExecuteAsync("CREATE TABLE dbo.t (id int NOT NULL PRIMARY KEY, g AS dbo.marked(id)); INSERT dbo.t (id) SELECT value FROM GENERATE_SERIES(1, 2000);");
        await far.ExecuteAsync("CREATE VIEW dbo.v AS SELECT t.id, dbo.marked(t.id) AS g FROM dbo.t AS t;");
        await far.ExecuteAsync("CREATE FUNCTION dbo.i(@a int) RETURNS TABLE AS RETURN SELECT dbo.marked(@a) AS g;");
        await clr.ExecuteAsync($"CREATE SYNONYM dbo.far_view_named FOR [{far.Name}].dbo.v;");
        await clr.ExecuteAsync("CREATE FUNCTION dbo.far_named_here(@a int) RETURNS int AS BEGIN RETURN dbo.far_named(@a); END;");
        await clr.ExecuteAsync("CREATE TABLE dbo.counted (id int NOT NULL PRIMARY KEY, g AS dbo.marked(id)); INSERT dbo.counted (id) SELECT i.id FROM dbo.item AS i;");
        foreach (var called in new[] { $"[{far.Name}].dbo.marked(id)", "dbo.far_named(id)" })
            await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => clr.ExecuteAsync($"CREATE TABLE dbo.refused (id int NOT NULL PRIMARY KEY, g AS {called});"));
        var bodies = new[]
        {
            ("RETURN (SELECT c.g FROM dbo.counted AS c WHERE c.id = @a);", "", 1),
            ("RETURN [far].dbo.marked(@a);", "", 1),
            ("RETURN [far].dbo.marked(@a);", " WITH ENCRYPTION", 1),
            ("RETURN dbo.far_named(@a);", "", 1),
            ("RETURN (SELECT v.g FROM dbo.far_view AS v WHERE v.id = @a);", "", 1),
            ("RETURN (SELECT r.g FROM dbo.far_rows(@a) AS r);", "", 1),
            ("RETURN dbo.far_named_here(@a);", "", 1),
            ("RETURN (SELECT v.g FROM [far].dbo.v AS v WHERE v.id = @a);", "", 1),
            ("RETURN (SELECT v.g FROM dbo.far_view_named AS v WHERE v.id = @a);", "", 1),
            ("RETURN (SELECT r.g FROM [far].dbo.i(@a) AS r);", "", 1),
            ("RETURN (SELECT t.g FROM [far].dbo.t AS t WHERE t.id = @a);", "", 1),
            ("RETURN [far].dbo.twice(@a);", "", 0),
            ("RETURN LEN(sys.fn_varbintohexstr(CAST(@a AS varbinary(4))));", "", 0),
            ("RETURN geometry::Point(@a, 2, 0).STNumPoints();", "", 0),
        };
        foreach (var ((body, option, nulls), at) in bodies.Select((b, at) => (b, at)))
        {
            await clr.ExecuteAsync($"CREATE FUNCTION dbo.wrap{at}(@a int) RETURNS int{option} AS BEGIN {body.Replace("[far]", $"[{far.Name}]", StringComparison.Ordinal)} END;");
            Assert.Equal((body, option, $"nulls: {nulls}"), (body, option, await AnyNull(clr, $"SELECT x.v FROM (SELECT dbo.wrap{at}(i.id) AS v FROM dbo.item AS i) AS x WHERE x.v IS NOT NULL")));
        }
    }

    // {0} is what is read.
    private const string Derived = "SELECT x.v FROM (SELECT CASE WHEN r.g = 1 THEN 1 END AS v FROM {0}) AS x WHERE x.v IS NOT NULL";

    /// <summary>A database whose view, table and inline function each give a marked CLR function's value, and whose other table stores one, persisted.</summary>
    private async Task<ClrDatabase> Far()
    {
        var far = await ClrDatabase.CreateAsync(server);
        try
        {
            foreach (var batch in Computed)
                await far.ExecuteAsync(batch);
            return far;
        }
        catch
        {
            await far.DisposeAsync();
            throw;
        }
    }

    private static readonly string[] Computed =
    [
        "CREATE FUNCTION dbo.given(@a int) RETURNS int AS EXTERNAL NAME Shelf.Shelf.Marked;",
        "CREATE TABLE dbo.t (id int NOT NULL PRIMARY KEY, g AS dbo.given(id)); INSERT dbo.t (id) SELECT value FROM GENERATE_SERIES(1, 2000);",
        "CREATE TABLE dbo.kept (id int NOT NULL PRIMARY KEY, g AS dbo.given(id) PERSISTED); INSERT dbo.kept (id) SELECT value FROM GENERATE_SERIES(1, 2000);",
        "CREATE TABLE dbo.stored (id int NOT NULL PRIMARY KEY, g int NULL); INSERT dbo.stored (id, g) SELECT value, NULLIF(value % 2, 0) FROM GENERATE_SERIES(1, 2000);",
        "CREATE VIEW dbo.v AS SELECT t.id, dbo.given(t.id) AS g FROM dbo.t AS t;",
        "CREATE FUNCTION dbo.i(@a int) RETURNS TABLE AS RETURN SELECT dbo.given(@a) AS g;",
    ];

    /// <summary>
    /// A view, inline function or table read with no function between is no different, whether it is of this database, of another or behind a synonym, and by whichever route its value comes.
    /// </summary>
    [Theory]
    [InlineData(Derived)]
    [InlineData("SELECT x.v FROM (SELECT r.g AS v FROM {0}) AS x WHERE x.v IS NOT NULL")]
    [InlineData("WITH x AS (SELECT CASE WHEN r.g = 1 THEN 1 END AS v FROM {0}) SELECT x.v FROM x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM (SELECT CASE WHEN q.g = 1 THEN 1 END AS v FROM (SELECT r.* FROM {0}) AS q) AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM (SELECT TOP (2000) CASE WHEN r.g = 1 THEN 1 END AS v FROM {0} ORDER BY id) AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT NULLIF(COALESCE(x.v, -1), 1) AS v FROM (SELECT CASE WHEN r.g = 1 THEN 1 END AS v FROM {0}) AS x WHERE COALESCE(x.v, -1) = 1")]
    public async Task A_clr_functions_value_read_from_another_database_is_computed_again(string query)
    {
        await using var clr = await Database();
        await using var far = await Far();
        foreach (var batch in Computed)
            await clr.ExecuteAsync(batch);
        await clr.ExecuteAsync($"CREATE SYNONYM dbo.v_named FOR [{far.Name}].dbo.v;");
        await clr.ExecuteAsync($"CREATE SYNONYM dbo.t_named FOR [{far.Name}].dbo.t;");

        foreach (var from in new[]
        {
            $"[{far.Name}].dbo.v AS r", $"[{far.Name}].dbo.t AS r", $"dbo.item AS i CROSS APPLY [{far.Name}].dbo.i(i.id) AS r",
            "dbo.v_named AS r", "dbo.t_named AS r", "dbo.v AS r", "dbo.t AS r", "dbo.item AS i CROSS APPLY dbo.i(i.id) AS r",
        })
        {
            Assert.Equal((from, "nulls: 1"), (from, await AnyNull(clr, query.Replace("{0}", from, StringComparison.Ordinal))));
        }
    }

    /// <summary>So is a value a subquery looks up, a row at a time.</summary>
    [Fact]
    public async Task A_clr_functions_value_a_subquery_reads_from_another_database_is_computed_again()
    {
        await using var clr = await Database();
        await using var far = await Far();

        foreach (var source in new[] { "t", "v" })
            Assert.Equal((source, "nulls: 1"), (source, await AnyNull(clr, $"SELECT x.v FROM (SELECT (SELECT CASE WHEN r.g = 1 THEN 1 END FROM [{far.Name}].dbo.{source} AS r WHERE r.id = z.id) AS v FROM dbo.item AS z) AS x WHERE x.v IS NOT NULL")));
    }

    /// <summary>
    /// None of these let a NULL through: a persisted column with no other column of its expression beside it, which
    /// <see cref="A_filter_proves_nothing_of_a_computed_column_over_a_marked_clr_function_persisted_or_not"/> shows isn't always so, a stored one, an <c>ISNULL</c> that nothing tests and
    /// a <c>PIVOT</c>'s aggregate.
    /// </summary>
    [Fact]
    public async Task A_persisted_column_a_pivot_and_an_isnull_nothing_tests_were_not_computed_again()
    {
        await using var clr = await Database();
        await using var far = await Far();

        foreach (var query in new[]
        {
            Derived.Replace("{0}", $"[{far.Name}].dbo.kept AS r", StringComparison.Ordinal),
            Derived.Replace("{0}", $"[{far.Name}].dbo.stored AS r", StringComparison.Ordinal),
            $"SELECT NULLIF(ISNULL(x.v, -1), 0) AS v FROM (SELECT CASE WHEN r.g = 1 THEN 1 END AS v FROM [{far.Name}].dbo.v AS r) AS x",
            $"SELECT x.v FROM (SELECT CASE WHEN p.[1] = 1 THEN 1 END AS v FROM (SELECT r.id, r.g, 1 AS k FROM [{far.Name}].dbo.v AS r) AS q PIVOT (MAX(g) FOR k IN ([1])) AS p) AS x WHERE x.v IS NOT NULL",
        })
        {
            Assert.Equal((query, "nulls: 0"), (query, await AnyNull(clr, query)));
        }
    }

    /// <summary>
    /// An object of another server is no different when it is read by its name, in four parts or in <c>OPENROWSET</c>. A query sent there as text gives its rows once, which the filter
    /// then tests.
    /// </summary>
    [Fact]
    public async Task A_value_from_another_server_is_computed_again_unless_its_query_is_sent_as_text()
    {
        // The test's own server, linked to itself, since a linked server is the whole server's (the shared one is never changed).
        await server.RequireAsync();
        Assert.SkipWhen(ClrAssembly.WhyNotCompiled is not null, ClrAssembly.WhyNotCompiled ?? "");
        var token = TestContext.Current.CancellationToken;
        await using var own = await RestartedServer.StartAsync(TestContext.Current.SendDiagnosticMessage, token);
        var assembly = ClrAssembly.Compile();
        await own.ReadAsync("EXEC sys.sp_configure 'show advanced options', 1; RECONFIGURE; EXEC sys.sp_configure 'clr enabled', 1; EXEC sys.sp_configure 'Ad Hoc Distributed Queries', 1; RECONFIGURE;", token);
        await own.ReadAsync($"EXEC sys.sp_add_trusted_assembly {assembly.Hash}, N'shelf'; CREATE ASSEMBLY Shelf FROM {assembly.Literal} WITH PERMISSION_SET = SAFE;", token);
        foreach (var batch in Computed)
            await own.ReadAsync(batch, token);
        await own.ReadAsync(
            """
            DECLARE @password nvarchar(60) = CONVERT(nvarchar(36), NEWID()) + N'Aa1!';
            EXECUTE (N'CREATE LOGIN obs_far WITH PASSWORD = N''' + @password + N''', CHECK_POLICY = OFF; ALTER SERVER ROLE sysadmin ADD MEMBER obs_far;');
            EXECUTE sp_addlinkedserver N'elsewhere', N'', N'MSOLEDBSQL', N'localhost', NULL, N'Encrypt=No;TrustServerCertificate=Yes';
            EXECUTE sp_addlinkedsrvlogin N'elsewhere', N'false', NULL, N'obs_far', @password;
            DECLARE @link nvarchar(300) = N'''MSOLEDBSQL'', ''Server=localhost;UID=obs_far;PWD=' + @password + N';Encrypt=No;TrustServerCertificate=yes''';
            EXECUTE (N'CREATE VIEW dbo.by_name AS SELECT o.g FROM OPENROWSET(' + @link + N', master.dbo.v) AS o;');
            EXECUTE (N'CREATE VIEW dbo.by_text AS SELECT o.g FROM OPENROWSET(' + @link + N', ''SELECT v.g FROM master.dbo.v AS v'') AS o;');
            """.Replace("\'", "'", StringComparison.Ordinal),
            token);

        foreach (var (from, nulls) in new[]
        {
            ("elsewhere.master.dbo.v AS r", 1),
            ("elsewhere.master.dbo.t AS r", 1),
            ("dbo.by_name AS r", 1),
            ("OPENQUERY(elsewhere, 'SELECT v.g FROM master.dbo.v AS v') AS r", 0),
            ("dbo.by_text AS r", 0),
        })
        {
            Assert.Equal((from, $"nulls: {nulls}"), (from, await own.ReadAsync(
                $"SELECT y.v INTO #seen FROM ({Derived.Replace("{0}", from, StringComparison.Ordinal)}) AS y; SELECT IIF(COUNT(*) > COUNT(v), 1, 0) AS nulls FROM #seen;", token)));
        }
    }

    /// <summary>
    /// Where the server knows that each group is one row, it computes the aggregate's argument again after a test of the aggregate: grouped by a key or by what a
    /// <c>DISTINCT</c> made one, by <c>GROUP BY ()</c> over one row, and with no <c>GROUP BY</c> in a subquery that looks one row up. <c>{0}</c> is the aggregate.
    /// </summary>
    [Theory]
    [InlineData("SELECT {0} AS v FROM dbo.item AS i GROUP BY i.id HAVING {0} IS NOT NULL")]
    [InlineData("SELECT CASE WHEN {0} IS NOT NULL THEN {0} ELSE 0 END AS v FROM dbo.item AS i GROUP BY i.id")]
    [InlineData("SELECT {0} AS v FROM (SELECT i.id, 1 AS one FROM dbo.item AS i) AS i GROUP BY i.one, i.id HAVING {0} IS NOT NULL")]
    [InlineData("SELECT {0} AS v FROM dbo.item AS i JOIN dbo.item AS j ON j.id = i.id GROUP BY i.id HAVING {0} IS NOT NULL")]
    [InlineData("SELECT {0} AS v FROM (SELECT DISTINCT i.id / 1 AS id FROM dbo.item AS i) AS i GROUP BY i.id HAVING {0} IS NOT NULL")]
    [InlineData("SELECT x.v FROM dbo.item AS z CROSS APPLY (SELECT {0} AS v FROM (VALUES (z.id)) AS i (id) GROUP BY () HAVING {0} IS NOT NULL) AS x")]
    [InlineData("SELECT x.v FROM dbo.item AS z CROSS APPLY (SELECT CASE WHEN {0} IS NOT NULL THEN {0} ELSE 0 END AS v FROM dbo.item AS i WHERE i.id = z.id) AS x")]
    public async Task A_test_of_an_aggregate_proves_nothing_of_one_over_a_marked_clr_function(string query)
    {
        await using var clr = await Database();

        foreach (var aggregate in new[] { "MAX(dbo.marked(i.id))", "SUM(dbo.marked(i.id))", "AVG(dbo.marked(i.id))" })
            Assert.Equal((aggregate, "nulls: 1"), (aggregate, await AnyNull(clr, query.Replace("{0}", aggregate, StringComparison.Ordinal))));
    }

    [Fact]
    public async Task A_test_proves_nothing_of_string_agg_over_a_marked_clr_function_grouped_by_a_key()
    {
        await using var clr = await Database();

        Assert.Equal("nulls: 1", await AnyNull(clr, "SELECT LEN(STRING_AGG(CAST(dbo.marked(i.id) AS varchar(9)), ',')) AS v FROM dbo.item AS i GROUP BY i.id HAVING STRING_AGG(CAST(dbo.marked(i.id) AS varchar(9)), ',') IS NOT NULL"));
    }

    /// <summary><c>{0}</c> is a query that gives <c>g</c> and <c>twin</c>, two columns of the same call. Each form but the last tests <c>g</c>: directly, by arithmetic, beside another column of its call, in an <c>APPLY</c> and by a join.</summary>
    private static readonly string[] Tested =
    [
        "x.g AS r FROM {0} WHERE x.g IS NOT NULL",
        "x.g AS r FROM {0} WHERE x.g + 1 > 0",
        "x.twin AS r FROM {0} WHERE x.g IS NOT NULL",
        "x.g AS r FROM {0} CROSS APPLY (SELECT TOP (1) j.id FROM dbo.item AS j WHERE j.id = x.g) AS a",
        "x.g AS r FROM {0} JOIN dbo.item AS j ON j.id = x.g OPTION (LOOP JOIN)",
        "x.g AS r FROM {0}",
    ];

    /// <summary>The query that gives <paramref name="value"/> of the tested column, for a form of <see cref="Tested"/>.</summary>
    private static string Reading(string value, string tested)
    {
        var parts = tested.Split(" AS r ", 2);
        return $"SELECT {value.Replace("{g}", parts[0], StringComparison.Ordinal)} AS v {parts[1].Replace("{0}", "(SELECT i.id, dbo.marked(i.id) AS g, dbo.marked(i.id) AS twin FROM dbo.item AS i) AS x", StringComparison.Ordinal)}";
    }

    /// <summary>
    /// Where something keeps the value from being NULL, the server leaves the <c>ISNULL</c> out and computes the value again: it need not be a filter on that column. By a hash or a merge
    /// join on the value none came through, so the plan decides too. With nothing that tests it, none did.
    /// </summary>
    [Theory]
    [InlineData("ISNULL({g}, 0)")]
    [InlineData("ISNULL(ISNULL({g}, NULL), 0)")]
    [InlineData("ISNULL(CAST({g} AS int), 0)")]
    [InlineData("COALESCE(ISNULL({g}, 0), 1)")]
    [InlineData("CASE WHEN x.id > 0 THEN ISNULL({g}, 0) ELSE 0 END")]
    [InlineData("GREATEST(ISNULL({g}, 0), ISNULL({g}, 0))")]
    public async Task Isnull_over_a_marked_clr_functions_value_can_be_null_where_something_tests_it(string value)
    {
        await using var clr = await Database();

        foreach (var tested in Tested[..^1])
            Assert.Equal((tested, "nulls: 1"), (tested, await AnyNull(clr, Reading(value, tested))));
        Assert.Equal("nulls: 0", await AnyNull(clr, Reading(value, Tested[^1])));
    }

    [Theory]
    [InlineData("SELECT ISNULL(MAX(dbo.marked(i.id)), 0) AS v FROM dbo.item AS i GROUP BY i.id HAVING MAX(dbo.marked(i.id)) IS NOT NULL")]
    [InlineData("SELECT MAX(ISNULL(x.g, 0)) AS v FROM (SELECT i.id, dbo.marked(i.id) AS g FROM dbo.item AS i) AS x WHERE x.g IS NOT NULL GROUP BY x.id")]
    [InlineData("SELECT MAX(ISNULL(x.g, 0)) OVER (PARTITION BY x.id) AS v FROM (SELECT i.id, dbo.marked(i.id) AS g FROM dbo.item AS i) AS x WHERE x.g IS NOT NULL")]
    [InlineData("SELECT ISNULL(y.g, 0) AS v FROM (SELECT x.g FROM (SELECT dbo.marked(i.id) AS g FROM dbo.item AS i) AS x WHERE x.g IS NOT NULL) AS y")]
    public async Task Isnull_of_an_aggregate_or_in_one_and_above_the_test_can_be_null_too(string query)
    {
        await using var clr = await Database();

        Assert.Equal("nulls: 1", await AnyNull(clr, query));
    }

    /// <summary>None came through an <c>ISNULL</c> written inside, before the test. That is what was seen, not a promise of the server's.</summary>
    [Theory]
    [InlineData("SELECT y.w AS v FROM (SELECT x.g, ISNULL(x.g, 0) AS w FROM (SELECT i.id, dbo.marked(i.id) AS g FROM dbo.item AS i) AS x) AS y WHERE y.g IS NOT NULL")]
    [InlineData("SELECT y.w AS v FROM (SELECT x.g, ISNULL(x.g, 0) AS w FROM (SELECT i.id, dbo.marked(i.id) AS g FROM dbo.item AS i) AS x) AS y WHERE y.w = 1")]
    [InlineData("SELECT y.w AS v FROM (SELECT x.g, ISNULL(x.g, 0) AS w FROM (SELECT i.id, dbo.marked(i.id) AS g FROM dbo.item AS i) AS x) AS y JOIN dbo.item AS j ON j.id = y.g OPTION (LOOP JOIN)")]
    [InlineData("SELECT y.w AS v FROM (SELECT x.g, ISNULL(x.g, 0) AS w FROM (SELECT i.id, dbo.marked(i.id) AS g FROM dbo.item AS i) AS x) AS y CROSS APPLY (SELECT TOP (1) j.id FROM dbo.item AS j WHERE j.id = y.g) AS a")]
    [InlineData("SELECT MAX(ISNULL(dbo.marked(i.id), 0)) AS v FROM dbo.item AS i GROUP BY i.id HAVING MAX(ISNULL(dbo.marked(i.id), 0)) = 1")]
    public async Task Isnull_inside_the_test_let_no_null_through(string query)
    {
        await using var clr = await Database();

        Assert.Equal("nulls: 0", await AnyNull(clr, query));
    }

    /// <summary>What reads the value more than once, or gives it as it is, can be NULL whatever tests it; <c>GREATEST</c>, <c>LEAST</c> and <c>CONCAT</c>, which pass over a NULL, let none through.</summary>
    [Theory]
    [InlineData("COALESCE({g}, 0)", 1)]
    [InlineData("CASE WHEN {g} IS NULL THEN 0 ELSE {g} END", 1)]
    [InlineData("IIF({g} IS NULL, 0, {g})", 1)]
    [InlineData("NULLIF({g}, 5)", 1)]
    [InlineData("CHOOSE(1, {g}, 0)", 1)]
    [InlineData("GREATEST({g}, 0)", 0)]
    [InlineData("LEAST({g}, 9)", 0)]
    [InlineData("LEN(CONCAT({g}, 'a'))", 0)]
    [InlineData("LEN(CONCAT_WS(',', {g}, 'a'))", 0)]
    public async Task Greatest_least_and_concat_of_a_marked_clr_functions_value_were_not_null_as_the_others_were(string value, int nulls)
    {
        await using var clr = await Database();

        foreach (var tested in Tested)
            Assert.Equal((tested, $"nulls: {nulls}"), (tested, await AnyNull(clr, Reading(value, tested))));
    }

    /// <summary>
    /// None came through where a group has two rows or nothing says it has one, under <c>ROLLUP</c>, or in <c>HAVING</c> with no <c>GROUP BY</c>; nor from an unmarked function,
    /// <c>NEWID()</c> or an <c>ISNULL</c> of an aggregate nothing tests, nor from a JSON aggregate. A count tested to be over 0 may come back 0, but not NULL.
    /// </summary>
    [Fact]
    public async Task An_aggregate_over_more_than_one_row_and_a_count_were_not_null_after_their_test()
    {
        await using var clr = await Database();
        await clr.ExecuteAsync("CREATE TABLE dbo.heap (id int NOT NULL, half int NOT NULL); INSERT dbo.heap SELECT i.id, i.id / 2 FROM dbo.item AS i;");

        foreach (var query in new[]
        {
            "SELECT MAX(dbo.marked(i.id)) AS v FROM dbo.heap AS i GROUP BY i.half HAVING MAX(dbo.marked(i.id)) IS NOT NULL",
            "SELECT MAX(dbo.marked(i.id)) AS v FROM dbo.heap AS i GROUP BY i.id HAVING MAX(dbo.marked(i.id)) IS NOT NULL",
            "SELECT MAX(dbo.marked(i.id)) AS v FROM dbo.item AS i GROUP BY ROLLUP (i.id) HAVING MAX(dbo.marked(i.id)) IS NOT NULL",
            "SELECT x.v FROM dbo.item AS z CROSS APPLY (SELECT MAX(dbo.marked(i.id)) AS v FROM dbo.item AS i WHERE i.id = z.id HAVING MAX(dbo.marked(i.id)) IS NOT NULL) AS x",
            "SELECT x.v FROM dbo.item AS z CROSS APPLY (SELECT MAX(dbo.marked(i.id)) AS v FROM (VALUES (z.id)) AS i (id) HAVING MAX(dbo.marked(i.id)) IS NOT NULL) AS x",
            "SELECT x.v FROM dbo.item AS z CROSS APPLY (SELECT MAX(dbo.marked(i.id)) AS v FROM (SELECT z.id AS id) AS i HAVING MAX(dbo.marked(i.id)) IS NOT NULL) AS x",
            "SELECT x.v FROM dbo.item AS z CROSS APPLY (SELECT MAX(dbo.marked(i.id)) AS v FROM (SELECT MAX(j.id) AS id FROM dbo.item AS j WHERE j.id <= z.id) AS i HAVING MAX(dbo.marked(i.id)) IS NOT NULL) AS x",
            "SELECT MAX(dbo.unmarked(i.id)) AS v FROM dbo.item AS i GROUP BY i.id HAVING MAX(dbo.unmarked(i.id)) IS NOT NULL",
            "SELECT MAX(CASE WHEN ABS(CHECKSUM(NEWID())) % 2 = 0 THEN 1 END) AS v FROM dbo.item AS i GROUP BY i.id HAVING MAX(CASE WHEN ABS(CHECKSUM(NEWID())) % 2 = 0 THEN 1 END) IS NOT NULL",
            "SELECT ISNULL(MAX(dbo.marked(i.id)), 0) AS v FROM dbo.item AS i GROUP BY i.id",
            "SELECT COUNT(dbo.marked(i.id)) AS v FROM dbo.item AS i GROUP BY i.id HAVING COUNT(dbo.marked(i.id)) > 0",
            "SELECT LEN(CAST(JSON_ARRAYAGG(dbo.marked(i.id)) AS nvarchar(max))) AS v FROM dbo.item AS i GROUP BY i.id",
            "SELECT LEN(CAST(JSON_OBJECTAGG(CAST(i.id AS varchar(9)) : dbo.marked(i.id)) AS nvarchar(max))) AS v FROM dbo.item AS i GROUP BY i.id",
        })
        {
            if (server.HasAllIn(query))
                Assert.Equal((query, "nulls: 0"), (query, await AnyNull(clr, query)));
        }

        Assert.Equal("nulls: 1", await AnyNull(clr, "SELECT NULLIF(COUNT(dbo.marked(i.id)), 0) AS v FROM dbo.item AS i GROUP BY i.id HAVING COUNT(dbo.marked(i.id)) > 0"));
    }

    /// <summary>So the server copies no call of a function in <c>sys</c>: it has CLR functions of its own there, none marked deterministic, and lets nobody make another.</summary>
    [Fact]
    public async Task The_servers_own_clr_functions_are_not_marked_deterministic()
    {
        await using var clr = await Database();

        Assert.Equal("functions,marked: 1,0", (await clr.CallAsync("SELECT IIF(COUNT(*) > 0, 1, 0) AS functions, COUNT(NULLIF(OBJECTPROPERTYEX(o.object_id, 'IsDeterministic'), 0)) AS marked FROM sys.all_objects AS o WHERE o.schema_id = SCHEMA_ID(N'sys') AND o.type = 'FS';")).ToString());
        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => clr.ExecuteAsync("CREATE FUNCTION sys.marked(@a int) RETURNS int AS EXTERNAL NAME Shelf.Shelf.Marked;"));
    }

    // ---- filters the server has of its own ------------------------------------------------------------------------------

    /// <summary>The query with <c>dbo.marked</c> gives a NULL, and with <c>dbo.unmarked</c>, which is run once, none.</summary>
    private static async Task NullOnlyWhereMarked(ClrDatabase clr, string query)
    {
        Assert.True(await AnyNull(clr, query) == "nulls: 1", $"No NULL from {query}");
        await NoNull(clr, query.Replace("marked", "unmarked", StringComparison.Ordinal));
    }

    private static async Task NoNull(ClrDatabase clr, string query) =>
        Assert.True(await AnyNull(clr, query) == "nulls: 0", $"A NULL from {query}");

    [Fact]
    public async Task The_value_of_an_unpivot_can_be_null_over_a_marked_clr_function()
    {
        // UNPIVOT leaves out a NULL as a filter does, and the call is copied into what it gives. One listed column is enough.
        const string input = "(SELECT i.id, dbo.marked(i.id) AS a, i.id AS b FROM dbo.item AS i) AS s";
        await using var clr = await Database();

        foreach (var query in new[]
        {
            $"SELECT u.v FROM {input} UNPIVOT (v FOR c IN (a, b)) AS u",
            $"SELECT u.v FROM {input} UNPIVOT (v FOR c IN (a)) AS u",
            $"SELECT u.v FROM {input} UNPIVOT (v FOR c IN (a)) AS u WHERE u.v IS NOT NULL",
            $"SELECT COALESCE(u.v, 0) AS v FROM {input} UNPIVOT (v FOR c IN (a)) AS u",
            $"SELECT MAX(u.v) AS v FROM {input} UNPIVOT (v FOR c IN (a)) AS u GROUP BY u.id",
            $"SELECT w.v FROM (SELECT u.id, u.r FROM {input} UNPIVOT (r FOR c IN (a)) AS u) AS t UNPIVOT (v FOR c IN (r)) AS w",
            "SELECT u.r AS v FROM dbo.v_marked AS s UNPIVOT (r FOR c IN (v)) AS u",
        })
        {
            await NullOnlyWhereMarked(clr, query);
        }
    }

    [Fact]
    public async Task The_other_values_of_an_unpivot_were_not_null()
    {
        // The kept columns and the name are read from no call. haruspex marks the value over an ISNULL inside all the same, and an
        // ISNULL of the value, as it does elsewhere.
        const string input = "(SELECT i.id, dbo.marked(i.id) AS a FROM dbo.item AS i) AS s";
        await using var clr = await Database();

        foreach (var query in new[]
        {
            $"SELECT u.id AS v FROM {input} UNPIVOT (v FOR c IN (a)) AS u",
            $"SELECT LEN(u.c) AS v FROM {input} UNPIVOT (v FOR c IN (a)) AS u",
            $"SELECT ISNULL(u.v, 0) AS v FROM {input} UNPIVOT (v FOR c IN (a)) AS u",
            "SELECT u.v FROM (SELECT ISNULL(dbo.marked(i.id), 0) AS a FROM dbo.item AS i) AS s UNPIVOT (v FOR c IN (a)) AS u",
            "SELECT u.v FROM (SELECT GREATEST(dbo.marked(i.id), 0) AS a FROM dbo.item AS i) AS s UNPIVOT (v FOR c IN (a)) AS u",
            "SELECT i.id, dbo.marked(i.id) AS a INTO #kept FROM dbo.item AS i; SELECT u.v FROM #kept AS k UNPIVOT (v FOR c IN (a)) AS u",
        })
        {
            await NoNull(clr, query);
        }
    }

    [Fact]
    public async Task A_filter_proves_nothing_of_a_marked_clr_functions_value_a_set_operation_or_a_values_list_converts()
    {
        // The call is copied into the conversion to the column's type, so it is computed again as it is where every row is of one type.
        const string big = "SELECT i.id, CAST(1 AS bigint) AS v FROM dbo.item AS i";
        const string text = "SELECT i.id, CAST(dbo.marked(i.id) AS varchar(9)) AS v FROM dbo.item AS i";
        await using var clr = await Database();

        foreach (var query in new[]
        {
            $"SELECT x.v FROM ({Call} UNION ALL {big}) AS x WHERE x.v IS NOT NULL",
            $"SELECT COALESCE(x.v, 0) AS v FROM ({Call} UNION ALL {big}) AS x",
            $"SELECT CASE WHEN x.v IS NOT NULL THEN x.v ELSE 0 END AS v FROM ({Call} UNION ALL {big}) AS x",
            $"SELECT x.v FROM (({text} EXCEPT SELECT i.id, 5 FROM dbo.item AS i) INTERSECT {One}) AS x",
        })
        {
            await NullOnlyWhereMarked(clr, query);
        }

        // A list of several rows is computed again whether the function is marked deterministic or not.
        foreach (var function in new[] { "marked", "unmarked" })
        {
            var list = $"SELECT a.v FROM dbo.item AS i CROSS APPLY (VALUES (dbo.{function}(i.id)), (CAST(1 AS bigint))) AS a(v) WHERE a.v IS NOT NULL";
            Assert.True(await AnyNull(clr, list) == "nulls: 1", $"No NULL from {list}");
        }
    }

    private const string Call = "SELECT i.id, dbo.marked(i.id) AS v FROM dbo.item AS i";
    private const string One = "SELECT i.id, 1 AS v FROM dbo.item AS i";
    private const string Stored = "SELECT i.id, NULLIF(1, i.id) AS v FROM dbo.item AS i";

    [Theory]
    [InlineData($"SELECT x.v FROM ({Call} INTERSECT {One}) AS x")]
    [InlineData($"SELECT x.v FROM ({Call} INTERSECT {One}) AS x OPTION (LOOP JOIN)")]
    [InlineData($"SELECT x.v FROM ({Call} INTERSECT {One}) AS x OPTION (HASH JOIN)")]
    [InlineData($"SELECT x.v FROM ({Call} INTERSECT {One}) AS x OPTION (MERGE JOIN)")]
    [InlineData($"SELECT x.v FROM ({Call} INTERSECT {One}) AS x WHERE x.v IS NOT NULL")]
    [InlineData($"SELECT x.v FROM ({Call} INTERSECT {One} UNION ALL {One}) AS x")]
    [InlineData($"SELECT x.v FROM ({One} UNION ALL {Call} INTERSECT {One}) AS x")]
    [InlineData($"SELECT x.v FROM (({Call} UNION ALL SELECT i.id, i.id / 2 FROM dbo.item AS i) INTERSECT {One}) AS x")]
    [InlineData($"WITH x AS ({Call} INTERSECT {One}) SELECT x.v FROM x")]
    [InlineData("SELECT a.v FROM dbo.item AS i CROSS APPLY (SELECT dbo.marked(i.id) AS v INTERSECT SELECT 1) AS a")]
    public async Task An_intersects_value_can_be_null_where_a_marked_clr_function_computes_the_left_one(string query)
    {
        // The left value is compared with one never NULL, and copied into what comes out.
        await using var clr = await Database();

        await NullOnlyWhereMarked(clr, query);
    }

    [Fact]
    public async Task An_except_beside_a_null_and_an_intersect_in_a_view_or_a_function_let_a_null_through()
    {
        // EXCEPT with a NULL on the right leaves out the left's as a filter does, though haruspex never took it for a proof.
        await using var clr = await Database();
        foreach (var marked in new[] { "marked", "unmarked" })
        {
            var query = $"{Call.Replace("marked", marked, StringComparison.Ordinal)} INTERSECT {One}";
            await clr.ExecuteAsync($"CREATE VIEW dbo.both_{marked} AS {query};");
            await clr.ExecuteAsync($"CREATE FUNCTION dbo.both_of_{marked}() RETURNS TABLE AS RETURN {query};");
        }

        await NullOnlyWhereMarked(clr, $"SELECT x.v FROM ({Call} EXCEPT SELECT i.id, CAST(NULL AS int) FROM dbo.item AS i) AS x");
        await NullOnlyWhereMarked(clr, "SELECT x.v FROM dbo.both_marked AS x");
        await NullOnlyWhereMarked(clr, "SELECT x.v FROM dbo.both_of_marked() AS x");
    }

    [Fact]
    public async Task An_intersects_other_values_were_not_null()
    {
        // The left value comes out, so a call on the right is only compared. The last two haruspex marks all the same.
        await using var clr = await Database();

        foreach (var query in new[]
        {
            $"SELECT x.v FROM ({One} INTERSECT {Call}) AS x",
            $"SELECT x.v FROM ({Stored} INTERSECT {Call} INTERSECT {One}) AS x",
            $"SELECT x.v FROM (SELECT i.id, GREATEST(dbo.marked(i.id), 0) AS v FROM dbo.item AS i INTERSECT {One}) AS x",
            $"SELECT i.id, dbo.marked(i.id) AS v INTO #kept FROM dbo.item AS i; SELECT x.v FROM (SELECT k.id, k.v FROM #kept AS k INTERSECT {One}) AS x",
            $"SELECT ISNULL(x.v, 0) AS v FROM ({Call} INTERSECT {One}) AS x",
            "SELECT dbo.marked(i.id) AS v FROM dbo.item AS i INTERSECT SELECT i.id FROM dbo.item AS i",
        })
        {
            await NoNull(clr, query);
        }
    }

    [Fact]
    public async Task A_test_proves_nothing_of_an_inline_functions_parameter_given_a_marked_clr_functions_value()
    {
        // The argument is put in the parameter's place, so the call is copied into the test and into what the function gives. One
        // written as the argument is copied whether it is marked deterministic or not; one a column holds, only where it is.
        // A parameter given a stored column, a variable or a constant holds one value.
        await using var clr = await Database();
        await clr.ExecuteAsync("CREATE FUNCTION dbo.given(@w int) RETURNS TABLE AS RETURN SELECT @w AS v WHERE @w IS NOT NULL;");
        await clr.ExecuteAsync("CREATE FUNCTION dbo.given_on(@w int) RETURNS TABLE AS RETURN SELECT t.v FROM dbo.given(@w) AS t;");
        string[] bodies =
        [
            "SELECT @v AS v WHERE @v IS NOT NULL",
            "SELECT @v AS v WHERE @v = 1",
            "SELECT CASE WHEN @v IS NOT NULL THEN @v ELSE 0 END AS v",
            "SELECT IIF(@v IS NULL, 0, @v) AS v",
            "SELECT MAX(@v) AS v FROM dbo.item AS k WHERE k.id = 1 AND @v IS NOT NULL GROUP BY k.id",
            "SELECT @v AS v FROM dbo.item AS k WHERE k.id = 1 GROUP BY k.id HAVING @v IS NOT NULL",
            "SELECT @v AS v WHERE @v IS NOT NULL UNION ALL SELECT 0",
            "SELECT t.v FROM dbo.given(@v) AS t",
            "SELECT t.v FROM dbo.given_on(@v) AS t",
        ];

        for (var i = 0; i < bodies.Length; i++)
        {
            await clr.ExecuteAsync($"CREATE FUNCTION dbo.tested_{i}(@v int) RETURNS TABLE AS RETURN {bodies[i]};");
            foreach (var function in new[] { "marked", "unmarked" })
            {
                var direct = $"SELECT t.v FROM dbo.item AS i CROSS APPLY dbo.tested_{i}(dbo.{function}(i.id)) AS t";
                Assert.True(await AnyNull(clr, direct) == "nulls: 1", $"No NULL from {direct}");
            }

            await NullOnlyWhereMarked(clr, $"SELECT t.v FROM dbo.v_marked AS x CROSS APPLY dbo.tested_{i}(x.v) AS t");
            foreach (var held in new[]
            {
                $"SELECT i.id, dbo.marked(i.id) AS v INTO #kept FROM dbo.item AS i; SELECT t.v FROM #kept AS k CROSS APPLY dbo.tested_{i}(k.v) AS t",
                $"DECLARE @held int = dbo.marked(1); SELECT t.v FROM dbo.item AS i CROSS APPLY dbo.tested_{i}(@held) AS t",
                $"SELECT t.v FROM dbo.item AS i CROSS APPLY dbo.tested_{i}(1) AS t",
            })
            {
                await NoNull(clr, held);
            }
        }
    }
}
