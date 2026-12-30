using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What a <c>WITH</c> column of <c>vector(n)</c> makes of each JSON value. It is the one type that takes an array without <c>AS JSON</c>, which it
/// refuses. The outcomes are the same at every level <c>OPENJSON</c> has, 130 to 170, and whatever the session's options.
/// </summary>
public partial class ParameterReadObservationTests
{
    private const string Greatest = "340282356779733623858607532500980858880";

    private const string PastGreatest = "340282356779733661637539395458142568448";

    /// <summary>
    /// From a string parameter: an array of exactly n numbers, each in <c>real</c>'s range, or a string that holds one, under lax and strict alike.
    /// <c>null</c> is NULL, and every other value fails the call.
    /// </summary>
    [Theory]
    [InlineData("[1,2]", "[1.0000000e+000,2.0000000e+000]")]
    [InlineData("[1.5,-2e2]", "[1.5000000e+000,-2.0000000e+002]")]
    [InlineData("[1e-50,-0]", "[0.0000000e+000,0.0000000e+000]")]
    [InlineData("\"[1,2]\"", "[1.0000000e+000,2.0000000e+000]")]
    [InlineData("\" [1, 2] \"", "[1.0000000e+000,2.0000000e+000]")]
    [InlineData("[" + Greatest + ",-" + Greatest + "]", "[3.4028235e+038,-3.4028235e+038]")]
    [InlineData("null", "null")]
    [InlineData("[" + PastGreatest + ",1]", "42241")]
    [InlineData("[1,-3.5e38]", "42241")]
    [InlineData("\"[3.5e38,1]\"", "42241")]
    [InlineData("[1]", "42204")]
    [InlineData("[1,2,3]", "42204")]
    [InlineData("\"[1]\"", "42204")]
    [InlineData("[]", "13670")]
    [InlineData("[1,null]", "13670")]
    [InlineData("[\"1\",\"2\"]", "13670")]
    [InlineData("[true,2]", "13670")]
    [InlineData("[[1,2]]", "13670")]
    [InlineData("1", "13670")]
    [InlineData("0.5", "13670")]
    [InlineData("true", "13670")]
    [InlineData("false", "13670")]
    [InlineData("{}", "13670")]
    [InlineData("{\"a\":1}", "13670")]
    [InlineData("\"1\"", "13670")]
    [InlineData("\"x\"", "13609")]
    [InlineData("\"\"", "13609")]
    public async Task A_vector_column_takes_an_array_of_its_dimensions_or_a_string_that_holds_one(string value, string outcome)
    {
        await server.NeedsAsync(ServerFeature.VectorType);
        string Read(string mode, string set = "") =>
            $"{set}DECLARE @p nvarchar(max) = N'{{\"x\":{value}}}'; SELECT CAST(x AS nvarchar(200)) AS a FROM OPENJSON(@p) WITH (x vector(2) '{mode} $.x');";

        // Items of an array read themselves come to the same.
        var itself = $"DECLARE @p nvarchar(max) = N'[{value}]'; SELECT CAST(x AS nvarchar(200)) AS a FROM OPENJSON(@p) WITH (x vector(2) '$');";
        const string Off = "SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; ";

        await AtEachLevel([Read("lax"), Read("strict"), Read("lax", Off), itself], string.Join(" | ", Enumerable.Repeat(outcome, 4)));
    }

    /// <summary>It fails whether or not the statement reads the column, finds no key as any column does, and is refused with <c>AS JSON</c>.</summary>
    [Fact]
    public async Task A_vector_column_fails_unread_and_is_refused_as_json()
    {
        await server.NeedsAsync(ServerFeature.VectorType);
        static string Count(string json, string column) => $"DECLARE @p nvarchar(max) = N'{json}'; SELECT COUNT(*) AS a FROM OPENJSON(@p) WITH (x {column});";

        await AtEachLevel(
            [Count("{\"x\":[1,2]}", "vector(2)"), Count("{\"x\":[1]}", "vector(2)"), Count("{\"x\":1}", "vector(2)"), Count("{\"y\":1}", "vector(2)"),
                Count("{\"y\":1}", "vector(2) 'strict $.x'"), Count("{\"x\":[1,2]}", "vector(2) '$.x' AS JSON")],
            "1 | 42204 | 13670 | 1 | 13608 | 13618");
    }

