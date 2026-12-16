using System.Text;
using System.Text.Json;
using Haruspex.Cli;
using Haruspex.DifferentialTests.Server;
using Haruspex.Ir;

namespace Haruspex.DifferentialTests;

/// <summary>
/// A parameter declared to hold JSON of a schema, through the generated function: the caller passes the value, which is checked
/// against the schema, serialised with <c>JSON.stringify</c> (for <c>varchar</c>, every character past ASCII escaped), and the text
/// checked against the parameter's type before anything is sent (docs/decisions/0143-a-parameter-s-json-may-be-declared.md,
/// docs/decisions/0145-varchar-json-is-read-through-its-code-page.md).
/// </summary>
public partial class MssqlFunctionTests
{
    private const string Order = """
        { "type": "object", "required": ["mode"], "properties": {
            "mode": { "enum": ["fast", "standard"] },
            "note": { "type": "string" } } }
        """;

    private const string ReadOrder = """
        CREATE PROCEDURE outlet.read_order @order nvarchar(60), @label varchar(60) = NULL
        AS SELECT json_value(@order, '$.mode') AS mode, @order AS sent, json_value(@label, '$.note') AS label;
        """;

    /// <summary>The database module of <see cref="ReadOrder"/>, its <c>@order</c> and <c>@label</c> declared to hold JSON of <see cref="Order"/>.</summary>
    private static IrDocument Declared()
    {
        using var dir = new TempDirectory();
        dir.File("db/schema.sql", "CREATE SCHEMA outlet;");
        dir.File("db/read_order.sql", ReadOrder);
        dir.File("schemas/order.schema.json", Order);
        var project = SqlProject.Load(Path.Combine(dir.Path, "db"));
        Assert.Empty(project.Diagnostics);
        var config = ConfigReader.Read(
            Encoding.UTF8.GetBytes("""{ "parameters": { "outlet.read_order.@order": { "jsonSchema": "schemas/order.schema.json" }, "outlet.read_order.@label": { "jsonSchema": "schemas/order.schema.json" } } }"""),
            Path.Combine(dir.Path, "haruspex.json"),
            dir.Path).Expected();
        return project.Infer(project.Procedures, config).Expected();
    }

    [Fact]
    public async Task A_declared_parameter_takes_the_value_and_sends_its_json_text()
    {
        var response = Assert.Single(await Run(Declared(), [ReadOrder], new GeneratedFunctions.Call("call", "readOrder", Params(("order", Params(("mode", "fast"), ("note", "x")))))));

        Assert.Null(response.Error);
        Assert.Equal("""{"mode":"fast","note":"x"}""", response.Value!.Value[0].GetProperty("sent").GetString());
    }

    [Fact]
    public async Task A_declared_parameter_takes_null_and_sends_null()
    {
        var response = Assert.Single(await Run(Declared(), [ReadOrder], new GeneratedFunctions.Call("call", "readOrder", Params(("order", null)))));

        Assert.Null(response.Error);
        Assert.Equal("""[{"mode":null,"sent":null,"label":null}]""", JsonSerializer.Serialize(response.Value));
    }

    [Fact]
    public async Task A_value_its_schema_refuses_is_refused_before_the_connection_is_touched()
    {
        var response = Assert.Single(await Run(Declared(), [ReadOrder], new GeneratedFunctions.Call("wrong", "readOrder", Params(("order", Params(("mode", "slow")))), Db: "untouchable")));

        var error = response.Error!;
        Assert.Equal(("HaruspexParameterError", "outlet.read_order"), (error.Name, error.Procedure));
        Assert.Equal(["order.mode"], error.Issues.Select(i => string.Join(".", i.Path)));
    }

