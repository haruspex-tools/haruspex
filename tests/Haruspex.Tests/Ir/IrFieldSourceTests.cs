using System.Text.Json.Nodes;
using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// Where a field came from (decision 0078): its source columns (<c>from</c>) and, combined, each database's field (<c>sides</c>)
/// round trip, and a field's sides are refused in a document of one database, which can't say them.
/// </summary>
public class IrFieldSourceTests
{
    private static IrFormatException Refused(IrDocument document, Action<JsonObject> change)
    {
        var json = JsonNode.Parse(IrJsonWriter.Write(document))!.AsObject();
        change(json);
        return Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json.ToJsonString()));
    }

    private static JsonObject FindOrdersRowField(JsonObject json, int i) => json["types"]!["FindOrdersRow"]!["fields"]![i]!.AsObject();

    [Fact]
    public void A_document_saying_where_its_fields_came_from_reads_back_equal_and_writes_the_same_bytes()
    {
        var json = IrJsonWriter.Write(IrSamples.Derived);

        var read = IrJsonReader.Read(json);

        Assert.Equal(IrSamples.Derived, read);
        Assert.Equal(json, IrJsonWriter.Write(read));
    }

    [Fact]
    public void A_field_s_sides_in_a_document_of_one_database_are_refused()
    {
        var e = Refused(IrSamples.Everything, json => FindOrdersRowField(json, 0)["sides"] = JsonNode.Parse("""{ "candidate": { "presence": "always", "nullable": false } }"""));

        Assert.Equal("$.types.FindOrdersRow.fields[0].sides is given, which only a document combining two databases says.", e.Message);
    }

    [Fact]
    public void An_empty_list_of_a_source_s_file_hashes_is_refused()
    {
        var e = Refused(IrSamples.Derived, json => json["source"]!["files"] = new JsonObject());

        Assert.Equal("$.source.files is empty: a source that points into no script leaves it out.", e.Message);
    }

    [Fact]
    public void An_empty_list_of_source_columns_is_refused()
    {
        var e = Refused(IrSamples.Derived, json => FindOrdersRowField(json, 0)["from"] = new JsonArray());

        Assert.Equal("$.types.FindOrdersRow.fields[0].from is empty: a field that reads no column leaves it out.", e.Message);
    }

    [Fact]
    public void Sides_that_name_neither_database_are_refused()
    {
        var e = Refused(IrSamples.Derived, json => FindOrdersRowField(json, 0)["sides"] = new JsonObject());

        Assert.Equal("$.types.FindOrdersRow.fields[0].sides names neither side: a combined field comes from at least one of the two databases.", e.Message);
    }

    [Fact]
    public void A_side_that_may_be_left_out_whatever_its_value_is_refused_under_0_46_s_label()
    {
        // A side says optional only in a document labelled 0.47 or later (decision 0166); IrJsonReaderTests reads one there.
        var e = Refused(IrSamples.Derived, json => FindOrdersRowField(json, 0)["sides"]!["baseline"]!["presence"] = "optional");

        Assert.Equal("$.types.FindOrdersRow.fields[0].sides.baseline.presence is \"optional\", which a side says only in a document labelled 0.47 or later, and this one is labelled 0.46.", e.Message);
    }

    [Fact]
    public void Where_a_field_came_from_is_no_claim_so_a_comparison_reports_no_change_in_it() =>
        Assert.Empty(IrComparison.Compare(IrSamples.Combined, IrSamples.Derived));
}
