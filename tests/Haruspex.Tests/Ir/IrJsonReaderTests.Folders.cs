using System.Text.Json.Nodes;
using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// What the reader reads and refuses of a source read from several folders (0.32, <see cref="IrSource.Paths"/>): the round
/// trip, a document of one folder without them, and folders listed other than once each, two or more. Why: docs/decisions/0127-a-source-may-be-several-folders.md.
/// </summary>
public partial class IrJsonReaderTests
{
    private static IrDocument ReadFrom(params string[] folders) =>
        IrSamples.Stamped with { Source = IrSamples.Stamped.Source with { Path = null, Paths = [.. folders] } };

    [Fact]
    public void A_document_read_from_several_folders_has_its_folders_sorted_and_reads_back_equal()
    {
        var document = ReadFrom("tables", "procedures");
        var json = IrJsonWriter.Write(document);
        Assert.Contains("\"paths\": [\n      \"procedures\",\n      \"tables\"\n    ]", json, StringComparison.Ordinal);
        Assert.Null(JsonNode.Parse(json)!["source"]!["path"]);
        Assert.Equal(document, IrJsonReader.Read(json));
        Assert.Equal(json, IrJsonWriter.Write(IrJsonReader.Read(json)));
    }

    [Fact]
    public void Every_folder_of_many_is_written_and_read_back()
    {
        var document = ReadFrom("views", "tables", "procedures", "functions");
        var json = IrJsonWriter.Write(document);

        Assert.Equal(["functions", "procedures", "tables", "views"], JsonNode.Parse(json)!["source"]!["paths"]!.AsArray().Select(p => p!.GetValue<string>()));
        Assert.Equal(document, IrJsonReader.Read(json));
    }

    [Fact]
    public void A_document_whose_baseline_alone_was_read_from_several_folders_keeps_its_own_path()
    {
        var json = IrJsonWriter.Write(IrSamples.Folders);
        Assert.Equal("database", JsonNode.Parse(json)!["source"]!["path"]!.GetValue<string>());
        Assert.Equal(IrSamples.Folders, IrJsonReader.Read(json));
    }

    [Fact]
    public void A_document_read_from_one_folder_records_no_paths()
    {
        var json = IrJsonWriter.Write(IrSamples.Stamped);
        Assert.DoesNotContain("\"paths\"", json, StringComparison.Ordinal);
    }

    [Fact]
    public void A_document_read_from_several_folders_may_record_packages_declared_builds()
    {
        var document = IrSamples.Folders;

        Assert.NotEmpty(document.Source.Builds);
        Assert.Equal(document, IrJsonReader.Read(IrJsonWriter.Write(document)));
    }

    [Theory]
    [InlineData("[]", "$.source.paths", "must list at least two folders")]
    [InlineData("[\"tables\"]", "$.source.paths", "must list at least two folders")]
    [InlineData("[\"tables\", \"tables\"]", "$.source.paths[1]", "named twice")]
    [InlineData("[\"tables\", \"\"]", "$.source.paths[1]", "is empty")]
    public void Folders_listed_other_than_once_each_two_or_more_are_refused(string paths, string at, string problem)
    {
        var json = JsonNode.Parse(IrJsonWriter.Write(ReadFrom("tables", "procedures")))!.AsObject();
        json["source"]!["paths"] = JsonNode.Parse(paths);

        var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json.ToJsonString()));

        Assert.Equal(at, e.Path);
        Assert.Contains(problem, e.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_path_beside_folders_is_refused()
    {
        var json = JsonNode.Parse(IrJsonWriter.Write(ReadFrom("tables", "procedures")))!.AsObject();
        json["source"]!["path"] = "database";

        var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json.ToJsonString()));

        Assert.Equal("$.source.path", e.Path);
    }

    [Fact]
    public void A_source_the_reader_would_refuse_is_not_written()
    {
        Assert.Throws<ArgumentException>(() => IrJsonWriter.Write(ReadFrom("tables")));
        Assert.Throws<ArgumentException>(() => IrJsonWriter.Write(ReadFrom("tables", "tables")));
        Assert.Throws<ArgumentException>(() => IrJsonWriter.Write(ReadFrom("tables", "procedures") with { Source = ReadFrom("tables", "procedures").Source with { Path = "database" } }));
    }
}