    [Fact]
    public async Task Json_text_longer_than_the_parameter_s_type_is_refused_since_the_server_would_cut_it_short()
    {
        // {"mode":"fast","note":"…"} with 36 characters of note is 61: one more than nvarchar(60) keeps, which would cut it into text that isn't JSON.
        var response = Assert.Single(await Run(Declared(), [ReadOrder], new GeneratedFunctions.Call("long", "readOrder", Params(("order", Params(("mode", "fast"), ("note", new string('n', 36))))), Db: "untouchable")));

        var error = response.Error!;
        Assert.True(error.Name == "HaruspexParameterError", error.Message);
        Assert.Equal(["order"], error.Issues.Select(i => string.Join(".", i.Path)));
    }

    [Fact]
    public async Task A_varchar_parameter_s_json_escapes_what_its_code_page_lacks_so_it_arrives_intact()
    {
        // Sent as itself, ā through the driver into code page 1252 is ? (observed by ANN2), and an emoji ??. Escaped, each UTF-16
        // unit is ASCII, which every code page keeps, and json_value reads the escapes back as the characters
        // (docs/decisions/0145-varchar-json-is-read-through-its-code-page.md).
        var response = Assert.Single(await Run(Declared(), [ReadOrder], new GeneratedFunctions.Call("code page", "readOrder", Params(("order", null), ("label", Params(("mode", "fast"), ("note", "ā😀")))))));

        Assert.Null(response.Error);
        Assert.Equal("ā😀", response.Value!.Value[0].GetProperty("label").GetString());
    }

    [Fact]
    public async Task A_varchar_parameter_s_length_is_checked_on_the_escaped_text()
    {
        // {"mode":"fast","note":"…"} is 25 characters and each ā escaped is 6: six of them make 61, one more than varchar(60)
        // keeps, though unescaped they would make 31.
        var response = Assert.Single(await Run(Declared(), [ReadOrder], new GeneratedFunctions.Call("escaped", "readOrder", Params(("order", null), ("label", Params(("mode", "fast"), ("note", new string('ā', 6))))), Db: "untouchable")));
        var fits = Assert.Single(await Run(Declared(), [ReadOrder], new GeneratedFunctions.Call("fits", "readOrder", Params(("order", null), ("label", Params(("mode", "fast"), ("note", new string('ā', 5))))))));

        var error = response.Error!;
        Assert.True(error.Name == "HaruspexParameterError", error.Message);
        Assert.Equal(["label"], error.Issues.Select(i => string.Join(".", i.Path)));
        Assert.Null(fits.Error);
        Assert.Equal(new string('ā', 5), fits.Value!.Value[0].GetProperty("label").GetString());
    }

    /// <summary>
    /// An open object's own <c>toJSON</c> is kept by the schema's copy, and <c>JSON.stringify</c> would send what it gives in place of every key
    /// checked: <c>{}</c>, so that <c>json_value(@order, '$.mode')</c>, which the IR says is never null, read null. The value is refused before
    /// the connection, in both libraries, for an <c>nvarchar</c> and a <c>varchar</c> parameter, and the same object without it is sent
    /// as itself (<c>TypeScriptHelpers.SentJsonHelper</c>).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_object_whose_toJSON_would_send_other_JSON_than_was_checked_is_refused_before_the_connection(bool valibot)
    {
        Dictionary<string, object?> Expression(string value) => Params(("expression", value));
        GeneratedFunctions.Call Refused(string name, string parameter, string value) =>
            new(name, "readOrder", parameter == "order" ? Params(("order", Expression(value))) : Params(("order", null), ("label", Expression(value))), Db: "untouchable");

        var responses = await GeneratedFunctions.RunAsync(
            server,
            Declared(),
            [Schema, ReadOrder],
            [
                Refused("empty", "order", "{ mode: 'fast', toJSON: () => ({}) }"),
                Refused("other", "order", "{ mode: 'fast', toJSON: () => ({ mode: 'slow' }) }"),
                Refused("date", "order", "{ mode: 'fast', note: 'x', when: new Date(0) }"),
                Refused("bigint", "order", "{ mode: 'fast', count: { of: 1n } }"),
                Refused("empty, varchar", "label", "{ mode: 'fast', toJSON: () => ({}) }"),
                new("plain", "readOrder", Params(("order", Expression("{ mode: 'fast', note: 'x' }")))),
            ],
            TestContext.Current.CancellationToken,
            valibot: valibot);

        Assert.Equal(
            [
                "empty: order: Expected a value that can be sent as JSON: the value has a toJSON, which would send other JSON than the value checked",
                "other: order: Expected a value that can be sent as JSON: the value has a toJSON, which would send other JSON than the value checked",
                "date: order: Expected a value that can be sent as JSON: the value at [\"when\"] has a toJSON, which would send other JSON than the value checked",
                "bigint: order: Expected a value that can be sent as JSON: the value at [\"count\"][\"of\"] is a bigint, which JSON can't hold",
                "empty, varchar: label: Expected a value that can be sent as JSON: the value has a toJSON, which would send other JSON than the value checked",
            ],
            responses.Take(5).Select(r => $"{r.Name}: {(r.Error is { Name: "HaruspexParameterError" } error ? string.Join(" | ", error.Issues.Select(i => string.Join(".", i.Path) + ": " + i.Message)) : r.Error?.Message ?? "sent")}"));
        Assert.Null(responses[5].Error);
        Assert.Equal("""{"mode":"fast","note":"x"}""", responses[5].Value!.Value[0].GetProperty("sent").GetString());
    }

