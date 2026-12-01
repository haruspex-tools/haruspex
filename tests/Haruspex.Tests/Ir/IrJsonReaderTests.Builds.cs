using System.Text.Json.Nodes;
using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// What the reader reads and refuses of the packages the config file declared builds (0.31, <see cref="IrSource.Builds"/>): the
/// round trip, and a name that is no package the source read. Why: docs/decisions/0122-the-ir-records-the-packages-declared-builds.md.
/// </summary>
public partial class IrJsonReaderTests
{
    [Fact]
    public void A_document_that_records_packages_declared_builds_reads_back_equal()
    {
        var document = IrSamples.Built;
        var json = IrJsonWriter.Write(document);
        Assert.Contains("\"builds\": [\n      \"catalogue.dacpac\",\n      \"shop.dacpac\"\n    ]", json, StringComparison.Ordinal);
        Assert.Contains("\"builds\": [\n        \"shop-release.dacpac\"\n      ]", json, StringComparison.Ordinal);
        Assert.Equal(document, IrJsonReader.Read(json));
        Assert.Equal(json, IrJsonWriter.Write(IrJsonReader.Read(json)));
    }

    [Fact]
    public void A_document_whose_baseline_alone_records_a_build_reads_back_equal()
    {
        var document = IrSamples.Built with { Source = IrSamples.Built.Source with { Builds = [] } };
        var json = IrJsonWriter.Write(document);
        Assert.Null(JsonNode.Parse(json)!["source"]!["builds"]);
        Assert.Equal(document, IrJsonReader.Read(json));
    }

    [Theory]
    [InlineData("sales.dacpac")]
    [InlineData("master.dacpac")]
    [InlineData("SHOP.dacpac")]
    public void A_build_that_is_no_package_the_source_read_is_refused(string name)
    {
        // master.dacpac is a reference that wasn't found, so nothing of it was read; a name is the one the source record gives.
        var json = JsonNode.Parse(IrJsonWriter.Write(IrSamples.Built))!.AsObject();
        json["source"]!["builds"] = new JsonArray(name);

        var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json.ToJsonString()));

        Assert.Equal("$.source.builds[0]", e.Path);
        Assert.Contains("which names no package the source read", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_build_named_twice_is_refused()
    {
        var json = JsonNode.Parse(IrJsonWriter.Write(IrSamples.Built))!.AsObject();
        json["source"]!["builds"] = new JsonArray("shop.dacpac", "shop.dacpac");

        var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json.ToJsonString()));

        Assert.Equal("$.source.builds[1]", e.Path);
    }

    [Fact]
    public void An_empty_list_of_builds_is_refused_since_none_declared_is_written_by_leaving_it_out()
    {
        var json = JsonNode.Parse(IrJsonWriter.Write(IrSamples.Built))!.AsObject();
        json["source"]!["builds"] = new JsonArray();

        var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json.ToJsonString()));

        Assert.Equal("$.source.builds", e.Path);
    }

    [Fact]
    public void A_document_whose_build_is_no_package_it_read_is_not_written()
    {
        var document = IrSamples.Built with { Source = IrSamples.Built.Source with { Builds = ["ledger.dacpac", "master.dacpac"] } };

        var e = Assert.Throws<ArgumentException>(() => IrJsonWriter.Write(document));

        Assert.Contains("declares master.dacpac a build, which is no package it read", e.Message, StringComparison.Ordinal);
    }
}
