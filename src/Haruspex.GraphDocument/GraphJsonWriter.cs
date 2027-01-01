using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Haruspex.Collections;

namespace Haruspex.GraphDocument;

/// <summary>
/// Writes a <see cref="DependencyGraph"/> as JSON that is the same byte for byte on every machine: keys in a fixed order, lists sorted ordinally, LF line endings and
/// nothing that varies between runs. The order the graph's lists are in changes nothing, but for a node's <see cref="GraphNode.Definitions"/>, which has an order of its own.
/// </summary>
public static class GraphJsonWriter
{
    /// <summary>Where the format's schema is, as it is on the main branch.</summary>
    public const string SchemaAddress = "https://haruspex.tools/schemas/main/haruspex.graph.schema.json";

    private static readonly JsonWriterOptions Options = new()
    {
        Indented = true,
        NewLine = "\n",
        // The file is data, never embedded in HTML, so escaping '<' or non-ASCII would only hurt readability.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>The graph as the text of a JSON file.</summary>
    /// <param name="graph">The graph.</param>
    /// <param name="schema">The address that the file gives its schema, such as a release's own.</param>
    public static string Write(DependencyGraph graph, string schema = SchemaAddress)
    {
        ArgumentNullException.ThrowIfNull(graph);
        using var buffer = new MemoryStream();
        using (var json = new Utf8JsonWriter(buffer, Options))
        {
            json.WriteStartObject();
            json.WriteString("$schema", schema);
            json.WriteNumber("version", DependencyGraph.CurrentVersion);
            json.WriteString("engine", graph.Engine);
            json.WriteString("detail", graph.Detail);
            if (graph.NameCollation is { } collation)
            {
                json.WriteStartObject("nameComparison");
                json.WriteString("collation", collation);
                json.WriteEndObject();
            }
            else
            {
                json.WriteNull("nameComparison");
            }

            Array(json, "nodes", graph.Nodes.OrderBy(n => n.Id, StringComparer.Ordinal), Node);
            Array(json, "edges", graph.Edges.OrderBy(e => e.From, StringComparer.Ordinal).ThenBy(e => Text(e.Kind), StringComparer.Ordinal).ThenBy(e => e.To, StringComparer.Ordinal), Edge);
            Array(
                json, "unresolved",
                graph.Unresolved.OrderBy(u => u.At, GraphPlace.InSourceOrder).ThenBy(u => u.Reason, StringComparer.Ordinal).ThenBy(u => u.In, StringComparer.Ordinal)
                    .ThenBy(u => Text(u.Scope), StringComparer.Ordinal).ThenBy(u => Key(u.Names), StringComparer.Ordinal),
                Unresolved);
            Array(
                json, "unread",
                graph.Unread.OrderBy(u => u.At, GraphPlace.InSourceOrder).ThenBy(u => u.Name, StringComparer.Ordinal).ThenBy(u => u.Kind, StringComparer.Ordinal).ThenBy(u => Key(u.Names), StringComparer.Ordinal),
                Unread);
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray()) + "\n";
    }

    private static void Node(Utf8JsonWriter json, GraphNode node)
    {
        json.WriteString("id", node.Id);
        Optional(json, "kind", node.Kind);
        json.WriteString("name", node.Name);
        Optional(json, "server", node.Server);
        Optional(json, "database", node.Database);
        Optional(json, "origin", node.Origin);
        if (node.IsSchemaBound)
            json.WriteBoolean("schemaBound", true);
        if (node.Definitions.Count > 0)
            Array(json, "definitions", node.Definitions.Distinct(), static (json, at) => json.WriteString("at", at.ToString()));
    }

    private static void Edge(Utf8JsonWriter json, GraphEdge edge)
    {
        json.WriteString("from", edge.From);
        json.WriteString("kind", Text(edge.Kind));
        json.WriteString("to", edge.To);
        Array(json, "sites", edge.Sites.OrderBy(s => s.At, GraphPlace.InSourceOrder).ThenBy(s => s.In, StringComparer.Ordinal).ThenBy(s => s.Through, StringComparer.Ordinal)
            .ThenBy(s => s.IsSure).ThenBy(s => s.IsDynamic).ThenBy(s => Key(s.On), StringComparer.Ordinal), Site);
    }

    private static void Site(Utf8JsonWriter json, GraphSite site)
    {
        json.WriteString("at", site.At.ToString());
        json.WriteString("certainty", site.IsSure ? "sure" : "possible");
        Optional(json, "in", site.In);
        Optional(json, "through", site.Through);
        if (site.On.Count > 0)
            Strings(json, "on", site.On.Select(Text).Distinct().Order(StringComparer.Ordinal));
        if (site.InsteadOf is { } insteadOf)
            json.WriteBoolean("insteadOf", insteadOf);
        if (site.Operations.Count > 0)
            Strings(json, "operations", site.Operations.Select(Text).Distinct().Order(StringComparer.Ordinal));
        if (!site.Fires)
            json.WriteBoolean("fires", false);
        if (site.Searched is { } searched)
            Strings(json, "searched", searched);
        if (site.AllColumns)
            json.WriteBoolean("allColumns", true);
        if (site.IsDynamic)
            json.WriteBoolean("dynamic", true);
        Optional(json, "how", site.How);
    }

    private static void Unresolved(Utf8JsonWriter json, GraphUnresolved entry)
    {
        json.WriteString("in", entry.In);
        json.WriteString("at", entry.At.ToString());
        json.WriteString("reason", entry.Reason);
        json.WriteString("scope", Text(entry.Scope));
        Names(json, entry.Scope, entry.Names);
    }

    private static void Unread(Utf8JsonWriter json, GraphUnread part)
    {
        json.WriteString("kind", part.Kind);
        Optional(json, "name", part.Name);
        Optional(json, "at", part.At?.ToString());
        json.WriteString("scope", Text(part.Scope));
        Names(json, part.Scope, part.Names);
    }

    /// <summary>The names a doubt is about: written even where empty for one that is about names alone, since it then concerns no object that is named.</summary>
    private static void Names(Utf8JsonWriter json, GraphScope scope, EquatableArray<GraphName> names)
    {
        if (names.Count > 0 || scope == GraphScope.Names)
        {
            Array(json, "names", names.Distinct().OrderBy(Key, StringComparer.Ordinal), static (json, name) =>
            {
                Optional(json, "set", name.Set);
                json.WriteString("schema", name.Schema);
                json.WriteString("name", name.Name);
            });
        }
    }

    private static string Key(EquatableArray<GraphOperation> operations) => string.Join(" ", operations.Select(Text).Order(StringComparer.Ordinal));

    // A null part, which is any, comes before every other.
    private static string Key(GraphName name) => $"{name.Set} {(name.Schema is null ? "0" : "1" + name.Schema)}\0{(name.Name is null ? "0" : "1" + name.Name)}";

    private static string Key(EquatableArray<GraphName> names) => string.Join("\n", names.Select(Key).Order(StringComparer.Ordinal));

    private static void Array<T>(Utf8JsonWriter json, string key, IEnumerable<T> items, Action<Utf8JsonWriter, T> write)
    {
        json.WriteStartArray(key);
        foreach (var item in items)
        {
            json.WriteStartObject();
            write(json, item);
            json.WriteEndObject();
        }

        json.WriteEndArray();
    }

    private static void Strings(Utf8JsonWriter json, string key, IEnumerable<string?> items)
    {
        json.WriteStartArray(key);
        foreach (var item in items)
            json.WriteStringValue(item);
        json.WriteEndArray();
    }

    private static void Optional(Utf8JsonWriter json, string key, string? value)
    {
        if (value is not null)
            json.WriteString(key, value);
    }

    private static string Text(GraphEdgeKind kind) => kind switch
    {
        GraphEdgeKind.Reads => "reads",
        GraphEdgeKind.Writes => "writes",
        GraphEdgeKind.Executes => "executes",
        GraphEdgeKind.Fires => "fires",
        GraphEdgeKind.References => "references",
    };

    private static string Text(GraphOperation operation) => operation switch
    {
        GraphOperation.Insert => "insert",
        GraphOperation.Update => "update",
        GraphOperation.Delete => "delete",
        GraphOperation.Truncate => "truncate",
        GraphOperation.Create => "create",
        GraphOperation.Define => "define",
    };

    private static string Text(GraphScope scope) => scope switch
    {
        GraphScope.Any => "any",
        GraphScope.Names => "names",
        GraphScope.Outside => "outside",
    };
}