    private const string CountBays = """
        CREATE PROCEDURE outlet.count_bays @load nvarchar(200)
        AS SELECT bays, tonnes FROM OPENJSON(@load) WITH (bays tinyint '$.bays', tonnes decimal(38,0) '$.tonnes');
        """;

    /// <summary>
    /// The database module of <see cref="CountBays"/>, its <c>@load</c> declared with bounds: <c>tinyint</c>'s range, as 0183's remedy
    /// writes it, and 6n-e's remedy bound at 21 integer digits, the greatest double under 1e21, which <c>JSON.stringify</c> writes as
    /// a number past it.
    /// </summary>
    private static IrDocument Bounded()
    {
        using var dir = new TempDirectory();
        dir.File("db/schema.sql", "CREATE SCHEMA outlet;");
        dir.File("db/count_bays.sql", CountBays);
        dir.File("schemas/load.schema.json", """
            { "type": "object", "required": ["bays"], "properties": {
                "bays": { "type": "integer", "minimum": 0, "exclusiveMaximum": 256 },
                "tonnes": { "type": "number", "minimum": -999999999999999868928, "maximum": 999999999999999868928 } } }
            """);
        var project = SqlProject.Load(Path.Combine(dir.Path, "db"));
        Assert.Empty(project.Diagnostics);
        var config = ConfigReader.Read(Encoding.UTF8.GetBytes("""{ "parameters": { "outlet.count_bays.@load": { "jsonSchema": "schemas/load.schema.json" } } }"""), Path.Combine(dir.Path, "haruspex.json"), dir.Path).Expected();
        return project.Infer(project.Procedures, config).Expected();
    }

    /// <summary>
    /// A declared bound is checked before anything is sent: a value inside it reaches the server, and one past it is refused with no
    /// connection touched (docs/decisions/0189-a-declared-parameter-s-bounds-are-checked-before-it-is-sent.md). The double nearest
    /// 999999999999999868928 is that number, but <c>JSON.stringify</c> writes it 999999999999999900000, which the declaration refuses,
    /// so the generated check refuses it; the double below it is written 999999999999999700000, which it allows.
    /// </summary>
    [Fact]
    public async Task A_declared_bound_lets_a_value_inside_it_reach_the_server_and_refuses_one_past_it_before_the_connection()
    {
        var module = Bounded();
        var inside = Assert.Single(await Run(module, [CountBays], new GeneratedFunctions.Call("inside", "countBays", Params(("load", Params(("bays", 255), ("tonnes", 999999999999999737856d)))))));
        var past = await Run(
            module,
            [CountBays],
            new GeneratedFunctions.Call("bays", "countBays", Params(("load", Params(("bays", 256)))), Db: "untouchable"),
            new GeneratedFunctions.Call("tonnes", "countBays", Params(("load", Params(("bays", 0), ("tonnes", 999999999999999868928d)))), Db: "untouchable"));

        Assert.Null(inside.Error);
        Assert.Equal(255, inside.Value!.Value[0].GetProperty("bays").GetInt32());
        Assert.Equal(
            [("HaruspexParameterError", "load.bays"), ("HaruspexParameterError", "load.tonnes")],
            past.Select(r => (r.Error!.Name, string.Join(".", Assert.Single(r.Error.Issues).Path))));
    }

