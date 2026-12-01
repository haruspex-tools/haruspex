using System.Text.Json.Nodes;
using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// A document combining two databases (decision 0072): it says so by naming the baseline's source, and it alone may have a field's
/// sides and a result set only one database returns.
/// </summary>
public class IrCombinedDocumentTests
{
    private static IrFormatException Refused(IrDocument document, Action<JsonObject> change)
    {
        var json = JsonNode.Parse(IrJsonWriter.Write(document))!.AsObject();
        change(json);
        return Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json.ToJsonString()));
    }

    [Fact]
    public void A_combined_document_reads_back_equal_and_writes_the_same_bytes()
    {
        var json = IrJsonWriter.Write(IrSamples.Combined);

        var read = IrJsonReader.Read(json);

        Assert.Equal(IrSamples.Combined, read);
        Assert.Equal(json, IrJsonWriter.Write(read));
    }

    [Fact]
    public void A_combined_document_names_its_baseline_s_source()
    {
        var json = JsonNode.Parse(IrJsonWriter.Write(IrSamples.Combined))!;

        Assert.Equal("""{"dialect":"tsql","package":"shop-release.dacpac","sha256":"dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd"}""", json["source"]!["baseline"]!.ToJsonString());
    }

    [Fact]
    public void A_key_that_may_be_left_out_whatever_its_value_is_read_in_a_document_of_one_database_as_declared_json_says_it()
    {
        // A key a declared schema doesn't require is one an application may leave out, in a document of one database too.
        var json = JsonNode.Parse(IrJsonWriter.Write(IrSamples.Everything))!.AsObject();
        json["types"]!["FindOrdersRow"]!["fields"]![0]!["presence"] = "optional";

        Assert.Equal(IrPresence.Optional, IrJsonReader.Read(json.ToJsonString()).Types["FindOrdersRow"].Fields[0].Presence);
    }

    [Fact]
    public void A_result_missing_because_one_database_lacks_it_is_refused_in_a_document_of_one_database()
    {
        var e = Refused(IrSamples.Everything, json =>
        {
            json["objects"]![0]!["results"]![0]!["mayBeMissing"] = true;
            json["objects"]![0]!["results"]![0]!["missingBecause"] = new JsonArray(new JsonObject { ["rule"] = "not-in-both", ["at"] = "sales.get_order" });
        });

        Assert.Equal("$.objects[0].results[0].missingBecause[0].rule is \"not-in-both\", which only a document combining two databases says.", e.Message);
    }

    [Fact]
    public void A_baseline_s_source_with_a_property_a_source_lacks_is_refused()
    {
        var e = Refused(IrSamples.Combined, json => json["source"]!["baseline"]!["baseline"] = new JsonObject { ["dialect"] = "tsql" });

        Assert.Equal("$.source.baseline.baseline", e.Path);
    }

    [Fact]
    public void A_baseline_has_no_baseline_of_its_own() =>
        Assert.Throws<ArgumentException>(() => new IrSource("tsql") { Baseline = IrSamples.Combined.Source });

    [Fact]
    public void A_result_only_one_database_returns_is_described_as_absent_against_the_other() =>
        Assert.Equal(
            "rows, [] when called against the database without it",
            IrResultText.Describe(IrSamples.Combined.Objects.Single(o => o.Id == "sales.get_order").Results![2]));
}
