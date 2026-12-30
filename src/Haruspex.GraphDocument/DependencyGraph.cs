using Haruspex.Collections;

namespace Haruspex.GraphDocument;

/// <summary>
/// The objects of a database and what each does to which: a list of dependencies in which nothing is left out in silence. What can't be told is in
/// <see cref="Unresolved"/> and <see cref="Unread"/>, with how far the doubt goes.
/// </summary>
/// <param name="Engine">The database engine, such as <c>sql-server</c>, whose words the kinds and the reasons are.</param>
/// <param name="Nodes">The objects, each id once.</param>
/// <param name="Edges">What each object does to another, one for each pair and kind.</param>
/// <param name="Unresolved">What can't be told of an object's own uses.</param>
/// <param name="Unread">What of the source wasn't read, so that any object may be used there.</param>
public sealed record DependencyGraph(
    string Engine, EquatableArray<GraphNode> Nodes, EquatableArray<GraphEdge> Edges, EquatableArray<GraphUnresolved> Unresolved, EquatableArray<GraphUnread> Unread)
{
    /// <summary>The version of the format this code writes.</summary>
    public const int CurrentVersion = 1;

    /// <summary>What the graph is of. Another value would say that nodes and sites have columns too.</summary>
    public string Detail { get; init; } = "objects";

    /// <summary>
    /// The collation the database compares its names by, so that a reader can match two graphs' names as it does; null where the source doesn't say, and names that differ
    /// only in case or accents may then be the same.
    /// </summary>
    public string? NameCollation { get; init; }
}
