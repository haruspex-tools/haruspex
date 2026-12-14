using Haruspex.Emit.Valibot;
using Haruspex.Emit.Valibot.Lowering;
using Haruspex.Ir;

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

        Assert.All(Passable.Keys, name => Assert.Matches($@"(?m)^(?:export )?const \w+ = noArray\(v\.\w+\({{\n(?:  .*\n)*}}\)\)\nexport type {name} |^export const {name}Schema = shape", module));
        Assert.All(Safe.Keys, name => Assert.Contains($"export const {name}Schema = v.object({{\n", module, StringComparison.Ordinal));
    }

    /// <summary>The application's own schema may be <c>v.optional</c> of something, which nothing here can see, so its key counts as one that may be left out.</summary>
    [Fact]
    public void A_key_of_an_imported_schema_is_not_one_that_keeps_an_array_out()
    {
        Assert.True(ArrayKeys.Fit(new IrObjectType([Key("settings", new IrImport("SettingsSchema", "./s"))])));
        Assert.False(ArrayKeys.Fit(new IrObjectType([Key("settings", new IrImport("SettingsSchema", "./s")), Key("id", Int)])));
    }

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
