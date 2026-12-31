using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// The level a query runs at, which its <c>USE HINT</c> may set apart from the database's: what follows it, and which other hints
/// change what folds.
/// </summary>
public partial class FoldingObservationTests
{
    // cspell:disable (the server's names for its hints)
    private const string NotNull = "JSON_OBJECT('j': CASE WHEN t.i IS NOT NULL THEN JSON_OBJECT('a': t.i) END)";
    private const string Inlined = "ISNULL(IIF(dbo.two(t.i) = 2, NULLIF('a', 'a'), 'crate'), 'order')";
    private static readonly string[] HintSchema =
    [
        "CREATE TABLE dbo.t (i int NOT NULL); INSERT dbo.t VALUES (2);",
        "CREATE FUNCTION dbo.two(@x int) RETURNS int AS BEGIN RETURN 2; END",
        $"CREATE VIEW dbo.w AS SELECT {NotNull} AS j, {Inlined} AS v FROM dbo.t AS t",
        $"CREATE FUNCTION dbo.g() RETURNS TABLE AS RETURN SELECT {NotNull} AS j, {Inlined} AS v FROM dbo.t AS t",
    ];

    private static readonly int[] TraceFlags = [2312, 4136, 4137, 4138, 4139, 4199, 9471, 9472, 9476, 9481];

    private static string LevelHint(int level) => $"USE HINT('QUERY_OPTIMIZER_COMPATIBILITY_LEVEL_{level.ToString(CultureInfo.InvariantCulture)}')";

