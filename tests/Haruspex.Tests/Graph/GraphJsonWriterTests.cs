using System.Text.Json.Nodes;
using Haruspex.GraphDocument;

namespace Haruspex.Tests.Graph;

/// <summary>The graph's JSON: every field it can have, and the order of everything in it.</summary>
public class GraphJsonWriterTests
{
    private static readonly GraphPlace Early = new("a.sql", 2, 9);
    private static readonly GraphPlace Late = new("a.sql", 10, 1);

    private static DependencyGraph Whole => new(
        "sql-server",
        [
            new GraphNode("object:far.ledger.dbo.entry", "far.ledger.dbo.entry") { Database = "ledger", Server = "far" },
            new GraphNode("object:apiary.move", "apiary.move") { Kind = "procedure", Origin = "statement", Definitions = [Late, Early], IsSchemaBound = true },
        ],
        [
            new GraphEdge("object:apiary.move", GraphEdgeKind.Writes, "object:far.ledger.dbo.entry",
            [
                new GraphSite(Late, IsSure: false) { IsDynamic = true, Operations = [GraphOperation.Update, GraphOperation.Insert], AllColumns = true, How = "MERGE", Searched = [null, "dbo"] },
                new GraphSite(Early, IsSure: true) { In = "cursor", Through = "object:apiary.home" },
                new GraphSite(Early, IsSure: true) { In = "trigger", On = [GraphOperation.Update, GraphOperation.Delete], InsteadOf = false, Fires = false },
            ]),
            new GraphEdge("object:apiary.move", GraphEdgeKind.Fires, "object:apiary.move", []),
        ],
        [
            new GraphUnresolved("object:apiary.move", Late, "dynamic-sql", GraphScope.Any, []),
            new GraphUnresolved("object:apiary.move", Early, "missing-object", GraphScope.Names, [new GraphName("object", "dbo", "tidy"), new GraphName("object", null, "tidy")]),
        ],
        [
            new GraphUnread("script", GraphScope.Names) { At = Early },
            new GraphUnread("package", GraphScope.Any) { Name = "quay.dacpac" },
        ])
    {
        NameCollation = "Latin1_General_100_CI_AS",
    };

    [Fact]
    public void Every_field_is_written_in_a_fixed_order() => Snapshotting.Snapshot.Match(GraphJsonWriter.Write(Whole), $"{nameof(GraphJsonWriterTests)}.{nameof(Every_field_is_written_in_a_fixed_order)}", "json");

    [Fact]
    public void The_order_of_the_lists_changes_nothing()
    {
        var graph = Whole;
        var turned = graph with
        {
            Nodes = [.. graph.Nodes.Reverse()],
            Edges = [.. graph.Edges.Reverse().Select(e => e with { Sites = [.. e.Sites.Reverse()] })],
            Unresolved = [.. graph.Unresolved.Reverse().Select(u => u with { Names = [.. u.Names.Reverse()] })],
            Unread = [.. graph.Unread.Reverse()],
        };

        Assert.Equal(GraphJsonWriter.Write(graph), GraphJsonWriter.Write(turned));
    }

    [Fact]
    public void A_source_that_does_not_say_how_names_compare_gives_null() =>
        Assert.Contains("\"nameComparison\": null", GraphJsonWriter.Write(Whole with { NameCollation = null }), StringComparison.Ordinal);

    /// <summary>A reader ignores a field it doesn't know, so one written and not documented would never be noticed.</summary>
    [Fact]
    public void Each_field_is_in_the_readme_and_no_other_is()
    {
        var written = new SortedSet<string>(StringComparer.Ordinal);
        Fields(JsonNode.Parse(GraphJsonWriter.Write(Whole))!);
        var documented = File.ReadAllLines(Path.Combine(RepositoryPaths.Root, "src", "Haruspex.GraphDocument", "README.md"))
            .SkipWhile(l => l != "## The fields").TakeWhile(l => l != "## What it guarantees").Where(l => l.StartsWith("| `", StringComparison.Ordinal)).Select(l => l.Split('`')[1]);

        Assert.Equal(written, documented.Distinct().Order(StringComparer.Ordinal));

        void Fields(JsonNode node)
        {
            foreach (var (key, value) in node as JsonObject ?? [])
            {
                written.Add(key);
                if (value is not null)
                    Fields(value);
            }

            foreach (var item in node as JsonArray ?? [])
            {
                if (item is JsonObject or JsonArray)
                    Fields(item);
            }
        }
    }
}
