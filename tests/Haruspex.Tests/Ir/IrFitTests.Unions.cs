using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// Objects of a union, and objects that may hold keys they don't list: a key the running application would strip on its own is refused where another
/// variant may have it, and an object that becomes open may hold any key (docs/decisions/0241-a-type-fits-only-where-the-server-keeps-every-value.md).
/// </summary>
public partial class IrFitTests
{
    private const string EitherKey = "CREATE PROCEDURE shop.either @n int AS IF @n = 1 SELECT 1 AS a FOR JSON PATH ELSE SELECT 2 AS b FOR JSON PATH;";

    private static readonly IrScalar Whole = new(IrScalarKind.Number, IrFormat.Int32, "int");

    private static IrField Key(string name, IrType? type = null, bool optional = false) => new(name, type ?? Whole, optional ? IrPresence.Optional : IrPresence.Always, []);

    /// <summary>A procedure whose one result, a column's JSON text, holds <paramref name="content"/>, whose types are <paramref name="types"/>.</summary>
    private static IrDocument Holding(IrType content, params (string Name, bool Open, IrField[] Fields)[] types) => Infer(ListOrders) with
    {
        Objects = [new IrObject("shop.held", "held", IrObjectKind.Procedure, "procedures.sql:1:1", [], [new IrResult(IrEncoding.Json, content, [])])],
        Types = types.ToDictionary(t => t.Name, t => new IrObjectType([.. t.Fields]) { Open = t.Open }, StringComparer.Ordinal),
    };

    /// <summary>Each finding with why, up to its first comma.</summary>
    private static List<string> Held(IrDocument application, IrDocument database, bool strict = false) =>
        [.. IrFit.Of(application, database, new IrFitOptions { StrictObjects = strict }).Select(f => $"{f}: {f.Why}")];

    [Fact]
    public void A_key_added_to_one_variant_that_another_lists_is_refused()
    {
        var both = Edit(EitherKey, "1 AS a", "1 AS a, 3 AS b");
        var third = Edit(EitherKey, "1 AS a", "1 AS a, 3 AS c");

        Assert.Equal(["refused: shop.either results[0][].b: added (number (int32), int): another variant of the application's union lists this key, so its schema refuses it here"], Held(Infer(EitherKey), Infer(both)));
        Assert.Equal(["ignored: shop.either results[0][].c: added (number (int32), int): the application's schema strips a key it doesn't list"], Held(Infer(EitherKey), Infer(third)));
        Assert.Empty(Fit(Infer(EitherKey), Infer(EitherKey)));
    }

