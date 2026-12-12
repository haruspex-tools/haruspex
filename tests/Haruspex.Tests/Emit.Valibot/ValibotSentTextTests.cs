using System.Text.Json;
using Haruspex.Emit.Valibot;

namespace Haruspex.Tests.Emit.Valibot;

/// <summary>
/// The text a Valibot module's parameter schema sends for a value of a JSON parameter, run with
/// <c>tests/emit-check/src/sent-text.mjs</c> on a fixture's module. An object whose keys are all optional takes an array as an
/// object of its indexes, so a union that tried it before its array variant would send <c>[]</c> as <c>"{}"</c>, where the
/// Zod module sends <c>"[]"</c> (docs/decisions/0197-a-valibot-module-beside-the-zod-one.md).
/// </summary>
public class ValibotSentTextTests
{
    /// <summary>
    /// <c>crate.first_line</c>'s <c>@lines</c> is inferred as an object or an array of objects, each with every key optional: an
    /// array, empty or not, is sent as the array it is, and an object as the object.
    /// </summary>
    [Fact]
    public void An_array_sent_to_a_union_with_an_all_optional_object_is_sent_as_an_array() =>
        Assert.Equal(["[]", "[{}]", "{}"], Sent("crates", [("FirstLineParamsSchema", "lines", "[]"), ("FirstLineParamsSchema", "lines", "[{}]"), ("FirstLineParamsSchema", "lines", "{}")]));

    private static string?[] Sent(string fixture, (string Schema, string Key, string Value)[] cases)
    {
        EmitCheckPackage.RequireNode(RepositoryPaths.EmitCheck, "the Valibot module's sent text was not observed");
        EmitCheckPackage.EnsureInstalled(RepositoryPaths.EmitCheck);
        var module = ValibotEmitter.Emit(Fixture.Named(fixture).Ir).Expected();

        // Under accept/, which git ignores, so that the module's import of valibot resolves to the package's own.
        var folder = Path.Combine(RepositoryPaths.EmitCheck, "accept", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "module.ts"), module);
            var casesFile = Path.Combine(folder, "cases.json");
            File.WriteAllText(casesFile, "[" + string.Join(",", cases.Select(c => $$"""{"schema":{{JsonSerializer.Serialize(c.Schema)}},"key":{{JsonSerializer.Serialize(c.Key)}},"value":{{c.Value}}}""")) + "]");
            Assert.True(
                EmitCheckPackage.TryRun("node", [Path.Combine("src", "sent-text.mjs"), folder, casesFile], RepositoryPaths.EmitCheck, out var output, out var why),
                $"The sent text was not observed ({why}):\n{output}");
            return JsonSerializer.Deserialize<string?[]>(output.Trim().Split('\n')[^1])!;
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
