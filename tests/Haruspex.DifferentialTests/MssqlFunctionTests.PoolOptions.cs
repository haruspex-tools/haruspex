using System.Text.Json;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What the pool's options change in a generated function's call: nothing of its rows or its errors under <c>stream</c> and <c>arrayRowMode</c>, and
/// under <c>parseJSON</c> only who finds that a <c>FOR JSON</c> result isn't JSON.
/// </summary>
public partial class MssqlFunctionTests
{
    private const string Crossings = """
        CREATE PROCEDURE outlet.crossings @many bit
        AS
        SELECT v.n AS berth FROM (VALUES (1), (2)) AS v (n) WHERE @many = 1 OR v.n = 1 FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;
        """;

    private const string CrossingAndTide = """
        CREATE PROCEDURE outlet.crossing_and_tide
        AS
        SELECT 4 AS tide;
        SELECT v.n AS berth FROM (VALUES (1), (2)) AS v (n) FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;
        """;

    private const string Berths = """
        CREATE PROCEDURE outlet.berths @fail bit
        AS
        IF @fail = 1 THROW 50001, 'no berth', 1;
        SELECT 1 AS berth UNION ALL SELECT 2 ORDER BY berth;
        """;

    [Fact]
    public async Task Json_of_several_objects_is_a_result_error_that_never_shows_the_text_and_the_driver_s_own_where_it_parses_json()
    {
        string[] procedures = [Crossings, CrossingAndTide];
        var responses = await Run(
            Module(procedures),
            procedures,
            new("one", "crossings", Params(("many", false))),
            new("one, parsed", "crossings", Params(("many", false)), ParseJson: true),
            new("two", "crossings", Params(("many", true))),
            new("two, parsed", "crossings", Params(("many", true)), ParseJson: true),
            new("of two sets", "crossingAndTide"));

        Assert.All(responses.Take(2), r => Assert.Equal("""{"berth":1}""", Compact(r)));
        const string Message = "Expected one JSON value, received text that is not: a query WITHOUT_ARRAY_WRAPPER returned more than one row, or a FOR JSON query failed partway and a CATCH hid its error";
        Assert.Equal(("HaruspexResultError", "result", "outlet.crossings", "the results", $"outlet.crossings, the results: {Message}"), Told(responses[2]));
        Assert.Equal((true, "EJSON", null, null), (responses[3].Error!.IsRequestError, responses[3].Error!.Code, responses[3].Error!.Number, responses[3].Error!.ProcName));
        Assert.Equal(("HaruspexResultError", "result", "outlet.crossing_and_tide", "the results", $"outlet.crossing_and_tide, the results: result set 2: {Message}"), Told(responses[4]));

        static (string, string?, string?, string?, string) Told(GeneratedFunctions.Response response) =>
            (response.Error!.Name, response.Error.Kind, response.Error.Procedure, response.Error.Part, response.Error.Message);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task A_function_reads_the_same_whatever_the_pool_s_stream_and_array_row_mode_are(bool stream, bool arrayRowMode)
    {
        var responses = await Run(
            Module(Berths),
            [Berths],
            new("rows", "berths", Params(("fail", false)), Stream: stream, ArrayRowMode: arrayRowMode),
            new("error", "berths", Params(("fail", true)), Stream: stream, ArrayRowMode: arrayRowMode));

        Assert.Equal("""[{"berth":1},{"berth":2}]""", Compact(responses[0]));
        Assert.Equal((true, 50001), (responses[1].Error?.IsRequestError, responses[1].Error?.Number));
    }

    [Fact]
    public async Task An_output_parameter_with_a_default_comes_back_only_when_it_is_given_a_value()
    {
        const string Stamp = "CREATE PROCEDURE outlet.stamp @n int = NULL OUTPUT AS SET @n = 7;";
        var responses = await Run(Module(Stamp), [Stamp], new("left out", "stamp"), new("given null", "stamp", Params(("n", null))));

        Assert.Equal(["{\"output\":{}}", "{\"output\":{\"n\":7}}"], responses.Select(Compact));
    }

    /// <summary>What a call returned, as JSON on one line: the responses are written indented.</summary>
    private static string? Compact(GeneratedFunctions.Response response) => response.Value is { } value ? JsonSerializer.Serialize(value) : null;
}
