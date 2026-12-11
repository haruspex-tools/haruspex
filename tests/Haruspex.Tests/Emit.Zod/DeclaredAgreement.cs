using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Haruspex.Emit.Valibot;
using Haruspex.Emit.Valibot.Model;
using Haruspex.Emit.Zod;
using Haruspex.Emit.Zod.Model;
using Haruspex.Ir;

namespace Haruspex.Tests.Emit.Zod;

/// <summary>
/// Whether a generated parameters schema gives a declaration's own verdict on every double asked about: each declared number is a
/// parameter's JSON twice, as an object's key and as an array's items; each schema's verdict in Node, against the pinned Zod, is
/// compared with <see cref="DeclaredSchemaCheck"/>'s on the text the generated function sends, which <c>JSON.stringify</c> writes
/// (<c>tests/emit-check/src/declared-bounds.mjs</c>). Shared by <see cref="DeclaredBoundsAgreementTests"/>,
/// <see cref="DeclaredIntegerAgreementTests"/>, <see cref="DeclaredStepAgreementTests"/> and <see cref="JsonTypeNumbersTests"/>, which
/// sends the JSON through a <c>json</c> parameter, where the verdict is the declaration's and the type's together; and by their
/// Valibot twins, which run the same declarations and doubles through a Valibot module, against the pinned Valibot.
/// </summary>
internal static class DeclaredAgreement
{
    /// <summary>Each verdict that differs, described; empty when every one agrees.</summary>
    /// <param name="numbers">Each declared number, as a JSON Schema.</param>
    /// <param name="values">The doubles a caller passes.</param>
    /// <param name="jsonType">
    /// Whether the parameter is of the <c>json</c> type rather than <c>nvarchar(max)</c>: then a value is to be accepted only where the
    /// declaration allows it and the type keeps every number of the text sent (<see cref="JsonTypeNumbers.KeepsEvery"/>).
    /// </param>
    /// <param name="inferred">Whether the JSON is the parameter's inferred content rather than its declared content.</param>
    /// <param name="valibot">Whether the module is Valibot's rather than Zod's.</param>
    public static List<string> Differences(IReadOnlyList<string> numbers, IReadOnlyList<double> values, bool jsonType = false, bool inferred = false, bool valibot = false)
    {
        using var dir = new TempDirectory();
        var declarations = new List<(ParameterDeclaration Declaration, string Form)>();
        var parameters = new StringBuilder();
        for (var i = 0; i < numbers.Count; i++)
        {
            // Each number twice: a key of an object, a named type's field; and an array's items, lowered where the parameter is.
            dir.File($"schemas/o{i}.schema.json", $$"""{ "type": "object", "properties": { "v": {{numbers[i]}} }, "required": ["v"] }""");
            dir.File($"schemas/a{i}.schema.json", $$"""{ "type": "array", "items": {{numbers[i]}} }""");
            parameters.Append(CultureInfo.InvariantCulture, $"\"shop.o{i}.@lines\": {{ \"jsonSchema\": \"schemas/o{i}.schema.json\" }}, \"shop.a{i}.@lines\": {{ \"jsonSchema\": \"schemas/a{i}.schema.json\" }},");
        }

        var read = ConfigReader.Read(Encoding.UTF8.GetBytes($$"""{ "parameters": { {{parameters.ToString().TrimEnd(',')}} } }"""), Path.Combine(dir.Path, "haruspex.json"), dir.Path);
        Assert.DoesNotContain(read.Diagnostics, d => d.IsError);
        Assert.DoesNotContain(read.Diagnostics, d => d.Code == ConfigCodes.UncheckedKeyword);
        var byOwner = read.Expected().Parameters.ToDictionary(p => p.Owner.Name, StringComparer.Ordinal);
        for (var i = 0; i < numbers.Count; i++)
        {
            declarations.Add((byOwner[$"o{i}"], "object"));
            declarations.Add((byOwner[$"a{i}"], "array"));
        }

        var document = new IrDocument(
            new IrSource("tsql"),
            [.. declarations.Select(d => new IrObject($"shop.{d.Declaration.Owner.Name}", d.Declaration.Owner.Name, IrObjectKind.Procedure, "p.sql:1:1", [Lines(d.Declaration, jsonType, inferred)], []))],
            declarations.SelectMany(d => d.Declaration.Types.Select(t => (Name: Settled(d.Declaration), t.Value))).ToDictionary(t => t.Name, t => t.Value),
            []);
        var cases = new JsonObject
        {
            ["schemas"] = new JsonArray([.. declarations.Select(d => new JsonObject { ["schema"] = valibot ? ValibotModule.SchemaOf(ValibotModule.ParametersOf(d.Declaration.Owner.Name)) : ZodModule.SchemaOf(ZodModule.ParametersOf(d.Declaration.Owner.Name)), ["key"] = "lines", ["form"] = d.Form })]),
            ["values"] = new JsonArray([.. values.Select(v => (JsonNode)BitConverter.DoubleToUInt64Bits(v).ToString("x16", CultureInfo.InvariantCulture))]),
        };

        var verdicts = Run(valibot ? ValibotEmitter.Emit(document).Expected() : ZodEmitter.Emit(document).Expected(), cases);
        var wrong = new List<string>();
        for (var s = 0; s < declarations.Count; s++)
        {
            var (declaration, form) = declarations[s];
            for (var v = 0; v < values.Count; v++)
            {
                var (accepted, sent) = (verdicts[s][v][0].GetBoolean(), verdicts[s][v][1].GetString()!);
                var allowed = declaration.Allows(sent);
                if (jsonType && allowed == true && !JsonTypeNumbers.KeepsEvery(sent))
                    allowed = false;
                if (allowed != accepted)
                    wrong.Add($"{numbers[s / 2]} as {form}: {sent} ({values[v].ToString("R", CultureInfo.InvariantCulture)}) is {(accepted ? "accepted" : "refused")} by {(valibot ? "Valibot" : "Zod")}, {(allowed is { } a ? a ? "allowed" : "refused" : "can't say")} by the {(jsonType ? "declaration and the json type" : "declaration")}");
            }
        }

        return wrong;
    }

    /// <summary>
    /// The parameter <c>@lines</c>, <c>nvarchar(max)</c> or of the <c>json</c> type (JSON text whose content the type doesn't give),
    /// declared to hold <paramref name="declaration"/>'s JSON, or inferred to, its object type named as the config's naming would name
    /// it (<see cref="Settled"/>).
    /// </summary>
    private static IrParameter Lines(ParameterDeclaration declaration, bool jsonType, bool inferred)
    {
        var content = declaration.Content is IrRef ? new IrRef(Settled(declaration)) : declaration.Content;
        var parameter = new IrParameter("@lines", jsonType ? new IrJsonText() : new IrScalar(IrScalarKind.String, null, "nvarchar(max)"), false, new IrPassedIn());
        return inferred ? parameter with { InferredContent = content } : parameter with { Content = content };
    }

    /// <summary>The name of a declaration's one object type, an identifier: <c>O3Lines</c>.</summary>
    private static string Settled(ParameterDeclaration declaration) => "O" + declaration.Owner.Name[1..] + "Lines";

    /// <summary>Runs <c>declared-bounds.mjs</c> on <paramref name="cases"/> against <paramref name="module"/>, and reads its verdicts.</summary>
    private static JsonElement Run(string module, JsonObject cases)
    {
        EmitCheckPackage.RequireNode(RepositoryPaths.EmitCheck, "the declared numbers' verdicts were not observed");
        EmitCheckPackage.EnsureInstalled(RepositoryPaths.EmitCheck);

        // Under accept/, which git ignores, so that the module's import of zod or valibot resolves to the package's own.
        var folder = Path.Combine(RepositoryPaths.EmitCheck, "accept", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "module.ts"), module);
            File.WriteAllText(Path.Combine(folder, "cases.json"), cases.ToJsonString());
            Assert.True(
                EmitCheckPackage.TryRun("node", [Path.Combine("src", "declared-bounds.mjs"), folder], RepositoryPaths.EmitCheck, out var output, out var why),
                $"The declared numbers were not run ({why}):\n{output}");
            return JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "verdicts.json"))).RootElement.Clone();
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
