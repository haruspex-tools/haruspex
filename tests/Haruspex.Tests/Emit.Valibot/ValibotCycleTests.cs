using System.Text.Json.Nodes;
using Haruspex.Emit.Types;
using Haruspex.Emit.Valibot;
using Haruspex.Emit.Valibot.Model;
using Haruspex.Emit.Zod;
using Haruspex.Ir;
using Haruspex.Tests.Emit.Zod;

namespace Haruspex.Tests.Emit.Valibot;

/// <summary>
/// Recursive types whose cycle goes through a union of objects, as <c>JSON_QUERY</c> over a <c>CASE</c> of a call to the function itself
/// and another object gives. A union's variants each refuse the others' keys in a copy of their object, and a copy holds its
/// recursive fields, the union among them: to write the union again inside the copy had no end, and the stack overflowed. The copy
/// reads the field from its type's own schema, so every depth is told apart as the first is. <c>EmitCheckTests</c> compiles
/// the module of <see cref="Document"/> and holds its types to its Zod module's.
/// </summary>
public class ValibotCycleTests
{
    private static readonly IrScalar Int = new(IrScalarKind.Number, IrFormat.Int32, "int");

    private static IrField Key(string name, IrType type) => new(name, type, IrPresence.Always, []);

    /// <summary>A key left out when null, so that a value without it doesn't say which object it is.</summary>
    private static IrField Maybe(string name, IrType type) => new(name, type, IrPresence.OmittedWhenNull, [new IrNullReason(IrNullRule.Unknown, "p.sql:1:1")]);

    private static IrUnion Either(params IrType[] variants) => new([.. variants]);

    private static IrRef To(string name) => new(name);

    private const string Awkward = "it's \"next\"] \\ */ @x\n";

    private static readonly Dictionary<string, IrObjectType> Types = new(StringComparer.Ordinal)
    {
        // The field is the type itself or another object.
        ["Node"] = new([Maybe("id", Int), Key("next", Either(To("Node"), To("Leaf")))]),
        ["Leaf"] = new([Maybe("label", Int)]),

        // Two objects that hold the same union of both.
        ["Ring"] = new([Maybe("ring", Int), Maybe("side", Either(To("Ring"), To("Hoop")))]),
        ["Hoop"] = new([Maybe("hoop", Int), Maybe("side", Either(To("Ring"), To("Hoop")))]),

        // Two functions that call each other.
        ["Ping"] = new([Maybe("ping", Int), Maybe("other", Either(To("Pong"), To("Leaf")))]),
        ["Pong"] = new([Maybe("pong", Int), Maybe("other", Either(To("Ping"), To("Leaf")))]),

        // An array of the union, whose key is no identifier.
        ["Branch"] = new([Maybe("name", Int), Key("sub parts", new IrArray(Either(To("Branch"), To("Twig"))))]),
        ["Twig"] = new([Maybe("size", Int), Maybe("sub parts", new IrArray(To("Leaf")))]),

        // A key that would end the string, the index, the comment or the line it is written in, read from its type and its schema by name.
        ["Turn"] = new([Maybe("turn", Int), Maybe(Awkward, Either(To("Turn"), To("Leaf")))]),

        // A union in a union, and unions that overlap without being the same.
        ["Knot"] = new([Maybe("knot", Int), Maybe("tied", Either(To("Leaf"), new IrArray(Either(To("Knot"), To("Loop")))))]),
        ["Loop"] = new([Maybe("loop", Int), Maybe("tied", Either(To("Knot"), new IrArray(Either(To("Loop"), To("Leaf")))))]),

        // One object beside what may hold any key, which closes it in a copy: the type itself beside a map, and two functions that call each
        // other, of which the one with no union is declared first.
        ["Vine"] = new([Maybe("vine", Int), Maybe("grown", Either(To("Vine"), new IrRecord(Int, [])))]),
        ["Root"] = new([Maybe("root", Int), Maybe("above", To("Stem"))]),
        ["Stem"] = new([Maybe("stem", Int), Maybe("below", Either(To("Root"), new IrRecord(Int, [])))]),

        // The same, where the copy writes again a field that holds the cycle's other type, beside a null in an array.
        ["Cane"] = new([Maybe("cane", Int), Maybe("shoots", Either(To("Bush"), new IrRecord(new IrArray(To("Leaf")), [])))]),
        ["Bush"] = new([Maybe("bush", Int), Maybe("under", new IrArray(To("Cane")) { ItemsNullableBecause = [new IrNullReason(IrNullRule.Unknown, "p.sql:1:1")] })]),
    };

