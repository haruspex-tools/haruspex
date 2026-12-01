using System.Text.Json.Nodes;
using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// What the reader reads and refuses of a fact an XML schema collection proves (0.35): the round trip. Why:
/// docs/decisions/0139-xml-is-typed-from-its-schema-collection-where-the-schema-proves-it.md.
/// </summary>
public partial class IrJsonReaderTests
{
    /// <summary>The schema-facts sample's field <c>weight</c>'s type, a number bounded by its node's simple type.</summary>
    private static JsonObject WeightType(JsonObject json) =>
        json["types"]!["FindOrdersRow"]!["fields"]!.AsArray().Single(f => (string?)f!["name"] == "weight")!["type"]!.AsObject();

    [Fact]
    public void A_document_that_holds_a_fact_of_a_schema_reads_back_equal()
    {
        var json = IrJsonWriter.Write(IrSamples.SchemaFacts);
        Assert.Equal(
            """{"value":0,"inclusive":false,"from":{"xml-schema":"sales.spec_schema spec/@weight"}}""",
            WeightType(JsonNode.Parse(json)!.AsObject())["min"]!.ToJsonString());
        Assert.Equal(IrSamples.SchemaFacts, IrJsonReader.Read(json));
        Assert.Equal(json, IrJsonWriter.Write(IrJsonReader.Read(json)));
    }
}
