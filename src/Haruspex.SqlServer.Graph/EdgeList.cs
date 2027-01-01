using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.GraphDocument;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;

namespace Haruspex.SqlServer.Graph;

/// <summary>
/// The edges and the unresolved entries of a graph, with one site and one entry for each statement: a statement that names an object several times gives the first place. It gives
/// two sites where one use is sure and another only possible, and the possible one does or depends on more.
/// </summary>
internal sealed class EdgeList
{
    private readonly Dictionary<(string From, GraphEdgeKind Kind, string To), Dictionary<SiteKey, GraphSite>> edges = [];
    private readonly Dictionary<(string In, SourceLocation Statement, string Reason, GraphScope Scope), GraphUnresolved> entries = [];

    /// <summary>The entries, each of the node that <paramref name="nodes"/> has for the name.</summary>
    /// <param name="nodes">The nodes.</param>
    public EquatableArray<GraphUnresolved> Entries(NodeList nodes) => [.. entries.Values.Select(e => e with { In = nodes.Spelt(e.In) })];

    /// <summary>The edges, each from and to the node that <paramref name="nodes"/> has for the name.</summary>
    /// <param name="nodes">The nodes.</param>
    public EquatableArray<GraphEdge> Edges(NodeList nodes) =>
    [
        .. edges.GroupBy(e => (From: nodes.Spelt(e.Key.From), e.Key.Kind, To: nodes.Spelt(e.Key.To)))
            .Select(g => new GraphEdge(g.Key.From, g.Key.Kind, g.Key.To, Sites(g.SelectMany(e => e.Value)))),
    ];

    /// <summary>Adds what a name in a body does to a node.</summary>
    /// <param name="body">The body.</param>
    /// <param name="name">The name.</param>
    /// <param name="to">The node's id.</param>
    /// <param name="isSure">Whether the name surely means it.</param>
    /// <param name="kind">What is done, where it isn't the name's own use.</param>
    /// <param name="shared">What the two share, where the name isn't the node's.</param>
    /// <param name="through">The id of what the name means, where the node is only reached through that.</param>
    /// <param name="isWritten">Whether the code reached <paramref name="through"/> that writes the name itself.</param>
    public void Add(ReadBody body, WrittenName name, string to, bool isSure, GraphEdgeKind? kind = null, string? shared = null, string? through = null, bool isWritten = false) =>
        Add(body.Id, kind ?? Kind(name.Use), to, name.Statement, new GraphSite(NodeList.Place(name.At), isSure && body.Stands)
        {
            In = shared ?? (name.IsString ? "string" : null),
            IsDynamic = name.IsDynamic,
            Through = through,
            Operations = shared is null && (kind ?? GraphEdgeKind.Writes) == GraphEdgeKind.Writes ? Operations(name.Operations) : [],
            Searched = through is null || isWritten ? name.Meaning.Searched : null,
            AllColumns = (through is null || isWritten) && name.AllColumns,
            How = name.How,

            // Observed: a truncate runs no trigger.
            Fires = (kind ?? Kind(name.Use)) != GraphEdgeKind.Writes || name.Operations != WriteOperations.Truncate,
        });

    /// <summary>Adds an edge that no statement's name gives.</summary>
    /// <param name="from">The id of the object it is from.</param>
    /// <param name="kind">What is done.</param>
    /// <param name="to">The node's id.</param>
    /// <param name="statement">Where the statement is that makes it so.</param>
    /// <param name="site">The site.</param>
    public void Add(string from, GraphEdgeKind kind, string to, SourceLocation statement, GraphSite site)
    {
        // An object that a deployment script names through a variable may have the name of any other, which then has another definition.
        if (site.IsSure && (SqlcmdVariableReference.HoldsUnset(from) || SqlcmdVariableReference.HoldsUnset(to)))
            site = site with { IsSure = false };
        var key = (from, kind, to);
        if (!edges.TryGetValue(key, out var sites))
            edges[key] = sites = [];

        // What each operation sets off is a site of its own, since a reader follows one by its operations.
        var use = new SiteKey(statement, site.In, site.Through, string.Join(' ', site.On.Concat(site.In is null ? [] : site.Operations).Select(o => (int)o)), site.InsteadOf, site.IsDynamic, site.IsSure);
        sites[use] = sites.TryGetValue(use, out var held) ? Joined(held, site) : site;
    }