    /// <summary>
    /// The same through JSON text. Its Zod module writes the text's function with its type, <c>(): z.ZodType =&gt;</c>, without which
    /// TypeScript can't infer the getter's (TS7023); <c>EmitCheckTests</c> compiles it.
    /// </summary>
    private static readonly Dictionary<string, IrObjectType> Texts = new(StringComparer.Ordinal)
    {
        ["Note"] = new([Maybe("note", Int), Maybe("text", new IrJsonText(Either(To("Note"), To("Leaf"))))]),
        ["Leaf"] = Types["Leaf"],
    };

    internal static IrDocument Document { get; } = Returning(Types);

    /// <summary>The document of <see cref="Texts"/>, whose cycle runs through JSON text.</summary>
    internal static IrDocument TextDocument { get; } = Returning(Texts);

    /// <summary>A document whose procedures each return one of the types or a leaf.</summary>
    private static IrDocument Returning(Dictionary<string, IrObjectType> types) => new(
        new IrSource("tsql"),
        [.. types.Keys.Select(name => new IrObject($"s.{name}", "Get" + name, IrObjectKind.Procedure, "p.sql:1:1", [], [new IrResult(IrEncoding.Json, Either(To(name), To(types.ContainsKey("Leaf") ? "Leaf" : types.Keys.Last())), [])]))],
        types,
        []);

    /// <summary>Values three objects deep, each holding the one key that says which object it is only at the bottom.</summary>
    private static readonly (string Type, string Value, bool Accepted)[] Cases =
    [
        ("GetNode", """{"id":1,"next":{"id":2,"next":{"next":{"label":3}}}}""", true),
        ("GetNode", """{"next":{"next":{"next":{"label":3}}}}""", true),
        ("GetNode", """{"next":{"next":{"next":{"label":"x"}}}}""", false),
        ("GetRing", """{"side":{"side":{"side":{"hoop":1}}}}""", true),
        ("GetRing", """{"side":{"side":{"side":{"ring":1}}}}""", true),
        ("GetRing", """{"side":{"hoop":1,"side":{"ring":2,"side":{"hoop":3}}}}""", true),
        ("GetHoop", """{"side":{"ring":1,"side":{"side":{"hoop":"x"}}}}""", false),
        ("GetPing", """{"other":{"other":{"other":{"pong":1}}}}""", true),
        ("GetPong", """{"other":{"other":{"other":{"label":1}}}}""", true),
        ("GetBranch", """{"sub parts":[{"sub parts":[{"size":1}]},{"size":2,"sub parts":[{"label":3}]}]}""", true),
        ("GetBranch", """{"sub parts":[{"sub parts":[{"name":1}]}]}""", false),
        ("GetTurn", """{"it's \"next\"] \\ */ @x\n":{"it's \"next\"] \\ */ @x\n":{"it's \"next\"] \\ */ @x\n":{"label":1}}}}""", true),
        ("GetTurn", """{"it's \"next\"] \\ */ @x\n":{"it's \"next\"] \\ */ @x\n":{"turn":"x"}}}""", false),
        ("GetKnot", """{"tied":[{"tied":[{"knot":1}]},{"tied":[{"loop":1}]},{"tied":{"label":1}}]}""", true),
        ("GetLoop", """{"tied":[{"tied":{"tied":[{"loop":1}]}}]}""", true),
        ("GetVine", """{"grown":{"grown":{"grown":{"101":2}}}}""", true),
        ("GetVine", """{"grown":{"grown":{"vine":1}}}""", true),
        ("GetVine", """{"grown":{"grown":{"101":"x"}}}""", false),
        ("GetRoot", """{"above":{"below":{"above":{"below":{"101":2}}}}}""", true),
        ("GetStem", """{"below":{"101":2}}""", true),
        ("GetCane", """{"shoots":{"under":[null,{"shoots":{"under":[null]}}]}}""", true),
        ("GetCane", """{"shoots":{"a":[{"label":1}],"b":[]}}""", true),
        ("GetBush", """{"under":[{"shoots":{"a":[{"label":1}]}},null]}""", true),
    ];

