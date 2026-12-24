using System.Text.Json.Nodes;
using Haruspex.Emit.JsonSchema;
using Haruspex.Emit.Valibot;
using Haruspex.Emit.Valibot.Model;
using Haruspex.Emit.Zod;
using Haruspex.Emit.Zod.Model;
using Haruspex.Ir;

namespace Haruspex.Tests.Emit.Zod;

/// <summary>
/// An object beside a variant that may hold any key, in each emitter's schemas
/// (docs/decisions/0239-an-object-beside-one-of-any-keys-is-closed-there.md): what the server returned is accepted down both branches and
/// keeps every key, and the object still strips where it stands alone.
/// </summary>
public class UnionSiblingTests
{
    private static readonly IrImport Import = new("NotesSchema", "./notes.ts");

    /// <summary>What <c>inn.contact</c>'s long branch holds, as inferred and as each other kind of type that may hold any key.</summary>
    public static TheoryData<string> Siblings { get; } = ["as inferred", "unknown", "import", "map", "open object"];

    [Theory]
    [MemberData(nameof(Siblings))]
    public void What_the_server_returned_keeps_every_key_beside_each_kind_of_sibling(string sibling)
    {
        var document = Contact(sibling);
        var cases = Recorded();

        ZodVerdictTests.Verdicts("module.ts", Own(ZodEmitter.Emit(document).Expected(), "z.any()"), Cases("schema", ZodModule.SchemaOf("Contact"), cases));
        ZodVerdictTests.Verdicts("module.ts", Own(ValibotEmitter.Emit(document).Expected(), "v.any()"), Cases("schema", ValibotModule.SchemaOf("Contact"), cases));
    }

    /// <summary>An application's own schema has no JSON Schema of its own here, so that sibling is left out.</summary>
    [Theory]
    [InlineData("as inferred")]
    [InlineData("unknown")]
    [InlineData("map")]
    [InlineData("open object")]
    public void The_json_schema_accepts_what_the_server_returned_beside_each_kind_of_sibling(string sibling)
    {
        var cases = Cases("definition", "Contact", Recorded());
        foreach (var c in cases)
            c!.AsObject().Remove("kept");
        ZodVerdictTests.Verdicts("document.json", JsonSchemaEmitter.Emit(Contact(sibling)).Expected(), cases);
    }

    /// <summary>The recorded notes of the kinds an unknown or any JSON takes; a map and an open object hold objects alone, so the array is left out for them.</summary>
    private static IrDocument Contact(string sibling)
    {
        var document = IrJsonReader.Read(File.ReadAllText(Path.Combine(Fixture.Named("guesthouse").Expected, "inn.contact.ir.verified.json")));
        IrType? type = sibling switch
        {
            "unknown" => new IrUnknownType(IrUnknownReason.UnsupportedExpression),
            "import" => Import,
            "map" => new IrUnion([new IrRecord(new IrAnyJson(), []), new IrArray(new IrAnyJson())]),
            "open object" => new IrUnion([new IrRef("Notes"), new IrArray(new IrAnyJson())]),
            _ => null,
        };
        if (type is null)
            return document;
        var types = document.Types.ToDictionary(t => t.Key, t => t.Key == "ContactRow2" ? t.Value with { Fields = [.. t.Value.Fields.Select(f => f.Name == "contact" ? f with { Type = type } : f)] } : t.Value, StringComparer.Ordinal);
        if (sibling == "open object")
            types["Notes"] = new IrObjectType([new IrField("allergy", new IrScalar(IrScalarKind.String, null, null), IrPresence.Optional, [])]) { Open = true };
        return document with { Types = types };
    }

    /// <summary>A module with the application's own schema written in it, since the verdicts are of one file.</summary>
    private static string Own(string module, string schema) =>
        module.Replace("import { NotesSchema } from './notes.ts'", $"const NotesSchema = {schema}", StringComparison.Ordinal);

    /// <summary>Each document the server returned from <c>inn.contact</c>, down both branches.</summary>
    private static List<JsonNode?> Recorded()
    {
        var rows = JsonNode.Parse(File.ReadAllText(Path.Combine(Fixture.Named("guesthouse").Expected, "inn.contact.rows.verified.json")))!;
        List<JsonNode?> documents = [.. rows["runs"]!.AsArray().Select(r => r!["results"]![0]!["json"]?.GetValue<string>()).Select(t => t is null ? null : JsonNode.Parse(t))];
        Assert.Equal(3, documents.Count);
        return documents;
    }

    private static JsonArray Cases(string kind, string name, List<JsonNode?> values) =>
        [.. values.Select(v => new JsonObject { [kind] = name, ["value"] = v?.DeepClone(), ["accepted"] = true, ["kept"] = true })];

    private static readonly IrScalar Number = new(IrScalarKind.Number, IrFormat.Int32, "int");

    /// <summary>A row with a field <c>u</c>, a <c>Card</c> or a map of numbers, and a field <c>alone</c>, the same <c>Card</c>.</summary>
    private static IrDocument Shared() => new(
        new IrSource("tsql"),
        [new IrObject("s.p", "P", IrObjectKind.Procedure, "p.sql:1:1", [], [new IrResult(IrEncoding.Json, new IrArray(new IrRef("Row")), [])])],
        new Dictionary<string, IrObjectType>
        {
            ["Card"] = new([new IrField("total", Number, IrPresence.OmittedWhenNull, [])]),
            ["Row"] = new([new IrField("u", new IrUnion([new IrRef("Card"), new IrRecord(Number, [])]), IrPresence.Always, []), new IrField("alone", new IrRef("Card"), IrPresence.Always, [])]),
        },
        []);

