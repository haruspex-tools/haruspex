using System.Text.Json;
using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// Whether a JSON value belongs to an IR content type (<see cref="IrJsonValues"/>): yes, no, or can't say, where no is said only
/// where the claim refuses the value. <c>check --baseline</c> builds a JSON parameter's witness on it
/// (docs/decisions/0185-a-baseline-s-json-content-is-judged-by-a-witness.md).
/// </summary>
public class IrJsonValuesTests
{
    private static readonly IrFactSource Type = new(IrFactSourceKind.Type, "");

    private static readonly IrNullReason Null = new(IrNullRule.Parameter, "p.sql:1:1");

    private static IrScalar Text(int? most = null, int? least = null, IrLengthUnit unit = IrLengthUnit.Utf16, IrValueSet? values = null) =>
        new(IrScalarKind.String, null, null, new IrFacets(
            Length: most is { } m ? new IrLength(m, false, unit, IrByteEncoding.Unknown, Type) : null,
            MinLength: least is { } l ? new IrMinLength(l, Type) { Unit = unit } : null,
            Values: values));

    private static IrScalar Number(IrFormat? format = null, string? min = null, string? max = null, IrDigits? digits = null) =>
        new(IrScalarKind.Number, format, null, new IrFacets(
            Min: min is null ? null : new IrBound(min, true, Type), Max: max is null ? null : new IrBound(max, true, Type), Digits: digits));

    private static IrDocument Document(params (string Name, IrObjectType Type)[] types) =>
        new(new IrSource("tsql"), [], types.ToDictionary(t => t.Name, t => t.Type, StringComparer.Ordinal), []);

    private static IrJsonAnswer Admits(string json, IrType type, IrDocument? document = null)
    {
        using var parsed = JsonDocument.Parse(json);
        return IrJsonValues.Admits(parsed.RootElement, type, document ?? Document());
    }

    [Theory]
    [InlineData("\"abc\"", IrJsonAnswer.Yes)]
    [InlineData("\"abcd\"", IrJsonAnswer.No)]
    [InlineData("\"\"", IrJsonAnswer.No)]
    [InlineData("3", IrJsonAnswer.No)]
    [InlineData("true", IrJsonAnswer.No)]
    [InlineData("{}", IrJsonAnswer.No)]
    public void A_string_is_judged_by_its_kind_and_lengths(string json, IrJsonAnswer answer) =>
        Assert.Equal(answer, Admits(json, Text(most: 3, least: 1)));

    [Fact]
    public void A_length_counts_its_own_unit_and_bytes_only_of_ascii()
    {
        // 😀 is two UTF-16 units and one code point.
        Assert.Equal(IrJsonAnswer.No, Admits("\"😀\"", Text(most: 1)));
        Assert.Equal(IrJsonAnswer.Yes, Admits("\"😀\"", Text(most: 1, unit: IrLengthUnit.CodePoints)));
        Assert.Equal(IrJsonAnswer.Yes, Admits("\"ab\"", Text(most: 2, unit: IrLengthUnit.Bytes)));
        Assert.Equal(IrJsonAnswer.CantSay, Admits("\"é\"", Text(most: 2, unit: IrLengthUnit.Bytes)));
    }

    [Fact]
    public void A_value_set_matched_exactly_refuses_any_other_value_and_one_matched_otherwise_can_t_say()
    {
        var exact = new IrValueSet([new IrValue("open", true)], IrValueMatch.Exact, []);
        var folded = exact with { Match = IrValueMatch.Collation, Fold = "ci" };

        Assert.Equal(IrJsonAnswer.Yes, Admits("\"open\"", Text(values: exact)));
        Assert.Equal(IrJsonAnswer.No, Admits("\"OPEN\"", Text(values: exact)));
        Assert.Equal(IrJsonAnswer.Yes, Admits("\"open\"", Text(values: folded)));
        Assert.Equal(IrJsonAnswer.CantSay, Admits("\"OPEN\"", Text(values: folded)));
    }

