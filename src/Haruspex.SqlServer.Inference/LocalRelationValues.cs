using Haruspex.Collections;
using Haruspex.Ir;

namespace Haruspex.SqlServer.Inference;

/// <summary>The columns of a relation and what each holds, or why they are not known.</summary>
/// <param name="Names">The columns' names; null when not known.</param>
/// <param name="Values">What each holds, by position; null when not known.</param>
/// <param name="Why">Why they are not known.</param>
internal sealed record LocalRelationValues(EquatableArray<string>? Names, EquatableArray<Value>? Values, UnknownShape? Why)
{
    /// <summary>One that can't be read, so that what it looks up can't be told either and counts as by a column.</summary>
    public static LocalRelationValues Unknown(UnknownShape why) => new(null, null, why) { LookedUp = KeyedBy.Column, LookedUpInTest = KeyedBy.Column };

    /// <summary>
    /// How many rows it has where it is read (for an APPLY's right side, for each outer row): set for derived tables, CTEs,
    /// VALUES lists and views from their query (Cardinality.cs); any number for the others, a recursive CTE included, which claims nothing.
    /// </summary>
    public IrCardinality Rows { get; init; } = IrCardinality.Many;

    /// <summary>
    /// Whether it always has a row: a query of exactly one row, or a VALUES list. On an OUTER APPLY's right side it is never
    /// null-extended (observed: An_ungrouped_aggregate_applied_gives_one_row_for_every_outer_row).
    /// </summary>
    public bool AtLeastOne { get; init; }

    /// <summary>Whether a row it always has is there only as an existence guard's, still held for it (<see cref="Row.IsFoundRow"/>).</summary>
    public bool IsFoundRow { get; init; }

    /// <summary>
    /// It read by its name with a table hint, which may miss a row that a guard holds: what was one row is at most one, and none is always there. <see cref="AsPlain"/> stays, since a
    /// query that hints what it reads is no plain lookup (<see cref="PlainLookup"/>).
    /// </summary>
    public LocalRelationValues Hinted => !IsFoundRow ? this : this with
    {
        Rows = Missed(Rows),
        SoughtRows = Missed(SoughtRows),
        CommittedRows = Missed(CommittedRows),
        AtLeastOne = false,
        IsFoundRow = false,
    };

    private static IrCardinality Missed(IrCardinality rows) => rows == IrCardinality.One ? IrCardinality.AtMostOne : rows;

    /// <summary>
    /// How many rows the query of a derived table, CTE, view or inline function returns were every row read committed
    /// (<see cref="Row.CommittedRows"/>), for the warning HAR2111 alone: no claim rests on it.
    /// </summary>
    public IrCardinality CommittedRows { get; init; } = IrCardinality.Many;

    /// <summary>How many rows it would have if the server sought every key (<see cref="Row.SoughtRows"/>), for the note HAR2112 alone.</summary>
    public IrCardinality SoughtRows { get; init; } = IrCardinality.Many;

    /// <summary>The keys it would have then, for that note alone: those a scan takes away, and <see cref="Keys"/>.</summary>
    public EquatableArray<RelationKey> SoughtKeys
    {
        get => field.Count == 0 ? Keys : field;
        init;
    } = [];

    /// <summary>What it is where a plain lookup that is a statement's own query reads it (<see cref="Row.AsPlain"/>); null where its own query isn't one, or is the same either way.</summary>
    public LocalRelationValues? AsPlain { get; init; }

    /// <summary>What from outside a derived table's, a CTE's or an inline function's query it looks up a row by a key with (<see cref="Row.LookedUp"/>).</summary>
    public KeyedBy LookedUp { get; init; }

    /// <summary>The same where an <c>EXISTS</c> or <c>IN</c> reads it (<see cref="Row.LookedUpInTest"/>).</summary>
    public KeyedBy LookedUpInTest { get; init; }

    /// <summary>
    /// For each column, the table columns its value is read from (<c>Typer.Reads.cs</c>), so that a query over the relation traces
    /// them through it; null where the relation doesn't trace them (a temporary table, a table-valued function).
    /// </summary>
    public EquatableArray<EquatableArray<IrSourceColumn>>? From { get; init; }

    /// <summary>
    /// For each column, the database's description of the one column it is, unchanged, or null (<c>Typer.Descriptions.cs</c>), so
    /// that a query reading it unchanged keeps it; null where the relation keeps none.
    /// </summary>
    public EquatableArray<string?>? Descriptions { get; init; }

    /// <summary>
    /// Its unique keys, which only a view (see <see cref="Typer"/>'s <c>ViewKeys</c>), a table variable (its <c>TableVariableValues</c>),
    /// a temporary table (<c>TemporaryKeys</c>) and a multi-statement function's return table have here.
    /// </summary>
    public EquatableArray<RelationKey> Keys { get; init; } = [];
}
