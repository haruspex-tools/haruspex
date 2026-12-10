using Haruspex.Ir;
using Haruspex.Schemas;
using Haruspex.Tests.Schemas;

namespace Haruspex.Tests.Ir;

/// <summary>
/// A whole number (<see cref="IrFacets.Whole"/>, 0.49), which a parameter's declared <c>integer</c> gives: written and read back,
/// labelling its document 0.49 alone; reported when it comes or goes; kept by a combined document only where it holds of both
/// databases' values. Why: docs/decisions/0190-a-declared-integer-is-checked-whole-before-it-is-sent.md.
/// </summary>
public class IrWholeTests
{
    private static readonly IrFactSource Declared = new(IrFactSourceKind.Declared, "shop.p.@n");

    private static IrScalar Number(bool whole) =>
        new(IrScalarKind.Number, null, null, whole ? new IrFacets(Whole: new IrWhole(Declared)) : null);

    /// <summary>A procedure taking <c>@n</c> of <paramref name="parameter"/> and returning a row whose <c>v</c> is <paramref name="field"/>.</summary>
    private static IrDocument Document(IrScalar parameter, IrScalar field) => new(
        new IrSource("tsql"),
        [new IrObject("shop.p", "P", IrObjectKind.Procedure, "p.sql:1:1",
            [new IrParameter("@n", parameter, false, new IrPassedIn())],
            [new IrResult(IrEncoding.Rowset, new IrArray(new IrRef("PRow")), [])])],
        new Dictionary<string, IrObjectType> { ["PRow"] = new([new IrField("v", field, IrPresence.Always, [])]) },
        []);

    [Fact]
    public void A_whole_number_is_written_and_read_back_and_alone_labels_its_document_0_49()
    {
        var document = Document(Number(whole: false), Number(whole: true));

        var json = IrJsonWriter.Write(document);

        Assert.StartsWith("{\n  \"irVersion\": \"0.49\",\n", json, StringComparison.Ordinal);
        Assert.Contains("\"whole\": {\n", json, StringComparison.Ordinal);
        Assert.Equal(document, IrJsonReader.Read(json));
        Assert.Empty(SchemaErrors.Of(HaruspexSchema.Ir, json));
    }

    [Fact]
    public void Without_one_the_document_keeps_its_label() =>
        Assert.StartsWith("{\n  \"irVersion\": \"0.46\",\n", IrJsonWriter.Write(Document(Number(whole: false), Number(whole: false))), StringComparison.Ordinal);

    [Fact]
    public void A_whole_number_in_a_document_labelled_before_0_49_is_refused_by_its_path()
    {
        var json = IrJsonWriter.Write(Document(Number(whole: false), Number(whole: true))).Replace("\"irVersion\": \"0.49\"", "\"irVersion\": \"0.46\"", StringComparison.Ordinal);

        var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json));

        Assert.Equal("$.types.PRow.fields[0].type.whole", e.Path);
        Assert.Equal("$.types.PRow.fields[0].type.whole is given, which a document holds only labelled 0.49, and this one is labelled 0.46.", e.Message);
    }

    [Fact]
    public void Only_a_number_is_whole()
    {
        var json = IrJsonWriter.Write(Document(Number(whole: false), Number(whole: true))).Replace("\"kind\": \"number\",\n            \"whole\"", "\"kind\": \"string\",\n            \"whole\"", StringComparison.Ordinal);

        var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json));

        Assert.EndsWith("is given on a value of kind \"string\": only a number is whole.", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_number_that_becomes_whole_or_stops_being_whole_is_reported()
    {
        var number = Document(Number(whole: false), Number(whole: false));
        var whole = Document(Number(whole: true), Number(whole: false));

        Assert.Equal(["shop.p parameters[\"@n\"]: changed from any number to a whole number"], IrComparison.Compare(number, whole).Select(c => c.ToString()));
        Assert.Equal(["shop.p parameters[\"@n\"]: changed from a whole number to any number"], IrComparison.Compare(whole, number).Select(c => c.ToString()));
    }

    /// <summary>
    /// Combined, a result's number is whole only where both databases' are, since a caller may read either's; a parameter's is
    /// whole where either's is, since the function sends only what both take.
    /// </summary>
    [Fact]
    public void A_combined_result_is_whole_where_both_are_and_a_combined_parameter_where_either_is()
    {
        foreach (var (baseline, candidate) in new[] { (true, false), (false, true) })
        {
            var combined = IrCombination.Of(
                Document(Number(baseline), Number(baseline)),
                Document(Number(candidate), Number(candidate)),
                new IrFitOptions()).Document;

            var p = Assert.Single(combined.Objects);
            Assert.NotNull(Assert.IsType<IrScalar>(Assert.Single(p.Parameters).Type).Facets?.Whole);
            Assert.Null(Assert.IsType<IrScalar>(Assert.Single(combined.Types["PRow"].Fields).Type).Facets?.Whole);
        }
    }
}