    private const string WeighAxles = """
        CREATE PROCEDURE outlet.weigh_axles @load nvarchar(200)
        AS SELECT CONVERT(varchar(40), axles) AS axles FROM OPENJSON(@load) WITH (axles decimal(38,0) '$.axles');
        """;

    /// <summary>
    /// A declared integer is checked whole before anything is sent, at any size
    /// (docs/decisions/0190-a-declared-integer-is-checked-whole-before-it-is-sent.md): 2^60, which <c>.int()</c> would refuse, reaches
    /// the server as <c>JSON.stringify</c> writes it, and is stored exactly; 1.5, which the <c>decimal(38,0)</c> column would round to 2
    /// without an error (<c>DeclaredIntegerObservationTests</c>), is refused with no connection touched.
    /// </summary>
    [Fact]
    public async Task A_declared_integer_lets_a_whole_number_past_2_53_reach_the_server_and_refuses_a_fraction_before_the_connection()
    {
        using var dir = new TempDirectory();
        dir.File("db/schema.sql", "CREATE SCHEMA outlet;");
        dir.File("db/weigh_axles.sql", WeighAxles);
        dir.File("schemas/load.schema.json", """{ "type": "object", "required": ["axles"], "properties": { "axles": { "type": "integer" } } }""");
        var project = SqlProject.Load(Path.Combine(dir.Path, "db"));
        Assert.Empty(project.Diagnostics);
        var config = ConfigReader.Read(Encoding.UTF8.GetBytes("""{ "parameters": { "outlet.weigh_axles.@load": { "jsonSchema": "schemas/load.schema.json" } } }"""), Path.Combine(dir.Path, "haruspex.json"), dir.Path).Expected();
        var module = project.Infer(project.Procedures, config).Expected();

        var whole = Assert.Single(await Run(module, [WeighAxles], new GeneratedFunctions.Call("whole", "weighAxles", Params(("load", Params(("axles", 1152921504606846976d)))))));
        var fraction = Assert.Single(await Run(module, [WeighAxles], new GeneratedFunctions.Call("fraction", "weighAxles", Params(("load", Params(("axles", 1.5)))), Db: "untouchable")));

        Assert.Null(whole.Error);
        Assert.Equal("1152921504606847000", whole.Value!.Value[0].GetProperty("axles").GetString());
        Assert.Equal(("HaruspexParameterError", "load.axles"), (fraction.Error!.Name, string.Join(".", Assert.Single(fraction.Error.Issues).Path)));
    }

    private const string PriceTicket = """
        CREATE PROCEDURE outlet.price_ticket @ticket nvarchar(200)
        AS SELECT CONVERT(varchar(40), price) AS price FROM OPENJSON(@ticket) WITH (price decimal(9,2) '$.price');
        """;

