using System.Text.Json.Nodes;
using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// What the reader reads and refuses of the compatibility level the config file declares (0.49,
/// <see cref="IrSource.CompatibilityLevel"/>): the round trip, the label it alone gives, and a level that is none. Why:
/// docs/decisions/0200-a-folder-s-compatibility-level-is-declared-in-the-config-file.md.
/// </summary>
public partial class IrJsonReaderTests
{
    private static IrDocument AtLevel(int? level, int? baseline)
    {
        var source = IrSamples.Combined.Source;
        return IrSamples.Combined with { Source = source with { CompatibilityLevel = level, Baseline = source.Baseline! with { CompatibilityLevel = baseline } } };
    }

    [Theory]
    [InlineData(120, null)]
    [InlineData(null, 130)]
    [InlineData(120, 130)]
    public void A_document_that_records_a_declared_level_is_labelled_0_49_and_reads_back_equal(int? level, int? baseline)
    {
        var document = AtLevel(level, baseline);
        var json = IrJsonWriter.Write(document);

        Assert.Equal("0.49", document.Version);
        Assert.Equal(level, JsonNode.Parse(json)!["source"]!["compatibilityLevel"]?.GetValue<int>());
        Assert.Equal(baseline, JsonNode.Parse(json)!["source"]!["baseline"]!["compatibilityLevel"]?.GetValue<int>());
        Assert.Equal(document, IrJsonReader.Read(json));
        Assert.Equal(json, IrJsonWriter.Write(IrJsonReader.Read(json)));
    }

    [Fact]
    public void A_document_with_no_level_declared_keeps_the_label_it_had() =>
        Assert.Equal(IrJsonWriter.Write(IrSamples.Combined), IrJsonWriter.Write(AtLevel(null, null)));

    [Theory]
    [InlineData(120, null, "$.source.compatibilityLevel")]
    [InlineData(null, 130, "$.source.baseline.compatibilityLevel")]
    public void A_declared_level_in_a_document_labelled_before_0_49_is_refused_where_it_is_given(int? level, int? baseline, string path)
    {
        var json = JsonNode.Parse(IrJsonWriter.Write(AtLevel(level, baseline)))!.AsObject(); // Never null: the writer writes an object.
        json["irVersion"] = IrSamples.Combined.Version;

        var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json.ToJsonString()));

        Assert.Equal(path, e.Path);
        Assert.Contains("only labelled 0.49", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_declared_level_of_0_is_refused_and_can_t_be_made()
    {
        var json = JsonNode.Parse(IrJsonWriter.Write(AtLevel(120, null)))!.AsObject(); // Never null: the writer writes an object.
        json["source"]!["compatibilityLevel"] = 0;

        var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json.ToJsonString()));

        Assert.Equal("$.source.compatibilityLevel", e.Path);
        Assert.Throws<ArgumentOutOfRangeException>(() => new IrSource("tsql") { CompatibilityLevel = 0 });
    }
}
