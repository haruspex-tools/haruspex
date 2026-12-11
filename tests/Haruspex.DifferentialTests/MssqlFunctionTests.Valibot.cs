using System.Text;
using System.Text.Json;
using Haruspex.Cli;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// The generated functions with the Valibot module beside them, as <c>"emit": ["valibot", "mssql"]</c> writes it: they check through
/// Standard Schema, which Valibot implements as Zod does, so a table-valued parameter's rows and a <c>json</c> parameter's numbers are
/// sent, or refused before anything is, as they are over the Zod module (docs/decisions/0197-a-valibot-module-beside-the-zod-one.md).
/// </summary>
public partial class MssqlFunctionTests
{
    [Fact]
    public async Task Over_valibot_a_table_valued_parameter_is_sent_as_rows_of_its_type_in_the_type_s_order()
    {
        var responses = await RunWithTypes(
            true,
            [LineList],
            [AddLines],
            new GeneratedFunctions.Call("rows", "addLines", Params(("order_id", 7), ("lines", new[] { Line(2, 5, null), Line(1, 3, "gift") }))),
            new GeneratedFunctions.Call("empty", "addLines", Params(("order_id", 7), ("lines", Array.Empty<object>()))),
            new GeneratedFunctions.Call("left out", "addLines", Params(("order_id", 7))));

        Assert.All(responses, r => Assert.Null(r.Error));
        Assert.Equal(
            """[{"order_id":7,"note":"gift","qty":3,"product_id":1},{"order_id":7,"note":null,"qty":5,"product_id":2}]""",
            JsonSerializer.Serialize(responses[0].Value));
        Assert.Equal("[]", JsonSerializer.Serialize(responses[1].Value));
        Assert.Equal("[]", JsonSerializer.Serialize(responses[2].Value));
    }

    [Fact]
    public async Task Over_valibot_a_row_the_type_refuses_is_refused_before_anything_is_sent_naming_the_row_and_column()
    {
        var missing = new Dictionary<string, object?> { ["product_id"] = 1, ["qty"] = 1 };
        var extra = new Dictionary<string, object?>(Line(1, 1, null)) { ["colour"] = "red" };
        var responses = await RunWithTypes(
            true,
            [LineList],
            [AddLines],
            new GeneratedFunctions.Call("missing", "addLines", Params(("order_id", 1), ("lines", new[] { missing })), Db: "untouchable"),
            new GeneratedFunctions.Call("null qty", "addLines", Params(("order_id", 1), ("lines", new[] { new Dictionary<string, object?> { ["product_id"] = 1, ["qty"] = null, ["note"] = null } })), Db: "untouchable"),
            new GeneratedFunctions.Call("qty 0", "addLines", Params(("order_id", 1), ("lines", new[] { Line(1, 0, null) })), Db: "untouchable"),
            new GeneratedFunctions.Call("long note", "addLines", Params(("order_id", 1), ("lines", new[] { Line(1, 1, new string('x', 21)) })), Db: "untouchable"),
            new GeneratedFunctions.Call("extra", "addLines", Params(("order_id", 1), ("lines", new[] { extra })), Db: "untouchable"),
            new GeneratedFunctions.Call("null", "addLines", Params(("order_id", 1), ("lines", null)), Db: "untouchable"));

        Assert.All(responses, r => Assert.Equal("HaruspexParameterError", r.Error?.Name));
        Assert.Equal(
            ["lines.0.note", "lines.0.qty", "lines.0.qty", "lines.0.note", "lines.0.colour", "lines"],
            responses.Select(r => string.Join(".", Assert.Single(r.Error!.Issues).Path)));
    }

    [Fact]
    public async Task Over_valibot_a_json_parameter_lets_a_number_the_type_keeps_reach_the_server_and_refuses_another_before_the_connection()
    {
        using var dir = new TempDirectory();
        dir.File("db/schema.sql", "CREATE SCHEMA outlet;");
        dir.File("db/log_rate.sql", LogRate);
        dir.File("schemas/reading.schema.json", """{ "type": "object", "required": ["rate"], "properties": { "rate": { "type": "number" } } }""");
        var project = SqlProject.Load(Path.Combine(dir.Path, "db"));
        Assert.Empty(project.Diagnostics);
        var config = ConfigReader.Read(Encoding.UTF8.GetBytes("""{ "parameters": { "outlet.log_rate.@reading": { "jsonSchema": "schemas/reading.schema.json" } } }"""), Path.Combine(dir.Path, "haruspex.json"), dir.Path).Expected();
        var module = project.Infer(project.Procedures, config).Expected();
        var token = TestContext.Current.CancellationToken;

        var kept = await GeneratedFunctions.RunAsync(
            server,
            module,
            [Schema, LogRate],
            [
                new GeneratedFunctions.Call("tenth", "logRate", Params(("reading", Params(("rate", 0.1))))),
                new GeneratedFunctions.Call("small", "logRate", Params(("reading", Params(("rate", 1.5e-7))))),
                new GeneratedFunctions.Call("large", "logRate", Params(("reading", Params(("rate", 1e23))))),
            ],
            token,
            valibot: true);
        var refused = await GeneratedFunctions.RunAsync(
            server,
            module,
            [Schema, LogRate],
            [
                new GeneratedFunctions.Call("rounded", "logRate", Params(("reading", Params(("rate", 1e-11)))), Db: "untouchable"),
                new GeneratedFunctions.Call("past", "logRate", Params(("reading", Params(("rate", 1e29)))), Db: "untouchable"),
            ],
            token,
            valibot: true);

        Assert.All(kept, k => Assert.Null(k.Error));
        Assert.Equal(
            ["{\"rate\":0.1}", "{\"rate\":0.0000001500}", "{\"rate\":99999999999999991611392.0000000000}"],
            kept.Select(k => k.Value!.Value[0].GetProperty("kept").GetString()));
        Assert.Equal(
            [("HaruspexParameterError", "reading"), ("HaruspexParameterError", "reading")],
            refused.Select(r => (r.Error!.Name, string.Join(".", Assert.Single(r.Error.Issues).Path))));
    }
}
