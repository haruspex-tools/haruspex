using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Haruspex.Emit.Zod;
using Haruspex.Emit.Zod.Model;
using Haruspex.Ir;

namespace Haruspex.Tests.Emit.Zod;

/// <summary>
/// The generated check of a parameter's declared bounds gives the declaration's own verdict, for every double a caller may pass:
/// each schema's verdict in Node, against the pinned Zod, on a double, equals <see cref="DeclaredSchemaCheck"/>'s on the text the
/// generated function sends, which <c>JSON.stringify</c> writes (<c>tests/emit-check/src/declared-bounds.mjs</c>). The doubles are
/// the bounds' own and their neighbours, the edges of what a double holds, and random ones from a seed, which
/// <c>HARUSPEX_BOUNDS_SEED</c> sets (6189 when unset) and every failure names.
/// Why: docs/decisions/0189-a-declared-parameter-s-bounds-are-checked-before-it-is-sent.md.
/// </summary>
public class DeclaredBoundsAgreementTests
{
    /// <summary>
    /// Each declared number: the bounds 6n-e's remedies write, bounds a double keeps the digits of, bounds whose nearest double is
    /// written otherwise (so that the check is the double next to it), both forms on one side, and bounds at a double's edges.
    /// </summary>
    private static readonly string[] Numbers =
    [
        """{ "type": "number", "minimum": 0 }""",
        """{ "type": "number", "exclusiveMinimum": 0 }""",
        """{ "type": "number", "maximum": 255 }""",
        """{ "type": "number", "minimum": 0, "exclusiveMaximum": 256 }""",
        """{ "type": "number", "minimum": 0.1 }""",
        """{ "type": "number", "exclusiveMaximum": 0.1 }""",
        """{ "type": "number", "minimum": -999.99, "maximum": -1e-6 }""",
        """{ "type": "number", "minimum": 1e-6, "maximum": 999999999999999868928 }""",
        """{ "type": "number", "minimum": -999999999999999868928, "exclusiveMaximum": 999999999999999868928 }""",
        """{ "type": "number", "exclusiveMinimum": -1E+21, "maximum": 1e21 }""",
        """{ "type": "number", "minimum": 0.30000000000000001 }""",
        """{ "type": "number", "exclusiveMinimum": 0.30000000000000001, "exclusiveMaximum": 0.30000000000000004 }""",
        """{ "type": "number", "maximum": 0.29999999999999999 }""",
        """{ "type": "number", "minimum": 2.5, "exclusiveMinimum": 2.5 }""",
        """{ "type": "number", "maximum": 7, "exclusiveMaximum": 7.5 }""",
        """{ "type": "number", "minimum": -5e-324, "maximum": 5e-324 }""",
        """{ "type": "number", "exclusiveMinimum": 2.4703282292062328e-324 }""",
        """{ "type": "number", "maximum": 1.7976931348623157e308, "minimum": -1.7976931348623157e308 }""",
        """{ "type": "number", "minimum": 9007199254740993, "maximum": 9007199254740995 }""",
        """{ "type": "number", "maximum": 0.30000000000000001 }""",
        """{ "type": "number", "exclusiveMaximum": 0.0000010000000000000001 }""",
        """{ "type": "number", "minimum": -0.30000000000000001 }""",
        """{ "type": "number", "exclusiveMinimum": -0.0000010000000000000001 }""",
        """{ "type": "number", "maximum": 1e-330, "exclusiveMinimum": -1E-401 }""",
    ];

