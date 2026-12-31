using System.Globalization;
using System.Text.RegularExpressions;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Where a module holds an expression SQL Server refuses for its type, the server refuses to create it whatever kind it is, and haruspex
/// warns of it with the server's first error (docs/decisions/0235). <see cref="CastGridTests"/> holds each pair of types.
/// </summary>
public partial class RefusedExpressionObservationTests(SqlServerFixture server)
{
    private const string Collation = "Latin1_General_100_CI_AS";

    private const string Schema = """
        CREATE TABLE dbo.g (id int NOT NULL PRIMARY KEY, i int NULL, d date NULL, dt datetime NULL, bt bit NULL, f float NULL, x xml NULL, v varchar(10) NULL, vm varchar(max) NULL, tx text NULL, sv sql_variant NULL);
        GO
        CREATE TABLE dbo.w (a int NULL, b date NULL, c xml NULL);
        GO
        """;

    /// <summary>Queries of one column, z, that every kind of module can hold.</summary>
    private static readonly string[] Queries =
    [
        // A conversion the server doesn't make, and beside each a neighbour it makes.
        "SELECT CAST(1 AS date) AS z FROM dbo.g", "SELECT CAST(g.i AS date) AS z FROM dbo.g AS g", "SELECT TRY_CAST(g.i AS date) AS z FROM dbo.g AS g", "SELECT CONVERT(xml, g.d) AS z FROM dbo.g AS g",
        "SELECT CONVERT(int, g.d, 112) AS z FROM dbo.g AS g", "SELECT CAST(g.vm AS sql_variant) AS z FROM dbo.g AS g", "SELECT CAST(g.i AS datetime) AS z FROM dbo.g AS g", "SELECT TRY_CAST('zz' AS date) AS z FROM dbo.g",
        "SELECT CAST(NULL AS date) AS z FROM dbo.g", "SELECT CAST(g.d AS datetime) AS z FROM dbo.g AS g", "SELECT CAST(CAST(g.vm AS varchar(8000)) AS sql_variant) AS z FROM dbo.g AS g", "SELECT CAST(REPLICATE(g.vm, 2) AS date) AS z FROM dbo.g AS g",

        // Where nothing reaches it or reads it.
        "SELECT 5 AS z FROM dbo.g AS g WHERE 1 = 0 AND CAST(g.i AS date) IS NULL", "SELECT CASE WHEN 1 = 0 THEN CAST(CAST(1 AS date) AS varchar(10)) ELSE 'a' END AS z FROM dbo.g", "SELECT 5 AS z WHERE EXISTS (SELECT CAST(1 AS date) FROM dbo.g)",
        "SELECT 5 AS z FROM (SELECT CAST(g.i AS date) AS e FROM dbo.g AS g) AS q", "WITH c AS (SELECT CAST(g.i AS date) AS e FROM dbo.g AS g) SELECT 5 AS z FROM c",

        // An inner expression before the one around it, the left before the right, and the clauses in their order.
        "SELECT CAST(CAST(g.i AS date) AS int) AS z FROM dbo.g AS g", "SELECT CAST(g.f % 2 AS date) AS z FROM dbo.g AS g", "SELECT CAST(g.i AS date) + 1 AS z FROM dbo.g AS g", "SELECT g.f % 2 + DATEPART(year, CAST(g.i AS date)) AS z FROM dbo.g AS g",
        "SELECT DATEPART(year, CAST(g.i AS date)) + g.f % 2 AS z FROM dbo.g AS g", "SELECT CAST(g.i AS date) AS z FROM dbo.g AS g WHERE g.f % 2 = 1", "SELECT g.f % 2 AS z FROM dbo.g AS g WHERE CAST(1 AS date) IS NULL",
        "SELECT g.f % 2 AS z FROM dbo.g AS g JOIN dbo.g AS h ON CAST(h.i AS date) = g.d", "SELECT CAST(g.i AS date) AS z FROM dbo.g AS g UNION ALL SELECT g.f % 2 FROM dbo.g AS g", "SELECT g.f % 2 AS z FROM dbo.g AS g UNION ALL SELECT CAST(g.i AS date) FROM dbo.g AS g",
        "SELECT ISNULL(1, CAST(1 AS date)) AS z FROM dbo.g", "SELECT ISNULL(g.i, g.d) AS z FROM dbo.g AS g WHERE CAST(1 AS date) IS NULL",

        // An argument of a type the function doesn't take, and beside each a neighbour it takes.
        "SELECT SUM(g.d) AS z FROM dbo.g AS g", "SELECT SUM(g.i) AS z FROM dbo.g AS g", "SELECT SUM(g.bt) AS z FROM dbo.g AS g", "SELECT MAX(g.bt) AS z FROM dbo.g AS g", "SELECT COUNT(g.x) AS z FROM dbo.g AS g", "SELECT COUNT(DISTINCT g.x) AS z FROM dbo.g AS g",
        "SELECT COUNT(*) AS z FROM dbo.g AS g", "SELECT ABS(g.d) AS z FROM dbo.g AS g", "SELECT ABS(g.dt) AS z FROM dbo.g AS g", "SELECT ABS(g.v) AS z FROM dbo.g AS g", "SELECT ABS(g.dt + 1) AS z FROM dbo.g AS g", "SELECT LEN(g.x) AS z FROM dbo.g AS g", "SELECT LEN(g.sv) AS z FROM dbo.g AS g",
        "SELECT REPLACE(g.tx, 'a', 'b') AS z FROM dbo.g AS g", "SELECT DATEPART(year, g.i) AS z FROM dbo.g AS g", "SELECT DATEFROMPARTS(1, g.d, 1) AS z FROM dbo.g AS g", "SELECT ISJSON(g.vm, VALUE) AS z FROM dbo.g AS g", "SELECT MAX(g.x) OVER (PARTITION BY g.i) AS z FROM dbo.g AS g",
        "SELECT STRING_AGG(g.x, ',') AS z FROM dbo.g AS g", "SELECT CONVERT(varchar(20), g.dt, g.f) AS z FROM dbo.g AS g", "SELECT CONVERT(varchar(20), g.dt, g.i) AS z FROM dbo.g AS g", "SELECT 5 AS z FROM dbo.g AS g GROUP BY g.i HAVING SUM(g.d) IS NULL", "SELECT 5 AS z FROM dbo.g AS g WHERE 1 = 0 AND ABS(g.d) = 1",

        // The kind an argument can't be before one that can't be converted, an argument's own refusal before both, and what the window holds before them.
        "SELECT REPLICATE(g.x, g.d) AS z FROM dbo.g AS g", "SELECT DATEADD(day, g.d, g.x) AS z FROM dbo.g AS g", "SELECT REPLACE(g.v, g.x, ABS(g.d)) AS z FROM dbo.g AS g", "SELECT DATEFROMPARTS(g.dt, g.d, 1) AS z FROM dbo.g AS g", "SELECT SUM(ABS(g.d)) AS z FROM dbo.g AS g",
        "SELECT ABS(SUM(g.d)) AS z FROM dbo.g AS g", "SELECT SUM(g.dt) OVER (PARTITION BY ABS(g.d)) AS z FROM dbo.g AS g", "SELECT SUM(ABS(g.d)) OVER (PARTITION BY LEN(g.x)) AS z FROM dbo.g AS g",
        "SELECT SUM(CAST(g.i AS date)) OVER (ORDER BY LEN(g.x)) AS z FROM dbo.g AS g", "SELECT SUM(ABS(g.d)) OVER (PARTITION BY LEN(g.x) ORDER BY g.f % 2) AS z FROM dbo.g AS g", "SELECT ABS(g.d) + SUM(g.i) OVER (PARTITION BY LEN(g.x)) AS z FROM dbo.g AS g",
        "SELECT SUM(g.i) OVER (PARTITION BY LEN(g.x)) + ABS(g.d) AS z FROM dbo.g AS g", "SELECT PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY ABS(g.d)) OVER (PARTITION BY LEN(g.x)) AS z FROM dbo.g AS g", "SELECT STRING_AGG(ABS(g.d), ',') WITHIN GROUP (ORDER BY LEN(g.x)) AS z FROM dbo.g AS g",

        // A conversion before its style, and CHOOSE's index before its values.
        "SELECT CONVERT(date, g.i, 'a') AS z FROM dbo.g AS g", "SELECT CONVERT(date, g.i, ABS(g.d)) AS z FROM dbo.g AS g", "SELECT CHOOSE(g.dt, g.i, g.d) AS z FROM dbo.g AS g", "SELECT CHOOSE(1, g.i, g.d) AS z FROM dbo.g AS g", "SELECT CHOOSE(g.d, 1, CAST(1 AS date)) AS z FROM dbo.g AS g",

        // Over a name that isn't there.
        "SELECT ABS(g.d) AS z FROM dbo.g AS g JOIN dbo.nowhere AS n ON 1 = 1", "SELECT CAST(1 AS date) AS z FROM dbo.nowhere", "SELECT CAST(n.i AS date) AS z FROM dbo.nowhere AS n",
    ];

