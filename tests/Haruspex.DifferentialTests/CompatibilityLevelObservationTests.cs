using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Haruspex.SqlServer.Inference;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// The compatibility levels the server supports, which are the ones the config file's <c>compatibilityLevel</c> takes
/// (docs/decisions/0200-a-folder-s-compatibility-level-is-declared-in-the-config-file.md), and what each level lacks
/// (docs/decisions/0231-a-construct-a-compatibility-level-refuses-is-unknown-at-a-level-known-to-refuse-it.md).
/// </summary>
public class CompatibilityLevelObservationTests(SqlServerFixture server)
{
    [Fact]
    public async Task Each_compatibility_level_the_config_file_takes_is_one_the_server_sets_and_no_other_is()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        var taken = new List<int>();

        // Every multiple of ten a level has been or might be, and the numbers beside one that is. In a session of the test's own, since
        // the scratch database's own batches skip the test at a level the server lacks.
        await using var session = await scratch.SessionAsync(token);
        foreach (var level in Enumerable.Range(6, 20).Select(tens => tens * 10).Concat([99, 101, 165]))
        {
            try
            {
                await using var command = session.Command(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"));
                await command.ExecuteNonQueryAsync(token);
                taken.Add(level);
            }
            catch (SqlException e)
            {
                Assert.Equal(15048, e.Number);
            }
        }

        Assert.Equal(server.Levels([.. HaruspexConfig.CompatibilityLevels]), taken);
    }

    /// <summary>The tables the samples read: a kiln, and glazes in a graph.</summary>
    private const string Kilns = """
        CREATE TABLE dbo.kiln (id int NOT NULL PRIMARY KEY, name varchar(20) NOT NULL, temp int NOT NULL, notes nvarchar(max) NULL);
        INSERT dbo.kiln VALUES (1, 'a,b', 1200, N'{"coat":1}');
        CREATE TABLE dbo.glaze (id int NOT NULL, name nvarchar(20) NOT NULL) AS NODE;
        CREATE TABLE dbo.layer (coat int NOT NULL) AS EDGE;
        """;

    /// <summary>Every shortest path from a glaze along layers.</summary>
    private const string Paths = "FROM dbo.glaze AS g, dbo.layer FOR PATH AS l, dbo.glaze FOR PATH AS h WHERE MATCH(SHORTEST_PATH(g(-(l)->h)+))";

    [Fact]
    public async Task Each_construct_the_level_table_names_is_refused_below_its_level_and_taken_from_it()
    {
        // The level table says, of each construct, the least level that has it, the error below it, and whether the server meets
        // that error as it compiles the statement (no procedure, view or function holding it can be created) or only when it runs (the
        // procedure is created, the call fails, and a view or inline function that reads it cannot be created). Every claim is checked here
        // at every level.
        //
        // The level is set in a batch of its own, and each statement after it runs in a session of its own: a batch that changes the
        // level goes on compiling at the old one, and so does dynamic SQL inside it, which hid every difference from the first sweep
        // that looked for them.
        //
        // A query that holds each construct of the level table, by the construct's name there. They are written here, in the test, so
        // that each row of the function table can cite it as a test that calls the function.
        var samples = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["TRY_CONVERT"] = "SELECT TRY_CONVERT(int, k.name) AS a FROM dbo.kiln AS k",
            ["PERCENTILE_CONT"] = "SELECT PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY k.temp) OVER () AS a FROM dbo.kiln AS k",
            ["PERCENTILE_DISC"] = "SELECT PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY k.temp) OVER () AS a FROM dbo.kiln AS k",
            ["APPROX_PERCENTILE_CONT"] = "SELECT APPROX_PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY k.temp) AS a FROM dbo.kiln AS k",
            ["APPROX_PERCENTILE_DISC"] = "SELECT APPROX_PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY k.temp) AS a FROM dbo.kiln AS k",
            ["WITHIN GROUP"] = "SELECT STRING_AGG(k.name, ',') WITHIN GROUP (ORDER BY k.id) AS a FROM dbo.kiln AS k",
            ["WITHIN GROUP (GRAPH PATH)"] = $"SELECT COUNT(h.id) WITHIN GROUP (GRAPH PATH) AS a {Paths}",
            ["LAST_VALUE WITHIN GROUP (GRAPH PATH)"] = $"SELECT LAST_VALUE(h.name) WITHIN GROUP (GRAPH PATH) AS a {Paths}",
            ["OPENJSON"] = "SELECT j.[key] AS a FROM dbo.kiln AS k CROSS APPLY OPENJSON(k.notes) AS j",
            ["OPENJSON WITH"] = "SELECT j.coat AS a FROM dbo.kiln AS k CROSS APPLY OPENJSON(k.notes) WITH (coat int) AS j",
            ["STRING_SPLIT"] = "SELECT s.value AS a FROM dbo.kiln AS k CROSS APPLY STRING_SPLIT(k.name, ',') AS s",
            ["GENERATE_SERIES"] = "SELECT s.value AS a FROM GENERATE_SERIES(1, 3) AS s",
            ["OVER w"] = "SELECT SUM(k.temp) OVER w AS a FROM dbo.kiln AS k WINDOW w AS (ORDER BY k.id)",
            ["LEADING, TRAILING or BOTH"] = "SELECT TRIM(LEADING 'x' FROM k.name) AS a FROM dbo.kiln AS k",
            ["REGEXP_MATCHES"] = "SELECT m.match_id AS a FROM dbo.kiln AS k CROSS APPLY REGEXP_MATCHES(k.name, 'a') AS m",
            ["REGEXP_SPLIT_TO_TABLE"] = "SELECT m.value AS a FROM dbo.kiln AS k CROSS APPLY REGEXP_SPLIT_TO_TABLE(k.name, ',') AS m",
            ["AI_GENERATE_CHUNKS"] = "SELECT c.chunk AS a FROM dbo.kiln AS k CROSS APPLY AI_GENERATE_CHUNKS(SOURCE = k.name, CHUNK_TYPE = FIXED, CHUNK_SIZE = 10) AS c",
        };
        var token = TestContext.Current.CancellationToken;
        Assert.Equal(Typer.LevelTable.Select(t => t.Construct).Order(StringComparer.Ordinal), samples.Keys.Order(StringComparer.Ordinal));

        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync(Kilns, token);
        var expected = new List<string>();
        var observed = new List<string>();
        foreach (var level in server.Levels([.. HaruspexConfig.CompatibilityLevels]))
        {
            await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
            foreach (var (construct, needs) in Typer.LevelTable)
            {
                var sample = samples[construct];
                var made = await Outcome(scratch, $"CREATE OR ALTER PROCEDURE dbo.obs_p AS {sample};", token);
                var run = made == "ok" ? await Outcome(scratch, "EXEC dbo.obs_p;", token) : "-";
                var view = await Outcome(scratch, $"CREATE OR ALTER VIEW dbo.obs_v AS {sample};", token);
                var inline = await Outcome(scratch, $"CREATE OR ALTER FUNCTION dbo.obs_f() RETURNS TABLE AS RETURN {sample};", token);
                var errors = needs.Errors.Split(" or ");
                var error = new[] { made, run, view, inline }.FirstOrDefault(o => errors.Contains(o)) ?? needs.Errors;

                // An inline function never holds a SHORTEST_PATH, at any level (13955, decision 0191); a view may.
                var inlineTaken = construct.EndsWith("(GRAPH PATH)", StringComparison.Ordinal) ? "13955" : "ok";
                expected.Add(level >= needs.Level
                    ? $"{level} {construct}: ok ok ok {inlineTaken}"
                    : needs.WhenRun ? $"{level} {construct}: ok {error} {error} {error}" : $"{level} {construct}: {error} - {error} {error}");
                observed.Add($"{level} {construct}: {made} {run} {view} {inline}");
            }
        }

