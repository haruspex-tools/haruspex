using System.Globalization;
using System.Text.Json;
using Haruspex.Emit.TypeScript.Printing;
using Haruspex.Emit.Valibot;
using Haruspex.Emit.Zod;
using Haruspex.Ir;

namespace Haruspex.Tests.Emit.Zod;

/// <summary>
/// JSON a schema writes for a <c>char</c> or <c>varchar</c> parameter has every character past ASCII in a string value written as an escape,
/// and its keys as they are, by a helper the Zod and the Valibot module define alike. What the server reads back is observed in
/// <c>CodePageObservationTests</c> and <c>MssqlFunctionTests</c>.
/// Why: docs/decisions/0145-varchar-json-is-read-through-its-code-page.md.
/// </summary>
public class EscapedJsonTests
{
    private static readonly IrScalar Text = new(IrScalarKind.String, null, null);

    [Fact]
    public void The_helper_escapes_of_random_values_what_reading_each_string_as_a_token_escapes()
    {
        var seed = (Environment.GetEnvironmentVariable("HARUSPEX_JSON_TEXT_SEED") is { Length: > 0 } text ? int.Parse(text, CultureInfo.InvariantCulture) : 145).ToString(CultureInfo.InvariantCulture);
        const int Count = 200_000;
        EmitCheckPackage.RequireNode(RepositoryPaths.EmitCheck, "what the helper escapes was not observed");
        EmitCheckPackage.EnsureInstalled(RepositoryPaths.EmitCheck);

        // Under accept/, which git ignores.
        var folder = Path.Combine(RepositoryPaths.EmitCheck, "accept", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "module.ts"), TypeScriptHelpers.EscapedJsonHelper + "\nexport { escapedJson }\n");
            Assert.True(
                EmitCheckPackage.TryRun("node", [Path.Combine("src", "json-escapes.mjs"), folder, seed, Count.ToString(CultureInfo.InvariantCulture)], RepositoryPaths.EmitCheck, out var output, out var why),
                $"The values were not run ({why}):\n{output}");
            var results = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "results.json"))).RootElement;

            Assert.Equal([], results.GetProperty("differ").EnumerateArray().Select(d => $"Seed {seed}: {d.GetString()}"));
            Assert.InRange(results.GetProperty("escaped").GetInt32(), Count / 5, Count); // Enough with something to escape.
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void No_string_however_long_makes_the_generated_schema_throw(bool valibot)
    {
        var document = WrittenJsonSchemas.Document(new IrArray(Text), sql: "varchar(max)");

        var said = WrittenJsonSchemas.Says(document, valibot, "['x'.repeat(20e6)]", "['\"'.repeat(10e6)]", "['\\\\'.repeat(10e6)]", "['é'.repeat(20e6)]");

        Assert.All(said, Assert.Empty);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Of_split_modules_each_file_that_escapes_defines_the_helper_and_no_other_does(bool valibot)
    {
        var escaped = WrittenJsonSchemas.Document(new IrArray(Text), sql: "varchar(max)").Objects[0];
        var plain = WrittenJsonSchemas.Document(new IrArray(Text), sql: "nvarchar(max)").Objects[0];
        var document = new IrDocument(new IrSource("tsql"), [escaped with { Id = "depot.take_note", Name = "DepotTakeNote" }, escaped with { Id = "outlet.take_note", Name = "OutletTakeNote" }, plain with { Id = "outpost.take_note", Name = "OutpostTakeNote" }], new Dictionary<string, IrObjectType>(StringComparer.Ordinal), []);
        var modules = IrModules.Of(document, document.Objects.ToDictionary(o => o.Id, o => o.Id[..o.Id.IndexOf('.', StringComparison.Ordinal)], StringComparer.Ordinal));
        var files = valibot ? ValibotEmitter.Emit(document, new ValibotOptions(), modules).Expected() : ZodEmitter.Emit(document, new ZodOptions(), modules).Expected();

        Assert.Equal(["depot", "outlet"], With("escapedJson(sentJson("));
        Assert.Equal(["depot", "outlet"], With("const escapedJson = "));
        Assert.Equal(["depot", "outlet", "outpost"], With("const sentJson = "));

        IEnumerable<string> With(string text) => files.Where(f => f.Value.Contains(text, StringComparison.Ordinal)).Select(f => f.Key).Order(StringComparer.Ordinal);
    }
}