    private static readonly (string Type, string Value, bool Accepted)[] TextCases =
    [
        ("GetNote", """{"text":"{\"text\":\"{\\\"label\\\":1}\"}"}""", true),
        ("GetNote", """{"text":"{\"text\":\"{\\\"label\\\":true}\"}"}""", false),
    ];

    private static JsonArray Verdicts((string Type, string Value, bool Accepted)[] cases) => new([.. cases.Select(c =>
    {
        var verdict = ZodVerdictTests.Case("schema", ValibotModule.SchemaOf(c.Type), null, c.Accepted);
        verdict["value"] = JsonNode.Parse(c.Value);
        verdict["kept"] = true;
        return verdict;
    })]);

    [Fact]
    public void Every_depth_of_a_cycle_through_a_union_keeps_the_keys_that_say_which_object_it_is() =>
        ZodVerdictTests.Verdicts("module.ts", ValibotEmitter.Emit(Document).Expected(), Verdicts(Cases));

    [Fact]
    public void A_cycle_through_json_text_keeps_them_too() =>
        ZodVerdictTests.Verdicts("module.ts", ValibotEmitter.Emit(Returning(Texts)).Expected(), Verdicts(TextCases));

    [Fact]
    public void The_zod_module_of_a_cycle_through_json_text_decides_the_same() =>
        ZodVerdictTests.Verdicts("module.ts", ZodEmitter.Emit(TextDocument).Expected(), Verdicts(TextCases));

    /// <summary>
    /// Only JSON text whose content reaches a type on a cycle is written with its function's type, which is the type the helper takes, so
    /// no other module changes.
    /// </summary>
    [Fact]
    public void Json_text_is_written_with_its_function_s_type_only_where_its_content_is_recursive()
    {
        var module = ZodEmitter.Emit(TextDocument).Expected();
        var plain = ZodEmitter.Emit(Returning(new Dictionary<string, IrObjectType>(StringComparer.Ordinal)
        {
            ["Memo"] = new([Maybe("text", new IrJsonText(To("Leaf")))]),
            ["Leaf"] = Types["Leaf"],
        })).Expected();

        Assert.Contains("get text() { return jsonText((): z.ZodType => z.union([NoteSchema.extend(", module, StringComparison.Ordinal);
        Assert.Contains("text: jsonText(() => LeafSchema).optional(),", plain, StringComparison.Ordinal);
        Assert.DoesNotContain("(): z.ZodType", plain, StringComparison.Ordinal);
    }

    [Fact]
    public void The_zod_module_decides_the_same_and_keeps_the_same() =>
        ZodVerdictTests.Verdicts("module.ts", ZodEmitter.Emit(Document).Expected(), Verdicts(Cases));

    /// <summary>
    /// Documents of a few types that refer to each other at random, through unions, arrays, maps and JSON text, beside values that may hold any key and
    /// with nulls inside: each emitter ends, with a module of a size in proportion.
    /// </summary>
    [Fact]
    public void Unions_round_any_cycle_come_to_an_end()
    {
        foreach (var (n, types) in RandomTypes(400, deepest: 2).Index())
        {
            var document = Returning(types);

            var longest = new[] { ValibotEmitter.Emit(document).Expected(), ZodEmitter.Emit(document).Expected(), TypesEmitter.Emit(document).Expected() }.Max(module => module.Length);

            Assert.True(longest < 1_000_000, $"Document {n}'s module is {longest} characters long.");
        }
    }