    /// <summary>
    /// An object in the array fails, and one in the array's place, which is a row too, gives NULL under lax, so that another column may read its
    /// keys, and fails under strict.
    /// </summary>
    [Fact]
    public async Task A_vector_column_at_the_element_itself_fails_on_an_object_in_the_array_and_not_in_its_place()
    {
        await server.NeedsAsync(ServerFeature.VectorType);
        static string Read(string json, string mode) => $"DECLARE @p nvarchar(max) = N'{json}'; SELECT CONCAT(CAST(x AS nvarchar(200)), n) AS a FROM OPENJSON(@p) WITH (x vector(2) '{mode} $', n int '$.n');";

        await AtEachLevel(
            [Read("[{\"n\":1}]", "lax"), Read("{\"n\":1}", "lax"), Read("{\"n\":1}", "strict"), Read("[[1,2]]", "strict")],
            "13670 | 1 | 13608 | [1.0000000e+000,2.0000000e+000]");
    }

    /// <summary>
    /// From a <c>json</c> parameter the array it should take fails, at a key and at the element itself, and so does the string, at a key alone. The same
    /// document read as a string, and the array taken by <c>JSON_QUERY</c>, convert. No other value is read here: SQL Server may give an empty array for
    /// one, or an array of another length, or fail, so nothing is claimed of it.
    /// </summary>
    [Fact]
    public async Task A_vector_column_of_a_json_parameter_fails_on_the_array_it_should_take()
    {
        await server.NeedsAsync(ServerFeature.VectorType);
        static string Read(string json, string path, string source = "@p") =>
            $"DECLARE @p json = N'{json}'; SELECT CAST(x AS nvarchar(200)) AS a FROM OPENJSON({source}) WITH (x vector(2) '{path}');";
        const string Kept = "[1.0000000e+000,2.0000000e+000]";

        await AtEachLevel(
            [Read("{\"x\":[1,2]}", "$.x"), Read("{\"x\":\"[1,2]\"}", "$.x"), Read("[[1,2]]", "$"), Read("[\"[1,2]\"]", "$"), Read("{\"x\":[1,2]}", "$.x", "CAST(@p AS nvarchar(max))"),
                "DECLARE @p json = N'{\"x\":[1,2]}'; SELECT CAST(CAST(JSON_QUERY(@p, '$.x') AS vector(2)) AS nvarchar(200)) AS a;"],
            $"13612 | 13612 | 13612 | {Kept} | {Kept} | {Kept}");
    }

    /// <summary>With the preview features on, a column of the base type <c>float16</c> takes the same, and fails from 65520 on.</summary>
    [Fact]
    public async Task A_vector_column_of_float16_takes_an_array_too()
    {
        await server.NeedsAsync(ServerFeature.VectorType);
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync("ALTER DATABASE SCOPED CONFIGURATION SET PREVIEW_FEATURES = ON;", token);
        var found = new List<string>();
        foreach (var value in new[] { "[1,2]", "\"[1,2]\"", "[65519,1]", "[65520,1]", "[1]", "1", "null" })
        {
            await using var session = await scratch.SessionAsync(token);
#pragma warning disable CA2100 // The test's own SQL.
            await using var command = session.Command($"DECLARE @p nvarchar(max) = N'{{\"x\":{value}}}'; SELECT CAST(x AS nvarchar(200)) AS a FROM OPENJSON(@p) WITH (x vector(2, float16) '$.x');");
#pragma warning restore CA2100
            found.Add((await ObservedCall.Read(command, errorsAsMessages: false, token)).ToString().Trim());
        }

        Assert.Equal(
            ["a: [1.0000000e+000,2.0000000e+000]", "a: [1.0000000e+000,2.0000000e+000]", "a: [6.5504000e+004,1.0000000e+000]", "! 42241", "! 42204", "! 13670", "a: null"],
            found);
    }
}
