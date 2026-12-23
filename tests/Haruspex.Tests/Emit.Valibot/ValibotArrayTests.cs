using System.Text.Json.Nodes;
using Haruspex.Collections;
using Haruspex.Emit.Valibot;
using Haruspex.Emit.Valibot.Lowering;
using Haruspex.Emit.Valibot.Model;
using Haruspex.Ir;
using Haruspex.Tests.Emit.Zod;

namespace Haruspex.Tests.Emit.Valibot;

/// <summary>
/// An array is no object to the Valibot module, as it is none to the Zod module
/// (docs/decisions/0215-a-valibot-object-refuses-an-array.md). <c>EmitCheckTests</c> writes the modules of <see cref="Document"/> and
/// runs them, and the functions over them, with <c>src/arrays.mjs</c>; this holds which objects are written against arrays.
/// </summary>
public class ValibotArrayTests
{
    private static readonly IrScalar Int = new(IrScalarKind.Number, IrFormat.Int32, "int");

    private static readonly IrScalar Text = new(IrScalarKind.String, null, "nvarchar(max)");

    private static readonly IrFactSource Declared = new(IrFactSourceKind.Declared, "yard.add_lines.@lines");

    private static readonly IrUnknownType Unknown = new(IrUnknownReason.DynamicSql);

    private static IrField Key(string name, IrType type) => new(name, type, IrPresence.Always, []);

    private static IrField Maybe(string name, IrType type) => new(name, type, IrPresence.Optional, []);

    /// <summary>A line of the JSON a parameter is declared to hold: open, and its only key one that may be left out.</summary>
    private static readonly IrObjectType Line = new([Maybe("qty", new IrScalar(IrScalarKind.Number, null, null, new IrFacets(Max: new IrBound("99", true, Declared))))]) { Open = true };

    /// <summary>The objects an array could pass for, by the keys each requires.</summary>
    private static readonly Dictionary<string, IrObjectType> Passable = new(StringComparer.Ordinal)
    {
        ["Loose"] = Line,
        ["Spare"] = new([Maybe("note", Int)]),
        ["Bare"] = new([]),
        ["Sized"] = new([Key("length", Int)]),
        ["First"] = new([Key("0", Int), Maybe("note", Int)]),
        ["Member"] = new([Key("values", Unknown), Key("toString", Unknown)]),
    };

    /// <summary>Those whose required keys no array has: an index is written without a leading zero, and one key is enough.</summary>
    private static readonly Dictionary<string, IrObjectType> Safe = new(StringComparer.Ordinal)
    {
        ["Plain"] = new([Key("id", Int), Maybe("note", Int)]),
        ["Padded"] = new([Key("00", Int)]),
        ["Both"] = new([Key("length", Int), Key("width", Int)]),
        ["Cased"] = new([Key("Length", Int)]),
    };

    /// <summary>A procedure returning each object as JSON, one a record, and two that take what a list could be read as.</summary>
    internal static IrDocument Document { get; } = new(
        new IrSource("tsql"),
        [
            .. Passable.Keys.Concat(Safe.Keys).Select(name => Returning(name, new IrRef(name))),
            Returning("Counts", new IrRecord(Int, [])),
            Returning("Anything", new IrAnyJson()),
            Returning("Nested", new IrUnion([new IrRef("Spare"), new IrRef("Plain"), new IrArray(Int)])),
            Taking("yard.add_lines", "AddLines", "@lines", new IrUnion([new IrArray(new IrRef("Loose")), new IrRef("Loose")])),
            Taking("yard.add_counts", "AddCounts", "@counts", new IrRecord(Int, [])),
        ],
        new Dictionary<string, IrObjectType>([.. Passable, .. Safe]),
        []);

    private static IrObject Returning(string name, IrType type) =>
        new($"yard.{name}", "Get" + name, IrObjectKind.Procedure, "p.sql:1:1", [], [new IrResult(IrEncoding.Json, type, [])]);

    private static IrObject Taking(string id, string name, string parameter, IrType content) =>
        new(id, name, IrObjectKind.Procedure, "p.sql:1:1", [new IrParameter(parameter, Text, false, new IrPassedIn()) { Content = content }], []);

    [Fact]
    public void An_object_is_written_against_arrays_only_where_an_array_has_every_key_it_requires()
    {
        var module = ValibotEmitter.Emit(Document).Expected();

        Assert.All(Passable.Keys, name => Assert.Matches($@"(?m)^(?:export )?const \w+ = noArray\((?:openObject\()?v\.\w+\({{\n(?:  .*\n)*}}\)\)\)?\nexport type {name} |^export const {name}Schema = shape", module));
        Assert.All(Safe.Keys, name => Assert.Contains($"export const {name}Schema = v.object({{\n", module, StringComparison.Ordinal));
    }

