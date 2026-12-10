using Haruspex.Ir;
using Haruspex.Schemas;
using Haruspex.Tests.Schemas;

namespace Haruspex.Tests.Ir;

/// <summary>
/// A number's step (<see cref="IrFacets.Step"/>, 0.49), which a parameter's declared <c>multipleOf</c> gives: written and read back,
/// labelling its document 0.49 alone; refused on another kind, at 0 or below, and before 0.49; reported when it comes, goes or changes;
/// combined to the greatest step both results' are multiples of, and the least multiple of both parameters'. Why:
/// docs/decisions/0194-a-declared-step-is-checked-before-it-is-sent.md.
/// </summary>
public class IrStepTests
{
    private static readonly IrFactSource Declared = new(IrFactSourceKind.Declared, "shop.p.@n");

    private static IrScalar Number(string? step) =>
        new(IrScalarKind.Number, null, null, step is null ? null : new IrFacets(Step: new IrStep(step, Declared)));

    /// <summary>A procedure taking <c>@n</c> of <paramref name="parameter"/> and returning a row whose <c>v</c> is <paramref name="field"/>.</summary>
    private static IrDocument Document(IrScalar parameter, IrScalar field) => new(
        new IrSource("tsql"),
        [new IrObject("shop.p", "P", IrObjectKind.Procedure, "p.sql:1:1",
            [new IrParameter("@n", parameter, false, new IrPassedIn())],
            [new IrResult(IrEncoding.Rowset, new IrArray(new IrRef("PRow")), [])])],
        new Dictionary<string, IrObjectType> { ["PRow"] = new([new IrField("v", field, IrPresence.Always, [])]) },
        []);

    [Fact]
    public void A_step_is_written_and_read_back_and_alone_labels_its_document_0_49()
    {
        var document = Document(Number(null), Number("0.01"));

        var json = IrJsonWriter.Write(document);

        Assert.StartsWith("{\n  \"irVersion\": \"0.49\",\n", json, StringComparison.Ordinal);
        Assert.Contains("\"step\": {\n", json, StringComparison.Ordinal);
        Assert.Contains("\"value\": 0.01,", json, StringComparison.Ordinal);
        Assert.Equal(document, IrJsonReader.Read(json));
        Assert.Empty(SchemaErrors.Of(HaruspexSchema.Ir, json));
    }

    [Fact]
    public void A_step_in_a_document_labelled_before_0_49_is_refused_by_its_path()
    {
        var json = IrJsonWriter.Write(Document(Number(null), Number("0.01"))).Replace("\"irVersion\": \"0.49\"", "\"irVersion\": \"0.46\"", StringComparison.Ordinal);

        var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json));

        Assert.Equal("$.types.PRow.fields[0].type.step", e.Path);
        Assert.NotEmpty(SchemaErrors.Of(HaruspexSchema.Ir, json));
    }

    [Fact]
    public void Only_a_number_has_a_step()
    {
        var json = IrJsonWriter.Write(Document(Number(null), Number("0.01"))).Replace("\"kind\": \"number\",\n            \"step\"", "\"kind\": \"string\",\n            \"step\"", StringComparison.Ordinal);

        var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json));

        Assert.EndsWith("is given on a value of kind \"string\": only a number has a step.", e.Message, StringComparison.Ordinal);
        Assert.NotEmpty(SchemaErrors.Of(HaruspexSchema.Ir, json));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-0.01")]
    public void A_step_not_above_0_is_refused(string step)
    {
        var json = IrJsonWriter.Write(Document(Number(null), Number("0.01"))).Replace("\"value\": 0.01,", $"\"value\": {step},", StringComparison.Ordinal);

        var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json));

        Assert.EndsWith("is a step that isn't above 0: every value would be its multiple or none would.", e.Message, StringComparison.Ordinal);
        Assert.NotEmpty(SchemaErrors.Of(HaruspexSchema.Ir, json));
    }

    [Fact]
    public void A_step_that_comes_goes_or_changes_is_reported()
    {
        var none = Document(Number(null), Number(null));
        var cents = Document(Number("0.01"), Number(null));
        var nickels = Document(Number("0.05"), Number(null));

        Assert.Equal(["shop.p parameters[\"@n\"]: changed from any number to a multiple of 0.01"], IrComparison.Compare(none, cents).Select(c => c.ToString()));
        Assert.Equal(["shop.p parameters[\"@n\"]: changed from a multiple of 0.01 to any number"], IrComparison.Compare(cents, none).Select(c => c.ToString()));
        Assert.Equal(["shop.p parameters[\"@n\"]: changed from a multiple of 0.01 to a multiple of 0.05"], IrComparison.Compare(cents, nickels).Select(c => c.ToString()));
    }

    /// <summary>
    /// Combined, a result's step is the greatest of which both databases' are multiples, since a caller may read either's, and none
    /// where either has none; a parameter's is the least multiple of both, since the function sends only what both take.
    /// </summary>
    [Theory]
    [InlineData("0.04", "0.06", "0.02", "0.12")]
    [InlineData("0.3", "0.5", "0.1", "1.5")]
    [InlineData("3", "0.01", "0.01", "3")]
    [InlineData("0.01", null, null, "0.01")]
    [InlineData(null, "250", null, "250")]
    public void A_combined_result_s_step_is_what_both_share_and_a_combined_parameter_s_what_both_take(string? baseline, string? candidate, string? result, string? parameter)
    {
        var combined = IrCombination.Of(Document(Number(baseline), Number(baseline)), Document(Number(candidate), Number(candidate)), new IrFitOptions()).Document;

        var p = Assert.Single(combined.Objects);
        Assert.Equal(parameter, Assert.IsType<IrScalar>(Assert.Single(p.Parameters).Type).Facets?.Step?.Value);
        Assert.Equal(result, Assert.IsType<IrScalar>(Assert.Single(combined.Types["PRow"].Fields).Type).Facets?.Step?.Value);
    }
}
