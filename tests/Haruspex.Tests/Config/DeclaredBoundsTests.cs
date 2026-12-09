using System.Text;
using Haruspex.Diagnostics;
using Haruspex.Ir;

namespace Haruspex.Tests.Config;

/// <summary>
/// A number's <c>minimum</c>, <c>maximum</c>, <c>exclusiveMinimum</c> and <c>exclusiveMaximum</c> in a parameter's declaration: read
/// into the IR as the declaration's bounds, exactly as written, so that the generated function checks them; and still unchecked
/// (HAR3151) in a column's declaration. Why: docs/decisions/0189-a-declared-parameter-s-bounds-are-checked-before-it-is-sent.md.
/// </summary>
public class DeclaredBoundsTests
{
    private static readonly IrFactSource Declared = new(IrFactSourceKind.Declared, "shop.place_lines.@lines");

    /// <summary>What <c>shop.place_lines.@lines</c>, declared to hold an object whose <c>v</c> is <paramref name="number"/>, reads.</summary>
    private static (IrScalar V, List<Diagnostic> Problems) Parameter(string number)
    {
        using var dir = new TempDirectory();
        dir.File("schemas/lines.schema.json", $$"""{ "type": "object", "properties": { "v": {{number}} } }""");
        var read = ConfigReader.Read(
            Encoding.UTF8.GetBytes("""{ "parameters": { "shop.place_lines.@lines": { "jsonSchema": "schemas/lines.schema.json" } } }"""),
            Path.Combine(dir.Path, "haruspex.json"),
            dir.Path);
        Assert.DoesNotContain(read.Diagnostics, d => d.IsError);
        var declaration = Assert.Single(read.Expected().Parameters);
        var type = Assert.Single(declaration.Types).Value;
        return ((IrScalar)Assert.Single(type.Fields).Type, [.. read.Diagnostics]);
    }

    [Theory]
    [InlineData("""{ "type": "integer", "minimum": 0, "maximum": 255 }""", "0", true, "255", true)]
    [InlineData("""{ "type": "number", "exclusiveMinimum": 0, "exclusiveMaximum": 256 }""", "0", false, "256", false)]
    [InlineData("""{ "type": "number", "minimum": 1e-6, "maximum": 999999999999999868928 }""", "0.000001", true, "999999999999999868928", true)]
    [InlineData("""{ "type": "number", "exclusiveMinimum": -1E+21 }""", "-1000000000000000000000", false, null, false)]
    [InlineData("""{ "type": "number", "maximum": 12.50e-1 }""", null, false, "1.25", true)]
    public void A_parameter_s_declared_bounds_are_read_as_exact_decimal_text(string number, string? min, bool minInclusive, string? max, bool maxInclusive)
    {
        var (v, problems) = Parameter(number);

        Assert.Equal(min is null ? null : new IrBound(min, minInclusive, Declared), v.Facets?.Min);
        Assert.Equal(max is null ? null : new IrBound(max, maxInclusive, Declared), v.Facets?.Max);
        Assert.DoesNotContain(problems, d => d.Code == ConfigCodes.UncheckedKeyword);
    }

    [Theory]
    [InlineData("""{ "type": "number", "minimum": 2, "exclusiveMinimum": 2 }""", "2", false)]
    [InlineData("""{ "type": "number", "minimum": 3, "exclusiveMinimum": 2 }""", "3", true)]
    [InlineData("""{ "type": "number", "minimum": 1, "exclusiveMinimum": 2 }""", "2", false)]
    public void Of_two_bounds_on_one_side_the_tighter_is_read_the_exclusive_where_they_are_equal(string number, string min, bool inclusive) =>
        Assert.Equal(new IrBound(min, inclusive, Declared), Parameter(number).V.Facets?.Min);

    [Fact]
    public void A_bound_is_read_with_the_type_s_format_which_it_never_replaces()
    {
        var (v, _) = Parameter("""{ "type": "integer", "format": "int32", "minimum": -1e12, "maximum": 10 }""");

        Assert.Equal(IrFormat.Int32, v.Format);
        Assert.Equal(new IrBound("-1000000000000", true, Declared), v.Facets?.Min);
    }