    /// <summary>
    /// Random documents as one, each type's name with its document's number, for <c>EmitCheckTests</c> to compile. They are nested less than the
    /// ones above, since TypeScript gives up on a type that holds itself in unions many deep (TS2589).
    /// </summary>
    internal static IrDocument RandomDocument { get; } = Returning(RandomTypes(40, deepest: 1).SelectMany((types, n) =>
        types.Select(t => KeyValuePair.Create($"D{n}{t.Key}", t.Value with { Fields = [.. t.Value.Fields.Select(f => f with { Type = IrTypeTree.RenameReferences(f.Type, name => $"D{n}{name}") })] })))
        .ToDictionary(StringComparer.Ordinal));

    /// <summary>Random types that refer to each other, a document's at a time.</summary>
    private static IEnumerable<Dictionary<string, IrObjectType>> RandomTypes(int documents, int deepest)
    {
        // A fixed sequence, so that a failure's document is the same each time.
        var state = 8u;
        int Next(int low, int high)
        {
            state = (state * 1664525) + 1013904223;
            return low + (int)((state >> 16) % (uint)(high - low));
        }

        IrNullReason Null() => new(IrNullRule.Unknown, "p.sql:1:1");
        for (var n = 0; n < documents; n++)
        {
            var names = Enumerable.Range(0, Next(2, 6)).Select(i => "T" + i).ToList();
            IrType Any(int depth) => Next(0, depth > deepest ? 3 : 10) switch
            {
                0 or 1 => To(names[Next(0, names.Count)]),
                2 => Next(0, 4) switch { 0 => new IrAnyJson(), 1 => new IrUnknownType(IrUnknownReason.UnsupportedExpression), _ => new IrRecord(Int, []) },
                3 => new IrArray(Any(depth + 1)) { ItemsNullableBecause = Next(0, 2) == 0 ? [] : [Null()] },
                4 => new IrJsonText(Any(depth + 1)),
                5 => new IrRecord(Any(depth + 1), Next(0, 2) == 0 ? [] : [Null()]),
                _ => Either(Any(depth + 1), Any(depth + 1)),
            };
            yield return names.ToDictionary(name => name, name => new IrObjectType([Maybe("k" + name, Int), .. Enumerable.Range(0, Next(1, 3)).Select(i => Maybe("f" + i, Any(0)))]) { Open = Next(0, 6) == 0 }, StringComparer.Ordinal);
        }
    }

