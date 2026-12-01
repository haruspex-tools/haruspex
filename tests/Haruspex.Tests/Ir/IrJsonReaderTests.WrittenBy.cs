using System.Text.Json.Nodes;
using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// What the reader reads and refuses of the build that wrote a document (0.30, <see cref="IrSource.WrittenBy"/>): the round
/// trip, a commit and a version that are no build's, and a baseline's writer named without the document's own.
/// Why: docs/decisions/0117-an-ir-document-names-the-build-that-made-its-claims.md.
/// </summary>
public partial class IrJsonReaderTests
{
    [Fact]
    public void A_document_that_names_its_writer_reads_back_equal()
    {
        var document = IrSamples.Stamped;
        var json = IrJsonWriter.Write(document);
        Assert.Contains($"\"writtenBy\": {{\n      \"version\": \"{IrSamples.Build.Version}\",\n      \"commit\": \"{IrSamples.Build.Commit}\"\n    }}", json, StringComparison.Ordinal);
        Assert.Equal(document, IrJsonReader.Read(json));
        Assert.Equal(json, IrJsonWriter.Write(IrJsonReader.Read(json)));
    }

    [Fact]
    public void A_writer_whose_commit_is_not_known_is_written_without_one_and_reads_back_equal()
    {
        var document = IrSamples.Everything with { Source = IrSamples.Everything.Source with { WrittenBy = new IrBuild("0.0.0-preview") } };
        var json = IrJsonWriter.Write(document);
        Assert.Contains("\"writtenBy\": {\n      \"version\": \"0.0.0-preview\"\n    }", json, StringComparison.Ordinal);
        Assert.Equal(document, IrJsonReader.Read(json));
    }

    [Fact]
    public void A_baseline_read_from_a_file_that_names_no_writer_is_written_without_one()
    {
        var document = IrSamples.Stamped with { Source = IrSamples.Stamped.Source with { Baseline = IrSamples.Stamped.Source.Baseline! with { WrittenBy = null } } };
        var json = JsonNode.Parse(IrJsonWriter.Write(document))!;

        Assert.Null(json["source"]!["baseline"]!["writtenBy"]);
        Assert.NotNull(json["source"]!["writtenBy"]);
        Assert.Equal(document, IrJsonReader.Read(json.ToJsonString()));
    }

    [Theory]
    [InlineData("ABCDEF0123456789ABCDEF0123456789ABCDEF01")]
    [InlineData("0123456")]
    [InlineData("")]
    public void A_commit_that_is_not_a_whole_one_is_refused(string commit)
    {
        var json = JsonNode.Parse(IrJsonWriter.Write(IrSamples.Stamped))!.AsObject();
        json["source"]!["writtenBy"]!["commit"] = commit;

        var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json.ToJsonString()));

        Assert.Equal("$.source.writtenBy.commit", e.Path);
    }

    [Fact]
    public void An_empty_version_is_refused()
    {
        var json = JsonNode.Parse(IrJsonWriter.Write(IrSamples.Stamped))!.AsObject();
        json["source"]!["writtenBy"]!["version"] = "";

        var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json.ToJsonString()));

        Assert.Equal("$.source.writtenBy.version", e.Path);
    }

    [Fact]
    public void A_document_whose_baseline_names_its_writer_and_whose_own_source_does_not_is_not_written()
    {
        var document = IrSamples.Stamped with { Source = IrSamples.Stamped.Source with { WrittenBy = null } };

        var e = Assert.Throws<ArgumentException>(() => IrJsonWriter.Write(document));

        Assert.Contains("names the build that wrote its baseline and not its own", e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_baseline_s_writer_named_without_the_document_s_own_is_refused()
    {
        var json = JsonNode.Parse(IrJsonWriter.Write(IrSamples.Stamped))!.AsObject();
        json["source"]!.AsObject().Remove("writtenBy");

        var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json.ToJsonString()));

        Assert.Equal("$.source.writtenBy is missing, but the baseline names the build that wrote it: a document that names its baseline's writer names its own.", e.Message);
    }

    [Fact]
    public void A_document_that_names_no_writer_reads_back_equal_as_one_written_through_the_library_may()
    {
        var json = IrJsonWriter.Write(IrSamples.Declared);

        Assert.DoesNotContain("writtenBy", json, StringComparison.Ordinal);
        Assert.Equal(IrSamples.Declared, IrJsonReader.Read(json));
    }
}
