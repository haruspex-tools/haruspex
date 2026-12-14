using System.Text.Json;
using Haruspex.Emit.Valibot;
using Haruspex.Emit.Zod;
using Haruspex.Ir;

namespace Haruspex.TestSupport;

/// <summary>
/// What the generated schemas say of a value whose JSON they write for a <c>json</c> parameter: the module each emitter writes for a
/// procedure <c>dbo.take</c> of one parameter, <c>@j</c>, run in Node against the validator the emit-check package pins.
/// </summary>
internal static class WrittenJsonSchemas
{
    /// <summary>A document of one procedure whose <c>json</c> parameter <c>@j</c> holds JSON of <paramref name="content"/>.</summary>
    /// <param name="content">What the parameter's JSON holds.</param>
    /// <param name="inferred">Whether it is the parameter's inferred content rather than its declared content.</param>
    /// <param name="sql">The parameter's type where it is a string type rather than <c>json</c>, such as <c>nvarchar(max)</c>.</param>
    /// <param name="types">The named types <paramref name="content"/> refers to.</param>
    public static IrDocument Document(IrType content, bool inferred = false, string? sql = null, params (string Name, IrObjectType Type)[] types)
    {
        var parameter = new IrParameter("@j", sql is null ? new IrJsonText() : new IrScalar(IrScalarKind.String, null, sql), false, new IrPassedIn());
        return new IrDocument(
            new IrSource("tsql"),
            [new IrObject("dbo.take", "Take", IrObjectKind.Procedure, "take.sql:1:1", [inferred ? parameter with { InferredContent = content } : parameter with { Content = content }], [])],
            types.ToDictionary(t => t.Name, t => t.Type),
            []);
    }

    /// <summary>The module each emitter writes for <paramref name="document"/>.</summary>
    public static string Module(IrDocument document, bool valibot) => valibot ? ValibotEmitter.Emit(document).Expected() : ZodEmitter.Emit(document).Expected();

    /// <summary>
    /// For each of <paramref name="values"/>, a JavaScript expression passed as <c>@j</c>, the messages of the issues the schema finds:
    /// none where it accepts the value. Fails where the schema throws.
    /// </summary>
    public static IReadOnlyList<IReadOnlyList<string>> Says(IrDocument document, bool valibot, params string[] values)
    {
        EmitCheckPackage.RequireNode(RepositoryPaths.EmitCheck, "the generated check of written JSON was not run");
        EmitCheckPackage.EnsureInstalled(RepositoryPaths.EmitCheck);

        // Under accept/, which git ignores, beside the package's own node_modules.
        var folder = Path.Combine(RepositoryPaths.EmitCheck, "accept", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "module.ts"), Module(document, valibot));
            File.WriteAllText(Path.Combine(folder, "cases.json"), JsonSerializer.Serialize(new { cases = values.Select(value => new { schema = "TakeParamsSchema", value }) }));
            Assert.True(
                EmitCheckPackage.TryRun("node", [Path.Combine("src", "written-json.mjs"), folder], RepositoryPaths.EmitCheck, out var output, out var why),
                $"The values were not run ({why}):\n{output}");
            return JsonSerializer.Deserialize<string[][]>(File.ReadAllText(Path.Combine(folder, "results.json")))!;
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
