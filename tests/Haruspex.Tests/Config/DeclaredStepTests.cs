using System.Text;
using Haruspex.Diagnostics;
using Haruspex.Ir;

namespace Haruspex.Tests.Config;

/// <summary>
/// A parameter's declared <c>multipleOf</c> is read as a step (<see cref="IrFacets.Step"/>), written as exact decimal text, so that the
/// generated function refuses a number that is no multiple; a column's is not read. Beside <c>enum</c> or <c>const</c>, a listed
/// number that is no multiple is left out. Why: docs/decisions/0194-a-declared-step-is-checked-before-it-is-sent.md.
/// </summary>
public class DeclaredStepTests
{
    private static readonly IrFactSource Declared = new(IrFactSourceKind.Declared, "shop.place_lines.@lines");

    /// <summary>What <c>shop.place_lines.@lines</c>, declared to hold an object whose <c>v</c> is <paramref name="schema"/>, reads.</summary>
    private static (IrType? Type, IReadOnlyList<Diagnostic> Diagnostics) Read(string schema, string place = "parameters", string name = "shop.place_lines.@lines")
    {
        using var dir = new TempDirectory();
        dir.File("schemas/lines.schema.json", $$"""{ "type": "object", "properties": { "v": {{schema}} } }""");
        var read = ConfigReader.Read(
            Encoding.UTF8.GetBytes($$"""{ "{{place}}": { "{{name}}": { "jsonSchema": "schemas/lines.schema.json" } } }"""),
            Path.Combine(dir.Path, "haruspex.json"),
            dir.Path);
        if (read.Diagnostics.Any(d => d.IsError))
            return (null, read.Diagnostics);
        var types = place == "parameters" ? Assert.Single(read.Expected().Parameters).Types : Assert.Single(read.Expected().Columns).Types;
        return (Assert.Single(Assert.Single(types).Value.Fields).Type, read.Diagnostics);
    }

    private static IrScalar Parameter(string schema)
    {
        var (type, diagnostics) = Read(schema);
        Assert.DoesNotContain(diagnostics, d => d.IsError || d.Code == ConfigCodes.UncheckedKeyword);
        return Assert.IsType<IrScalar>(type);
    }

    /// <summary>The step is the value the text writes, in plain decimal form with no trailing zero, however it is written.</summary>
    [Theory]
    [InlineData("0.01", "0.01")]
    [InlineData("1e-2", "0.01")]
    [InlineData("0.010", "0.01")]
    [InlineData("2.5e2", "250")]
    [InlineData("3", "3")]
    [InlineData("1.5e-7", "0.00000015")]
    public void A_parameter_s_step_is_read_as_exact_decimal_text(string written, string step) =>
        Assert.Equal(new IrStep(step, Declared), Parameter($$"""{ "type": "number", "multipleOf": {{written}} }""").Facets?.Step);

    [Fact]
    public void A_step_is_read_beside_the_bounds_and_wholeness() =>
        Assert.Equal(
            new IrFacets(Min: new IrBound("0", true, Declared), Max: new IrBound("100", true, Declared), Whole: new IrWhole(Declared), Step: new IrStep("5", Declared)),
            Parameter("""{ "type": "integer", "minimum": 0, "maximum": 100, "multipleOf": 5 }""").Facets);

    [Fact]
    public void An_int32_takes_a_step_too() =>
        Assert.Equal(new IrStep("2", Declared), Parameter("""{ "type": "integer", "format": "int32", "multipleOf": 2 }""").Facets?.Step);

    [Fact]
    public void A_nullable_number_has_its_step_when_it_is_not_null() =>
        Assert.Equal(new IrStep("0.5", Declared), Parameter("""{ "type": ["number", "null"], "multipleOf": 0.5 }""").Facets?.Step);

    /// <summary>A step that isn't a number above 0 isn't a schema (draft 2020-12 requires one), which is an error.</summary>
    [Theory]
    [InlineData("0")]
    [InlineData("-0.01")]
    [InlineData("\"0.01\"")]
    [InlineData("true")]
    public void A_step_that_is_not_a_number_above_0_is_an_error(string written)
    {
        var (_, diagnostics) = Read($$"""{ "type": "number", "multipleOf": {{written}} }""");

        var error = Assert.Single(diagnostics, d => d.IsError);
        Assert.Equal(ConfigCodes.WrongKind, error.Code);
        Assert.EndsWith("must be a number above 0.", error.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// A step more than 1,000 places from 1 is past what a double's text comes near, where the declaration's own check might not
    /// answer, so it is warned of and not checked.
    /// </summary>
    [Theory]
    [InlineData("1e-1001")]
    [InlineData("1e1001")]
    public void A_step_past_a_thousand_places_is_not_checked(string written)
    {
        var (type, diagnostics) = Read($$"""{ "type": "number", "multipleOf": {{written}} }""");

        Assert.Contains(diagnostics, d => d.Code == ConfigCodes.UncheckedKeyword && d.Message.Contains("more than 1000 places from 1", StringComparison.Ordinal));
        Assert.Null(Assert.IsType<IrScalar>(type).Facets);
    }

    [Theory]
    [InlineData("1e-1000")]
    [InlineData("1e1000")]
    public void A_step_a_thousand_places_from_1_is_checked(string written) =>
        Assert.NotNull(Parameter($$"""{ "type": "number", "multipleOf": {{written}} }""").Facets?.Step);

    /// <summary>
    /// Beside a list, a listed number that is no multiple is no value the declaration allows, so it is left out, exactly, as the
    /// declaration's own check divides; a list of no multiple allows nothing.
    /// </summary>
    [Theory]
    [InlineData("""{ "enum": [1.005, 1.01, 0.07, 3, 0.30000000000000004], "multipleOf": 0.01 }""", "1.01|0.07|3")]
    [InlineData("""{ "type": "number", "const": 0.3, "multipleOf": 0.1 }""", "0.3")]
    [InlineData("""{ "type": ["number", "null"], "enum": [2.5, 5, null], "multipleOf": 5 }""", "5")]
    public void A_listed_number_that_is_no_multiple_is_left_out(string schema, string values) =>
        Assert.Equal(values, string.Join('|', Parameter(schema).Facets!.Values!.Items.Select(v => v.Text)));

    [Fact]
    public void A_list_of_no_multiple_allows_nothing() =>
        Assert.Contains(Read("""{ "type": "number", "enum": [1.5, 2.5], "multipleOf": 1 }""").Diagnostics, d => d.Code == ConfigCodes.NoType);

    /// <summary>A column's declared step is not read, as its bounds aren't: it stays a keyword the generated schema doesn't check.</summary>
    [Fact]
    public void A_column_s_declared_step_is_not_read()
    {
        var (type, diagnostics) = Read("""{ "type": "number", "multipleOf": 0.01 }""", "columns", "shop.orders.settings");

        Assert.Null(Assert.IsType<IrScalar>(type).Facets);
        Assert.Contains(diagnostics, d => d.Code == ConfigCodes.UncheckedKeyword && d.Message.Contains("is not supported yet", StringComparison.Ordinal));
    }
}