    [Theory]
    [InlineData("""{ "type": "number", "exclusiveMinimum": true, "minimum": 0 }""", "exclusiveMinimum", "0")]
    [InlineData("""{ "type": "number", "maximum": "10" }""", "maximum", null)]
    [InlineData("""{ "type": "number", "minimum": 1e400 }""", "minimum", null)]
    [InlineData("""{ "type": "number", "maximum": -2e308 }""", "maximum", null)]
    [InlineData("""{ "type": "number", "minimum": 1e-500 }""", "minimum", null)]
    [InlineData("""{ "type": "number", "minimum": 1.7976931348623158e308 }""", "minimum", null)]
    [InlineData("""{ "type": "number", "maximum": -1.7976931348623158e308 }""", "maximum", null)]
    [InlineData("""{ "type": "number", "exclusiveMinimum": 1.79769313486231570001e308 }""", "exclusiveMinimum", null)]
    [InlineData("""{ "type": "number", "maximum": 1.7976931348623158e308 }""", "maximum", null)]
    [InlineData("""{ "type": "number", "minimum": -1.7976931348623158e308 }""", "minimum", null)]
    public void A_bound_that_is_not_a_number_or_that_no_double_comes_near_is_warned_of_and_not_read(string number, string keyword, string? min)
    {
        var (v, problems) = Parameter(number);

        Assert.Contains(problems, d => d.Code == ConfigCodes.UncheckedKeyword && d.At is JsonLocation { Path: var path } && path.EndsWith(keyword, StringComparison.Ordinal));
        Assert.Equal(min is null ? null : new IrFacets(Min: new IrBound(min, true, Declared)), v.Facets);
    }

    /// <summary>
    /// A step and a pattern stay unchecked in a parameter's declaration too: Zod tests a step with a tolerance, and runs a pattern as
    /// an ECMA 262 expression the declaration's own check doesn't, so neither could give the declaration's verdict exactly. An
    /// integer is still whole (decision 0190), which is the type's fact, not the step's.
    /// </summary>
    [Theory]
    [InlineData("""{ "type": "number", "multipleOf": 0.1 }""", "multipleOf", false)]
    [InlineData("""{ "type": "integer", "multipleOf": 5 }""", "multipleOf", true)]
    [InlineData("""{ "type": "string", "pattern": "^[0-9]+$" }""", "pattern", false)]
    public void A_parameter_s_step_and_pattern_are_warned_of_and_give_no_fact(string schema, string keyword, bool whole)
    {
        var (v, problems) = Parameter(schema);

        Assert.Contains(problems, d => d.Code == ConfigCodes.UncheckedKeyword && d.At is JsonLocation { Path: var path } && path.EndsWith(keyword, StringComparison.Ordinal));
        Assert.Equal(whole ? new IrFacets(Whole: new IrWhole(Declared)) : null, v.Facets);
    }

    [Fact]
    public void A_bound_beside_a_type_it_does_not_apply_to_is_neither_checked_nor_warned_of()
    {
        var (v, problems) = Parameter("""{ "type": "string", "minimum": 3 }""");

        Assert.Null(v.Facets);
        Assert.DoesNotContain(problems, d => d.Code == ConfigCodes.UncheckedKeyword);
    }

    [Fact]
    public void A_column_s_declared_bounds_stay_unchecked_and_warned_of()
    {
        using var dir = new TempDirectory();
        dir.File("schemas/settings.schema.json", """{ "type": "object", "properties": { "v": { "type": "number", "minimum": 0 } } }""");
        var read = ConfigReader.Read(
            Encoding.UTF8.GetBytes("""{ "columns": { "shop.orders.settings": { "jsonSchema": "schemas/settings.schema.json" } } }"""),
            Path.Combine(dir.Path, "haruspex.json"),
            dir.Path);

        Assert.Contains(read.Diagnostics, d => d.Code == ConfigCodes.UncheckedKeyword);
        var type = Assert.Single(Assert.Single(read.Expected().Columns).Types).Value;
        Assert.Null(((IrScalar)Assert.Single(type.Fields).Type).Facets);
    }
}
