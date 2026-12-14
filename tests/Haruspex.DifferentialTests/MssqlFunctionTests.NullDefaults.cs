using System.Text.Json;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// A parameter whose default is a NULL the procedure refuses must be given
/// (docs/decisions/0161-a-parameter-whose-null-default-a-guard-refuses-is-required.md), whichever way the NULL is written.
/// </summary>
public partial class MssqlFunctionTests
{
    private static string FindKites(string name, string @default) => $"""
        CREATE PROCEDURE outlet.{name} @colour nvarchar(20) = {@default} AS
        IF @colour IS NULL THROW 50001, N'A colour is needed.', 1;
        SELECT @colour AS colour;
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_default_that_is_a_null_the_procedure_refuses_must_be_given_and_one_that_is_text_may_be_left_out(bool valibot)
    {
        string[] procedures = [FindKites("by_null", "NULL"), FindKites("by_keyword", "DEFAULT"), FindKites("by_name", "[DEFAULT]"), "CREATE PROCEDURE outlet.leaves_out AS EXEC outlet.by_keyword;"];
        var responses = await GeneratedFunctions.RunAsync(
            server,
            Module(procedures),
            [Schema, .. procedures],
            [
                new("by_null left out", "byNull", Params(), Db: "untouchable"),
                new("by_keyword left out", "byKeyword", Params(), Db: "untouchable"),
                new("by_null given", "byNull", Params(("colour", "red"))),
                new("by_keyword given", "byKeyword", Params(("colour", "red"))),
                new("by_name left out", "byName", Params()),
                new("left out on the server", "leavesOut"),
            ],
            TestContext.Current.CancellationToken,
            valibot: valibot);

        Assert.Equal(
            [
                "HaruspexParameterError colour",
                "HaruspexParameterError colour",
                """[{"colour":"red"}]""",
                """[{"colour":"red"}]""",
                """[{"colour":"DEFAULT"}]""",
                "RequestError 50001",
            ],
            responses.Select(r => r.Error is { } error ? $"{error.Name} {error.Number?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? string.Join(".", error.Issues.SelectMany(i => i.Path))}" : JsonSerializer.Serialize(r.Value)));
    }
}
