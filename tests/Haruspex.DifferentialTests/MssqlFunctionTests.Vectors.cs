using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// A <c>vector(n)</c> parameter through the generated function: the caller passes the array, which the parameters' schema checks
/// and sends as <c>JSON.stringify</c>'s text, as <c>nvarchar(max)</c>
/// (docs/decisions/0188-a-vector-parameter-takes-an-array-of-its-dimensions-reals.md). A vector a result hands over is text, which
/// the caller passes on with <c>JSON.parse</c>.
/// </summary>
public partial class MssqlFunctionTests
{
    private const string Products = """
        CREATE PROCEDURE outlet.similar_products @probe vector(3), @top int = 3
        AS
        DECLARE @products TABLE (sku varchar(20) NOT NULL, embedding vector(3) NOT NULL);
        INSERT INTO @products VALUES ('kettle', '[1,0,0]'), ('teapot', '[0.5,0.5,0]'), ('trivet', '[0,0,1]');
        SELECT TOP (@top) p.sku, vector_distance('euclidean', p.embedding, @probe) AS distance, @probe AS probe, p.embedding
        FROM @products AS p ORDER BY distance, p.sku;
        """;

    private const string Echo = "CREATE PROCEDURE outlet.echo_probe @probe vector(3) AS SELECT @probe AS probe;";

    private const double Greatest = 340282356779733623858607532500980858880d;

    [Fact]
    public async Task A_vector_parameter_takes_its_array_and_sends_json_text_the_server_takes()
    {
        var responses = await Run(
            Module(Products, Echo),
            [Products, Echo],
            new GeneratedFunctions.Call("near", "similarProducts", Params(("probe", new object[] { 1, 0.1, 0 }), ("top", 1))),
            new GeneratedFunctions.Call("edges", "echoProbe", Params(("probe", new object[] { Greatest, -Greatest, 5e-324 }))));

        Assert.All(responses, r => Assert.Null(r.Error));
        var row = responses[0].Value!.Value[0];
        Assert.Equal(("kettle", "[1.0000000e+000,1.0000000e-001,0.0000000e+000]"), (row.GetProperty("sku").GetString(), row.GetProperty("probe").GetString()));
        Assert.Equal("[3.4028235e+038,-3.4028235e+038,0.0000000e+000]", responses[1].Value!.Value[0].GetProperty("probe").GetString());
    }

    [Fact]
    public async Task A_vector_parameter_takes_null_and_sends_null()
    {
        var response = Assert.Single(await Run(Module(Products), [Products], new GeneratedFunctions.Call("null", "similarProducts", Params(("probe", null)))));

        Assert.Null(response.Error);
        Assert.All(response.Value!.Value.EnumerateArray(), r => Assert.Equal(System.Text.Json.JsonValueKind.Null, r.GetProperty("distance").ValueKind));
    }

    [Theory]
    [InlineData("two items")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("past real")]
    [InlineData("a string")]
    [InlineData("the text")]
    public async Task A_vector_the_server_would_refuse_is_refused_before_the_connection_is_touched(string what)
    {
        object probe = what switch
        {
            "two items" => new object[] { 1, 2 },
            "NaN" => new object[] { new MssqlDriver.JsValue("NaN"), 1, 1 },
            "Infinity" => new object[] { new MssqlDriver.JsValue("Infinity"), 1, 1 },
            "past real" => new object[] { 340282356779733661637539395458142568448d, 1, 1 },
            "a string" => new object[] { "1", 2, 3 },
            _ => "[1,2,3]",
        };

        var response = Assert.Single(await Run(Module(Products), [Products], new GeneratedFunctions.Call(what, "similarProducts", Params(("probe", probe)), Db: "untouchable")));

        var error = response.Error!;
        Assert.Equal(("HaruspexParameterError", "outlet.similar_products"), (error.Name, error.Procedure));
        Assert.All(error.Issues, i => Assert.Equal("probe", i.Path[0]));
    }

    [Fact]
    public async Task A_vector_a_result_hands_over_as_text_is_passed_back_with_json_parse()
    {
        // The read hands each embedding over as the engine's text; JSON.parse makes it the array the parameter takes, and the
        // nearest product to its own embedding is itself.
        var responses = await Run(
            Module(Products),
            [Products],
            new GeneratedFunctions.Call("read", "similarProducts", Params(("probe", new object[] { 0, 0, 1 }), ("top", 1))),
            new GeneratedFunctions.Call("again", "similarProducts", Params(("probe", new GeneratedFunctions.JsonOf(["read", 0, "embedding"])), ("top", 1))));

        Assert.All(responses, r => Assert.Null(r.Error));
        Assert.Equal("[0.0000000e+000,0.0000000e+000,1.0000000e+000]", responses[0].Value!.Value[0].GetProperty("embedding").GetString());
        Assert.Equal(("trivet", 0d), (responses[1].Value!.Value[0].GetProperty("sku").GetString(), responses[1].Value!.Value[0].GetProperty("distance").GetDouble()));
    }
}
