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
        // COALESCE(v, -1) is CASE WHEN v IS NOT NULL THEN v ELSE -1 END, so v is copied twice; ISNULL reads it once.
        await using var clr = await Database();

        Assert.Equal("nulls: 1", await AnyNull(clr, "SELECT COALESCE(x.v, -1) AS v FROM (SELECT dbo.marked(i.id) AS v FROM dbo.item AS i) AS x"));
        Assert.Equal("nulls: 1", await AnyNull(clr, "SELECT COALESCE(x.v, -1) AS v FROM dbo.v_marked AS x"));
        Assert.Equal("nulls: 0", await AnyNull(clr, "SELECT ISNULL(x.v, -1) AS v FROM (SELECT dbo.marked(i.id) AS v FROM dbo.item AS i) AS x"));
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

    /// <summary>A view, inline function or table of another database read with no function between is no different.</summary>
    [Fact]
    public async Task A_clr_functions_value_read_from_another_database_is_computed_again()
    {
        await using var clr = await Database();
        await using var far = await ClrDatabase.CreateAsync(server);
        await far.ExecuteAsync("CREATE FUNCTION dbo.marked(@a int) RETURNS int AS EXTERNAL NAME Shelf.Shelf.Marked;");
        await far.ExecuteAsync("CREATE TABLE dbo.t (id int NOT NULL PRIMARY KEY, g AS dbo.marked(id)); INSERT dbo.t (id) SELECT value FROM GENERATE_SERIES(1, 2000);");
        await far.ExecuteAsync("CREATE VIEW dbo.v AS SELECT t.id, dbo.marked(t.id) AS g FROM dbo.t AS t;");
        await far.ExecuteAsync("CREATE FUNCTION dbo.i(@a int) RETURNS TABLE AS RETURN SELECT dbo.marked(@a) AS g;");

        foreach (var from in new[] { $"[{far.Name}].dbo.v AS r", $"[{far.Name}].dbo.t AS r", $"dbo.item AS i CROSS APPLY [{far.Name}].dbo.i(i.id) AS r" })
            Assert.Equal((from, "nulls: 1"), (from, await AnyNull(clr, $"SELECT x.v FROM (SELECT CASE WHEN r.g = 1 THEN 1 END AS v FROM {from}) AS x WHERE x.v IS NOT NULL")));
    }

    /// <summary>So the server copies no call of a function in <c>sys</c>: it has CLR functions of its own there, none marked deterministic, and lets nobody make another.</summary>
    [Fact]
    public async Task The_servers_own_clr_functions_are_not_marked_deterministic()
    {
        await using var clr = await Database();

        Assert.Equal("functions,marked: 1,0", (await clr.CallAsync("SELECT IIF(COUNT(*) > 0, 1, 0) AS functions, COUNT(NULLIF(OBJECTPROPERTYEX(o.object_id, 'IsDeterministic'), 0)) AS marked FROM sys.all_objects AS o WHERE o.schema_id = SCHEMA_ID(N'sys') AND o.type = 'FS';")).ToString());
        await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => clr.ExecuteAsync("CREATE FUNCTION sys.marked(@a int) RETURNS int AS EXTERNAL NAME Shelf.Shelf.Marked;"));
    }
}
