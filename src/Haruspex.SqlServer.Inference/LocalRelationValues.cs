using Haruspex.Collections;
using Haruspex.Ir;
using Haruspex.SqlServer.Semantics;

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
    /// VALUES lists and views from their query (Cardinality.cs), and for a body's own temporary table or table variable from what its statements inserted
    /// (<see cref="HeldRows"/>); any number for the others, a recursive CTE included, which claims nothing.
    /// </summary>
    public IrCardinality Rows { get; init; } = IrCardinality.Many;

    /// <summary>
    /// Where the columns aren't known, the masked column one of them may be, or be computed from, as <see cref="Value.MaskedBy"/> names it; null
    /// where none may.
    /// </summary>
    public string? MaskedBy { get; init; }

    /// <summary>
    /// Whether it always has a row: a query of exactly one row, or a VALUES list. On an OUTER APPLY's right side it is never
    /// null-extended (observed: An_ungrouped_aggregate_applied_gives_one_row_for_every_outer_row).
    /// </summary>
    public bool AtLeastOne { get; init; }

    /// <summary>
    /// How many rows the query of a derived table, CTE, view or inline function returns were every row read committed
    /// (<see cref="Row.CommittedRows"/>), or a temporary table or table variable holds where it is read (<see cref="HeldRows"/>), for the warning HAR2111 alone: no claim rests on it.
    /// </summary>
    public IrCardinality CommittedRows { get; init; } = IrCardinality.Many;

    /// <summary>
    /// Whether it never gives a row, for the same warning alone: a call that fails before its first one (<see cref="RowsetCalls"/>), or a query that reads one
    /// (<see cref="Row.GivesNoRow"/>).
    /// </summary>
    public bool GivesNoRow { get; init; }

    /// <summary>How many rows it would have if the server sought every key (<see cref="Row.SoughtRows"/>), for the note HAR2112 alone.</summary>
    public IrCardinality SoughtRows { get; init; } = IrCardinality.Many;

    /// <summary>How many rows it has with no key to bound them (<see cref="Row.KeylessRows"/>), for that note alone.</summary>
    public IrCardinality KeylessRows
    {
        get => Rows == IrCardinality.One ? IrCardinality.One : field;
        init;
    } = IrCardinality.Many;

    /// <summary>The same where an <c>APPLY</c> runs it for each row of another (<see cref="Row.KeylessRowsForEachRow"/>).</summary>
    public IrCardinality KeylessRowsForEachRow { get; init; } = IrCardinality.Many;

    /// <summary>The keys it would have then, for that note alone: those a scan takes away, and <see cref="Keys"/>.</summary>
    public EquatableArray<RelationKey> SoughtKeys
    {
        get => field.Count == 0 ? Keys : field;
        init;
    } = [];

    /// <summary>
    /// The keys it would have were every row read committed too, for the warning HAR2111 alone: those that pass out of the query of a derived table, CTE, view or inline
    /// function (<see cref="Row.CommittedKeys"/>), whatever <c>NOLOCK</c>, <c>AS OF</c> or a scan takes away; for any other, <see cref="SoughtKeys"/>.
    /// </summary>
    public EquatableArray<RelationKey> CommittedKeys
    {
        get => field.Count == 0 ? SoughtKeys : field;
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
    /// For each column, the width of a character of its string, by its collation (<c>Typer.CharacterWidths.cs</c>); null where
    /// the relation doesn't say, and then none is known.
    /// </summary>
    public EquatableArray<CharacterWidths>? Widths { get; init; }

    /// <summary>
    /// For each column, whether nothing gives it a type (<see cref="RowColumn.IsUntyped"/>), which only a derived table's, a CTE's and a
    /// VALUES list's is asked of; null where the relation doesn't say.
    /// </summary>
    public EquatableArray<bool>? Untyped { get; init; }

    /// <summary>For each column, whether it is only NULL (<see cref="RowColumn.IsNullLiteral"/>); null where the relation says of none.</summary>
    public EquatableArray<bool>? NullLiterals { get; init; }

    /// <summary>
    /// Its unique keys, which only a view (see <see cref="Typer"/>'s <c>ViewKeys</c>), a table variable (its <c>TableVariableValues</c>),
    /// a temporary table (<c>TemporaryKeys</c>) and a multi-statement function's return table have here.
    /// </summary>
    public EquatableArray<RelationKey> Keys { get; init; } = [];
}