    /// <summary>
    /// A declared step is checked before anything is sent, exactly on the text <c>JSON.stringify</c> writes
    /// (docs/decisions/0194-a-declared-step-is-checked-before-it-is-sent.md): 1.07, a multiple of 0.01, reaches the server and is
    /// stored unchanged; 1.005, which the <c>decimal(9,2)</c> column would round to 1.01 without an error
    /// (<c>DeclaredRoundingObservationTests</c>), and 1.0500000000000003, which Zod's own <c>.multipleOf(0.01)</c> takes and the
    /// column would round to 1.05, are refused with no connection touched.
    /// </summary>
    [Fact]
    public async Task A_declared_step_lets_a_multiple_reach_the_server_unchanged_and_refuses_another_number_before_the_connection()
    {
        using var dir = new TempDirectory();
        dir.File("db/schema.sql", "CREATE SCHEMA outlet;");
        dir.File("db/price_ticket.sql", PriceTicket);
        dir.File("schemas/ticket.schema.json", """{ "type": "object", "required": ["price"], "properties": { "price": { "type": "number", "minimum": 0, "maximum": 9999999.99, "multipleOf": 0.01 } } }""");
        var project = SqlProject.Load(Path.Combine(dir.Path, "db"));
        Assert.Empty(project.Diagnostics);
        var config = ConfigReader.Read(Encoding.UTF8.GetBytes("""{ "parameters": { "outlet.price_ticket.@ticket": { "jsonSchema": "schemas/ticket.schema.json" } } }"""), Path.Combine(dir.Path, "haruspex.json"), dir.Path).Expected();
        var module = project.Infer(project.Procedures, config).Expected();

        var multiple = Assert.Single(await Run(module, [PriceTicket], new GeneratedFunctions.Call("multiple", "priceTicket", Params(("ticket", Params(("price", 1.07)))))));
        var refused = await Run(
            module,
            [PriceTicket],
            new GeneratedFunctions.Call("half", "priceTicket", Params(("ticket", Params(("price", 1.005)))), Db: "untouchable"),
            new GeneratedFunctions.Call("near", "priceTicket", Params(("ticket", Params(("price", 1.0500000000000003)))), Db: "untouchable"));

        Assert.Null(multiple.Error);
        Assert.Equal("1.07", multiple.Value!.Value[0].GetProperty("price").GetString());
        Assert.Equal(
            [("HaruspexParameterError", "ticket.price"), ("HaruspexParameterError", "ticket.price")],
            refused.Select(r => (r.Error!.Name, string.Join(".", Assert.Single(r.Error.Issues).Path))));
    }

    private const string LogRate = """
        CREATE PROCEDURE outlet.log_rate @reading json
        AS SELECT CAST(@reading AS nvarchar(max)) AS kept;
        """;

    /// <summary>
    /// A <c>json</c> parameter's text is checked before anything is sent for a number the type would change or refuse
    /// (docs/decisions/0195-a-json-parameter-s-numbers-are-checked-as-the-json-type-keeps-them.md): 0.1, 1.5e-7 and 1e23 reach the server
    /// and are kept as the same doubles, in the type's own spelling; 1e-11, which the type would keep as 0, 1e29, which it refuses
    /// (error 1007), and 3.8e22 and 9.5e21, which it would keep as the doubles below them
    /// (docs/decisions/0214-a-json-number-is-judged-by-what-the-type-keeps-of-it.md), are refused at the parameter with a database name that can't be reached, so with no connection touched.
    /// </summary>
    [Fact]
    public async Task A_json_parameter_lets_a_number_the_type_keeps_reach_the_server_and_refuses_another_before_the_connection()
    {
        using var dir = new TempDirectory();
        dir.File("db/schema.sql", "CREATE SCHEMA outlet;");
        dir.File("db/log_rate.sql", LogRate);
        dir.File("schemas/reading.schema.json", """{ "type": "object", "required": ["rate"], "properties": { "rate": { "type": "number" } } }""");
        var project = SqlProject.Load(Path.Combine(dir.Path, "db"));
        Assert.Empty(project.Diagnostics);
        var config = ConfigReader.Read(Encoding.UTF8.GetBytes("""{ "parameters": { "outlet.log_rate.@reading": { "jsonSchema": "schemas/reading.schema.json" } } }"""), Path.Combine(dir.Path, "haruspex.json"), dir.Path).Expected();
        var module = project.Infer(project.Procedures, config).Expected();

        var kept = await Run(
            module,
            [LogRate],
            new GeneratedFunctions.Call("tenth", "logRate", Params(("reading", Params(("rate", 0.1))))),
            new GeneratedFunctions.Call("small", "logRate", Params(("reading", Params(("rate", 1.5e-7))))),
            new GeneratedFunctions.Call("large", "logRate", Params(("reading", Params(("rate", 1e23))))));
        var refused = await Run(
            module,
            [LogRate],
            new GeneratedFunctions.Call("rounded", "logRate", Params(("reading", Params(("rate", 1e-11)))), Db: "untouchable"),
            new GeneratedFunctions.Call("past", "logRate", Params(("reading", Params(("rate", 1e29)))), Db: "untouchable"),
            new GeneratedFunctions.Call("halfway", "logRate", Params(("reading", Params(("rate", 3.8e22)))), Db: "untouchable"),
            new GeneratedFunctions.Call("halfway", "logRate", Params(("reading", Params(("rate", 9.5e21)))), Db: "untouchable"));

        Assert.All(kept, k => Assert.Null(k.Error));
        Assert.Equal(
            ["{\"rate\":0.1}", "{\"rate\":0.0000001500}", "{\"rate\":99999999999999991611392.0000000000}"],
            kept.Select(k => k.Value!.Value[0].GetProperty("kept").GetString()));
        Assert.Equal(
            Enumerable.Repeat(("HaruspexParameterError", "reading"), 4),
            refused.Select(r => (r.Error!.Name, string.Join(".", Assert.Single(r.Error.Issues).Path))));
    }

