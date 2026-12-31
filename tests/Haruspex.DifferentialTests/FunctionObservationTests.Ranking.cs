namespace Haruspex.DifferentialTests;

// CUME_DIST and PERCENT_RANK, a row's place in its partition as a float. Inference's README.md, "Window functions", gives the rule.
public partial class FunctionObservationTests
{
    [Fact]
    public async Task Cume_dist_and_percent_rank_are_floats_from_0_to_1_and_never_null()
    {
        Assert.Equal("a float, b float", await Describe("SELECT CUME_DIST() OVER (ORDER BY v) AS a, PERCENT_RANK() OVER (ORDER BY v) AS b FROM (VALUES (1)) AS t (v)"));

        // Over NULL keys, peers and a partition of one row: CUME_DIST is never 0 and reaches 1, PERCENT_RANK runs from 0.
        Assert.Equal(
            "id,c,p: 1,0.5,0;2,0.5,0;3,0.75,0.6666666666666666;4,1,1;5,1,0;6,1,0",
            (await Run([], """
                SELECT id, CUME_DIST() OVER (PARTITION BY g ORDER BY v) AS c, PERCENT_RANK() OVER (PARTITION BY g ORDER BY v) AS p
                FROM (VALUES (1, 1, NULL), (2, 1, NULL), (3, 1, 3), (4, 1, 4), (5, 2, 9), (6, 3, NULL)) AS t (id, g, v) ORDER BY id;
                """)).ToString());
        Assert.Equal("c,p: 1,0;1,0", (await Run([], "SELECT CUME_DIST() OVER (ORDER BY (SELECT NULL)) AS c, PERCENT_RANK() OVER (ORDER BY (SELECT NULL)) AS p FROM (VALUES (1), (2)) AS t (v);")).ToString());

        // Partitions of every size to 700, whose divisions round each way, stay within 0 and 1, under the caller's options too.
        const string Places = """
            WITH s AS (SELECT CAST(value AS int) AS g FROM GENERATE_SERIES(1, 700)),
                 p AS (SELECT CUME_DIST() OVER (PARTITION BY s.g ORDER BY n.value) AS c, PERCENT_RANK() OVER (PARTITION BY s.g ORDER BY n.value) AS p FROM s CROSS APPLY GENERATE_SERIES(1, s.g) AS n)
            SELECT COUNT(*) AS n, SUM(CASE WHEN c > 0 AND c <= 1 AND p >= 0 AND p <= 1 THEN 0 ELSE 1 END) AS outside, MAX(c) AS c, MIN(p) AS least, MAX(p) AS most FROM p;
            """;
        Assert.Equal("n,outside,c,least,most: 245350,0,1,0,1", (await Run([], Places)).ToString());
        Assert.Equal("n,outside,c,least,most: 245350,0,1,0,1", (await Run([], OptionsOff + Places)).ToString());
    }

    [Fact]
    public async Task Cume_dist_and_percent_rank_refuse_an_argument_a_frame_and_a_window_without_order()
    {
        async Task Refused(int error, string call) => Assert.Equal((call, error), (call, (await Run([], $"SELECT {call} AS a FROM (VALUES (1)) AS t (v);")).Error));
        await Refused(4114, "CUME_DIST(1) OVER (ORDER BY v)");
        await Refused(4114, "PERCENT_RANK(1) OVER (ORDER BY v)");
        await Refused(10752, "CUME_DIST() OVER (ORDER BY v ROWS UNBOUNDED PRECEDING)");
        await Refused(10752, "PERCENT_RANK() OVER (ORDER BY v ROWS UNBOUNDED PRECEDING)");
        await Refused(4112, "CUME_DIST() OVER ()");
        await Refused(4112, "PERCENT_RANK() OVER (PARTITION BY v)");
        await Refused(10753, "CUME_DIST()");
        await Refused(10753, "PERCENT_RANK()");

        // At every compatibility level the two are there.
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        foreach (var level in server.Levels(100, 110, 120, 130, 140, 150, 160, 170))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            await using var connection = await scratch.OpenAsync(token);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT STRING_AGG(COALESCE(system_type_name, error_message), ', ') FROM sys.dm_exec_describe_first_result_set(N'SELECT CUME_DIST() OVER (ORDER BY v) AS a, PERCENT_RANK() OVER (ORDER BY v) AS b FROM (VALUES (1)) AS t (v)', NULL, 0);";
            Assert.Equal((level, "float, float"), (level, (string?)await command.ExecuteScalarAsync(token)));
        }
    }
}
