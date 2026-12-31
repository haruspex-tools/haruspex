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

    /// <summary>A node of a column of each type the rules read, two rows along one leg of a path.</summary>
    private const string Kinds = """
        CREATE TABLE dbo.obs_kind (id int NOT NULL, label nvarchar(20) NULL, code char(3) NOT NULL, small tinyint NOT NULL, mid smallint NULL,
            big bigint NULL, price decimal(5,2) NULL, cash money NULL, wide float NULL, weight real NULL, flag bit NULL, staffed bit NOT NULL,
            seen datetime2(3) NULL, ref uniqueidentifier NULL, raw varbinary(10) NULL, notes nvarchar(max) NULL, tag varchar(10) NULL,
            doc xml NULL) AS NODE;
        CREATE TABLE dbo.obs_hop (km tinyint NOT NULL) AS EDGE;
        """;

    [Fact]
    public async Task A_graph_path_aggregate_has_the_ordinary_aggregates_type()
    {
        // Each of the eight aggregates the server takes over a path, over a column of each type, against the ordinary aggregate
        // over the same column (LAST_VALUE against its window form): the describe's type, or the error, is the same in every case.
        var columns = new[] { "id", "label", "code", "small", "mid", "big", "price", "cash", "wide", "weight", "flag", "staffed", "seen", "ref", "raw", "notes", "tag", "doc" };
        static string[] Pair(string path, string plain) =>
        [
            $"SELECT {path} AS v FROM dbo.obs_kind AS p, dbo.obs_hop FOR PATH AS h, dbo.obs_kind FOR PATH AS f WHERE MATCH(SHORTEST_PATH(p(-(h)->f)+))",
            $"SELECT {plain} AS v FROM dbo.obs_kind AS f",
        ];
        var pairs = columns.SelectMany(c => new[]
        {
            Pair($"COUNT(f.{c}) WITHIN GROUP (GRAPH PATH)", $"COUNT(f.{c})"),
            Pair($"COUNT_BIG(f.{c}) WITHIN GROUP (GRAPH PATH)", $"COUNT_BIG(f.{c})"),
            Pair($"SUM(f.{c}) WITHIN GROUP (GRAPH PATH)", $"SUM(f.{c})"),
            Pair($"AVG(f.{c}) WITHIN GROUP (GRAPH PATH)", $"AVG(f.{c})"),
            Pair($"MIN(f.{c}) WITHIN GROUP (GRAPH PATH)", $"MIN(f.{c})"),
            Pair($"MAX(f.{c}) WITHIN GROUP (GRAPH PATH)", $"MAX(f.{c})"),
            Pair($"STRING_AGG(f.{c}, ',') WITHIN GROUP (GRAPH PATH)", $"STRING_AGG(f.{c}, ',')"),
            Pair($"STRING_AGG(f.{c}, N',') WITHIN GROUP (GRAPH PATH)", $"STRING_AGG(f.{c}, N',')"),
            Pair($"LAST_VALUE(f.{c}) WITHIN GROUP (GRAPH PATH)", $"LAST_VALUE(f.{c}) OVER (ORDER BY f.id)"),
        }).ToList();
        var described = await DescribedAtBothLevels([Kinds], [.. pairs.SelectMany(p => p)]);
        var types = described.Chunk(2).Select(d => (Path: d[0], Plain: d[1])).ToList();
        var outcomes = new[] { $"n: {types.Count(t => t.Path != t.Plain)}", $"n: {types.Count(t => !t.Path.StartsWith('!'))}" };

        // Of the 162 pairs, none differs; 128 are typed, and the other 34 refused alike (8117, as SUM of a string is; 8116, as
        // STRING_AGG of xml is).
        Assert.Equal(["n: 0", "n: 128"], outcomes);
    }

    [Fact]
    public async Task A_graph_paths_last_value_counts_the_digits_of_what_its_argument_folds_to_but_min_and_max_their_types() =>
        // IIF(1 = 1, 3, f.id) is folded to 3 in arithmetic, and LAST_VALUE of it is the last step's, still folded: 1.0 / x is
        // numeric(7,6). MIN and MAX of it are ints of 10 digits, as LAST_VALUE of a column is.
        Assert.Equal(
            ["numeric(7,6)", "numeric(13,12)", "numeric(13,12)", "numeric(13,12)"],
            (await DescribedAtBothLevels(
                [Kinds],
                [.. ((string[])["LAST_VALUE(IIF(1 = 1, 3, f.id))", "MIN(IIF(1 = 1, 3, f.id))", "MAX(IIF(1 = 1, 3, f.id))", "LAST_VALUE(f.id)"]).Select(e =>
                    $"SELECT 1.0 / {e} WITHIN GROUP (GRAPH PATH) AS v FROM dbo.obs_kind AS p, dbo.obs_hop FOR PATH AS h, dbo.obs_kind FOR PATH AS f WHERE MATCH(SHORTEST_PATH(p(-(h)->f)+))")])).Select(t => t.Split(' ')[0]));

    [Fact]
    public async Task A_graph_path_aggregate_is_null_only_where_its_argument_is()
    {
        // Over a NOT NULL column never NULL, on paths of one step and of two, with + and with {1,3}: a quantifier starts at 1
        // (13942), so every path has a step. Over a nullable one SUM, AVG, MIN, MAX and STRING_AGG are NULL only where every step's
        // value is (1→2's label, 2→3's minutes), LAST_VALUE where the last step's is (1→3's minutes), COUNT_BIG never, though the
        // server describes it as nullable. A SUM past int's range is NULL under ANSI_WARNINGS and ARITHABORT off, an error (8115)
        // under the defaults, as the ordinary SUM's.
        const string Values = "SELECT p.id, LAST_VALUE(f.id) WITHIN GROUP (GRAPH PATH) AS t, SUM(l.km) WITHIN GROUP (GRAPH PATH) AS s, AVG(l.km) WITHIN GROUP (GRAPH PATH) AS a, "
            + "MIN(f.code) WITHIN GROUP (GRAPH PATH) AS mn, STRING_AGG(f.code, ',') WITHIN GROUP (GRAPH PATH) AS j, LAST_VALUE(f.code) WITHIN GROUP (GRAPH PATH) AS lc, "
            + "COUNT_BIG(f.label) WITHIN GROUP (GRAPH PATH) AS cb, MAX(f.label) WITHIN GROUP (GRAPH PATH) AS mx, LAST_VALUE(f.label) WITHIN GROUP (GRAPH PATH) AS ll, "
            + "SUM(l.minutes) WITHIN GROUP (GRAPH PATH) AS sm, LAST_VALUE(l.minutes) WITHIN GROUP (GRAPH PATH) AS lm";
        const string Rows = "id,t,s,a,mn,j,lc,cb,mx,ll,sm,lm: 1,2,200,200,BEE,BEE,BEE,0,null,null,10,10;1,3,400,200,BEE,BEE,COV,COV,1,cove,cove,10,null;2,3,200,200,COV,COV,COV,1,cove,cove,null,null";
        const string Overflow = "SELECT p.id, LAST_VALUE(f.id) WITHIN GROUP (GRAPH PATH) AS t, SUM(l.km * 10000000) WITHIN GROUP (GRAPH PATH) AS s";
        Assert.Equal(
            [
                Rows,
                Rows,
                "is_nullable: True",
                "id,t,s: 1,2,2000000000;1,3,null;2,3,2000000000",
                " ! 8115",
            ],
            await AtBothLevels(
                [Routes],
                [
                    $"{Values} {Path} ORDER BY p.id, t;",
                    $"{Values} {Path.Replace(")+))", "){1,3}))", StringComparison.Ordinal)} ORDER BY p.id, t;",
                    $"SELECT is_nullable FROM sys.dm_exec_describe_first_result_set(N'SELECT COUNT_BIG(f.label) WITHIN GROUP (GRAPH PATH) AS cb {Path}', NULL, 0);",
                    $"SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; {Overflow} {Path} ORDER BY p.id, t;",
                    $"{Overflow} {Path} ORDER BY p.id, t;",
                ]));
    }

    [Fact]
    public async Task A_graph_path_string_agg_past_its_limit_is_cut_short_without_an_error()
    {
        // Two items of 3000 characters and a separator are 6001 characters; over a path they come back as the first 4000 (8000
        // bytes), ending inside the second item, where the ordinary STRING_AGG refuses the same values (9829). Over max they are whole.
        const string Long = """
            CREATE TABLE dbo.obs_post (k int NOT NULL, body nvarchar(3000) NOT NULL) AS NODE;
            CREATE TABLE dbo.obs_wire (v int NOT NULL) AS EDGE;
            INSERT INTO dbo.obs_post VALUES (1, REPLICATE(N'a', 3000)), (2, REPLICATE(N'b', 3000)), (3, REPLICATE(N'c', 3000));
            INSERT INTO dbo.obs_wire ($from_id, $to_id, v) SELECT a.$node_id, b.$node_id, 1 FROM dbo.obs_post AS a, dbo.obs_post AS b WHERE b.k = a.k + 1;
            """;
        const string Wires = "FROM dbo.obs_post AS a, dbo.obs_wire FOR PATH AS w, dbo.obs_post FOR PATH AS b WHERE MATCH(SHORTEST_PATH(a(-(w)->b)+)) AND a.k = 1";
        Assert.Equal(
            [
                "n,tail,m: 3000,bbb,3000;4000,ccc,6001",
                " ! 9829",
            ],
            await AtBothLevels(
                [Long],
                [
                    $"SELECT LEN(STRING_AGG(b.body, N',') WITHIN GROUP (GRAPH PATH)) AS n, RIGHT(STRING_AGG(b.body, N',') WITHIN GROUP (GRAPH PATH), 3) AS tail, LEN(STRING_AGG(CAST(b.body AS nvarchar(max)), N',') WITHIN GROUP (GRAPH PATH)) AS m {Wires} ORDER BY n;",
                    "SELECT LEN(STRING_AGG(p.body, N',')) AS n FROM dbo.obs_post AS p WHERE p.k > 1;",
                ]));
    }

    [Fact]
    public async Task A_graph_path_aggregate_of_an_id_is_the_id_only_in_last_value()
    {
        // LAST_VALUE of a FOR PATH table's id is the last step's id, which FOR JSON nests as its object; STRING_AGG and MAX of one
        // are text, nested escaped. The describe calls LAST_VALUE of $node_id NOT NULL, of the edge's ids nullable.
        const string Stop3 = "{\"type\":\"node\",\"schema\":\"dbo\",\"table\":\"obs_stop\",\"id\":2}";
        const string Leg2 = "{\"type\":\"edge\",\"schema\":\"dbo\",\"table\":\"obs_leg\",\"id\":1}";
        var escaped = Stop3.Replace("\"", "\\\"", StringComparison.Ordinal);
        Assert.Equal(
            [
                $"JSON_F52E2B61-18A1-11d1-B105-00805F49916B: [{{\"n\":{Stop3},\"e\":{Leg2},\"t\":{Stop3},\"s\":\"{escaped}\",\"m\":\"{escaped}\"}}]",
                "c: n nvarchar(1000) 0;e nvarchar(1000) 1;t nvarchar(1000) 1",
            ],
            await AtBothLevels(
                [Routes],
                [
                    $"SELECT LAST_VALUE(f.$node_id) WITHIN GROUP (GRAPH PATH) AS n, LAST_VALUE(l.$edge_id) WITHIN GROUP (GRAPH PATH) AS e, LAST_VALUE(l.$to_id) WITHIN GROUP (GRAPH PATH) AS t, "
                        + $"STRING_AGG(f.$node_id, ',') WITHIN GROUP (GRAPH PATH) AS s, MAX(f.$node_id) WITHIN GROUP (GRAPH PATH) AS m {Path} AND p.id = 2 FOR JSON PATH;",
                    $"SELECT CONCAT(name, ' ', system_type_name, ' ', is_nullable) AS c FROM sys.dm_exec_describe_first_result_set(N'SELECT LAST_VALUE(f.$node_id) WITHIN GROUP (GRAPH PATH) AS n, LAST_VALUE(l.$edge_id) WITHIN GROUP (GRAPH PATH) AS e, LAST_VALUE(l.$to_id) WITHIN GROUP (GRAPH PATH) AS t {Path}', NULL, 0) ORDER BY column_ordinal;",
                ]));
    }

    [Fact]
    public async Task The_server_refuses_what_a_graph_path_aggregate_cannot_read()
    {
        // Each refused when the procedure is created: a statistic or CHECKSUM_AGG (13951), FIRST_VALUE (10753), an argument that
        // reads no FOR PATH table's column (13952) or reads the anchor's (13954), and DISTINCT, IGNORE NULLS or OVER beside it (102,
        // 156: syntax). The eight it takes are created.
        static string Procedure(int n, string expression) => $"CREATE OR ALTER PROCEDURE dbo.obs_refused_{n} AS SELECT {expression} AS v {Path};";
        string[] refused =
        [
            "STDEV(f.id) WITHIN GROUP (GRAPH PATH)", "VAR(f.id) WITHIN GROUP (GRAPH PATH)", "CHECKSUM_AGG(f.id) WITHIN GROUP (GRAPH PATH)",
            "APPROX_COUNT_DISTINCT(f.id) WITHIN GROUP (GRAPH PATH)", "FIRST_VALUE(f.id) WITHIN GROUP (GRAPH PATH)", "COUNT(1) WITHIN GROUP (GRAPH PATH)",
            "SUM(l.km + p.id) WITHIN GROUP (GRAPH PATH)", "COUNT(DISTINCT f.id) WITHIN GROUP (GRAPH PATH)", "LAST_VALUE(f.id) IGNORE NULLS WITHIN GROUP (GRAPH PATH)",
            "COUNT(f.id) WITHIN GROUP (GRAPH PATH) OVER ()",
            "COUNT(f.id) WITHIN GROUP (GRAPH PATH)", "COUNT_BIG(f.id) WITHIN GROUP (GRAPH PATH)", "SUM(l.km) WITHIN GROUP (GRAPH PATH)", "AVG(l.km) WITHIN GROUP (GRAPH PATH)",
            "MIN(f.code) WITHIN GROUP (GRAPH PATH)", "MAX(f.code) WITHIN GROUP (GRAPH PATH)", "STRING_AGG(f.code, ',') WITHIN GROUP (GRAPH PATH)", "LAST_VALUE(f.code) WITHIN GROUP (GRAPH PATH)",
        ];
        Assert.Equal(
            [" ! 13951", " ! 13951", " ! 13951", " ! 13951", " ! 10753", " ! 13952", " ! 13954", " ! 102", " ! 102", " ! 156", "", "", "", "", "", "", "", ""],
            await AtBothLevels([Routes], [.. refused.Select((e, i) => Procedure(i, e))]));
    }

    [Fact]
    public async Task A_for_path_tables_column_is_read_only_in_a_graph_path_aggregate()
    {
        // Anywhere else, the select list, WHERE, ORDER BY or a grouping aggregate, it is refused when the procedure is created (13961).
        // ORDER BY a name that is both an aggregate's alias and a FOR PATH table's column reads the column, and is refused too.
        Assert.Equal(
            [" ! 13961", " ! 13961", " ! 13961", " ! 13961", " ! 13961", "", " ! 13961"],
            await AtBothLevels(
                [Routes],
                [
                    $"CREATE OR ALTER PROCEDURE dbo.obs_off_1 AS SELECT f.id {Path};",
                    $"CREATE OR ALTER PROCEDURE dbo.obs_off_2 AS SELECT p.id {Path} AND f.label IS NOT NULL;",
                    $"CREATE OR ALTER PROCEDURE dbo.obs_off_3 AS SELECT p.id, COUNT(f.id) WITHIN GROUP (GRAPH PATH) AS c {Path} ORDER BY f.id;",
                    $"CREATE OR ALTER PROCEDURE dbo.obs_off_4 AS SELECT COUNT(f.id) AS c {Path};",
                    $"CREATE OR ALTER PROCEDURE dbo.obs_off_5 AS SELECT LAST_VALUE(l.$edge_id) WITHIN GROUP (GRAPH PATH) AS e {Path} AND l.km > 0;",
                    $"CREATE OR ALTER PROCEDURE dbo.obs_off_6 AS SELECT p.id, COUNT(f.id) WITHIN GROUP (GRAPH PATH) AS c {Path};",
                    $"CREATE OR ALTER PROCEDURE dbo.obs_off_7 AS SELECT p.id, SUM(l.km) WITHIN GROUP (GRAPH PATH) AS km {Path} ORDER BY km;",
                ]));
    }

    [Fact]
    public async Task A_scalar_function_over_a_graph_path_aggregate_is_accepted_and_run()
    {
        // A built-in function over a graph-path aggregate reads the FOR PATH table's column only inside the aggregate, so the
        // procedure is created and run: LEN of STRING_AGG, ISNULL of MAX with a fallback, UPPER of LAST_VALUE, of the types the
        // ordinary functions give.
        const string Select = "SELECT p.id, LEN(STRING_AGG(f.code, ',') WITHIN GROUP (GRAPH PATH)) AS n, ISNULL(MAX(f.label) WITHIN GROUP (GRAPH PATH), N'-') AS m, "
            + "UPPER(LAST_VALUE(f.label) WITHIN GROUP (GRAPH PATH)) AS u";
        Assert.Equal(
            [
                "",
                "id,n,m,u: 1,3,-,null;1,7,cove,COVE;2,3,cove,COVE",
                "c: n int;m nvarchar(20);u nvarchar(20)",
            ],
            await AtBothLevels(
                [Routes],
                [
                    $"CREATE OR ALTER PROCEDURE dbo.obs_scalar AS {Select} {Path} ORDER BY p.id, n;",
                    "EXEC dbo.obs_scalar;",
                    $"SELECT CONCAT(name, ' ', system_type_name) AS c FROM sys.dm_exec_describe_first_result_set(N'{Select.Replace("'", "''", StringComparison.Ordinal)} {Path}', NULL, 0) WHERE column_ordinal > 1 ORDER BY column_ordinal;",
                ]));
    }

    [Fact]
    public async Task For_json_auto_nests_a_graph_path_aggregate_under_its_for_path_table()
    {
        // AUTO nests LAST_VALUE under the FOR PATH table's alias, in an array, as though it were that table's column, and COUNT at
        // the top, as a column of no table.
        Assert.Equal(
            ["JSON_F52E2B61-18A1-11d1-B105-00805F49916B: [{\"id\":1,\"c\":1,\"f\":[{\"n\":\"BEE\"}]},{\"id\":1,\"c\":2,\"f\":[{\"n\":\"COV\"}]},{\"id\":2,\"c\":1,\"f\":[{\"n\":\"COV\"}]}]"],
            await AtBothLevels(
                [Routes],
                [$"SELECT p.id, COUNT(f.id) WITHIN GROUP (GRAPH PATH) AS c, LAST_VALUE(f.code) WITHIN GROUP (GRAPH PATH) AS n {Path} ORDER BY p.id, c FOR JSON AUTO;"]));
    }

    [Fact]
    public async Task The_anchor_and_every_other_match_tables_not_null_column_is_never_null()
    {
        // The anchor at the start, with the arrows reversed and at the end; a node after LAST_NODE; a node and an edge matched before
        // the path. The describe calls each node's NOT NULL column nullable (1), but not the edge's or the anchor's $node_id (0); no
        // row has a NULL there. A node without a path
        // gives no row. The edge after LAST_NODE can't be read at all (13961).
        const string More = """
            CREATE TABLE dbo.obs_town (tid int NOT NULL, name varchar(10) NOT NULL) AS NODE;
            CREATE TABLE dbo.obs_ferry (fare int NOT NULL) AS EDGE;
            INSERT INTO dbo.obs_town VALUES (1, 'tarn');
            INSERT INTO dbo.obs_ferry ($from_id, $to_id, fare) SELECT s.$node_id, t.$node_id, 5 FROM dbo.obs_stop AS s, dbo.obs_town AS t WHERE s.id = 3;
            """;
        Assert.Equal(
            [
                "code,c: ASH,1;ASH,2;BEE,1",
                "code,c: BEE,1;COV,1;COV,2",
                "code,c: BEE,1;COV,1;COV,2",
                "name,c: tarn,1;tarn,2",
                "code,km,c: ASH,200,1",
                " ! 13961",
                "c: code 1;km 0;nn 0",
            ],
            await AtBothLevels(
                [Routes, More],
                [
                    $"SELECT p.code, COUNT(f.id) WITHIN GROUP (GRAPH PATH) AS c {Path} ORDER BY p.code, c;",
                    "SELECT p.code, COUNT(f.id) WITHIN GROUP (GRAPH PATH) AS c FROM dbo.obs_stop AS p, dbo.obs_leg FOR PATH AS l, dbo.obs_stop FOR PATH AS f WHERE MATCH(SHORTEST_PATH(p(<-(l)-f)+)) ORDER BY p.code, c;",
                    "SELECT p.code, COUNT(f.id) WITHIN GROUP (GRAPH PATH) AS c FROM dbo.obs_stop AS p, dbo.obs_leg FOR PATH AS l, dbo.obs_stop FOR PATH AS f WHERE MATCH(SHORTEST_PATH((f-(l)->)+p)) ORDER BY p.code, c;",
                    $"SELECT t.name, COUNT(f.id) WITHIN GROUP (GRAPH PATH) AS c FROM dbo.obs_stop AS p, dbo.obs_leg FOR PATH AS l, dbo.obs_stop FOR PATH AS f, dbo.obs_ferry AS e, dbo.obs_town AS t WHERE MATCH(SHORTEST_PATH(p(-(l)->f)+) AND LAST_NODE(f)-(e)->t) ORDER BY c;",
                    "SELECT q.code, e.km, COUNT(f.id) WITHIN GROUP (GRAPH PATH) AS c FROM dbo.obs_stop AS q, dbo.obs_leg AS e, dbo.obs_stop AS p, dbo.obs_leg FOR PATH AS l, dbo.obs_stop FOR PATH AS f WHERE MATCH(q-(e)->p AND SHORTEST_PATH(p(-(l)->f)+)) ORDER BY c;",
                    "SELECT e.fare FROM dbo.obs_stop AS p, dbo.obs_leg FOR PATH AS l, dbo.obs_stop FOR PATH AS f, dbo.obs_ferry AS e, dbo.obs_town AS t WHERE MATCH(SHORTEST_PATH(p(-(l)->f)+) AND LAST_NODE(f)-(e)->t);",
                    "SELECT CONCAT(name, ' ', is_nullable) AS c FROM sys.dm_exec_describe_first_result_set(N'SELECT q.code, e.km, p.$node_id AS nn, COUNT(f.id) WITHIN GROUP (GRAPH PATH) AS c FROM dbo.obs_stop AS q, dbo.obs_leg AS e, dbo.obs_stop AS p, dbo.obs_leg FOR PATH AS l, dbo.obs_stop FOR PATH AS f WHERE MATCH(q-(e)->p AND SHORTEST_PATH(p(-(l)->f)+))', NULL, 0) WHERE column_ordinal < 4 ORDER BY column_ordinal;",
                ]));
    }

    [Fact]
    public async Task A_cte_over_a_path_passes_its_aggregates_on_and_an_outer_join_over_it_makes_them_null()
    {
        // A CTE, a view and a derived table may hold a SHORTEST_PATH; a scalar subquery (13957) and an inline function (13955) may
        // not. Over a CTE an outer join makes its COUNT NULL where nothing matched.
        Assert.Equal(
            [
                "id,hops: 1,1;1,2;2,1;3,null;4,null",
                "",
                "n: 3",
                "id: 1;1;2",
                " ! 13957",
                " ! 13955",
            ],
            await AtBothLevels(
                [Routes],
                [
                    $"WITH r AS (SELECT p.id, COUNT(f.id) WITHIN GROUP (GRAPH PATH) AS hops {Path}) SELECT s.id, r.hops FROM dbo.obs_stop AS s LEFT JOIN r ON r.id = s.id ORDER BY s.id, r.hops;",
                    $"CREATE OR ALTER VIEW dbo.obs_paths AS SELECT p.id, COUNT(f.id) WITHIN GROUP (GRAPH PATH) AS hops {Path};",
                    "SELECT COUNT(*) AS n FROM dbo.obs_paths;",
                    $"SELECT x.id FROM (SELECT p.id, COUNT(f.id) WITHIN GROUP (GRAPH PATH) AS hops {Path}) AS x ORDER BY x.id;",
                    $"SELECT (SELECT TOP (1) p.id {Path}) AS s;",
                    $"CREATE OR ALTER FUNCTION dbo.obs_paths_of (@id int) RETURNS TABLE AS RETURN SELECT p.id, COUNT(f.id) WITHIN GROUP (GRAPH PATH) AS hops {Path} AND p.id = @id;",
                ]));
    }

    /// <summary>
    /// Runs <paramref name="setup"/> in a scratch database, then each of <paramref name="batches"/> alone, at compatibility level 160
    /// and, where the server has it, at 170; asserts the levels agree and gives what each batch gave.
    /// </summary>
    private async Task<string[]> AtBothLevels(string[] setup, string[] batches)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        foreach (var batch in setup)
            await scratch.ExecuteAsync(batch, token);
        var levels = new List<string[]>();
        foreach (var level in server.Levels(160, 170))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            var outcomes = new List<string>();
            foreach (var batch in batches)
                outcomes.Add(await Outcome(scratch, batch, token));
            levels.Add([.. outcomes]);
        }

        Assert.All(levels, level => Assert.Equal(levels[0], level));
        return levels[^1];
    }

    /// <summary>What the server describes each query's first column as (<see cref="DescribedQueries"/>), the same at 160 and 170.</summary>
    private async Task<string[]> DescribedAtBothLevels(string[] setup, string[] queries)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        foreach (var batch in setup)
            await scratch.ExecuteAsync(batch, token);
        var levels = new List<string[]>();
        foreach (var level in server.Levels(160, 170))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            await using var session = await scratch.SessionAsync(token);
            levels.Add(await DescribedQueries.DescribeAsync(session, queries));
        }

        Assert.All(levels, level => Assert.Equal(levels[0], level));
        return levels[^1];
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
