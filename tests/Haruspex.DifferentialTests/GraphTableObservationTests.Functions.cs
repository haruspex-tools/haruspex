using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>The functions that read an id's parts and build an id from them: what the function table's rows follow.</summary>
public partial class GraphTableObservationTests
{
    [Fact]
    public async Task The_functions_that_read_an_id_are_null_for_text_that_is_no_id_of_an_existing_table_of_their_kind()
    {
        // int and bigint, each described as nullable.
        Assert.Equal(
            "a int null, b bigint null, c int null, d bigint null",
            await FirstResultSet.DescribeNullability(server, "SELECT OBJECT_ID_FROM_NODE_ID(d.$node_id) AS a, GRAPH_ID_FROM_NODE_ID(d.$node_id) AS b, OBJECT_ID_FROM_EDGE_ID(r.$edge_id) AS c, GRAPH_ID_FROM_EDGE_ID(r.$edge_id) AS d FROM dbo.obs_depot AS d, dbo.obs_road AS r", [Graph]));

        // An id, and text holding one, give the table's object id and the number inside, a row's that doesn't exist and a negative one
        // too; names are matched in the database's collation.
        Assert.Equal(
            "a,b,c,d,e,f,g: 1,1,1,0,1,7,-5",
            (await Run([Graph], """
                SELECT IIF(OBJECT_ID_FROM_NODE_ID(d.$node_id) = OBJECT_ID(N'dbo.obs_depot'), 1, 0) AS a, GRAPH_ID_FROM_NODE_ID(d.$node_id) AS b,
                       IIF(OBJECT_ID_FROM_EDGE_ID(r.$edge_id) = OBJECT_ID(N'dbo.obs_road'), 1, 0) AS c, GRAPH_ID_FROM_EDGE_ID(r.$edge_id) AS d,
                       IIF(OBJECT_ID_FROM_NODE_ID('{"type":"node","schema":"DBO","table":"OBS_DEPOT","id":0}') = OBJECT_ID(N'dbo.obs_depot'), 1, 0) AS e,
                       GRAPH_ID_FROM_NODE_ID(N'{"type":"node","schema":"dbo","table":"obs_depot","id":7}') AS f,
                       GRAPH_ID_FROM_NODE_ID(N'{"type":"node","schema":"dbo","table":"obs_depot","id":-5}') AS g
                FROM dbo.obs_depot AS d, dbo.obs_road AS r WHERE d.id = 2;
                """)).ToString());

        // NULL for NULL, text that is no id, keys in another order, an id of the other kind, a table that is missing, and an id past
        // bigint.
        Assert.Equal(
            "a,b,c,d,e,f,g,h: null,null,null,null,null,null,null,null",
            (await Run([Graph], """
                SELECT OBJECT_ID_FROM_NODE_ID(NULL) AS a, GRAPH_ID_FROM_EDGE_ID(NULL) AS b, OBJECT_ID_FROM_NODE_ID(N'nonsense') AS c,
                       GRAPH_ID_FROM_NODE_ID(N'{"id":0,"table":"obs_depot","schema":"dbo","type":"node"}') AS d,
                       OBJECT_ID_FROM_NODE_ID(r.$edge_id) AS e, OBJECT_ID_FROM_EDGE_ID(r.$from_id) AS f,
                       OBJECT_ID_FROM_NODE_ID(N'{"type":"node","schema":"dbo","table":"nowhere","id":0}') AS g,
                       GRAPH_ID_FROM_NODE_ID(N'{"type":"node","schema":"dbo","table":"obs_depot","id":99999999999999999999}') AS h
                FROM dbo.obs_road AS r;
                """)).ToString());
    }

