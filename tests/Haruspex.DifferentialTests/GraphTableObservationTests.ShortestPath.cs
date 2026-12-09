using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// <c>SHORTEST_PATH</c> and the aggregates it computes over each path's steps, <c>WITHIN GROUP (GRAPH PATH)</c>: what
/// <c>GraphIdTests.ShortestPath.cs</c> claims. Each is observed at compatibility levels 160 and 170, which agree.
/// </summary>
public partial class GraphTableObservationTests
{
    /// <summary>
    /// Stops and the legs between them: paths 1→2, 1→2→3 and 2→3; stop 4 reaches nothing and nothing reaches it. Stop 2's label
    /// is NULL, and so are the second leg's minutes.
    /// </summary>
    private const string Routes = """
        CREATE TABLE dbo.obs_stop (id int NOT NULL, label nvarchar(20) NULL, code char(3) NOT NULL) AS NODE;
        CREATE TABLE dbo.obs_leg (minutes int NULL, km tinyint NOT NULL) AS EDGE;
        INSERT INTO dbo.obs_stop VALUES (1, N'ash', 'ASH'), (2, NULL, 'BEE'), (3, N'cove', 'COV'), (4, N'dell', 'DEL');
        INSERT INTO dbo.obs_leg ($from_id, $to_id, minutes, km)
        SELECT a.$node_id, b.$node_id, v.minutes, v.km
        FROM (VALUES (1, 2, 10, 200), (2, 3, NULL, 200)) AS v (f, t, minutes, km)
        JOIN dbo.obs_stop AS a ON a.id = v.f JOIN dbo.obs_stop AS b ON b.id = v.t;
        """;

    /// <summary>Every shortest path from a stop along legs, the stop the anchor, the legs and the stops reached FOR PATH.</summary>
    private const string Path = "FROM dbo.obs_stop AS p, dbo.obs_leg FOR PATH AS l, dbo.obs_stop FOR PATH AS f WHERE MATCH(SHORTEST_PATH(p(-(l)->f)+))";

    [Fact]
    public async Task A_graph_path_aggregate_gives_a_row_per_path_and_refuses_group_by_beside_it()
    {
        // A row per path, none for a stop that reaches nothing; GROUP BY, or a grouping aggregate beside one, is refused, so the
        // query never returns the one row of an aggregate without GROUP BY. A grouping aggregate alone over the paths does.
        Assert.Equal(
            [
                "id,c: 1,1;1,2;2,1",
                "id,c: ",
                " ! 8120",
                " ! 8120",
                "n: 3",
                "JSON_F52E2B61-18A1-11d1-B105-00805F49916B: ",
            ],
            await AtBothLevels(
                [Routes],
                [
                    $"SELECT p.id, COUNT(f.id) WITHIN GROUP (GRAPH PATH) AS c {Path} ORDER BY p.id, c;",
                    $"SELECT p.id, COUNT(f.id) WITHIN GROUP (GRAPH PATH) AS c {Path} AND p.id = 3;",
                    $"SELECT p.id, COUNT(f.id) WITHIN GROUP (GRAPH PATH) AS c {Path} GROUP BY p.id;",
                    $"SELECT COUNT(*) AS n, COUNT(f.id) WITHIN GROUP (GRAPH PATH) AS c {Path};",
                    $"SELECT COUNT(*) AS n {Path};",
                    $"SELECT COUNT(f.id) WITHIN GROUP (GRAPH PATH) AS c {Path} AND p.id = 3 FOR JSON PATH;",
                ]));
    }

    /// <summary>
    /// Runs <paramref name="setup"/> in a scratch database, then each of <paramref name="batches"/> alone, at compatibility level 160
    /// and at 170; asserts the two levels agree and gives what each batch gave.
    /// </summary>
    private async Task<string[]> AtBothLevels(string[] setup, string[] batches)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        foreach (var batch in setup)
            await scratch.ExecuteAsync(batch, token);
        var levels = new List<string[]>();
        foreach (var level in new[] { 160, 170 })
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            var outcomes = new List<string>();
            foreach (var batch in batches)
                outcomes.Add(await Outcome(scratch, batch, token));
            levels.Add([.. outcomes]);
        }

        Assert.Equal(levels[0], levels[1]);
        return levels[1];
    }

    private static async Task<string> Outcome(ScratchDatabase scratch, string batch, CancellationToken token)
    {
        await using var connection = await scratch.OpenAsync(token);
#pragma warning disable CA2100 // Observation tests' own batches.
        await using var command = new SqlCommand(batch, connection);
#pragma warning restore CA2100
        return (await ObservedCall.Read(command, errorsAsMessages: false, token)).ToString();
    }
}