    /// <summary>Statements of a procedure and a trigger.</summary>
    private static readonly string[] Statements =
    [
        "DECLARE @n int = CAST(1 AS date)", "DECLARE @n int; SET @n = CAST(1 AS date)", "IF CAST(1 AS date) IS NULL PRINT 1", "WHILE CAST(1 AS date) IS NULL BREAK", "PRINT CAST(1 AS date)", "RETURN; SELECT CAST(1 AS date) AS z",
        "BEGIN TRY SELECT CAST(1 AS date) AS z; END TRY BEGIN CATCH SELECT 1 AS z; END CATCH", "INSERT dbo.w (a) SELECT CAST(g.i AS date) FROM dbo.g AS g", "INSERT dbo.w (a, b) VALUES (CAST(1 AS date), 1)", "UPDATE dbo.w SET a = b, b = CAST(1 AS date)", "DELETE dbo.w WHERE CAST(a AS date) = b",
        "DECLARE @t TABLE (i int, y AS (CAST(i AS date))); SELECT 5 AS z", "DECLARE @t TABLE (i int CHECK (CAST(i AS date) IS NULL)); SELECT 5 AS z", "DECLARE @t TABLE (i date DEFAULT CAST(1 AS date)); SELECT 5 AS z", "DECLARE c CURSOR FOR SELECT CAST(1 AS date) AS z",
        "SELECT CAST(1 AS date) AS y; SELECT CAST(1 AS float) % 2 AS z", "SELECT CAST(1 AS float) % 2 AS z; SELECT CAST(1 AS date) AS y", "SELECT 5 AS z FROM dbo.nowhere; SELECT CAST(1 AS date) AS y",

        "DECLARE @n int = ABS(CAST('2020-01-01' AS date))", "IF ABS(CAST('2020-01-01' AS date)) = 1 PRINT 1", "UPDATE dbo.w SET a = ABS(b)", "UPDATE dbo.w SET b = 1, a = ABS(b)", "INSERT dbo.w (a) SELECT SUM(g.d) FROM dbo.g AS g", "DECLARE @t TABLE (i date, y AS (ABS(i))); SELECT 5 AS z",

        // The server leaves these until they run.
        "EXEC (N'SELECT CAST(1 AS date) AS z')", "CREATE TABLE #t (i int, y AS (CAST(i AS date))); SELECT 5 AS z", "CREATE TABLE #t (i int); SELECT CAST(t.i AS date) AS z FROM #t AS t",
    ];