    /// <summary>The ids of all that does anything, or may.</summary>
    public IReadOnlySet<string> Doers() => edges.Keys.Select(k => k.From).Concat(entries.Keys.Select(k => k.In)).ToHashSet(StringComparer.Ordinal);

    /// <summary>Adds what the edges can't show.</summary>
    /// <param name="from">The id of the object that does it.</param>
    /// <param name="at">Where.</param>
    /// <param name="statement">Where the statement is.</param>
    /// <param name="reason">Why (<see cref="UnresolvedReasons"/>).</param>
    /// <param name="scope">How far the doubt goes.</param>
    /// <param name="about">The names it is about.</param>
    /// <param name="isCall">Whether the name is one that is run.</param>
    public void Unresolved(string from, SourceLocation at, SourceLocation statement, string reason, GraphScope scope, IEnumerable<GraphName> about, bool isCall = false)
    {
        var key = (from, statement, reason, scope);
        var place = NodeList.Place(at);
        entries[key] = entries.TryGetValue(key, out var held)
            ? held with { At = First(held.At, place), Names = [.. held.Names.Union(about)], IsCall = held.IsCall && isCall }
            : new GraphUnresolved(from, place, reason, scope, [.. about.Distinct()]) { IsCall = isCall };
    }

    /// <summary>The sites of an edge, without each possible one that says no more than the sure one of its statement.</summary>
    private static EquatableArray<GraphSite> Sites(IEnumerable<KeyValuePair<SiteKey, GraphSite>> uses)
    {
        var joined = uses.GroupBy(u => u.Key, u => u.Value).ToDictionary(u => u.Key, u => u.Aggregate(Joined));
        return [.. joined.Where(u => u.Key.IsSure || !joined.TryGetValue(u.Key with { IsSure = true }, out var sure) || SaysMore(u.Value, sure)).Select(u => u.Value)];
    }

    private static bool SaysMore(GraphSite possible, GraphSite sure) =>
        possible.Operations.Except(sure.Operations).Any() || (possible.Fires && !sure.Fires) || (possible.AllColumns && !sure.AllColumns) || (possible.Searched ?? []).Except(sure.Searched ?? []).Any();

    private static GraphSite Joined(GraphSite a, GraphSite b) => a with
    {
        At = First(a.At, b.At),
        Operations = [.. a.Operations.Union(b.Operations)],
        Searched = a.Searched is null ? b.Searched : b.Searched is null ? a.Searched : [.. a.Searched.Union(b.Searched)],
        AllColumns = a.AllColumns || b.AllColumns,
        Fires = a.Fires || b.Fires,
        How = a.How ?? b.How,
    };

    private static GraphPlace First(GraphPlace a, GraphPlace b) => GraphPlace.InSourceOrder.Compare(a, b) <= 0 ? a : b;

    private static GraphEdgeKind Kind(NameUse use) => use switch
    {
        NameUse.Reads => GraphEdgeKind.Reads,
        NameUse.Writes => GraphEdgeKind.Writes,
        NameUse.Executes => GraphEdgeKind.Executes,
        NameUse.References => GraphEdgeKind.References,
    };

    private static EquatableArray<GraphOperation> Operations(WriteOperations operations) =>
    [
        .. new[]
        {
            (WriteOperations.Insert, GraphOperation.Insert), (WriteOperations.Update, GraphOperation.Update), (WriteOperations.Delete, GraphOperation.Delete),
            (WriteOperations.Truncate, GraphOperation.Truncate), (WriteOperations.Create, GraphOperation.Create), (WriteOperations.Define, GraphOperation.Define),
        }.Where(o => operations.HasFlag(o.Item1)).Select(o => o.Item2),
    ];

    /// <summary>What sets one site of an edge apart from another.</summary>
    private readonly record struct SiteKey(SourceLocation Statement, string? In, string? Through, string Operations, bool? InsteadOf, bool IsDynamic, bool IsSure);
}
