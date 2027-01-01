using System.Text.Json.Nodes;
using Haruspex.GraphDocument;
using Haruspex.Schemas;
using Haruspex.SqlServer.Graph;
using Haruspex.SqlServer.Sources;

namespace Haruspex.Tests.Schemas;

/// <summary>
/// The schema of what <c>haruspex graph --json</c> writes (<c>schemas/haruspex.graph.schema.json</c>): the graph of every fixture passes, a document broken one way each fails, in the
/// validator the writer uses and in Ajv alike, and it describes every field that is written. Why: docs/decisions/0164-every-file-haruspex-writes-is-checked-against-its-schema.md.
/// </summary>
public class GraphSchemaTests
{
    private static string Schema => Path.Combine(RepositoryPaths.Root, "schemas", "haruspex.graph.schema.json");

    /// <summary>The reviewed graph of each fixture, which <c>GraphSnapshotTests</c> holds to what is written.</summary>
    private static Dictionary<string, string> Graphs() => Directory.GetFiles(Path.Combine(RepositoryPaths.Root, "tests", "fixtures"), "graph.verified.json", SearchOption.AllDirectories)
        .ToDictionary(f => f, File.ReadAllText, StringComparer.Ordinal);

    [Fact]
    public void The_graph_of_every_fixture_passes_the_schema() =>
        Assert.All(Graphs(), g => Assert.True(SchemaErrors.Of(HaruspexSchema.Graph, g.Value).Count == 0, $"{g.Key}: {string.Join("; ", SchemaErrors.Of(HaruspexSchema.Graph, g.Value))}"));

    [Fact]
    public void A_broken_document_fails_the_schema() =>
        Assert.All(Broken(), b => Assert.True(SchemaErrors.Of(HaruspexSchema.Graph, b.Value).Count > 0, $"{b.Key} passes the schema."));

    // A reader passes over a field that it doesn't know, so that one may be added without a new version.
    [Fact]
    public void A_field_that_the_schema_does_not_have_passes() => Assert.Empty(SchemaErrors.Of(HaruspexSchema.Graph, Edited(g => g["nodes"]![0]!["planted"] = true)));

    /// <summary>Ajv gives every document above the verdict the writer's validator gives, so the two, written apart, agree.</summary>
    [Fact]
    public void Ajv_gives_every_document_the_verdict_the_writers_validator_gives()
    {
        var documents = Graphs().Concat(Broken()).ToDictionary(StringComparer.Ordinal);

        var verdicts = AjvVerdicts.Of(Schema, documents);

        Assert.All(documents, d => Assert.True(SchemaErrors.Of(HaruspexSchema.Graph, d.Value).Count == 0 == (verdicts[d.Key].Count == 0), $"{d.Key}: Ajv says {string.Join("; ", verdicts[d.Key])}"));
    }

    /// <summary>The schema is open, so a field that it lacks would pass: each one of the fixtures' graphs, and of the writer's own test document, which has every field, is in it.</summary>
    [Fact]
    public void Every_field_that_is_written_is_in_the_schema()
    {
        var schema = JsonNode.Parse(File.ReadAllText(Schema))!;
        var described = Keys(schema).ToHashSet(StringComparer.Ordinal);

        var full = Directory.GetFiles(Path.Combine(RepositoryPaths.Root, "tests", "Haruspex.Tests", "Snapshots"), "GraphJsonWriterTests.*.verified.json").Select(File.ReadAllText);
        Assert.All(Graphs().Values.Concat(full).SelectMany(g => Written(JsonNode.Parse(g)!)).Distinct(), k => Assert.Contains(k, described));

        static IEnumerable<string> Keys(JsonNode? node) => node switch
        {
            JsonObject o => o.SelectMany(p => p.Key == "properties" ? p.Value!.AsObject().Select(f => f.Key).Concat(Keys(p.Value)) : Keys(p.Value)),
            JsonArray a => a.SelectMany(Keys),
            _ => [],
        };

        static IEnumerable<string> Written(JsonNode? node) => node switch
        {
            JsonObject o => o.SelectMany(p => Written(p.Value).Prepend(p.Key)),
            JsonArray a => a.SelectMany(Written),
            _ => [],
        };
    }

    /// <summary>Documents broken one way each, by name, from a real one.</summary>
    private static Dictionary<string, string> Broken() => new(StringComparer.Ordinal)
    {
        ["another version"] = Edited(g => g["version"] = 2),
        ["no schema named"] = Edited(g => g.Remove("$schema")),
        ["no nodes"] = Edited(g => g.Remove("nodes")),
        ["a node with no name"] = Edited(g => g["nodes"]![0]!.AsObject().Remove("name")),
        ["an id with no set"] = Edited(g => g["nodes"]![0]!["id"] = "apiary.hive"),
        ["a kind of edge that the version lacks"] = Edited(g => g["edges"]![0]!["kind"] = "renames"),
        ["an edge with no site"] = Edited(g => g["edges"]![0]!["sites"] = new JsonArray()),
        ["a certainty between the two"] = Edited(g => g["edges"]![0]!["sites"]![0]!["certainty"] = "likely"),
        ["a place with no column"] = Edited(g => g["edges"]![0]!["sites"]![0]!["at"] = "a.sql:1"),
        ["an operation that the version lacks"] = Edited(g => g["edges"]![0]!["sites"]![0]!["operations"] = new JsonArray("rename")),
        ["a scope that the version lacks"] = Edited(g => g["unresolved"]![0]!["scope"] = "some"),
        ["a doubt about names with no names"] = Edited(g => g["unresolved"]![0]!["scope"] = "names"),
        ["a part that wasn't read with no scope"] = Edited(g => g["unread"]!.AsArray().Add(new JsonObject { ["kind"] = "script" })),
    };

    private static string Edited(Action<JsonObject> edit)
    {
        using var folder = new TempDirectory();
        folder.File("a.sql", "CREATE TABLE apiary.hive (id int NOT NULL);\nGO\nCREATE PROCEDURE apiary.move @sql nvarchar(99) AS BEGIN DELETE apiary.hive; EXEC (@sql); END;");
        var root = JsonNode.Parse(GraphJsonWriter.Write(ObjectGraph.Of(SqlScriptFolder.Read(folder.Path, statements: true).Model)))!.AsObject();
        edit(root);
        return root.ToJsonString();
    }
}
