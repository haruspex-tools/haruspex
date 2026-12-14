using Haruspex.Emit.TypeScript;
using Haruspex.Ir;

namespace Haruspex.Tests.Emit.TypeScript;

/// <summary>
/// Which types' JSON may pass the <c>json</c> type's limits, and so is checked as it is sent (<see cref="JsonTypeLimits"/>). A type
/// wrongly said not to goes unchecked without a word, so every kind of type the IR has is asked about here, by name.
/// Why: docs/decisions/0210-json-a-function-writes-is-checked-for-the-json-type-s-limits.md.
/// </summary>
public class JsonTypeLimitsTests
{
    private static readonly IrScalar Text = new(IrScalarKind.String, null, null);

    /// <summary>For each kind of type, its verdict as an array's item, where a scalar isn't at the top, and whether every type of the kind has it.</summary>
    private static readonly (IrType Type, bool MayPass)[] Items =
    [
        (Text, false),
        (new IrJsonText(), false),
        (new IrJsonText(new IrAnyJson()), false), // A string there, whatever it holds.
        (new IrArray(Text), false),
        (new IrArray(new IrAnyJson()), true),
        (new IrTuple([new IrElement(Text, []), new IrElement(Text, [])]), false),
        (new IrTuple([new IrElement(Text, []), new IrElement(new IrAnyJson(), [])]), true),
        (new IrUnion([Text, new IrArray(Text)]), false),
        (new IrUnion([Text, new IrAnyJson()]), true),
        (new IrRef("Closed"), false),
        (new IrRef("Empty"), false),
        (new IrRef("Open"), true),
        (new IrRef("HoldsAny"), true),
        (new IrRef("HoldsOpen"), true),
        (new IrRef("Tree"), true),
        (new IrRef("HoldsTree"), true),
        (new IrRef("LongKey"), true),
        (new IrRef("LongestKey"), false),
        (new IrRef("NotDeclared"), true),
        (new IrRecord(Text, []), true),
        (new IrAnyJson(), true),
        (new IrAnyJson(ObjectOrArray: true), true),
        (new IrImport("NoteSchema", "./note.js"), true),
        (new IrUnknownType(IrUnknownReason.UnsupportedExpression), true),
    ];

    private static readonly Dictionary<string, IrObjectType> Types = new(StringComparer.Ordinal)
    {
        ["Closed"] = Object(("note", Text), ("parts", new IrArray(new IrRef("Empty"))), ("more", new IrRef("Empty"))),
        ["Empty"] = Object(),
        ["Open"] = Object(("note", Text)) with { Open = true },
        ["HoldsAny"] = Object(("note", Text), ("extra", new IrAnyJson())),
        ["HoldsOpen"] = Object(("inner", new IrRef("Open")), ("note", Text)),
        ["Tree"] = Object(("branches", new IrArray(new IrRef("Branch")))),
        ["Branch"] = Object(("tree", new IrRef("Tree"))),
        ["HoldsTree"] = Object(("branch", new IrRef("Branch")), ("tree", new IrRef("Tree"))),
        ["LongKey"] = Object((new string('\u0001', 1334), Text)),
        ["LongestKey"] = Object((new string('\u0001', 1333), Text)),
    };

    private static IrObjectType Object(params (string Name, IrType Type)[] fields) => new([.. fields.Select(f => new IrField(f.Name, f.Type, IrPresence.Always, []))]);

    [Fact]
    public void Only_a_type_whose_nesting_and_keys_are_all_declared_goes_unchecked() =>
        Assert.Equal(Items.Select(i => $"{i.Type}: {i.MayPass}"), Items.Select(i => $"{i.Type}: {JsonTypeLimits.MayPass(new IrArray(i.Type), Types)}"));

    [Fact]
    public void Every_kind_of_type_the_IR_has_is_asked_about() =>
        Assert.Equal(
            typeof(IrType).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(IrType)) && !t.IsAbstract).Select(t => t.Name).Order(StringComparer.Ordinal),
            Items.Select(i => i.Type.GetType().Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));

    [Fact]
    public void A_scalar_at_the_top_is_checked_in_any_branch_of_a_union()
    {
        Assert.True(JsonTypeLimits.MayPass(Text, Types));
        Assert.True(JsonTypeLimits.MayPass(new IrJsonText(), Types));
        Assert.True(JsonTypeLimits.MayPass(new IrUnion([new IrArray(Text), new IrUnion([new IrRef("Closed"), Text])]), Types));
        Assert.False(JsonTypeLimits.MayPass(new IrUnion([new IrArray(Text), new IrRef("Closed")]), Types));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Declared_nesting_is_checked_from_129_levels(bool objects)
    {
        Assert.False(JsonTypeLimits.MayPass(Nested(128, out var types), types));
        Assert.True(JsonTypeLimits.MayPass(Nested(129, out types), types));

        IrType Nested(int levels, out Dictionary<string, IrObjectType> named)
        {
            named = new(StringComparer.Ordinal);
            IrType type = Text;
            for (var level = 0; level < levels; level++)
            {
                if (objects)
                    named[$"T{level}"] = Object(("a", Text), ("k", type));
                type = objects ? new IrRef($"T{level}") : level % 2 == 0 ? new IrArray(type) : new IrTuple([new IrElement(Text, []), new IrElement(type, [])]);
            }

            return type;
        }
    }
}