    [Fact]
    public async Task The_functions_that_read_an_id_refuse_an_integer_and_a_max_string()
    {
        const string Max = "CAST(N'x' AS nvarchar(max))";
        foreach (var (query, error) in new[]
        {
            ("SELECT OBJECT_ID_FROM_NODE_ID(5) AS a;", 8116), ($"SELECT OBJECT_ID_FROM_NODE_ID({Max}) AS a;", 536),
            ("SELECT OBJECT_ID_FROM_EDGE_ID(5) AS a;", 8116), ($"SELECT OBJECT_ID_FROM_EDGE_ID({Max}) AS a;", 536),
            ("SELECT GRAPH_ID_FROM_NODE_ID(5) AS a;", 8116), ($"SELECT GRAPH_ID_FROM_NODE_ID({Max}) AS a;", 536),
            ("SELECT GRAPH_ID_FROM_EDGE_ID(5) AS a;", 8116), ($"SELECT GRAPH_ID_FROM_EDGE_ID({Max}) AS a;", 536),
        })
        {
            Assert.Equal((query, error), (query, (await Run([Graph], query)).Error));
        }
    }

    [Fact]
    public async Task The_functions_that_build_an_id_are_null_for_an_object_that_is_no_table_of_their_kind()
    {
        Assert.Equal(
            "a nvarchar(1000) null, b nvarchar(1000) null",
            await FirstResultSet.DescribeNullability(server, "SELECT NODE_ID_FROM_PARTS(1, 1) AS a, EDGE_ID_FROM_PARTS(1, 1) AS b"));

        // The id is any bigint, negative too.
        Assert.Equal(
            "a,b: " + Depot + "-1}," + "{\"type\":\"edge\",\"schema\":\"dbo\",\"table\":\"obs_road\",\"id\":9223372036854775807}",
            (await Run([Graph], "SELECT NODE_ID_FROM_PARTS(OBJECT_ID(N'dbo.obs_depot'), -1) AS a, EDGE_ID_FROM_PARTS(OBJECT_ID(N'dbo.obs_road'), CAST(9223372036854775807 AS bigint)) AS b;")).ToString());

        // NULL for NULL, an object that is no table, a missing or negative one, and a table of the other kind.
        Assert.Equal(
            "a,b,c,d,e,f,g: null,null,null,null,null,null,null",
            (await Run([Graph], """
                SELECT NODE_ID_FROM_PARTS(NULL, 1) AS a, EDGE_ID_FROM_PARTS(OBJECT_ID(N'dbo.obs_road'), NULL) AS b,
                       NODE_ID_FROM_PARTS(OBJECT_ID(N'dbo.obs_plain'), 1) AS c, NODE_ID_FROM_PARTS(12345, 1) AS d, NODE_ID_FROM_PARTS(-1, 1) AS e,
                       NODE_ID_FROM_PARTS(OBJECT_ID(N'dbo.obs_road'), 1) AS f, EDGE_ID_FROM_PARTS(OBJECT_ID(N'dbo.obs_depot'), 1) AS g;
                """)).ToString());
    }

    [Fact]
    public async Task The_functions_that_build_an_id_take_integers_only()
    {
        Assert.Equal(
            "a,b: " + Depot + "3}," + Depot + "4}",
            (await Run([Graph], "SELECT NODE_ID_FROM_PARTS(OBJECT_ID(N'dbo.obs_depot'), CAST(3 AS smallint)) AS a, NODE_ID_FROM_PARTS(CAST(OBJECT_ID(N'dbo.obs_depot') AS bigint), 4) AS b;")).ToString());
        foreach (var argument in new[] { "1.9", "CAST(1 AS decimal(5, 0))", "'12'", "N'12'", "CAST(1 AS sql_variant)" })
        {
            Assert.Equal((argument, 8116), (argument, (await Run([Graph], $"SELECT NODE_ID_FROM_PARTS(OBJECT_ID(N'dbo.obs_depot'), {argument}) AS a;")).Error));
            Assert.Equal((argument, 8116), (argument, (await Run([Graph], $"SELECT EDGE_ID_FROM_PARTS({argument}, 1) AS a;")).Error));
        }
    }
}
