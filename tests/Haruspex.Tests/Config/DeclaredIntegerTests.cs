using System.Text;
using Haruspex.Ir;

namespace Haruspex.Tests.Config;

/// <summary>
/// A parameter's declared <c>"type": "integer"</c> is read as a whole number of any size (<see cref="IrFacets.Whole"/>), so that
/// the generated function refuses a fraction; a <c>number</c>, and a column's declared integer, are not. Why:
/// docs/decisions/0190-a-declared-integer-is-checked-whole-before-it-is-sent.md.
/// </summary>
public class DeclaredIntegerTests
{
    private static readonly IrFactSource Declared = new(IrFactSourceKind.Declared, "shop.place_lines.@lines");

    /// <summary>What <c>shop.place_lines.@lines</c>, declared to hold an object whose <c>v</c> is <paramref name="schema"/>, reads.</summary>
    private static IrType Parameter(string schema)
    {
        using var dir = new TempDirectory();
        dir.File("schemas/lines.schema.json", $$"""{ "type": "object", "properties": { "v": {{schema}} } }""");
        var read = ConfigReader.Read(
            Encoding.UTF8.GetBytes("""{ "parameters": { "shop.place_lines.@lines": { "jsonSchema": "schemas/lines.schema.json" } } }"""),
            Path.Combine(dir.Path, "haruspex.json"),
            dir.Path);
        Assert.DoesNotContain(read.Diagnostics, d => d.IsError);
        var type = Assert.Single(Assert.Single(read.Expected().Parameters).Types).Value;
        return Assert.Single(type.Fields).Type;
    }

    [Fact]
    public void A_parameter_s_integer_is_whole() =>
        Assert.Equal(new IrFacets(Whole: new IrWhole(Declared)), Assert.IsType<IrScalar>(Parameter("""{ "type": "integer" }""")).Facets);

    /// <summary>A format of an integer says the number is whole already, so the IR says it once.</summary>
    [Theory]
    [InlineData("int32", IrFormat.Int32)]
    [InlineData("int64", IrFormat.Int64)]
    public void An_integer_s_format_says_it_is_whole(string format, IrFormat irFormat)
    {
        var v = Assert.IsType<IrScalar>(Parameter($$"""{ "type": "integer", "format": "{{format}}" }"""));

        Assert.Equal(irFormat, v.Format);
        Assert.Null(v.Facets);
    }

    /// <summary>A format haruspex doesn't check is warned of and left out, so the number is whole by the facet.</summary>
    [Fact]
    public void An_integer_of_a_format_left_out_is_whole() =>
        Assert.Equal(new IrWhole(Declared), Assert.IsType<IrScalar>(Parameter("""{ "type": "integer", "format": "uint8" }""")).Facets?.Whole);

    [Fact]
    public void An_integer_s_bounds_are_read_beside_its_wholeness() =>
        Assert.Equal(
            new IrFacets(Min: new IrBound("0", true, Declared), Max: new IrBound("256", false, Declared), Whole: new IrWhole(Declared)),
            Assert.IsType<IrScalar>(Parameter("""{ "type": "integer", "minimum": 0, "exclusiveMaximum": 256 }""")).Facets);

    [Fact]
    public void A_number_is_not_whole() =>
        Assert.Null(Assert.IsType<IrScalar>(Parameter("""{ "type": "number" }""")).Facets);

    /// <summary>
    /// <c>"type": ["integer", "number"]</c> allows every number, as the declaration's own check does: a whole number beside any
    /// number, never the whole number alone.
    /// </summary>
    [Fact]
    public void An_integer_or_a_number_allows_any_number()
    {
        var v = Parameter("""{ "type": ["integer", "number"] }""");

        Assert.Contains(v is IrUnion union ? union.Variants : [v], t => t is IrScalar { Kind: IrScalarKind.Number, Facets: null });
    }

    [Fact]
    public void A_nullable_integer_is_whole_when_it_is_not_null() =>
        Assert.Equal(new IrWhole(Declared), Assert.IsType<IrScalar>(Parameter("""{ "type": ["integer", "null"] }""")).Facets?.Whole);

    [Fact]
    public void A_column_s_declared_integer_is_not_whole()
    {
        using var dir = new TempDirectory();
        dir.File("schemas/settings.schema.json", """{ "type": "object", "properties": { "v": { "type": "integer" } } }""");
        var read = ConfigReader.Read(
            Encoding.UTF8.GetBytes("""{ "columns": { "shop.orders.settings": { "jsonSchema": "schemas/settings.schema.json" } } }"""),
            Path.Combine(dir.Path, "haruspex.json"),
            dir.Path);

        var type = Assert.Single(Assert.Single(read.Expected().Columns).Types).Value;
        Assert.Null(((IrScalar)Assert.Single(type.Fields).Type).Facets);
    }
}
