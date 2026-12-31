using System.Text.Json;
using Haruspex.DifferentialTests.Server;
using Haruspex.Emit.Zod;
using Haruspex.Ir;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>What a graph table's id is, where it is NULL, and how it nests: what <c>Typer.GraphIds.cs</c> follows.</summary>
public partial class GraphTableObservationTests
{
    /// <summary>A name of 128 characters, a quote and a control character among them.</summary>
    private static readonly string OddName = "[q\"\u0001" + new string('x', 125) + "]";

    /// <summary>A node table named by 128 characters, a quote and a control character among them.</summary>
    private static readonly string Odd = $"CREATE TABLE dbo.{OddName} (id int NOT NULL) AS NODE;";

    private const string Depot = "{\"type\":\"node\",\"schema\":\"dbo\",\"table\":\"obs_depot\",\"id\":";

    private static readonly bool[] ParseJsonModes = [true, false];

    [Fact]
    public async Task An_id_is_nvarchar_1000_in_the_databases_collation_at_every_compatibility_level()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CS_AS_SC_UTF8");
        await scratch.ExecuteAsync(Graph, token);
        var outcomes = new List<string>();
        foreach (var level in server.Levels(100, 160, 170))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            outcomes.Add($"{level}: {await Read(scratch, """
                SELECT name + ' ' + system_type_name + ' ' + collation_name AS c
                FROM sys.dm_exec_describe_first_result_set(N'SELECT d.$node_id AS n, r.$edge_id AS e, r.$from_id AS f, r.$to_id AS t FROM dbo.obs_depot AS d, dbo.obs_road AS r', NULL, 0)
                ORDER BY column_ordinal;
                """, token)}");
        }

        const string Described = "c: n nvarchar(1000) Latin1_General_100_CS_AS_SC_UTF8;e nvarchar(1000) Latin1_General_100_CS_AS_SC_UTF8;f nvarchar(1000) Latin1_General_100_CS_AS_SC_UTF8;t nvarchar(1000) Latin1_General_100_CS_AS_SC_UTF8";
        Assert.Equal(server.Levels(100, 160, 170).Select(level => $"{level}: {Described}"), outcomes);
    }

    [Fact]
    public async Task An_id_reaches_the_driver_as_json_text_holding_its_object_and_for_json_nests_the_object()
    {
        // Through the driver: a string holding the object, its keys in order, its names escaped, its id a bigint written in full; NULL
        // where the outer join matched nothing. FOR JSON nests the object. The generated Zod accepts each, with parseJSON on and off.
        const string Procedure = """
            CREATE PROCEDURE dbo.obs_graph_read
            AS
            SELECT d.$node_id AS n, r.$edge_id AS e, r.$from_id AS f, r.$to_id AS t, NODE_ID_FROM_PARTS(OBJECT_ID(N'dbo.obs_depot'), CAST(9007199254740993 AS bigint)) AS big
            , y.$node_id AS y
            FROM dbo.obs_depot AS d LEFT JOIN dbo.obs_road AS r ON r.$from_id = d.$node_id LEFT JOIN dbo.obs_yard AS y ON y.id = d.id ORDER BY d.id;
            SELECT d.$node_id AS n, NODE_ID_FROM_PARTS(OBJECT_ID(N'dbo.obs_depot'), CAST(9007199254740993 AS bigint)) AS big FROM dbo.obs_depot AS d WHERE d.id = 1 FOR JSON PATH;
            SELECT o.$node_id AS n FROM dbo.odd AS o;
            """;
        var procedure = Procedure.Replace("dbo.odd", "dbo." + OddName, StringComparison.Ordinal);
        string[] setup = [Graph, Odd, $"INSERT INTO dbo.{OddName} VALUES (1);"];
        var document = InferProcedure.Infer("dbo.*", [("graph.sql", Graph), ("odd.sql", Odd), ("procedure.sql", procedure)]);
        var module = ZodEmitter.Emit(document).Expected();
        var read = document.Objects.Single();
        var calls = ParseJsonModes.Select(parseJson => new MssqlDriver.Call(
            $"parseJSON {(parseJson ? "on" : "off")}",
            parseJson,
            Procedure: read.Id,
            Check: new(read.Name + "Schema", [.. read.Results!.Select(r => r.Encoding == IrEncoding.Json ? "json" : "rowset")], parseJson ? "return result.recordset?.[0] ?? null" : "const text = result.recordset?.[0]?.['JSON_F52E2B61-18A1-11d1-B105-00805F49916B'] ?? ''\nreturn text === '' ? null : JSON.parse(text)"))).ToList();
        var responses = await MssqlDriver.RunAsync(server, module, [.. setup, procedure], calls, TestContext.Current.CancellationToken);

        Assert.All(responses, r => Assert.True(r.Error is null && r.Check is { Success: true }, $"{r.Name}: {r.Error?.Message ?? string.Join("; ", r.Check?.Issues ?? [])}"));
        var rows = responses[1].Recordsets[0].Rows;
        Assert.Equal(
            (Depot + "0}", Depot + "1}", JsonValueKind.Null, JsonValueKind.Null, Depot + "9007199254740993}"),
            (rows[0].GetProperty("n").GetString(), rows[1].GetProperty("n").GetString(), rows[1].GetProperty("e").ValueKind, rows[1].GetProperty("y").ValueKind, rows[0].GetProperty("big").GetString()));
        Assert.Equal(
            ("{\"type\":\"edge\",\"schema\":\"dbo\",\"table\":\"obs_road\",\"id\":0}", Depot + "0}", Depot + "1}"),
            (rows[0].GetProperty("e").GetString(), rows[0].GetProperty("f").GetString(), rows[0].GetProperty("t").GetString()));
        Assert.Equal(
            "[{\"n\":" + Depot + "0},\"big\":" + Depot + "9007199254740993}}]",
            responses[1].Recordsets[1].Rows[0].EnumerateObject().Single().Value.GetString());
        var odd = responses[1].Recordsets[2].Rows[0].GetProperty("n").GetString()!;
        Assert.StartsWith("{\"type\":\"node\",\"schema\":\"dbo\",\"table\":\"q\\\"\\u0001xxx", odd, StringComparison.Ordinal);
        Assert.Equal(128, JsonDocument.Parse(odd).RootElement.GetProperty("table").GetString()!.Length);
    }

    [Fact]
    public async Task An_id_on_the_optional_side_of_an_outer_join_is_null_though_the_metadata_says_not_null()
    {
        const string Query = "SELECT d.$node_id AS n, r.$edge_id AS e FROM dbo.obs_depot AS d LEFT JOIN dbo.obs_road AS r ON r.$from_id = d.$node_id WHERE d.id = 2";
        Assert.Equal("n nvarchar(1000) not null, e nvarchar(1000) not null", await FirstResultSet.DescribeNullability(server, Query, [Graph]));
        Assert.Equal("n,e: " + Depot + "1},null", (await Run([Graph], Query + ";")).ToString());
    }

    [Fact]
    public async Task An_edges_from_and_to_id_are_null_once_its_node_table_is_dropped()
    {
        // The catalogue calls a node's and an edge's id never null, and the ids an edge points at nullable, which they are once the
        // node table is gone.
        Assert.Equal(
            "c: $edge_id 0,$from_id 1,$to_id 1,$node_id 0",
            (await Run([Graph], """
                SELECT STRING_AGG(LEFT(c.name, LEN(c.name) - 33) + N' ' + CAST(c.is_nullable AS nchar(1)), N',') WITHIN GROUP (ORDER BY o.name DESC, c.column_id) AS c
                FROM sys.columns AS c JOIN sys.objects AS o ON o.object_id = c.object_id
                WHERE o.name IN (N'obs_depot', N'obs_road') AND c.graph_type IN (2, 5, 8) AND c.is_hidden = 0;
                """)).ToString());
        Assert.Equal(
            "e,f,t: {\"type\":\"edge\",\"schema\":\"dbo\",\"table\":\"obs_road\",\"id\":0},null,null",
            (await Run([Graph, "DROP SYNONYM dbo.obs_depot_syn; DROP TABLE dbo.obs_depot;"], "SELECT $edge_id AS e, $from_id AS f, $to_id AS t FROM dbo.obs_road;")).ToString());
    }

    [Fact]
    public async Task An_edges_from_id_is_always_a_nodes_and_an_edges_id_there_is_refused()
    {
        Assert.Equal(
            515,
            (await Run([Graph], "INSERT INTO dbo.obs_road ($from_id, $to_id) SELECT r.$edge_id, d.$node_id FROM dbo.obs_road AS r, dbo.obs_depot AS d WHERE d.id = 1;")).Error);
    }

    [Fact]
    public async Task An_ids_names_follow_sp_rename()
    {
        Assert.Equal(
            "n: {\"type\":\"node\",\"schema\":\"dbo\",\"table\":\"obs_moved\",\"id\":0}",
            (await Run([Graph, "EXEC sp_rename N'dbo.obs_depot', N'obs_moved';"], "SELECT $node_id AS n FROM dbo.obs_moved WHERE id = 1;")).ToString());
    }

    [Fact]
    public async Task An_ids_bigint_is_written_in_full_past_two_to_the_fifty_third()
    {
        Assert.Equal(
            "a,b: {\"type\":\"node\",\"schema\":\"dbo\",\"table\":\"obs_depot\",\"id\":9007199254740993},[{\"n\":{\"type\":\"node\",\"schema\":\"dbo\",\"table\":\"obs_depot\",\"id\":9223372036854775807}}]",
            (await Run([Graph], """
                SELECT NODE_ID_FROM_PARTS(OBJECT_ID(N'dbo.obs_depot'), CAST(9007199254740993 AS bigint)) AS a,
                       (SELECT NODE_ID_FROM_PARTS(OBJECT_ID(N'dbo.obs_depot'), CAST(9223372036854775807 AS bigint)) AS n FOR JSON PATH) AS b;
                """)).ToString());
    }

    [Fact]
    public async Task An_id_longer_than_1000_characters_ends_the_batch_with_no_value()
    {
        // A control character is escaped to six characters, so a schema and a table of 79 make an id of 993 characters, and of 80 one
        // past 1000. The server then ends the batch with no message of its own: what came before arrives, no value of the id and nothing
        // after it, and SqlClient reports an error numbered 0.
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        var outcomes = new List<string>();
        foreach (var n in new[] { 79, 80 })
        {
            var name = $"[{new string('\u0001', n)}]";
            await scratch.ExecuteAsync($"CREATE SCHEMA {name};", token);
            await scratch.ExecuteAsync($"CREATE TABLE {name}.{name} (id int NOT NULL) AS NODE; INSERT INTO {name}.{name} VALUES (1);", token);
            outcomes.Add($"{n}: {await Read(scratch, $"SELECT 1 AS a; SELECT LEN($node_id) AS l, ISJSON($node_id) AS j FROM {name}.{name}; SELECT 2 AS b;", token)}");
        }

        Assert.Equal(["79: a: 1 | l,j: 993,1 | b: 2", "80: a: 1 ! 0"], outcomes);
    }

    [Fact]
    public async Task An_id_nests_as_its_object_or_as_escaped_text_as_observed_in_each_place()
    {
        // As the object: FOR JSON, a subquery, a derived table, a CTE, a set operation, CASE, IIF, COALESCE and ISNULL over ids, a
        // conversion to json. As escaped text: a conversion to a string, + N'', STRING_AGG, MAX, an nvarchar variable, a table variable.
        Assert.Equal(
            """
            a: {"p":{"type":"node","schema":"dbo","table":"obs_depot","id":0},"s":{"type":"node","schema":"dbo","table":"obs_depot","id":0},"d":{"type":"node","schema":"dbo","table":"obs_depot","id":0},"c":{"type":"node","schema":"dbo","table":"obs_depot","id":0},"u":{"type":"node","schema":"dbo","table":"obs_depot","id":0},"k":{"type":"node","schema":"dbo","table":"obs_depot","id":0},"i":{"type":"node","schema":"dbo","table":"obs_depot","id":0},"co":{"type":"node","schema":"dbo","table":"obs_depot","id":0},"is":{"type":"node","schema":"dbo","table":"obs_depot","id":0},"t":"{\"type\":\"node\",\"schema\":\"dbo\",\"table\":\"obs_depot\",\"id\":0}","pl":"{\"type\":\"node\",\"schema\":\"dbo\",\"table\":\"obs_depot\",\"id\":0}","sa":"{\"type\":\"node\",\"schema\":\"dbo\",\"table\":\"obs_depot\",\"id\":0}","mx":"{\"type\":\"node\",\"schema\":\"dbo\",\"table\":\"obs_depot\",\"id\":0}","v":"{\"type\":\"node\",\"schema\":\"dbo\",\"table\":\"obs_depot\",\"id\":0}","tv":"{\"type\":\"node\",\"schema\":\"dbo\",\"table\":\"obs_depot\",\"id\":0}"}
            """,
            (await Run([Graph], """
                DECLARE @v nvarchar(1000) = (SELECT $node_id FROM dbo.obs_depot WHERE id = 1);
                DECLARE @t TABLE (x nvarchar(1000) NOT NULL);
                INSERT INTO @t SELECT $node_id FROM dbo.obs_depot WHERE id = 1;
                WITH c AS (SELECT $node_id AS x FROM dbo.obs_depot WHERE id = 1)
                SELECT (SELECT d.$node_id AS p, (SELECT d.$node_id) AS s, x.x AS d, (SELECT c.x FROM c) AS c,
                               (SELECT y FROM (SELECT $node_id FROM dbo.obs_depot WHERE id = 1 UNION ALL SELECT $node_id FROM dbo.obs_depot WHERE id = 1) AS u (y) WHERE y IS NULL OR 1 = 1 ORDER BY y OFFSET 0 ROWS FETCH NEXT 1 ROWS ONLY) AS u,
                               CASE WHEN d.id = 1 THEN d.$node_id ELSE x.x END AS k, IIF(d.id = 1, d.$node_id, x.x) AS i,
                               COALESCE(d.$node_id, x.x) AS co, ISNULL(d.$node_id, x.x) AS [is],
                               CAST(d.$node_id AS nvarchar(1000)) AS t, d.$node_id + N'' AS pl,
                               (SELECT STRING_AGG($node_id, N',') FROM dbo.obs_depot WHERE id = 1) AS sa, (SELECT MAX($node_id) FROM dbo.obs_depot WHERE id = 1) AS mx,
                               @v AS v, (SELECT x FROM @t) AS tv
                        FROM dbo.obs_depot AS d CROSS JOIN (SELECT $node_id AS x FROM dbo.obs_depot WHERE id = 1) AS x
                        WHERE d.id = 1
                        FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS a;
                """)).ToString());

        const string AsJson = "SELECT (SELECT CAST(d.$node_id AS json) AS j FROM dbo.obs_depot AS d WHERE d.id = 1 FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS a;";
        Assert.Equal(server.Has(ServerFeature.JsonType) ? """a: {"j":{"type":"node","schema":"dbo","table":"obs_depot","id":0}}""" : " ! 243", (await Run([Graph], AsJson)).ToString());
    }

    [Fact]
    public async Task Json_object_and_json_array_nest_an_id_as_its_object_or_as_escaped_text_as_the_plan_decides()
    {
        // A bare column is escaped text in json_object; in json_array the id NODE_ID_FROM_PARTS computes is the object and the columns
        // beside it escaped text: the same id, as the object or as text, as the plan decides.
        Assert.Equal(
            "a: {\"n\":\"{\\\"type\\\":\\\"node\\\",\\\"schema\\\":\\\"dbo\\\",\\\"table\\\":\\\"obs_depot\\\",\\\"id\\\":0}\"}",
            (await Run([Graph], "SELECT JSON_OBJECT('n': d.$node_id) AS a FROM dbo.obs_depot AS d WHERE d.id = 1;")).ToString());
        Assert.Equal(
            "a: [{\"type\":\"node\",\"schema\":\"dbo\",\"table\":\"obs_depot\",\"id\":0},\"{\\\"type\\\":\\\"edge\\\",\\\"schema\\\":\\\"dbo\\\",\\\"table\\\":\\\"obs_road\\\",\\\"id\\\":0}\",\"{\\\"type\\\":\\\"node\\\",\\\"schema\\\":\\\"dbo\\\",\\\"table\\\":\\\"obs_depot\\\",\\\"id\\\":1}\"]",
            (await Run([Graph], "SELECT JSON_ARRAY(NODE_ID_FROM_PARTS(OBJECT_ID(N'dbo.obs_depot'), 0), r.$edge_id, r.$to_id) AS a FROM dbo.obs_road AS r;")).ToString());
    }

    [Fact]
    public async Task A_string_beside_an_id_in_coalesce_or_isnull_is_written_into_for_json_as_it_is()
    {
        // Unquoted: x is no JSON, and {"a":1} is an object only because the text happens to be one.
        Assert.Equal(
            "a: {\"c\":x,\"i\":{\"a\":1}}",
            (await Run([Graph, "DROP SYNONYM dbo.obs_depot_syn; DROP TABLE dbo.obs_depot;"], """
                SELECT (SELECT COALESCE(r.$from_id, N'x') AS c, ISNULL(r.$from_id, N'{"a":1}') AS i FROM dbo.obs_road AS r FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS a;
                """)).ToString());
    }

    [Fact]
    public async Task Output_reads_the_ids_of_the_rows_a_write_inserts_and_deletes()
    {
        // inserted and deleted hold a node's and an edge's ids as their table does, $from_id nullable there too; through the driver,
        // each a string holding the object, which the generated Zod accepts.
        const string Procedure = """
            CREATE PROCEDURE dbo.obs_graph_write
            AS
            INSERT INTO dbo.obs_depot (id) OUTPUT inserted.$node_id AS n VALUES (3);
            INSERT INTO dbo.obs_road ($from_id, $to_id, km) OUTPUT inserted.$edge_id AS e, inserted.$from_id AS f
            SELECT a.$node_id, b.$node_id, 1 FROM dbo.obs_depot AS a, dbo.obs_depot AS b WHERE a.id = 3 AND b.id = 1;
            UPDATE dbo.obs_road SET km = 2 OUTPUT inserted.$edge_id AS e, deleted.$to_id AS t WHERE km = 1;
            DELETE FROM dbo.obs_road OUTPUT deleted.$edge_id AS e, deleted.$from_id AS f WHERE km = 2;
            DELETE FROM dbo.obs_depot OUTPUT deleted.$node_id AS n WHERE id = 3;
            """;
        var document = InferProcedure.Infer("dbo.*", [("graph.sql", Graph), ("procedure.sql", Procedure)]);
        var module = ZodEmitter.Emit(document).Expected();
        var write = document.Objects.Single();
        var call = new MssqlDriver.Call(
            "write",
            false,
            Procedure: write.Id,
            Check: new(write.Name + "Schema", [.. write.Results!.Select(_ => "rowset")], "return null"));
        var responses = await MssqlDriver.RunAsync(server, module, [Graph, Procedure], [call], TestContext.Current.CancellationToken);

        var response = Assert.Single(responses);
        Assert.True(response.Error is null && response.Check is { Success: true }, response.Error?.Message ?? string.Join("; ", response.Check?.Issues ?? []));
        const string Edge = "{\"type\":\"edge\",\"schema\":\"dbo\",\"table\":\"obs_road\",\"id\":1}";
        Assert.Equal(
            [Depot + "2}", Edge + "|" + Depot + "2}", Edge + "|" + Depot + "0}", Edge + "|" + Depot + "2}", Depot + "2}"],
            response.Recordsets.Select(r => string.Join("|", r.Rows[0].EnumerateObject().Select(p => p.Value.GetString()))));
    }

    /// <summary>The outcome of a batch in a scratch database, as <see cref="ObservedCall.Read"/> gives it.</summary>
    private static async Task<string> Read(ScratchDatabase scratch, string batch, CancellationToken token)
    {
        await using var connection = await scratch.OpenAsync(token);
#pragma warning disable CA2100 // Observation tests' own batches.
        await using var command = new SqlCommand(batch, connection);
#pragma warning restore CA2100
        return (await ObservedCall.Read(command, errorsAsMessages: false, token)).ToString();
    }
}