    [Theory]
    [InlineData(100)]
    [InlineData(110)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_module_with_a_refused_expression_is_warned_of_with_the_server_s_first_error(int level)
    {
        var token = TestContext.Current.CancellationToken;
        var modules = Modules();
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        foreach (var batch in Batches().Split(Schema).Where(b => !string.IsNullOrWhiteSpace(b)))
            await scratch.ExecuteAsync(batch, token);
        await using var session = await scratch.SessionAsync(token);

        var warned = RefusedModules.Warned(Schema, modules.Select(m => m.Definition), level);
        var differences = new List<string>();
        var refused = 0;
        foreach (var (name, definition) in modules)
        {
            var error = await RefusedModules.FirstError(session, definition, token);
            refused += error is null ? 0 : 1;
            var said = warned.GetValueOrDefault(name);

            // Beside a name that isn't there a refusal isn't sure, and nothing is warned of (decision 0225).
            if (definition.Contains("nowhere", StringComparison.Ordinal))
                error = null;
            if (said != error && !(said == "257 or 260" && error is "257" or "260"))
                differences.Add($"{definition.ReplaceLineEndings(" ")}: haruspex {said ?? "says nothing"}, SQL Server {error ?? "creates it"}");
        }

        Assert.True(differences.Count == 0, $"{differences.Count} of {modules.Count} differ:\n" + string.Join("\n", differences));
        Assert.InRange(refused, 1, modules.Count - 1);
    }

    /// <summary>
    /// COLLATE of anything but a string is the server's error for the module (447), whatever takes the value, so haruspex, which doesn't
    /// look for it, says nothing of what takes it.
    /// </summary>
    [Theory]
    [InlineData("CAST(g.i COLLATE Latin1_General_CI_AS AS date)", "447", null)]
    [InlineData("(g.f COLLATE Latin1_General_CI_AS) % 2", "447", null)]
    [InlineData("ABS(g.d COLLATE Latin1_General_CI_AS)", "447", null)]
    [InlineData("LEN(g.x COLLATE Latin1_General_CI_AS)", "447", null)]
    [InlineData("SUM(g.v COLLATE Latin1_General_CI_AS)", "8117", "8117")]
    [InlineData("LEN(g.tx COLLATE Latin1_General_CI_AS)", "8116", "8116")]
    [InlineData("LEN(g.v COLLATE Latin1_General_CI_AS)", null, null)]
    public async Task A_collation_of_anything_but_a_string_is_refused_before_what_the_value_is_given_to(string expression, string? error, string? warned)
    {
        var token = TestContext.Current.CancellationToken;
        var definition = $"CREATE PROCEDURE dbo.p AS SELECT {expression} AS z FROM dbo.g AS g";
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        foreach (var batch in Batches().Split(Schema).Where(b => !string.IsNullOrWhiteSpace(b)))
            await scratch.ExecuteAsync(batch, token);
        await using var session = await scratch.SessionAsync(token);

        Assert.Equal(error, await RefusedModules.FirstError(session, definition, token));
        Assert.Equal(warned, RefusedModules.Warned(Schema, [definition], 170).GetValueOrDefault("dbo.p"));
    }

    /// <summary>2025 refuses each. 2022 has no type of either name, and creates it (docs/decisions/0297).</summary>
    [Fact]
    public async Task No_type_called_json_or_vector_can_be_created()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync("CREATE SCHEMA sales;", token);
        await using var session = await scratch.SessionAsync(token);
        foreach (var type in new[] { "dbo.json", "sales.json", "dbo.[json]", "dbo.JSON", "dbo.vector", "sales.vector" })
        {
            Assert.Equal((type, server.Has(ServerFeature.JsonType) ? "219" : null), (type, await RefusedModules.FirstError(session, $"CREATE TYPE {type} FROM nvarchar(40);", token)));
            await scratch.ExecuteAsync($"DROP TYPE IF EXISTS {type};", token);
        }
    }