    [Theory]
    [InlineData("32767", IrJsonAnswer.Yes)]
    [InlineData("32768", IrJsonAnswer.No)]
    [InlineData("-32769", IrJsonAnswer.No)]
    [InlineData("0.5", IrJsonAnswer.No)]
    [InlineData("1.0", IrJsonAnswer.CantSay)]
    [InlineData("1e3", IrJsonAnswer.CantSay)]
    [InlineData("\"3\"", IrJsonAnswer.No)]
    public void An_integer_format_takes_its_range_and_no_fraction(string json, IrJsonAnswer answer) =>
        Assert.Equal(answer, Admits(json, Number(IrFormat.Int16)));

    /// <summary>A whole number has a zero fractional part, so <c>1.0</c> is one; an exponent isn't read. Why: decision 0190.</summary>
    [Theory]
    [InlineData("1", IrJsonAnswer.Yes)]
    [InlineData("1.0", IrJsonAnswer.Yes)]
    [InlineData("-12.000", IrJsonAnswer.Yes)]
    [InlineData("1.5", IrJsonAnswer.No)]
    [InlineData("0.01", IrJsonAnswer.No)]
    [InlineData("1e0", IrJsonAnswer.CantSay)]
    public void A_whole_number_takes_a_fraction_of_zeros_and_no_other(string json, IrJsonAnswer answer) =>
        Assert.Equal(answer, Admits(json, Number() with { Facets = new IrFacets(Whole: new IrWhole(Type)) }));

    /// <summary>A multiple of a step, exactly, as the declaration's own check divides (0.49).</summary>
    [Theory]
    [InlineData("0.07", "0.01", IrJsonAnswer.Yes)]
    [InlineData("1.005", "0.01", IrJsonAnswer.No)]
    [InlineData("-1.10", "0.01", IrJsonAnswer.Yes)]
    [InlineData("0.30000000000000004", "0.1", IrJsonAnswer.No)]
    [InlineData("0.9", "0.3", IrJsonAnswer.Yes)]
    [InlineData("1000", "250", IrJsonAnswer.Yes)]
    [InlineData("1050", "250", IrJsonAnswer.No)]
    [InlineData("0", "3", IrJsonAnswer.Yes)]
    [InlineData("1e2", "0.01", IrJsonAnswer.CantSay)]
    public void A_stepped_number_takes_its_multiples(string json, string step, IrJsonAnswer answer) =>
        Assert.Equal(answer, Admits(json, Number() with { Facets = new IrFacets(Step: new IrStep(step, Type)) }));

    [Theory]
    [InlineData("1234567.89", IrJsonAnswer.Yes)]
    [InlineData("0.001", IrJsonAnswer.No)]
    [InlineData("12345678", IrJsonAnswer.No)]
    [InlineData("1.10", IrJsonAnswer.Yes)]
    public void A_decimal_takes_its_digits(string json, IrJsonAnswer answer) =>
        Assert.Equal(answer, Admits(json, Number(IrFormat.Decimal, digits: new IrDigits(9, 2, Type))));

    [Fact]
    public void A_number_s_bounds_are_its_own()
    {
        Assert.Equal(IrJsonAnswer.Yes, Admits("255", Number(max: "255")));
        Assert.Equal(IrJsonAnswer.No, Admits("255.5", Number(max: "255")));
        Assert.Equal(IrJsonAnswer.No, Admits("-1", Number(min: "0")));
    }

    [Fact]
    public void A_date_is_a_calendar_date_and_a_uuid_or_time_of_its_shape_can_t_be_said()
    {
        Assert.Equal(IrJsonAnswer.Yes, Admits("\"2024-01-31\"", new IrScalar(IrScalarKind.Date, null, null)));
        Assert.Equal(IrJsonAnswer.No, Admits("\"2024-02-30\"", new IrScalar(IrScalarKind.Date, null, null)));
        Assert.Equal(IrJsonAnswer.No, Admits("\"x\"", new IrScalar(IrScalarKind.Uuid, null, null)));
        Assert.Equal(IrJsonAnswer.CantSay, Admits("\"6f9619ff-8b86-4011-b42d-00c04fd430c8\"", new IrScalar(IrScalarKind.Uuid, null, null)));
        Assert.Equal(IrJsonAnswer.CantSay, Admits("\"12:00\"", new IrScalar(IrScalarKind.Time, null, null)));
    }