    [Fact]
    public void A_key_added_to_one_variant_fits_where_the_value_is_then_another_variant_whole()
    {
        IrUnion either = new([new IrRef("One"), new IrRef("Two")]);
        var application = Holding(either, ("One", false, [Key("a")]), ("Two", false, [Key("a"), Key("b")]));

        Assert.Empty(Fit(application, Holding(either, ("One", false, [Key("a"), Key("b")]), ("Two", false, [Key("a"), Key("b")]))));
        Assert.StartsWith(
            "refused: shop.held results[0].b: type changed from number (int32) to string",
            Assert.Single(Fit(application, Holding(either, ("One", false, [Key("a"), Key("b", new IrScalar(IrScalarKind.String, null, null))]), ("Two", false, [Key("a"), Key("b")])))),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("nested")]
    [InlineData("items")]
    [InlineData("tuple")]
    [InlineData("values")]
    public void A_key_added_inside_one_variant_is_refused_where_another_lists_it_at_the_same_place(string place)
    {
        IrType Wrapped(string inner) => place switch
        {
            "nested" => new IrRef($"Outer{inner}"),
            "items" => new IrArray(new IrRef(inner)),
            "tuple" => new IrTuple([new IrElement(new IrRef(inner), [])]),
            _ => new IrRecord(new IrRef(inner), []),
        };
        IrDocument Of(params IrField[] one) => Holding(
            new IrUnion([Wrapped("One"), Wrapped("Two")]),
            ("One", false, one), ("Two", false, [Key("b")]), ("OuterOne", false, [Key("in", new IrRef("One"))]), ("OuterTwo", false, [Key("in", new IrRef("Two"))]));

        Assert.Contains("another variant", Assert.Single(Held(Of(Key("a")), Of(Key("a"), Key("b")))), StringComparison.Ordinal);
        Assert.StartsWith("ignored", Assert.Single(Held(Of(Key("a")), Of(Key("a"), Key("c")))), StringComparison.Ordinal);
    }

    [Fact]
    public void A_key_added_to_an_object_beside_one_of_any_keys_is_refused()
    {
        static IrDocument Of(params IrField[] one) => Holding(new IrUnion([new IrRef("One"), new IrRecord(new IrScalar(IrScalarKind.String, null, null), [])]), ("One", false, one));

        Assert.StartsWith("refused: shop.held results[0].b: added", Assert.Single(Held(Of(Key("a")), Of(Key("a"), Key("b")))), StringComparison.Ordinal);
    }

    [Fact]
    public void A_type_met_first_on_its_own_is_still_judged_where_it_is_met_in_a_union()
    {
        static IrDocument Of(params IrField[] one) => Holding(
            new IrTuple([new IrElement(new IrRef("One"), []), new IrElement(new IrUnion([new IrRef("One"), new IrRef("Two")]), [])]), ("One", false, one), ("Two", false, [Key("b")]));

        Assert.Equal(
            ["ignored: shop.held results[0][0].b: added (number (int32), int)", "refused: shop.held results[0][1].b: added (number (int32), int)"],
            Fit(Of(Key("a")), Of(Key("a"), Key("b"))));
    }

    [Fact]
    public void A_recursive_union_ends_and_fits_itself()
    {
        IrUnion either = new([new IrRef("One"), new IrRef("Two")]);
        IrDocument Of(params IrField[] more) => Holding(
            either, ("One", false, [Key("kids", new IrArray(either)), .. more]), ("Two", false, [Key("kids", new IrArray(new IrUnion([new IrRef("Two"), new IrRef("One")]))), Key("b", optional: true)]));

        Assert.Empty(Fit(Of(), Of()));
        Assert.Empty(Fit(Of(), Of(), strict: true));
        Assert.Empty(Fit(Of(), Of(Key("b"))));
        Assert.NotEmpty(Fit(Of(), Of(Key("b", new IrScalar(IrScalarKind.String, null, null)))));
    }

    [Fact]
    public void An_object_that_becomes_open_is_refused_under_strict_and_set_aside_otherwise()
    {
        var closed = Holding(new IrRef("One"), ("One", false, [Key("a")]));
        var open = Holding(new IrRef("One"), ("One", true, [Key("a")]));
        const string Change = "shop.held results[0]: type changed from an object of its keys alone to an object that may hold other keys";

        Assert.Equal([$"ignored: {Change}"], Fit(closed, open));
        Assert.Equal([$"refused: {Change}"], Fit(closed, open, strict: true));
        Assert.Empty(Fit(open, closed, strict: true));
        Assert.Empty(Fit(open, open, strict: true));
    }

    [Fact]
    public void An_object_that_becomes_open_is_refused_beside_a_variant_whose_keys_it_may_now_hold()
    {
        static IrDocument Of(bool open) => Holding(new IrUnion([new IrRef("One"), new IrRef("Two")]), ("One", open, [Key("a")]), ("Two", false, [Key("b")]));

        Assert.StartsWith("refused: shop.held results[0]: type changed from an object of its keys alone", Assert.Single(Fit(Of(open: false), Of(open: true))), StringComparison.Ordinal);
    }

    [Fact]
    public void A_key_an_open_object_no_longer_lists_may_arrive_with_any_value()
    {
        static IrDocument Of(bool open, params IrField[] more) => Holding(new IrRef("One"), ("One", open, [Key("a"), .. more]));
        var text = Key("note", new IrScalar(IrScalarKind.String, null, null), optional: true);
        var container = Key("note", new IrAnyJson(ObjectOrArray: true), optional: true);
        var any = Key("note", new IrAnyJson(), optional: true) with { NullableBecause = [new IrNullReason(IrNullRule.NullableColumn, "")] };

        Assert.Equal(["refused: shop.held results[0].note: removed (string)"], Fit(Of(open: true, text), Of(open: true)));
        Assert.Empty(Fit(Of(open: true, any), Of(open: true)));
        Assert.Equal(["refused: shop.held results[0].note: removed (any JSON object or array)"], Fit(Of(open: true, container), Of(open: true)));
        Assert.Empty(Fit(Of(open: false, text), Of(open: false)));
    }

    [Fact]
    public void An_open_object_keeps_a_key_added_even_under_strict()
    {
        static IrDocument Of(params IrField[] more) => Holding(new IrRef("One"), ("One", true, [Key("a"), .. more]));

        Assert.Empty(Fit(Of(), Of(Key("b")), strict: true));
        Assert.Empty(Fit(Of(), Of(Key("b"))));
    }

    /// <summary>JSON text in a column is checked by its variant's schema, which refuses a key the text in another variant's column lists.</summary>
    [Fact]
    public void A_key_added_to_json_text_is_refused_where_the_text_in_another_variant_lists_it()
    {
        static IrDocument Of(params IrField[] one) => Holding(
            new IrUnion([new IrRef("RowOne"), new IrRef("RowTwo")]),
            ("RowOne", false, [Key("text", new IrJsonText(new IrRef("One")))]), ("RowTwo", false, [Key("text", new IrJsonText(new IrRef("Two")))]), ("One", false, one), ("Two", false, [Key("b")]));

        Assert.StartsWith("refused: shop.held results[0].text<json>.b: added", Assert.Single(Fit(Of(Key("a")), Of(Key("a"), Key("b")))), StringComparison.Ordinal);
        Assert.StartsWith("ignored: shop.held results[0].text<json>.c: added", Assert.Single(Fit(Of(Key("a")), Of(Key("a"), Key("c")))), StringComparison.Ordinal);
    }

    /// <summary>A union inside a variant of another: a variant of the inner one is beside what the outer one's other variants hold there too.</summary>
    [Fact]
    public void A_key_added_to_a_variant_of_an_inner_union_is_refused_where_the_outer_union_s_other_variant_lists_it()
    {
        static IrDocument Of(params IrField[] one) => Holding(
            new IrUnion([new IrRef("OuterOne"), new IrRef("OuterTwo")]),
            ("OuterOne", false, [Key("p"), Key("d", new IrUnion([new IrRef("One"), new IrRef("Two")]))]), ("OuterTwo", false, [Key("q"), Key("d", new IrRef("Three"))]),
            ("One", false, one), ("Two", false, [Key("b")]), ("Three", false, [Key("c")]));

        Assert.StartsWith("refused: shop.held results[0].d.c: added", Assert.Single(Fit(Of(Key("a")), Of(Key("a"), Key("c")))), StringComparison.Ordinal);
        Assert.StartsWith("ignored: shop.held results[0].d.e: added", Assert.Single(Fit(Of(Key("a")), Of(Key("a"), Key("e")))), StringComparison.Ordinal);
    }
}
