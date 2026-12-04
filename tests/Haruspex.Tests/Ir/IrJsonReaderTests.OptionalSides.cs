using System.Text.Json.Nodes;
using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// What the reader reads and refuses of a side that says <c>optional</c> (0.47): the round trip, and the label held to it both
/// ways, as decisions 0024 and 0162 label by content: a document labelled 0.46 holds no such side, and one labelled 0.47 holds one.
/// Why: docs/decisions/0166-a-side-may-say-optional.md.
/// </summary>
public partial class IrJsonReaderTests
{
    /// <summary>The path of the sample's optional side's presence: the candidate's side of <c>FindOrdersRow</c>'s <c>channel</c>.</summary>
    private static string OptionalPresencePath()
    {
        var i = IrSamples.OptionalSide.Types["FindOrdersRow"].Fields.Select((f, i) => (f, i)).Single(p => p.f.Name == "channel").i;
        return $"$.types.FindOrdersRow.fields[{i}].sides.candidate.presence";
    }

    [Fact]
    public void A_side_that_says_optional_reads_back_equal_under_the_label_0_47()
    {
        var json = IrJsonWriter.Write(IrSamples.OptionalSide);

        Assert.StartsWith("{\n  \"irVersion\": \"0.47\",\n", json, StringComparison.Ordinal);
        Assert.Equal(IrSamples.OptionalSide, IrJsonReader.Read(json));
        Assert.Equal(json, IrJsonWriter.Write(IrJsonReader.Read(json)));
    }

    [Fact]
    public void A_document_with_no_side_that_says_optional_is_still_labelled_0_46()
    {
        Assert.Equal("0.46", IrSamples.NullDefault.Version);
        Assert.StartsWith("{\n  \"irVersion\": \"0.46\",\n", IrJsonWriter.Write(IrSamples.NullDefault), StringComparison.Ordinal);
        Assert.Equal("0.47", IrSamples.OptionalSide.Version);
    }

    [Fact]
    public void A_side_that_says_optional_in_a_document_labelled_0_46_is_refused_where_it_says_it()
    {
        var json = JsonNode.Parse(IrJsonWriter.Write(IrSamples.OptionalSide))!.AsObject(); // Never null: the writer writes an object.
        json["irVersion"] = "0.46";

        var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json.ToJsonString()));

        Assert.Equal(OptionalPresencePath(), e.Path);
        Assert.Equal(
            $"{OptionalPresencePath()} is \"optional\", which a side says only in a document labelled 0.47 or later, and this one is labelled 0.46.",
            e.Message);
    }

    [Fact]
    public void A_document_labelled_0_47_with_no_side_that_says_optional_is_refused_at_its_label()
    {
        var json = JsonNode.Parse(IrJsonWriter.Write(IrSamples.NullDefault))!.AsObject(); // Never null: the writer writes an object.
        json["irVersion"] = "0.47";

        var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json.ToJsonString()));

        Assert.Equal("$.irVersion", e.Path);
        Assert.Equal(
            "$.irVersion is \"0.47\", which labels a document in which a field's side says \"optional\", and in this one none does. One in which none does is labelled 0.46.",
            e.Message);
    }
}
