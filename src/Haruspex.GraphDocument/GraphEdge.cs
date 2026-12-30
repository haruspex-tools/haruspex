using Haruspex.Collections;

namespace Haruspex.GraphDocument;

/// <summary>What one object does to another, and everywhere it does.</summary>
/// <param name="From">The id of the object that does it.</param>
/// <param name="Kind">What it does.</param>
/// <param name="To">The id of the object it is done to.</param>
/// <param name="Sites">Where, one for each statement, or two where it surely does one thing and may do more.</param>
public sealed record GraphEdge(string From, GraphEdgeKind Kind, string To, EquatableArray<GraphSite> Sites);
