using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Inference;

/// <summary>The row a query gives (<see cref="Typer"/>): each column's name and value, and how many rows there are.</summary>
/// <param name="Columns">Its columns, in order.</param>
/// <param name="Unlisted">Why its columns are not all listed, when they are not: a <c>SELECT *</c> that can't be expanded.</param>
/// <param name="Rows">How many rows the query returns.</param>
/// <param name="Sources">The sources of its FROM, for a view's keys.</param>
internal sealed record Row(EquatableArray<RowColumn> Columns, UnknownShape? Unlisted, IrCardinality Rows = IrCardinality.Many, EquatableArray<BoundSource>? Sources = null)
{
    /// <summary>
    /// Where an existence guard found the row this query reads, when nothing holds the row for it, so another session may
    /// have deleted it since (<see cref="FoundRow"/>): the reason a scalar subquery of it states for being empty.
    /// </summary>
    public SourceLocation? Raced { get; init; }

    /// <summary>
    /// How many rows the query returns were every row it reads committed, so that no hint takes a key away (<see cref="Cardinality.Of"/>), for
    /// the warning HAR2111 alone: no claim rests on it. A set operation's is <see cref="Rows"/>.
    /// </summary>
    public IrCardinality CommittedRows
    {
        get => Rows != IrCardinality.Many ? Rows : field;
        init;
    } = IrCardinality.Many;

    /// <summary>Whether a scalar subquery may repeat its rows (<see cref="Cardinality.RepeatedBySubquery"/>), so that no key of what it reads is one of its own.</summary>
    public bool Repeated { get; init; }

    /// <summary>How many rows it would have if the server sought every key (<see cref="CountedAs.Sought"/>), for the note HAR2112 alone.</summary>
    public IrCardinality SoughtRows { get; init; } = IrCardinality.Many;

    /// <summary>The note that a scan costs it the claim of one row at most (<see cref="RepeatedRows"/>), or null when none does.</summary>
    public Diagnostic? RepeatedBy { get; init; }

    /// <summary>What from outside the query it looks up its row by a key with; <see cref="KeyedBy.Nothing"/> for one of many rows, which bounds nothing.</summary>
    public KeyedBy LookedUp { get; init; }

    /// <summary>Whether, in a function's body, it may repeat the row of a caller that gives the function a column (<see cref="Cardinality.RepeatsItsCaller"/>).</summary>
    public bool RepeatsItsCaller { get; init; }

    /// <summary>
    /// Whether <c>FOR JSON … WITHOUT_ARRAY_WRAPPER</c> over the query may write several objects, for the warning that says so
    /// (<see cref="SeveralObjects"/>); no claim rests on it. False for a query without that clause. A set operation's row leaves it null: its
    /// <see cref="Rows"/> say it.
    /// </summary>
    public bool? Several { get; init; }
}