    /// <summary>
    /// A type only in another schema isn't found, nor one written with its schema or in brackets (15036), and one that a column or a parameter uses stays (3732), where one that only a body
    /// uses goes. Without a type made after it, what names the type is refused (2715).
    /// </summary>
    [Fact]
    public async Task Sp_droptype_drops_dbos_type_of_the_whole_name_that_nothing_uses()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        foreach (var batch in new[]
        {
            "CREATE SCHEMA sales;", "CREATE USER obs_clerk WITHOUT LOGIN WITH DEFAULT_SCHEMA = sales;", "ALTER ROLE db_owner ADD MEMBER obs_clerk;",
            "CREATE TYPE sales.code FROM varchar(11);", "CREATE TYPE sales.only FROM varchar(11);", "CREATE TYPE dbo.held FROM varchar(10);", "CREATE TABLE dbo.crates (c dbo.held);",
            "CREATE TYPE dbo.sent FROM varchar(10);", "CREATE PROCEDURE dbo.sends @x dbo.sent AS SELECT @x AS x;",
            "CREATE TYPE dbo.inside FROM varchar(10);", "CREATE PROCEDURE dbo.holds AS DECLARE @x dbo.inside = 'a'; SELECT @x AS x;", "CREATE TYPE dbo.listed AS TABLE (n int);",
            "CREATE TYPE dbo.[sales.code] FROM int;",
        })
        {
            await scratch.ExecuteAsync(batch, token);
        }

