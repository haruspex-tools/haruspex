using Haruspex.GraphDocument;
using Haruspex.SqlServer.Graph;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources;

namespace Haruspex.TestSupport;

/// <summary>What a reader of a graph finds from an object: everything it does, at any depth, and what of that can't be told. A write leads on by what its operations set off.</summary>
/// <param name="graph">The graph.</param>
internal sealed class GraphReach(DependencyGraph graph)
{
    private readonly ILookup<string, GraphEdge> edges = graph.Edges.ToLookup(e => Folded(e.From), StringComparer.Ordinal);
    private readonly ILookup<string, GraphUnresolved> entries = graph.Unresolved.ToLookup(u => Folded(u.In), StringComparer.Ordinal);

    /// <summary>The graph of a folder of scripts.</summary>
    /// <param name="folder">The folder.</param>
    public static GraphReach Of(string folder) => new(ObjectGraph.Of(SqlScriptFolder.Read(folder, statements: true).Model));

    /// <summary>The graph.</summary>
    public DependencyGraph Graph => graph;

    /// <summary>An object's id, in one case, since the server compares the fixtures' names without it.</summary>
    /// <param name="schema">Its schema.</param>
    /// <param name="name">Its name.</param>
    /// <param name="set">The set of names it is in.</param>
    public static string Id(string schema, string name, string set = "object") => Folded($"{set}:{new ObjectName(schema, name)}");

    /// <summary>An id in one case.</summary>
    /// <param name="id">The id.</param>
    public static string Folded(string id) => id.ToUpperInvariant();

    /// <summary>What one object does itself.</summary>
    /// <param name="id">Its id, in one case.</param>
    public IEnumerable<GraphEdge> From(string id) => edges[id];

    /// <summary>What can't be told of one object itself.</summary>
    /// <param name="id">Its id, in one case.</param>
    public IEnumerable<GraphUnresolved> Doubts(string id) => entries[id];

    /// <summary>The ids of all that an object leads to, itself included, in one case.</summary>
    /// <param name="id">Its id, in one case.</param>
    public IReadOnlySet<string> All(string id)
    {
        var seen = new HashSet<(string Id, GraphOperation? By)> { (id, null) };
        var left = new Queue<(string Id, GraphOperation? By)>(seen);
        while (left.TryDequeue(out var next))
        {
            foreach (var edge in edges[next.Id])
            {
                foreach (var site in edge.Sites.Where(s => s.On.Count == 0 || (next.By is { } by && s.On.Contains(by))))
                {
                    // Where a write fires no trigger, it leads on as a use that isn't a write does.
                    foreach (var by in site.Operations.Select(o => (GraphOperation?)o).DefaultIfEmpty(null))
                    {
                        if (seen.Add((Folded(edge.To), by)))
                            left.Enqueue((Folded(edge.To), by));
                    }
                }
            }
        }

        return seen.Select(s => s.Id).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Whether something that an object leads to says that it may depend on another.</summary>
    /// <param name="reached">What the object leads to (<see cref="All"/>).</param>
    /// <param name="schema">The other's schema.</param>
    /// <param name="name">The other's name.</param>
    public bool Admits(IReadOnlySet<string> reached, string schema, string name) =>
        reached.SelectMany(r => entries[r]).Any(u => u.Scope == GraphScope.Any || u.Names.Any(n => Is(n.Schema, schema) && Is(n.Name, name)));

    private static bool Is(string? given, string part) => given is null || given.Equals(part, StringComparison.OrdinalIgnoreCase);
}
