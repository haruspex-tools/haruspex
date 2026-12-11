using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// A table type's <c>json</c> and <c>vector(n)</c> columns through the generated function: the caller passes a json column's text
/// and a vector column's array, which the row's schema checks and sends as <c>JSON.stringify</c>'s text, as a parameter of the type
/// is (docs/decisions/0196-a-table-type-s-json-or-vector-column-is-json-text-as-its-parameter-is.md). The types are committed
/// before the calls, as a table type created in the calls' transaction deadlocks the call that sends it.
/// </summary>
public partial class MssqlFunctionTests
{
    private const string ProbeRows = "CREATE TYPE outlet.probe_rows AS TABLE (id int NOT NULL, attrs json NULL, embedding vector(3) NOT NULL, hint vector(2) NULL);";

    private const string EchoProbeRows = """
        CREATE PROCEDURE outlet.echo_probe_rows @rows outlet.probe_rows READONLY
        AS
        SELECT id, CAST(attrs AS nvarchar(max)) AS attrs, CAST(embedding AS varchar(max)) AS embedding, CAST(hint AS varchar(max)) AS hint
        FROM @rows ORDER BY id;
        """;

    private const string LongRows = "CREATE TYPE outlet.long_rows AS TABLE (v vector(1998) NOT NULL);";

    private const string MeasureLongRows = "CREATE PROCEDURE outlet.measure_long_rows @rows outlet.long_rows READONLY AS SELECT DATALENGTH(v) AS bytes FROM @rows;";

    private static Dictionary<string, object?> ProbeRow(int id, string? attrs, object? embedding, object? hint) =>
        new() { ["id"] = id, ["attrs"] = attrs, ["embedding"] = embedding, ["hint"] = hint };

    [Fact]
    public async Task A_json_or_vector_column_takes_what_the_caller_passes_and_null_where_the_column_may_be()
    {
        var longest = Enumerable.Range(1, 1998).Select(i => (object)(-1.2345678901234567e-30 * i)).ToArray();

        var responses = await RunWithTypes(
            [ProbeRows, LongRows],
            [EchoProbeRows, MeasureLongRows],
            new GeneratedFunctions.Call("rows", "echoProbeRows", Params(("rows", new[]
            {
                ProbeRow(2, """{"colour":"ünï€😀","sizes":[1,2]}""", new object[] { Greatest, -Greatest, 0.5 }, null),
                ProbeRow(1, null, new object[] { 1, 0, 0 }, new object[] { 0.25, 4 }),
            }))),
            new GeneratedFunctions.Call("longest", "measureLongRows", Params(("rows", new[] { new Dictionary<string, object?> { ["v"] = longest } }))));

        Assert.All(responses, r => Assert.True(r.Error is null, $"{r.Name}: {r.Error}"));

        // Text outside any code page comes back whole: declared varchar, it would be stored as "?" without an error.
        static string? Text(System.Text.Json.JsonElement row, string column) => row.GetProperty(column).GetString();
        Assert.Equal(
            [
                ("1", null, "[1.0000000e+000,0.0000000e+000,0.0000000e+000]", "[2.5000000e-001,4.0000000e+000]"),
                ("2", """{"colour":"ünï€😀","sizes":[1,2]}""", "[3.4028235e+038,-3.4028235e+038,5.0000000e-001]", null),
            ],
            responses[0].Value!.Value.EnumerateArray().Select(r => (r.GetProperty("id").ToString(), Text(r, "attrs"), Text(r, "embedding"), Text(r, "hint"))));

        // A vector of 1998 reals: 8 bytes of header and 4 a real.
        Assert.Equal(8 + (4 * 1998), responses[1].Value!.Value[0].GetProperty("bytes").GetInt32());
    }

    [Theory]
    [InlineData("null where NOT NULL")]
    [InlineData("two items")]
    [InlineData("NaN")]
    [InlineData("past real")]
    [InlineData("a string")]
    [InlineData("the text")]
    [InlineData("the json text null")]
    public async Task A_vector_column_s_value_the_server_would_refuse_is_refused_before_the_connection_is_touched(string what)
    {
        object? embedding = what switch
        {
            "null where NOT NULL" => null,
            "two items" => new object[] { 1, 2 },
            "NaN" => new object[] { new MssqlDriver.JsValue("NaN"), 1, 1 },
            "past real" => new object[] { 340282356779733661637539395458142568448d, 1, 1 },
            "a string" => new object[] { "1", 2, 3 },
            "the text" => "[1,2,3]",
            _ => "null",
        };

        var response = Assert.Single(await RunWithTypes(
            [ProbeRows],
            [EchoProbeRows],
            new GeneratedFunctions.Call(what, "echoProbeRows", Params(("rows", new[] { ProbeRow(1, null, embedding, null) })), Db: "untouchable")));

        var error = response.Error!;
        Assert.Equal(("HaruspexParameterError", "outlet.echo_probe_rows"), (error.Name, error.Procedure));
        Assert.All(error.Issues, i => Assert.Equal(["rows", "0", "embedding"], i.Path.Take(3)));
    }

    [Fact]
    public async Task A_json_column_s_text_is_unchecked_so_text_that_isn_t_json_reaches_the_server_which_refuses_it()
    {
        // Decision 0196: a json column's text is checked by the server alone, as a json parameter's is: 13609, then 8061.
        var response = Assert.Single(await RunWithTypes(
            [ProbeRows],
            [EchoProbeRows],
            new GeneratedFunctions.Call("not json", "echoProbeRows", Params(("rows", new[] { ProbeRow(1, "{colour: teal}", new object[] { 1, 0, 0 }, null) })))));

        var error = response.Error!;
        Assert.Equal([13609, 8061], error.Preceding);
    }
}