        await using var session = await scratch.SessionAsync(token);
        foreach (var (call, error) in new (string, string?)[]
        {
            ("sp_droptype 'code'", null), ("sys.sp_droptype @typename = N'CODE'", null), ("sp_droptype code", null), ("sp_executesql N'EXEC sp_droptype ''code'''", null),
            ("sp_droptype 'dbo.code'", "15036"), ("sp_droptype '[code]'", "15036"), ("sp_droptype 'only'", "15036"), ("sp_droptype NULL", "15036"),
        })
        {
            await scratch.ExecuteAsync("IF TYPE_ID('dbo.code') IS NULL CREATE TYPE dbo.code FROM varchar(10);", token);
            Assert.Equal((call, error), (call, await RefusedModules.FirstError(session, $"EXECUTE AS USER = 'obs_clerk'; EXEC {call}; REVERT;", token)));
        }

        foreach (var (call, error) in new (string, string?)[]
        {
            ("EXEC sp_droptype 'held'", "3732"), ("EXEC sp_droptype 'sent'", "3732"), ("EXEC sp_droptype 'inside'", null), ("EXEC sp_droptype 'listed'", null), ("EXEC sp_droptype 'sales.code'", null),
            ("EXEC sp_droptype 'code'", null), ("CREATE TABLE dbo.gone (c dbo.code)", "2715"), ("EXEC sp_addtype 'code', 'int'", null), ("CREATE TABLE dbo.made (c dbo.code)", null),
        })
        {
            Assert.Equal((call, error), (call, await RefusedModules.FirstError(session, call + ";", token)));
        }

