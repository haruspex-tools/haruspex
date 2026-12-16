using System.Text.Json;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// A parameter named as a member every object inherits is an ordinary key where it must be given: an own key of every object
/// the schema accepts, checked and sent as any other. One the caller may leave out is refused before anything is written
/// (HAR5010, docs/decisions/0092-a-key-named-proto-is-refused-by-the-typescript-emitters.md).
/// </summary>
public partial class MssqlFunctionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_parameter_that_must_be_given_named_as_a_member_every_object_inherits_is_sent_as_given(bool valibot)
    {
        const string Echo = """
            CREATE PROCEDURE outlet.echo_inherited @constructor int, @toString nvarchar(10), @valueOf int
            AS SELECT @constructor AS c, @toString AS t, @valueOf AS v;
            """;
        var responses = await RunWithTypes(
            valibot,
            [],
            [Echo],
            new GeneratedFunctions.Call("given", "echoInherited", Params(("constructor", 1), ("toString", "two"), ("valueOf", 3))),
            new GeneratedFunctions.Call("one left out", "echoInherited", Params(("constructor", 1), ("toString", "two")), Db: "untouchable"));

        Assert.Null(responses[0].Error);
        Assert.Equal("""[{"c":1,"t":"two","v":3}]""", JsonSerializer.Serialize(responses[0].Value));
        Assert.Equal(("HaruspexParameterError", "valueOf"), (responses[1].Error?.Name, string.Join(".", Assert.Single(responses[1].Error!.Issues).Path)));
    }
}