    /// <summary>The same from SQL: a function whose field is itself or another object, and two that call each other.</summary>
    [Theory]
    [InlineData("""
        CREATE FUNCTION yard.route(@stop int) RETURNS nvarchar(max) AS
        BEGIN
            RETURN (SELECT s.stop, JSON_QUERY(CASE WHEN s.next IS NULL THEN (SELECT s.gate FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) ELSE yard.route(s.next) END) AS onward
                FROM yard.stop AS s WHERE s.stop = @stop FOR JSON PATH, WITHOUT_ARRAY_WRAPPER);
        END
        """)]
    [InlineData("""
        CREATE FUNCTION yard.route(@stop int) RETURNS nvarchar(max) AS
        BEGIN
            RETURN (SELECT s.stop, JSON_QUERY(CASE WHEN s.next IS NULL THEN (SELECT s.gate FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) ELSE yard.back(s.next) END) AS onward
                FROM yard.stop AS s WHERE s.stop = @stop FOR JSON PATH, WITHOUT_ARRAY_WRAPPER);
        END
        GO
        CREATE FUNCTION yard.back(@stop int) RETURNS nvarchar(max) AS
        BEGIN
            RETURN (SELECT s.next, JSON_QUERY(CASE WHEN s.next IS NULL THEN (SELECT s.gate FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) ELSE yard.route(s.next) END) AS onward
                FROM yard.stop AS s WHERE s.stop = @stop FOR JSON PATH, WITHOUT_ARRAY_WRAPPER);
        END
        """)]
    public void Functions_that_call_themselves_in_one_branch_of_a_case_have_a_module(string functions)
    {
        var document = InferProcedure.Infer("yard.p", ("yard.sql", $"""
            CREATE TABLE yard.stop (stop int NOT NULL PRIMARY KEY, next int NULL, gate nvarchar(20) NOT NULL);
            GO
            {functions}
            GO
            CREATE PROCEDURE yard.p @stop int AS SELECT JSON_QUERY(yard.route(@stop)) AS route FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;
            """));

        Assert.Empty(document.Unknowns);
        Assert.Contains(".entries.onward)", ValibotEmitter.Emit(document).Expected(), StringComparison.Ordinal);
        Assert.NotEmpty(ZodEmitter.Emit(document).Expected());
        Assert.Contains("[\"onward\"] | undefined; ", TypesEmitter.Emit(document).Expected(), StringComparison.Ordinal);
    }

    /// <summary>The key as text in each place it is an index: of the type, in a schema's annotation, the Valibot module's type and the types module's, and of the schema's entries.</summary>
    [Fact]
    public void An_awkward_name_that_holds_a_union_is_quoted_where_a_copy_reads_it()
    {
        const string key = """["it's \"next\"] \\ */ @x\n"]""";
        var module = ValibotEmitter.Emit(Document).Expected();

        Assert.Contains("v.GenericSchema<unknown, Turn" + key + ">", module, StringComparison.Ordinal);
        Assert.Contains("?: Turn" + key + " | undefined;", module, StringComparison.Ordinal);
        Assert.Contains("v.lazy(() => TurnSchema.entries" + key + ")", module, StringComparison.Ordinal);
        Assert.Contains("Turn" + key + " | undefined", TypesEmitter.Emit(Document).Expected(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_copy_reads_a_field_that_holds_a_union_from_its_type_s_own_schema()
    {
        var module = ValibotEmitter.Emit(Document).Expected();

        Assert.Contains("""export const NodeSchema: v.GenericSchema<unknown, Node> & { readonly entries: { readonly next: v.GenericSchema<unknown, Node["next"]> } } = v.object({""", module, StringComparison.Ordinal);
        Assert.Contains("  next: v.lazy(() => NodeSchema.entries.next),\n  label: v.optional(v.never()),\n", module, StringComparison.Ordinal);
        Assert.Contains("""  "sub parts": v.lazy(() => BranchSchema.entries["sub parts"]),""", module, StringComparison.Ordinal);
        Assert.Contains("  side: v.optional(v.lazy(() => RingSchema.entries.side)),\n", module, StringComparison.Ordinal);
    }

    /// <summary>The module of types reads such a field by its key; that each type is Zod's is the emit check's (<c>cycles.types-equal.ts</c>).</summary>
    [Fact]
    public void A_copy_in_a_module_of_types_reads_the_field_s_type_from_its_interface()
    {
        var module = TypesEmitter.Emit(Document).Expected();

        Assert.Contains("""{ id?: number | undefined; next: Node["next"]; label?: undefined }""", module, StringComparison.Ordinal);
        Assert.Contains("""side?: Ring["side"] | undefined; hoop?: undefined }""", module, StringComparison.Ordinal);
        Assert.Contains("""; "sub parts": Branch["sub parts"]; size?: undefined; label?: undefined }""", module, StringComparison.Ordinal);
        Assert.Contains("which parses to { note?: number | undefined; text?: Note[\"text\"] | undefined; label?: undefined } | ", TypesEmitter.Emit(Returning(Texts)).Expected(), StringComparison.Ordinal);
    }
}