    [Fact]
    public void A_declared_bound_s_generated_check_gives_the_declaration_s_verdict_on_the_text_sent()
    {
        var seed = Environment.GetEnvironmentVariable("HARUSPEX_BOUNDS_SEED") is { Length: > 0 } text ? int.Parse(text, CultureInfo.InvariantCulture) : 6189;
        using var dir = new TempDirectory();
        var declarations = new List<(ParameterDeclaration Declaration, string Form)>();
        var parameters = new StringBuilder();
        for (var i = 0; i < Numbers.Length; i++)
        {
            // Each number twice: a key of an object, a named type's field; and an array's items, lowered where the parameter is.
            dir.File($"schemas/o{i}.schema.json", $$"""{ "type": "object", "properties": { "v": {{Numbers[i]}} }, "required": ["v"] }""");
            dir.File($"schemas/a{i}.schema.json", $$"""{ "type": "array", "items": {{Numbers[i]}} }""");
            parameters.Append(CultureInfo.InvariantCulture, $"\"shop.o{i}.@lines\": {{ \"jsonSchema\": \"schemas/o{i}.schema.json\" }}, \"shop.a{i}.@lines\": {{ \"jsonSchema\": \"schemas/a{i}.schema.json\" }},");
        }

        var read = ConfigReader.Read(Encoding.UTF8.GetBytes($$"""{ "parameters": { {{parameters.ToString().TrimEnd(',')}} } }"""), Path.Combine(dir.Path, "haruspex.json"), dir.Path);
        Assert.DoesNotContain(read.Diagnostics, d => d.IsError);
        Assert.DoesNotContain(read.Diagnostics, d => d.Code == ConfigCodes.UncheckedKeyword);
        var byOwner = read.Expected().Parameters.ToDictionary(p => p.Owner.Name, StringComparer.Ordinal);
        for (var i = 0; i < Numbers.Length; i++)
        {
            declarations.Add((byOwner[$"o{i}"], "object"));
            declarations.Add((byOwner[$"a{i}"], "array"));
        }

        var values = Values(new Random(seed));
        var document = new IrDocument(
            new IrSource("tsql"),
            [.. declarations.Select(d => new IrObject($"shop.{d.Declaration.Owner.Name}", d.Declaration.Owner.Name, IrObjectKind.Procedure, "p.sql:1:1", [Lines(d.Declaration)], []))],
            declarations.SelectMany(d => d.Declaration.Types.Select(t => (Name: Settled(d.Declaration), t.Value))).ToDictionary(t => t.Name, t => t.Value),
            []);
        var cases = new JsonObject
        {
            ["schemas"] = new JsonArray([.. declarations.Select(d => new JsonObject { ["schema"] = ZodModule.SchemaOf(ZodModule.ParametersOf(d.Declaration.Owner.Name)), ["key"] = "lines", ["form"] = d.Form })]),
            ["values"] = new JsonArray([.. values.Select(v => (JsonNode)BitConverter.DoubleToUInt64Bits(v).ToString("x16", CultureInfo.InvariantCulture))]),
        };

        var verdicts = Run(ZodEmitter.Emit(document).Expected(), cases);
        var wrong = new List<string>();
        for (var s = 0; s < declarations.Count; s++)
        {
            var (declaration, form) = declarations[s];
            for (var v = 0; v < values.Count; v++)
            {
                var (accepted, sent) = (verdicts[s][v][0].GetBoolean(), verdicts[s][v][1].GetString()!);
                var allowed = declaration.Allows(sent);
                if (allowed != accepted)
                    wrong.Add($"{Numbers[s / 2]} as {form}: {sent} ({values[v].ToString("R", CultureInfo.InvariantCulture)}) is {(accepted ? "accepted" : "refused")} by Zod, {(allowed is { } a ? a ? "allowed" : "refused" : "can't say")} by the declaration");
            }
        }

        Assert.True(wrong.Count == 0, $"Seed {seed}: {wrong.Count} verdicts differ, the first:\n{string.Join('\n', wrong.Take(20))}");
    }

    /// <summary>
    /// The parameter <c>@lines</c>, <c>nvarchar(max)</c>, declared to hold <paramref name="declaration"/>'s JSON, its object type
    /// named as the config's naming would name it (<see cref="Settled"/>).
    /// </summary>
    private static IrParameter Lines(ParameterDeclaration declaration) =>
        new("@lines", new IrScalar(IrScalarKind.String, null, "nvarchar(max)"), false, new IrPassedIn())
        {
            Content = declaration.Content is IrRef ? new IrRef(Settled(declaration)) : declaration.Content,
        };

    /// <summary>The name of a declaration's one object type, an identifier: <c>O3Lines</c>.</summary>
    private static string Settled(ParameterDeclaration declaration) => "O" + declaration.Owner.Name[1..] + "Lines";

    /// <summary>
    /// The doubles asked about: each bound's nearest double and the two either side; the edges of what a double holds; integers
    /// around 2^53; and random ones, as bits (any magnitude), as short decimals near each bound, and as short decimals of any size.
    /// </summary>
#pragma warning disable CA5394 // A seeded Random gives the same values on every run, which is the point; nothing here is secret.
    private static List<double> Values(Random random)
    {
        var values = new List<double> { 0, -0.0, double.Epsilon, -double.Epsilon, double.MaxValue, -double.MaxValue, 1e21, -1e21, 1e-7, -1e-7, 1e-6 };
        for (var n = -3; n <= 3; n++)
        {
            values.Add(9007199254740992 + (n * 1.0));
            values.Add(-9007199254740992 + (n * 1.0));
        }

        var bounds = Numbers.SelectMany(n => JsonNode.Parse(n)!.AsObject().Where(m => m.Key != "type").Select(m => m.Value!.ToJsonString())).Distinct().ToList();
        foreach (var bound in bounds)
        {
            var nearest = double.Parse(bound, NumberStyles.Float, CultureInfo.InvariantCulture);
            var below = nearest;
            var above = nearest;
            values.Add(nearest);
            for (var step = 0; step < 3; step++)
            {
                below = Math.BitDecrement(below);
                above = Math.BitIncrement(above);
                values.Add(below);
                values.Add(above);
            }

            for (var k = 0; k < 200; k++)
            {
                // A short decimal within a few units of the bound's last digits, as a caller might write one.
                var places = random.Next(0, 18);
                var offset = (random.NextDouble() - 0.5) * Math.Pow(10, -places) * Math.Max(1, Math.Abs(nearest));
                values.Add(double.Parse((nearest + offset).ToString("G" + random.Next(1, 18).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture), CultureInfo.InvariantCulture));
            }
        }

        for (var k = 0; k < 2000; k++)
        {
            var bits = (ulong)random.NextInt64() ^ ((ulong)random.Next(2) << 63);
            var any = BitConverter.UInt64BitsToDouble(bits);
            if (double.IsFinite(any))
                values.Add(any);
            var digits = random.Next(1, 18);
            var scale = random.Next(-30, 30);
            values.Add(double.Parse($"{(random.NextDouble() - 0.5).ToString("F" + digits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)}e{scale}", NumberStyles.Float, CultureInfo.InvariantCulture));
        }

        return [.. values.Where(double.IsFinite)];
    }
#pragma warning restore CA5394

    /// <summary>Runs <c>declared-bounds.mjs</c> on <paramref name="cases"/> against <paramref name="module"/>, and reads its verdicts.</summary>
    private static JsonElement Run(string module, JsonObject cases)
    {
        EmitCheckPackage.RequireNode(RepositoryPaths.EmitCheck, "the declared bounds' verdicts were not observed");
        EmitCheckPackage.EnsureInstalled(RepositoryPaths.EmitCheck);

        // Under accept/, which git ignores, so that the module's import of zod resolves to the package's own.
        var folder = Path.Combine(RepositoryPaths.EmitCheck, "accept", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "module.ts"), module);
            File.WriteAllText(Path.Combine(folder, "cases.json"), cases.ToJsonString());
            Assert.True(
                EmitCheckPackage.TryRun("node", [Path.Combine("src", "declared-bounds.mjs"), folder], RepositoryPaths.EmitCheck, out var output, out var why),
                $"The declared bounds were not run ({why}):\n{output}");
            return JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "verdicts.json"))).RootElement.Clone();
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
