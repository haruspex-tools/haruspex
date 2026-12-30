using Haruspex.Collections;

namespace Haruspex.GraphDocument;

/// <summary>A statement that does what its edge says.</summary>
/// <param name="At">The first place in the statement that names the object.</param>
/// <param name="IsSure">Whether it surely is this object: otherwise it may be another, or none.</param>
public sealed record GraphSite(GraphPlace At, bool IsSure)
{
    /// <summary>What the two share, where it isn't the object's name: <c>temporary-table</c>, <c>temporary-procedure</c> or <c>cursor</c>. Null where the statement names the object.</summary>
    public string? In { get; init; }

    /// <summary>For a write, what it does; empty for any other kind.</summary>
    public EquatableArray<GraphOperation> Operations { get; init; } = [];

    /// <summary>
    /// The schemas looked in for a name written without one, in order: an object added to one may be found instead. A null one is any schema. Null for a name written with
    /// its schema.
    /// </summary>
    public EquatableArray<string?>? Searched { get; init; }

    /// <summary>Whether it depends on the object's whole list of columns.</summary>
    public bool AllColumns { get; init; }

    /// <summary>The statement, where the operations don't say which: <c>BULK INSERT</c>.</summary>
    public string? How { get; init; }
}
