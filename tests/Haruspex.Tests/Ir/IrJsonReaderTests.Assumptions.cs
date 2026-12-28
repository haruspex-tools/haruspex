using System.Text.Json.Nodes;
using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// What the reader reads and refuses of what the config file has the tool assume (0.49, <see cref="IrSource.Assumptions"/>): the round trip, the label it alone
/// gives, and its order. Why: docs/decisions/0245-a-team-can-accept-a-rare-race-by-name.md.
/// </summary>
public partial class IrJsonReaderTests
{
    private static IrDocument Assuming(string[] own, string[] baseline)
    {
        var source = IrSamples.Combined.Source;
        return IrSamples.Combined with { Source = source with { Assumptions = [.. own], Baseline = source.Baseline! with { Assumptions = [.. baseline] } } };
    }

    [Theory]
    [InlineData("b,a", "")]
    [InlineData("", "a")]
    [InlineData("a", "a")]
    public void A_document_that_assumes_something_is_labelled_0_49_and_reads_back_equal(string own, string baseline)
    {
        static string[] Names(string list) => list.Split(',', StringSplitOptions.RemoveEmptyEntries);
        var document = Assuming(Names(own), Names(baseline));
        var json = IrJsonWriter.Write(document);

        Assert.Equal("0.49", document.Version);
        Assert.Equal(own.Length == 0 ? null : string.Join(',', Names(own).Order(StringComparer.Ordinal)), JsonNode.Parse(json)!["source"]!["assumptions"] is JsonArray listed ? string.Join(',', listed.Select(n => n!.GetValue<string>())) : null);
        Assert.Equal(document, IrJsonReader.Read(json));
        Assert.Equal(json, IrJsonWriter.Write(IrJsonReader.Read(json)));
    }

    [Fact]
    public void A_document_that_assumes_nothing_is_written_as_it_was() =>
        Assert.Equal(IrJsonWriter.Write(IrSamples.Combined), IrJsonWriter.Write(Assuming([], [])));

    [Theory]
    [InlineData("a", "", "$.source.assumptions")]
    [InlineData("", "a", "$.source.baseline.assumptions")]
    public void An_assumption_in_a_document_labelled_before_0_49_is_refused_where_it_is_given(string own, string baseline, string path)
    {
        var json = JsonNode.Parse(IrJsonWriter.Write(Assuming(own.Length == 0 ? [] : [own], baseline.Length == 0 ? [] : [baseline])))!.AsObject(); // Never null: the writer writes an object.
        json["irVersion"] = IrSamples.Combined.Version;

        var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json.ToJsonString()));

        Assert.Equal(path, e.Path);
        Assert.Contains("only labelled 0.49", e.Message, StringComparison.Ordinal);
    }
}
