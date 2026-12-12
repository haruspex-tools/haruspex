using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Haruspex.Emit.Valibot;
using Haruspex.Emit.Valibot.Model;
using Haruspex.Emit.Zod;
using Haruspex.Ir;

namespace Haruspex.Tests.Emit.Valibot;

/// <summary>
/// Valibot's own checks of a UUID and of ISO dates and times refuse forms Zod's accept and a server writes (observed:
/// <c>ValibotObservationTests</c>), so the Valibot emitter writes Zod 4.6.7's own patterns in their place. Here each such schema, of a
/// result in JSON and of a parameter's JSON sent, gives Zod's verdict on every string <c>tests/emit-check/src/valibot-parity.mjs</c>
/// asks about: every version and variant of a GUID and the forms near one, dates across the leap-year rules and each month's edges,
/// and times and date-times with each field's edges, fractions of each length and each kind of suffix. A difference fails.
/// </summary>
public class ValibotParityTests
{
    private static readonly List<(string Name, IrScalar Scalar, string Kind)> Scalars =
    [
        ("Guid", new IrScalar(IrScalarKind.Uuid, null, "uniqueidentifier"), "guid"),
        ("Date", new IrScalar(IrScalarKind.Date, null, "date"), "date"),
        ("DeclaredDate", new IrScalar(IrScalarKind.Date, null, null), "date"),
        ("DeclaredTime", new IrScalar(IrScalarKind.Time, null, null), "time"),
        ("DeclaredLocal", new IrScalar(IrScalarKind.Datetime, IrFormat.Local, null), "datetime"),
        ("DeclaredOffset", new IrScalar(IrScalarKind.Datetime, IrFormat.Offset, null), "datetime"),
        ("Datetime", new IrScalar(IrScalarKind.Datetime, IrFormat.Local, "datetime"), "datetime"),
        ("Small", new IrScalar(IrScalarKind.Datetime, IrFormat.Local, "smalldatetime"), "datetime"),
        .. Enumerable.Range(0, 8).SelectMany(n => new[]
        {
            ($"Time{n}", new IrScalar(IrScalarKind.Time, null, $"time({n})"), "time"),
            ($"Local{n}", new IrScalar(IrScalarKind.Datetime, IrFormat.Local, $"datetime2({n})"), "datetime"),
            ($"Offset{n}", new IrScalar(IrScalarKind.Datetime, IrFormat.Offset, $"datetimeoffset({n})"), "datetime"),
        }),
    ];

    [Fact]
    public void Each_pattern_in_place_of_zod_s_check_gives_zod_s_verdict_on_every_value_asked_about()
    {
        // A result in JSON of each scalar, and a parameter whose declared JSON holds one, which is checked as it is sent.
        var document = new IrDocument(
            new IrSource("tsql"),
            [.. Scalars.SelectMany(s => new[]
            {
                new IrObject($"s.{s.Name}", s.Name, IrObjectKind.Procedure, "p.sql:1:1", [], [new IrResult(IrEncoding.Json, new IrArray(new IrRef(s.Name + "Row")), [])]),
                new IrObject($"s.Send{s.Name}", "Send" + s.Name, IrObjectKind.Procedure, "p.sql:1:1",
                    [new IrParameter("@doc", new IrScalar(IrScalarKind.String, null, "nvarchar(max)"), false, new IrPassedIn()) { Content = new IrRef(s.Name + "Doc") }], []),
            })],
            Scalars.SelectMany(s => new[] { s.Name + "Row", s.Name + "Doc" }.Select(n => (n, s.Scalar)))
                .ToDictionary(t => t.n, t => new IrObjectType([new IrField("v", t.Scalar, IrPresence.Always, [])]), StringComparer.Ordinal),
            []);
        var cases = new JsonObject
        {
            ["schemas"] = new JsonArray([.. Scalars.SelectMany(s => new JsonNode[]
            {
                new JsonObject { ["schema"] = ValibotModule.SchemaOf(s.Name + "Row"), ["kind"] = s.Kind },
                new JsonObject { ["schema"] = ValibotModule.SchemaOf(ValibotModule.ParametersOf("Send" + s.Name)), ["kind"] = s.Kind, ["key"] = "doc" },
            })]),
        };

        var differences = Run(ZodEmitter.Emit(document).Expected(), ValibotEmitter.Emit(document).Expected(), cases);
        Assert.True(
            differences.GetArrayLength() == 0,
            $"{differences.GetArrayLength()} values decided otherwise than Zod decides them, the first:\n"
            + string.Join('\n', differences.EnumerateArray().Take(30).Select(d => string.Create(CultureInfo.InvariantCulture, $"{d.GetProperty("schema")}: {d.GetProperty("value")} {(d.GetProperty("zod").GetBoolean() ? "accepted by Zod, refused by Valibot" : "refused by Zod, accepted by Valibot")}"))));
    }

    private static JsonElement Run(string zod, string valibot, JsonObject cases)
    {
        EmitCheckPackage.RequireNode(RepositoryPaths.EmitCheck, "the Valibot patterns were not compared with Zod's checks");
        EmitCheckPackage.EnsureInstalled(RepositoryPaths.EmitCheck);

        // Under accept/, which git ignores, so that the modules' imports of zod and valibot resolve to the package's own.
        var folder = Path.Combine(RepositoryPaths.EmitCheck, "accept", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "zod.ts"), zod);
            File.WriteAllText(Path.Combine(folder, "valibot.ts"), valibot);
            File.WriteAllText(Path.Combine(folder, "cases.json"), cases.ToJsonString());
            Assert.True(
                EmitCheckPackage.TryRun("node", [Path.Combine("src", "valibot-parity.mjs"), folder], RepositoryPaths.EmitCheck, out var output, out var why),
                $"The parity check was not run ({why}):\n{output}");
            // Every schema asked about every string of its kind, so that a check that ran on nothing can't pass.
            var checkedCount = int.Parse(output.Split(' ')[0], CultureInfo.InvariantCulture);
            Assert.True(checkedCount > 100_000, $"Only {checkedCount} values were checked:\n{output}");
            return JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "differences.json"))).RootElement.Clone();
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