    private static JsonObject Row(string kind, string u, string alone, bool accepted, bool kept) => new()
    {
        [kind] = kind == "schema" ? "RowSchema" : "Row",
        ["value"] = new JsonObject { ["u"] = JsonNode.Parse(u), ["alone"] = JsonNode.Parse(alone) },
        ["accepted"] = accepted,
        ["kept"] = kept,
    };

    /// <summary>A key added to the database's object is stripped where the type stands alone and refused in the union, where it was the map's or nobody's.</summary>
    [Fact]
    public void The_same_type_still_strips_outside_the_union()
    {
        static JsonArray Rows() =>
        [
            Row("schema", """{"101":2,"102":1}""", """{"total":3}""", accepted: true, kept: true),
            Row("schema", """{"total":3}""", """{"total":3}""", accepted: true, kept: true),
            Row("schema", """{"total":3}""", """{"total":3,"added":"x"}""", accepted: true, kept: false),
            Row("schema", """{"total":3,"added":"x"}""", """{"total":3}""", accepted: false, kept: false),
        ];
        ZodVerdictTests.Verdicts("module.ts", ZodEmitter.Emit(Shared()).Expected(), Rows());
        ZodVerdictTests.Verdicts("module.ts", ValibotEmitter.Emit(Shared()).Expected(), Rows());
        ZodVerdictTests.Verdicts("document.json", JsonSchemaEmitter.Emit(Shared()).Expected(),
        [
            Row("definition", """{"101":2,"102":1}""", """{"total":3,"added":"x"}""", accepted: true, kept: false),
            Row("definition", """{"total":3,"added":"x"}""", """{"total":3}""", accepted: false, kept: false),
        ]);
    }

    /// <summary>
    /// The object is closed below the top too, wherever the sibling may hold any key at the same place: a value whose only unknown key is nested keeps
    /// it, since the sibling takes it.
    /// </summary>
    [Theory]
    [InlineData("object", """{"a":{"zz":1}}""")]
    [InlineData("array", """{"a":[{"zz":1}]}""")]
    [InlineData("tuple", """{"a":[1,{"zz":1}]}""")]
    [InlineData("map", """{"a":{"k":{"zz":1}}}""")]
    public void A_key_only_a_nested_object_does_not_list_is_kept(string shape, string value)
    {
        var inner = new IrRef("Inner");
        IrType at = shape switch
        {
            "array" => new IrArray(inner),
            "tuple" => new IrTuple([new IrElement(Number, []), new IrElement(inner, [])]),
            "map" => new IrRecord(inner, []),
            _ => inner,
        };
        IrType[] siblings = [new IrAnyJson(), new IrUnknownType(IrUnknownReason.UnsupportedExpression), new IrRef("Open"), new IrRef("OpenThere")];
        foreach (var sibling in siblings)
        {
            var shared = Shared();
            var document = shared with
            {
                Types = new Dictionary<string, IrObjectType>
                {
                    ["Inner"] = new([new IrField("x", Number, IrPresence.Optional, [])]),
                    ["Outer"] = new([new IrField("a", at, IrPresence.Optional, [])]),
                    ["Open"] = new([new IrField("q", Number, IrPresence.Optional, [])]) { Open = true },
                    ["OpenThere"] = new([new IrField("a", new IrAnyJson(), IrPresence.Optional, [])]) { Open = true },
                    ["Row"] = new([new IrField("u", new IrUnion([new IrRef("Outer"), sibling]), IrPresence.Always, [])]),
                },
            };
            JsonArray Kept() => [new JsonObject { ["schema"] = "RowSchema", ["value"] = new JsonObject { ["u"] = JsonNode.Parse(value) }, ["accepted"] = true, ["kept"] = true }];
            ZodVerdictTests.Verdicts("module.ts", ZodEmitter.Emit(document).Expected(), Kept());
            ZodVerdictTests.Verdicts("module.ts", ValibotEmitter.Emit(document).Expected(), Kept());
        }
    }

    /// <summary>Under the strict setting the type refuses such a key itself, so nothing is written twice.</summary>
    [Fact]
    public void A_strict_module_names_the_type_as_it_is()
    {
        Assert.Contains("z.union([CardSchema, z.record(", ZodEmitter.Emit(Shared(), new ZodOptions { Objects = ZodObjects.Strict }).Expected(), StringComparison.Ordinal);
        Assert.DoesNotContain("CardSchema.entries", ValibotEmitter.Emit(Shared(), new ValibotOptions { Objects = ValibotObjects.Strict }).Expected(), StringComparison.Ordinal);
        Assert.Equal(
            """{"$ref":"#/$defs/Card"}""",
            JsonNode.Parse(JsonSchemaEmitter.Emit(Shared(), new JsonSchemaOptions { Objects = JsonSchemaObjects.Strict }).Expected())!["$defs"]!["Row"]!["properties"]!["u"]!["anyOf"]![0]!.ToJsonString());
    }
}