        await using var left = session.Command("SELECT STRING_AGG(SCHEMA_NAME(schema_id) + '.' + name, ', ') WITHIN GROUP (ORDER BY SCHEMA_NAME(schema_id), name) FROM sys.types WHERE is_user_defined = 1;");
        Assert.Equal("dbo.code, dbo.held, dbo.sent, sales.code, sales.only", await left.ExecuteScalarAsync(token));
    }

    /// <summary>So that an unqualified name of one can only mean the system's type, in any case, and a style beside one is refused whatever types a project has.</summary>
    [Theory]
    [InlineData("Latin1_General_100_CI_AS")]
    [InlineData("Latin1_General_100_CS_AS")]
    [InlineData("Latin1_General_100_BIN2")]
    public async Task No_type_of_a_system_type_s_name_can_be_created(string collation)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(collation);
        await scratch.ExecuteAsync("CREATE SCHEMA sales;", token);
        await using var session = await scratch.SessionAsync(token);
        foreach (var type in new[] { "geography", "Geography", "geometry", "GEOMETRY", "hierarchyid", "HierarchyId", "sysname", "SysName" })
        {
            Assert.Equal("219", await RefusedModules.FirstError(session, $"CREATE TYPE dbo.{type} FROM int;", token));
            Assert.Equal("219", await RefusedModules.FirstError(session, $"CREATE TYPE sales.{type} FROM int;", token));

            var definition = $"CREATE PROCEDURE sales.p AS SELECT CONVERT({type}, NULL, CAST(NULL AS date)) AS z;";
            Assert.Equal("8116", await RefusedModules.FirstError(session, definition, token));

            // sysname as what a value is converted to is a known gap.
            Assert.Equal(type.StartsWith("sys", StringComparison.OrdinalIgnoreCase) ? null : "8116", RefusedModules.Warned("CREATE SCHEMA sales;", [definition], 170).GetValueOrDefault("sales.p"));
        }
    }

    [Theory]
    [InlineData("VALUE", "8116")]
    [InlineData("value", "8116")]
    [InlineData("[VALUE]", "8116")]
    [InlineData("ARRAY", "8116")]
    [InlineData("OBJECT", "8116")]
    [InlineData("SCALAR", "8116")]
    // No kind, though a column, and refused for that.
    [InlineData("t.VALUE", "155")]
    [InlineData("n", "155")]
    [InlineData("other", "155")]
    public async Task The_kind_isjson_tests_for_is_a_keyword_whatever_columns_there_are(string kind, string error)
    {
        var token = TestContext.Current.CancellationToken;
        const string Tables = "CREATE TABLE dbo.t (x xml NULL, n int NULL); CREATE TABLE dbo.held (x xml NULL, n int NULL, VALUE int NULL);";
        await using var scratch = await server.ScratchAsync(Collation);
        await scratch.ExecuteAsync(Tables, token);
        await using var session = await scratch.SessionAsync(token);
        foreach (var table in new[] { "t", "held" })
        {
            var definition = $"CREATE PROCEDURE dbo.p AS SELECT ISJSON(t.x, {kind}) AS z FROM dbo.{table} AS t;";

            Assert.Equal(error, await RefusedModules.FirstError(session, definition, token));
            Assert.Equal(error == "8116" ? error : null, RefusedModules.Warned(Tables, [definition], 170).GetValueOrDefault("dbo.p"));
        }
    }

    /// <summary>Each query in a view, two functions, a procedure and a trigger, and each statement in a procedure and a trigger.</summary>
    private static List<(string Name, string Definition)> Modules()
    {
        var modules = new List<(string, string)>();
        void Add(string kind, Func<string, string> definition)
        {
            var name = string.Create(CultureInfo.InvariantCulture, $"dbo.{kind}{modules.Count}");
            modules.Add((name, definition(name)));
        }

        foreach (var query in Queries)
        {
            Add("v", n => $"CREATE VIEW {n} AS {query}");
            Add("i", n => $"CREATE FUNCTION {n}() RETURNS TABLE AS RETURN {query}");
            Add("p", n => $"CREATE PROCEDURE {n} AS {query}");
            Add("t", n => $"CREATE TRIGGER {n} ON dbo.w AFTER UPDATE AS {query}");

            // A WITH can't stand in an EXISTS.
            if (!query.StartsWith("WITH", StringComparison.Ordinal))
            {
                Add("m", n => $"CREATE FUNCTION {n}() RETURNS @r TABLE (z int) AS BEGIN INSERT INTO @r (z) SELECT 1 WHERE EXISTS ({query}); RETURN; END");
                Add("s", n => $"CREATE FUNCTION {n}() RETURNS int AS BEGIN IF EXISTS ({query}) RETURN 1; RETURN 0; END");
            }
        }

        foreach (var statement in Statements)
        {
            Add("p", n => $"CREATE PROCEDURE {n} AS {statement}");
            Add("t", n => $"CREATE TRIGGER {n} ON dbo.w AFTER UPDATE AS {statement}");
        }

        return modules;
    }

    [GeneratedRegex(@"^GO\r?$", RegexOptions.Multiline)]
    private static partial Regex Batches();
}