    private const string ReadBadge = """
        CREATE PROCEDURE outlet.read_badge @badge varchar(200) AS
        IF @badge IS NULL RETURN;
        SELECT json_value(@badge, N'$."café"') AS cafe, json_value(@badge, N'$.o."Ω"') AS omega;
        """;

    [Fact]
    public async Task A_varchar_parameter_s_keys_are_sent_as_written_so_a_path_finds_one_its_code_page_holds()
    {
        // A path never finds a key written as an escape (observed by ann3-review), so keys are sent as themselves: café, which code
        // page 1252 holds, arrives intact and is found; Ω, which it lacks, arrives as O, and the read side types it as optional. The
        // read of café is still nullable: another caller may send its é as an escape, which no path finds
        // (docs/decisions/0147-a-key-a-writer-may-escape-may-be-missing-from-a-path.md).
        using var dir = new TempDirectory();
        dir.File("db/schema.sql", "CREATE SCHEMA outlet;");
        dir.File("db/read_badge.sql", ReadBadge);
        dir.File("schemas/badge.schema.json", """
            { "type": "object", "required": ["café", "o"], "properties": {
                "café": { "type": "string", "maxLength": 10 },
                "o": { "type": "object", "required": ["Ω"], "properties": { "Ω": { "type": "string" } } } } }
            """);
        var project = SqlProject.Load(Path.Combine(dir.Path, "db"), "SQL_Latin1_General_CP1_CI_AS");
        var config = ConfigReader.Read(Encoding.UTF8.GetBytes("""{ "parameters": { "outlet.read_badge.@badge": { "jsonSchema": "schemas/badge.schema.json" } } }"""), Path.Combine(dir.Path, "haruspex.json"), dir.Path).Expected();
        var doc = project.Infer(project.Procedures, config).Expected();

        var response = Assert.Single(await Run(doc, [ReadBadge], new GeneratedFunctions.Call("keys", "readBadge", Params(("badge", Params(("café", "ā"), ("o", Params(("Ω", "p")))))))));

        Assert.Null(response.Error);
        Assert.Equal("ā", response.Value!.Value[0].GetProperty("cafe").GetString());
        Assert.Equal(JsonValueKind.Null, response.Value!.Value[0].GetProperty("omega").ValueKind);
        Assert.True(IrNavigation.Field(doc, "cafe").Nullable);
        Assert.True(IrNavigation.Field(doc, "omega").Nullable);
    }
}
