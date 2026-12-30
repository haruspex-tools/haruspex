using Haruspex.Diagnostics;

namespace Haruspex.SqlServer.Model;

/// <summary>An object of a kind that says nothing of a result or a table, so that only a graph of the objects asks for it (<see cref="KeptSource.Others"/>).</summary>
/// <param name="Name">Its name.</param>
/// <param name="Span">Where it is created.</param>
/// <param name="Kind">What it is.</param>
public sealed record OtherObject(ObjectName Name, SourceSpan Span, OtherObjectKind Kind) : SchemaObject(Name, Span);