    [Fact]
    public void An_object_refuses_a_required_key_missing_null_where_a_key_is_never_null_and_an_unlisted_key_only_when_closed()
    {
        var fields = new IrObjectType([
            new IrField("sku", Text(), IrPresence.Always, []),
            new IrField("qty", Number(), IrPresence.Optional, [Null]),
        ]);
        var closed = Document(("Line", fields));
        var open = Document(("Line", fields with { Open = true }));
        var line = new IrRef("Line");

        Assert.Equal(IrJsonAnswer.Yes, Admits("""{"sku":"a"}""", line, closed));
        Assert.Equal(IrJsonAnswer.Yes, Admits("""{"sku":"a","qty":null}""", line, closed));
        Assert.Equal(IrJsonAnswer.No, Admits("""{"qty":1}""", line, closed));
        Assert.Equal(IrJsonAnswer.No, Admits("""{"sku":null}""", line, closed));
        Assert.Equal(IrJsonAnswer.No, Admits("""{"sku":"a","colour":"red"}""", line, closed));
        Assert.Equal(IrJsonAnswer.Yes, Admits("""{"sku":"a","colour":"red"}""", line, open));
        Assert.Equal(IrJsonAnswer.No, Admits("""["sku"]""", line, closed));
    }

    [Fact]
    public void An_array_is_judged_by_its_bounds_and_each_item_and_null_by_whether_its_items_may_be()
    {
        var array = new IrArray(Number()) { MinItems = 1, MaxItems = 2 };

        Assert.Equal(IrJsonAnswer.Yes, Admits("[1,2]", array));
        Assert.Equal(IrJsonAnswer.No, Admits("[]", array));
        Assert.Equal(IrJsonAnswer.No, Admits("[1,2,3]", array));
        Assert.Equal(IrJsonAnswer.No, Admits("[null]", array));
        Assert.Equal(IrJsonAnswer.Yes, Admits("[null]", array with { ItemsNullableBecause = [Null] }));
    }

    [Fact]
    public void A_union_admits_what_one_variant_does_and_can_t_say_only_where_none_says_yes()
    {
        var union = new IrUnion([Number(IrFormat.Int16), new IrScalar(IrScalarKind.Uuid, null, null)]);

        Assert.Equal(IrJsonAnswer.Yes, Admits("3", union));
        Assert.Equal(IrJsonAnswer.No, Admits("true", union));
        Assert.Equal(IrJsonAnswer.CantSay, Admits("\"6f9619ff-8b86-4011-b42d-00c04fd430c8\"", union));
    }

    [Fact]
    public void Any_json_admits_everything_and_an_object_or_array_only_those()
    {
        Assert.Equal(IrJsonAnswer.Yes, Admits("3", new IrAnyJson()));
        Assert.Equal(IrJsonAnswer.No, Admits("3", new IrAnyJson(ObjectOrArray: true)));
        Assert.Equal(IrJsonAnswer.Yes, Admits("[]", new IrAnyJson(ObjectOrArray: true)));
    }

    [Fact]
    public void A_record_judges_every_value_and_a_type_that_isn_t_content_can_t_be_said()
    {
        var record = new IrRecord(Number(), []);

        Assert.Equal(IrJsonAnswer.Yes, Admits("""{"a":1,"b":2}""", record));
        Assert.Equal(IrJsonAnswer.No, Admits("""{"a":"x"}""", record));
        Assert.Equal(IrJsonAnswer.CantSay, Admits("\"x\"", new IrUnknownType(IrUnknownReason.UnsupportedSqlType)));
    }
}