    /// <summary>The application's own schema may be <c>v.optional</c> of something, which nothing here can see, so its key counts as one that may be left out.</summary>
    [Fact]
    public void A_key_of_an_imported_schema_is_not_one_that_keeps_an_array_out()
    {
        Assert.True(ArrayKeys.Fit(new IrObjectType([Key("settings", new IrImport("SettingsSchema", "./s"))])));
        Assert.False(ArrayKeys.Fit(new IrObjectType([Key("settings", new IrImport("SettingsSchema", "./s")), Key("id", Int)])));
    }

    /// <summary>A table type may have a column named <c>length</c> and no other, which an empty list has, so a row is written against arrays too.</summary>
    [Fact]
    public void A_list_is_no_row_of_a_table_type_whose_columns_a_list_has()
    {
        var row = new IrObjectType([Key("length", Int)]) { Identity = new IrTypeIdentity(IrTypeOwner.TableType, "yard.cut", "<yard.cut>") };
        var document = Of(new IrObject("yard.saw", "Saw", IrObjectKind.Procedure, "p.sql:1:1", [new IrParameter("@cuts", new IrArray(new IrRef("CutRow")), false, new IrPassedTable("yard.cut"))], [])) with
        {
            Types = new Dictionary<string, IrObjectType> { ["CutRow"] = row }.ToEquatableMap(t => t.Key, t => t.Value),
            TableTypes = new Dictionary<string, IrTableType> { ["yard.cut"] = new("yard", "cut", [new IrTableColumn("length", "int", false) { Type = Int }], "t.sql:1:1") }.ToEquatableMap(t => t.Key, t => t.Value),
        };

        Verdicts(document, "SawParams", ("""{"cuts":[{"length":2}]}""", true), ("""{"cuts":[[]]}""", false));
    }

    /// <summary>The config file names the result sets, and may name them as a list's own members. Their rows are unknown here, so their names alone decide.</summary>
    [Fact]
    public void A_list_is_no_object_of_named_result_sets_whose_names_a_list_has()
    {
        var document = Of(new IrObject("yard.sizes", "Sizes", IrObjectKind.Procedure, "p.sql:1:1", [], [Set("length"), Set("values")]));

        Verdicts(document, "Sizes", ("""{"length":1,"values":2}""", true), ("[]", false));

        static IrResult Set(string name) => new(IrEncoding.Json, Unknown, []) { Name = name };
    }

    /// <summary>A description goes round the schema that says the key may be left out, which must still be seen inside it.</summary>
    [Fact]
    public void A_list_is_no_parameters_object_whose_only_key_is_optional_and_described()
    {
        var document = Of(new IrObject("yard.find", "Find", IrObjectKind.Procedure, "p.sql:1:1", [new IrParameter("@size", Int, HasDefault: true, new IrPassedIn()) { Description = "How long it is." }], []));

        Verdicts(document, "FindParams", ("{}", true), ("""{"size":1}""", true), ("[]", false));
    }

    /// <summary>JSON a parameter is declared to hold may be checked by the application's own schema, which may be optional as a field's may.</summary>
    [Fact]
    public void A_parameter_whose_json_has_an_imported_schema_is_not_one_that_keeps_an_array_out()
    {
        Assert.Contains("SetParamsSchema = noArray(v.strictObject({\n", Setting(new IrImport("SettingsSchema", "./s")), StringComparison.Ordinal);
        Assert.Contains("SetParamsSchema = v.strictObject({\n", Setting(new IrArray(Int)), StringComparison.Ordinal);

        static string Setting(IrType content) => ValibotEmitter.Emit(Of(Taking("yard.set", "Set", "@settings", content))).Expected();
    }

    private static IrDocument Of(IrObject obj) => new(new IrSource("tsql"), [obj], new Dictionary<string, IrObjectType>(), []);

    /// <summary>Holds the schema of <paramref name="name"/> in the document's module to what it takes and refuses.</summary>
    private static void Verdicts(IrDocument document, string name, params (string Value, bool Accepted)[] cases) =>
        ZodVerdictTests.Verdicts("module.ts", ValibotEmitter.Emit(document).Expected(), new JsonArray([.. cases.Select(c =>
        {
            var verdict = ZodVerdictTests.Case("schema", ValibotModule.SchemaOf(name), null, c.Accepted);
            verdict["value"] = JsonNode.Parse(c.Value);
            return verdict;
        })]));

    [Theory]
    [InlineData("0", true)]
    [InlineData("10", true)]
    [InlineData("length", true)]
    [InlineData("constructor", true)]
    [InlineData("", false)]
    [InlineData("00", false)]
    [InlineData("-1", false)]
    [InlineData("1.5", false)]
    [InlineData("١", false)]
    [InlineData("name", false)]
    public void An_array_has_its_indexes_and_its_members_and_no_other_key(string key, bool has) => Assert.Equal(has, ArrayKeys.Has(key));
}