    /// <summary>What a query gives: <c>json</c> or <c>text</c> for a value nested under <c>j</c>, its text otherwise, or its error's number.</summary>
    private static async Task<string> Given(DbConnection connection, string query)
    {
        try
        {
            await using var command = Command(connection, "EXEC sp_executesql @q;", query);
            var answer = Convert.ToString(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken), CultureInfo.InvariantCulture)!;
            return !answer.StartsWith("{\"j\":", StringComparison.Ordinal) ? answer : answer.StartsWith("{\"j\":\"", StringComparison.Ordinal) ? "text" : "json";
        }
        catch (SqlException error)
        {
            return $"error {error.Number.ToString(CultureInfo.InvariantCulture)}";
        }
    }

    [Fact]
    public async Task Is_not_null_folds_by_the_level_a_hint_sets_even_in_a_view_and_a_function_is_inlined_by_it_only_in_the_query_itself()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        foreach (var batch in HintSchema)
            await scratch.ExecuteAsync(batch, token);
        foreach (var level in server.Levels(Levels))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level.ToString(CultureInfo.InvariantCulture)};", token);
            await using var connection = await scratch.OpenAsync(token);
            foreach (var hinted in server.Levels(Levels))
            {
                async Task<string> All(string column, string expression) => string.Join(" ",
                    await Given(connection, $"SELECT {expression} FROM dbo.t AS t OPTION (RECOMPILE, {LevelHint(hinted)})"),
                    await Given(connection, $"SELECT {column} FROM dbo.w OPTION (RECOMPILE, {LevelHint(hinted)})"),
                    await Given(connection, $"SELECT {column} FROM dbo.g() OPTION (RECOMPILE, {LevelHint(hinted)})"));
                var nests = hinted < 160 ? "json" : "text";
                var inside = level < 150 ? "order" : "o";
                Assert.Equal($"{level} {hinted}: {nests} {nests} {nests}", $"{level} {hinted}: {await All("j", NotNull)}");
                Assert.Equal($"{level} {hinted}: {(hinted < 150 ? "order" : "o")} {inside} {inside}", $"{level} {hinted}: {await All("v", Inlined)}");
            }
        }
    }

    [Fact]
    public async Task Only_the_level_hints_and_the_one_against_inlining_change_what_folds()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        foreach (var batch in HintSchema)
            await scratch.ExecuteAsync(batch, token);
        var hints = new List<string>();
        await using (var connection = await scratch.OpenAsync(token))
        {
            await using var names = Command(connection, "EXEC sp_executesql @q;", "SELECT name FROM sys.dm_exec_valid_use_hints");
            await using var reader = await names.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
                hints.Add($"USE HINT('{reader.GetString(0)}')");
        }

        hints.AddRange(TraceFlags.Select(f => $"QUERYTRACEON {f.ToString(CultureInfo.InvariantCulture)}"));
        var changed = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var level in server.Levels(140, 150, 170))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level.ToString(CultureInfo.InvariantCulture)};", token);
            await using var connection = await scratch.OpenAsync(token);
            async Task<string> Both(string more) =>
                $"{await Given(connection, $"SELECT {NotNull} FROM dbo.t AS t OPTION (RECOMPILE{more})")} {await Given(connection, $"SELECT {Inlined} FROM dbo.t AS t OPTION (RECOMPILE{more})")}";
            var plain = await Both("");
            foreach (var hint in hints)
            {
                if (await Both($", {hint}") is var given && given != plain)
                    changed.Add(given.Contains("error", StringComparison.Ordinal) ? $"{hint} {given}" : hint);
            }
        }

        // One stops every query it is given to, and one isn't for this kind of server. SQL Server 2022 has neither, and takes the hint for level 170, which it lacks.
        string[] refused = server.Version == ServerVersion.V2022 ? [] : ["USE HINT('ABORT_QUERY_EXECUTION') error 8778 error 8778", "USE HINT('DISABLE_RESULT_SET_CACHE') error 10715 error 10715"];
        Assert.Equal(
            [
                .. refused, "USE HINT('DISABLE_TSQL_SCALAR_UDF_INLINING')",
                .. EveryLevel.Select(LevelHint),
            ],
            changed);
    }

    /// <summary>
    /// The id Query Store gives <paramref name="query"/>, once it has recorded it. It may not have after the query's first run (seen once in a full run,
    /// whose hint was then refused for a NULL id), so the query is run again until it has.
    /// </summary>
    private static async Task<long> Recorded(ScratchDatabase scratch, DbConnection connection, string query)
    {
        // The whole text, which is stored without its last semicolon: Query Store records this look too, and a pattern would find the look itself.
        var look = $"""
            SELECT CAST(MAX(q.query_id) AS varchar(20)) FROM sys.query_store_query AS q
            JOIN sys.query_store_query_text AS x ON x.query_text_id = q.query_text_id
            WHERE q.object_id = 0 AND x.query_sql_text = N'{query.TrimEnd(';').Replace("'", "''", StringComparison.Ordinal)}';
            """;
        var token = TestContext.Current.CancellationToken;
        var clock = Stopwatch.StartNew();
        while (true)
        {
            await scratch.ExecuteAsync("EXEC sys.sp_query_store_flush_db;", token);
            if (long.TryParse(await Given(connection, look), CultureInfo.InvariantCulture, out var id))
                return id;
            if (clock.Elapsed > TimeSpan.FromSeconds(30))
            {
                var state = await Given(connection, "SELECT CONCAT('actual_state_desc ', actual_state_desc, ', readonly_reason ', readonly_reason) FROM sys.database_query_store_options;");
                Assert.Fail($"Query Store never recorded the query in {clock.Elapsed.TotalSeconds:F0} s ({state}): {query}");
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), token);
            await Given(connection, query);
        }
    }

    [Theory]
    [InlineData(170, 140, NotNull, "text", "json", "json")]
    [InlineData(140, 170, Inlined, "order", "order", "o")]
    [InlineData(170, 140, Inlined, "o", "o", "order")]
    public async Task A_query_store_hint_and_a_plan_guide_set_a_level_as_a_written_hint_does(int level, int hinted, string expression, string plain, string stored, string guided)
    {
        // Except that a Query Store hint comes too late for inlining, which a plan guide's level decides as a written hint's does: where the
        // function is inlined the IIF folds, and ISNULL cuts its second argument.
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        foreach (var batch in HintSchema)
            await scratch.ExecuteAsync(batch, token);
        await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level.ToString(CultureInfo.InvariantCulture)};", token);
        var query = $"SELECT {expression} AS stored FROM dbo.t AS t;";
        var hints = $"N'OPTION (RECOMPILE, {LevelHint(hinted).Replace("'", "''", StringComparison.Ordinal)})'";
        await scratch.ExecuteAsync($"CREATE PROCEDURE dbo.guided AS {query}", token);
        await scratch.ExecuteAsync("ALTER DATABASE CURRENT SET QUERY_STORE = ON (OPERATION_MODE = READ_WRITE, QUERY_CAPTURE_MODE = ALL);", token);
        await using var connection = await scratch.OpenAsync(token);
        Assert.Equal($"{plain} {plain}", $"{await Given(connection, query)} {await Given(connection, "EXEC dbo.guided;")}");

        await scratch.ExecuteAsync($"EXEC sp_create_plan_guide @name = N'guide', @stmt = N'{query.Replace("'", "''", StringComparison.Ordinal)}', @type = N'OBJECT', @module_or_batch = N'dbo.guided', @params = NULL, @hints = {hints};", token);
        var id = await Recorded(scratch, connection, query);
        await scratch.ExecuteAsync($"EXEC sys.sp_query_store_set_hints @query_id = {id.ToString(CultureInfo.InvariantCulture)}, @query_hints = {hints};", token);
        Assert.Equal($"{stored} {guided}", $"{await Given(connection, query)} {await Given(connection, "EXEC dbo.guided;")}");

        // The server took the stored hint, once and without a failure.
        Assert.Equal("1 0", await Given(connection, "SELECT CONCAT(COUNT(*), ' ', SUM(last_query_hint_failure_reason)) FROM sys.query_store_query_hints;"));

        // The query the README gives lists both.
        const string Listed = "SELECT hints FROM sys.plan_guides WHERE hints LIKE '%COMPATIBILITY_LEVEL%' UNION ALL SELECT query_hint_text FROM sys.query_store_query_hints WHERE query_hint_text LIKE '%COMPATIBILITY_LEVEL%'";
        Assert.Equal("2", await Given(connection, $"SELECT CAST(COUNT(*) AS varchar(5)) FROM ({Listed}) AS listed;"));
    }

    [Fact]
    public async Task A_level_hint_reaches_a_view_named_with_a_space_after_it_or_without_its_accent()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AI");
        await scratch.ExecuteAsync("CREATE TABLE dbo.t (i int NOT NULL); INSERT dbo.t VALUES (2);", token);
        await scratch.ExecuteAsync($"CREATE VIEW dbo.[caf\u00e9] AS SELECT {NotNull} AS j FROM dbo.t AS t", token);
        await using var connection = await scratch.OpenAsync(token);
        foreach (var name in new[] { "[caf\u00e9]", "[caf\u00e9 ]", "cafe" })
        {
            Assert.Equal("text", await Given(connection, $"SELECT j FROM dbo.{name} OPTION (RECOMPILE)"));
            Assert.Equal("json", await Given(connection, $"SELECT j FROM dbo.{name} OPTION (RECOMPILE, {LevelHint(140)})"));
        }
    }

    // cspell:enable
}
