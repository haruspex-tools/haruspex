using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>What each variant of a union refuses so that a value keeps every key (<see cref="IrVariants"/>).</summary>
public class IrVariantsTests
{
    private static readonly IrScalar Number = new(IrScalarKind.Number, IrFormat.Int32, "int");

    private static IrField Field(string name, IrType type) => new(name, type, IrPresence.OmittedWhenNull, []);

    private static IrObjectType Object(bool open, params IrField[] fields) => new([.. fields]) { Open = open };

    /// <summary>What <paramref name="type"/> refuses, one line for each place that refuses something: <c>0.kids[]: -b</c>.</summary>
    private static string[] Refused(IrType type, bool checks, params (string Name, IrObjectType Type)[] types)
    {
        var named = types.ToDictionary(t => t.Name, t => t.Type, StringComparer.Ordinal);
        var document = new IrDocument(
            new IrSource("tsql"),
            [new IrObject("x.p", "P", IrObjectKind.Procedure, "p.sql:1:1", [], [new IrResult(IrEncoding.Json, type, [])])],
            named,
            []);
        return [.. Lines(new IrVariants(named, IrTypeGraph.Of(document), checks).Of(type), "")];
    }

    private static IEnumerable<string> Lines(IrVariantKeys? keys, string at)
    {
        if (keys is null)
            yield break;
        if (keys.Keys.Count > 0)
            yield return $"{at}: -{string.Join(" -", keys.Keys)}";
        if (keys.Closed)
            yield return $"{at}: closed";
        for (var i = 0; i < keys.Children.Count; i++)
        {
            foreach (var line in Lines(keys.Children[i], $"{at}/{i}"))
                yield return line;
        }

        foreach (var field in keys.Fields.Where(f => !f.AsDeclared))
        {
            foreach (var line in Lines(field.Refusal, $"{at}.{field.Key}"))
                yield return line;
        }
    }

    private static readonly (string, IrObjectType) A = ("A", Object(false, Field("p", Number)));
    private static readonly (string, IrObjectType) B = ("B", Object(false, Field("q", Number)));

    [Fact]
    public void Each_closed_object_refuses_the_keys_only_the_others_have() =>
        Assert.Equal(["/0: -q", "/1: -p"], Refused(new IrUnion([new IrRef("A"), new IrRef("B"), Number]), true, A, B));

    /// <summary>The open object's own keys aren't named: any other key is refused with them.</summary>
    [Fact]
    public void An_object_beside_an_open_one_is_closed_and_the_open_one_refuses_nothing() =>
        Assert.Equal(["/0: closed"], Refused(new IrUnion([new IrRef("A"), new IrRef("Open")]), true, A, ("Open", Object(true, Field("q", Number)))));

    public static TheoryData<IrType> AnyKeys { get; } =
    [
        new IrRecord(Number, []), new IrAnyJson(), new IrAnyJson(ObjectOrArray: true), new IrUnknownType(IrUnknownReason.UnsupportedExpression), new IrImport("X", "./x.ts"),
    ];

    [Theory]
    [MemberData(nameof(AnyKeys))]
    public void An_object_is_closed_beside_each_type_that_may_hold_any_key(IrType sibling) =>
        Assert.Equal(["/0: closed"], Refused(new IrUnion([new IrRef("A"), sibling]), true, A));

    [Fact]
    public void An_object_beside_an_array_or_a_scalar_is_not_closed() =>
        Assert.Empty(Refused(new IrUnion([new IrRef("A"), new IrArray(new IrAnyJson()), Number]), true, A));

    [Fact]
    public void A_target_that_only_describes_values_closes_nothing() =>
        Assert.Empty(Refused(new IrUnion([new IrRef("A"), new IrRecord(Number, [])]), false, A));

    /// <summary>The text is checked and handed over as it is, so nothing in it is stripped.</summary>
    [Fact]
    public void An_object_in_json_text_is_not_closed() =>
        Assert.Empty(Refused(new IrUnion([new IrJsonText(new IrRef("A")), new IrJsonText(new IrRecord(Number, []))]), true, A));

    [Fact]
    public void A_tuple_s_items_are_told_apart_by_position_and_from_an_array_s()
    {
        static IrTuple Pair(string second) => new([new IrElement(Number, []), new IrElement(new IrRef(second), [])]);

        Assert.Equal(["/0/1: -q", "/1/1: -p"], Refused(new IrUnion([Pair("A"), Pair("B")]), true, A, B));
        Assert.Equal(["/0/1: -q", "/1/0: -p"], Refused(new IrUnion([Pair("A"), new IrArray(new IrRef("B"))]), true, A, B));
    }

    [Fact]
    public void Tuples_of_other_lengths_are_never_the_same_value() =>
        Assert.Empty(Refused(new IrUnion([new IrTuple([new IrElement(new IrRef("A"), [])]), new IrTuple([new IrElement(new IrRef("B"), []), new IrElement(Number, [])])]), true, A, B));

    [Fact]
    public void A_map_s_values_are_told_apart_from_a_map_s_and_an_object_s() =>
        Assert.Equal(
            ["/0/0: -q", "/1: closed", "/1.x: -p"],
            Refused(new IrUnion([new IrRecord(new IrRef("A"), []), new IrRef("Holder")]), true, A, B, ("Holder", Object(false, Field("x", new IrRef("B"))))));

    /// <summary>What any JSON may hold is any JSON, so an object is closed at every depth beside it.</summary>
    [Fact]
    public void An_object_below_one_beside_any_json_is_closed_too() =>
        Assert.Equal(
            ["/0: closed", "/0.x/0: closed"],
            Refused(new IrUnion([new IrRef("Holder"), new IrAnyJson()]), true, A, ("Holder", Object(false, Field("x", new IrArray(new IrRef("A")))))));

    [Fact]
    public void Objects_are_told_apart_through_fields_items_and_a_union_below() =>
        Assert.Equal(
            ["/0.x/0: -q", "/1.x/0/0: -p"],
            Refused(new IrUnion([new IrRef("Left"), new IrRef("Right")]), true, A, B,
                ("Left", Object(false, Field("x", new IrArray(new IrRef("A"))))),
                ("Right", Object(false, Field("x", new IrArray(new IrUnion([new IrRef("B"), Number])))))));

    [Fact]
    public void What_json_text_holds_tells_variants_apart_only_for_a_target_that_reads_it()
    {
        var type = new IrUnion([new IrJsonText(new IrRef("A")), new IrJsonText(new IrRef("B"))]);

        Assert.Equal(["/0/0: -q", "/1/0: -p"], Refused(type, true, A, B));
        Assert.Empty(Refused(type, false, A, B));
    }

    [Fact]
    public void A_cycle_is_gone_into_once()
    {
        var kids = new IrArray(new IrRef("Tree"));
        var buds = new IrArray(new IrRef("Bush"));

        Assert.Equal(
            ["/0: -b", "/0.kids/0: -b", "/1: -a", "/1.kids/0: -a"],
            Refused(new IrUnion([new IrRef("Tree"), new IrRef("Bush")]), true,
                ("Tree", Object(false, Field("kids", kids), Field("a", Number))),
                ("Bush", Object(false, Field("kids", buds), Field("b", Number)))));
    }

    [Fact]
    public void A_type_with_no_union_refuses_nothing() => Assert.Empty(Refused(new IrArray(new IrRef("A")), true, A));
}