        Assert.Equal(expected, observed);
    }

    [Fact]
    public async Task A_column_the_server_cant_find_is_refused_at_create_unless_a_construct_the_level_lacks_comes_first_or_refuses_the_module()
    {
        // What HAR2110 says at a declared level (decision 0231): a rowset function the level doesn't have, met before the missing
        // column, is taken for an object that isn't there, so the procedure is created and its call fails (208); met after it, the
        // column's 207 refuses the procedure at CREATE; and a construct the level refuses with an error of its own (here 102)
        // refuses the procedure for itself, so the column's 207 never comes. Each case is run at every level, the level set in a
        // batch of its own.
        (string Construct, bool First, string Query)[] cases =
        [
            ("GENERATE_SERIES", true, "SELECT k.id FROM dbo.kiln AS k JOIN GENERATE_SERIES(1, 3) AS g ON g.value = k.id WHERE k.nope = 1"),
            ("REGEXP_MATCHES", true, "SELECT k.id FROM dbo.kiln AS k JOIN REGEXP_MATCHES('ab', 'a') AS m ON m.match_id = k.id WHERE k.nope = 1"),
            ("STRING_SPLIT", false, "SELECT k.id FROM dbo.kiln AS k WHERE k.nope = 1 AND k.name IN (SELECT value FROM STRING_SPLIT('a,b', ','))"),
            ("LEADING, TRAILING or BOTH", false, "SELECT k.id, TRIM(BOTH 'x' FROM k.name) AS t FROM dbo.kiln AS k WHERE k.nope = 1"),
        ];
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync(Kilns, token);
        var expected = new List<string>();
        var observed = new List<string>();
        foreach (var level in server.Levels([.. HaruspexConfig.CompatibilityLevels]))
        {
            await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
            foreach (var (construct, first, query) in cases)
            {
                var needs = Typer.LevelTable.Single(t => t.Construct == construct).Needs;
                var made = await Outcome(scratch, $"CREATE OR ALTER PROCEDURE dbo.obs_c AS {query};", token);
                var run = made == "ok" ? await Outcome(scratch, "EXEC dbo.obs_c;", token) : "-";
                expected.Add(level >= needs.Level ? $"{level} {construct}: 207 -"
                    : !needs.WhenRun ? $"{level} {construct}: {needs.Errors} -"
                    : first ? $"{level} {construct}: ok 208" : $"{level} {construct}: 207 -");
                observed.Add($"{level} {construct}: {made} {run}");
                if (made == "ok")
                    await scratch.ExecuteAsync("DROP PROCEDURE dbo.obs_c;", token);
            }
        }

        Assert.Equal(expected, observed);
    }

    /// <summary>"ok", or the number of the error a batch fails with.</summary>
    private static async Task<string> Outcome(ScratchDatabase scratch, string batch, CancellationToken token)
    {
        try
        {
            await scratch.ExecuteAsync(batch, token);
            return "ok";
        }
        catch (SqlException e)
        {
            return e.Number.ToString(CultureInfo.InvariantCulture);
        }
    }
}
