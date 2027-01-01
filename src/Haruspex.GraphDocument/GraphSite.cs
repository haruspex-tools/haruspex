using Haruspex.Collections;

namespace Haruspex.GraphDocument;

/// <summary>A statement that does what its edge says.</summary>
/// <param name="At">The first place in the statement that names the object.</param>
/// <param name="IsSure">Whether it surely is this object: otherwise it may be another, or none.</param>
public sealed record GraphSite(GraphPlace At, bool IsSure)
{
    /// <summary>
    /// What the two share where it isn't the object's name (<c>temporary-table</c>, <c>temporary-procedure</c> or <c>cursor</c>), or what sets it off where no statement does it
    /// (<c>trigger</c>, <c>ddl-trigger</c>, <c>event-notification</c>, <c>foreign-key</c>, <c>edge-constraint</c>, <c>history</c>, <c>indexed-view</c> or <c>security-policy</c>). It is
    /// <c>string</c> where only a string says so that is the object's name, or has it, and may be data. Null where the statement names the object and does it.
    /// </summary>
    public string? In { get; init; }

    /// <summary>Whether the statement is in SQL that is run from a string.</summary>
    public bool IsDynamic { get; init; }

    /// <summary>For a write, what it does; empty for any other kind.</summary>
    public EquatableArray<GraphOperation> Operations { get; init; } = [];

    /// <summary>For what something else sets off, the operations on the object it is from that do; empty for what a statement does.</summary>
    public EquatableArray<GraphOperation> On { get; init; } = [];

    /// <summary>For a trigger that a table or a view fires, whether it runs instead of the write; null for any other.</summary>
    public bool? InsteadOf { get; init; }

    /// <summary>Whether a write fires the triggers of what it writes: false for one that is observed not to.</summary>
    public bool Fires { get; init; } = true;

    /// <summary>The id of the synonym, view, function or table that the statement names, or of any object of another database, where it reaches this object through that; null where it names this object.</summary>
    public string? Through { get; init; }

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
