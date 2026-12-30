using Haruspex.Collections;

namespace Haruspex.GraphDocument;

/// <summary>A part of the source that wasn't read.</summary>
/// <param name="Kind">What it is: <c>package</c>, <c>element</c> for a part of one, <c>script</c>, or <c>string</c> for SQL that a script runs from one.</param>
/// <param name="Scope">How far the doubt goes.</param>
public sealed record GraphUnread(string Kind, GraphScope Scope)
{
    /// <summary>A package's name, as the source gives it, or an element's type; null for any other.</summary>
    public string? Name { get; init; }

    /// <summary>Where a script, a string or an element is; null for a package.</summary>
    public GraphPlace? At { get; init; }

    /// <summary>The names it holds, where they are known.</summary>
    public EquatableArray<GraphName> Names { get; init; } = [];
}
