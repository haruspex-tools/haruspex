using Haruspex.Collections;

namespace Haruspex.GraphDocument;

/// <summary>Something an object does that the edges can't show, or can't show all of.</summary>
/// <param name="In">The id of the object that does it.</param>
/// <param name="At">Where.</param>
/// <param name="Reason">Why it can't be told, such as <c>dynamic-sql</c>. A reader that doesn't know a reason goes by its scope.</param>
/// <param name="Scope">How far the doubt goes.</param>
/// <param name="Names">The names it is about, where they are known.</param>
public sealed record GraphUnresolved(string In, GraphPlace At, string Reason, GraphScope Scope, EquatableArray<GraphName> Names)
{
    /// <summary>Whether each name it is about is one that is run. The JSON doesn't have it: it is for a summary that says what is missing.</summary>
    public bool IsCall { get; init; }
}
