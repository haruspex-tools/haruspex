using Haruspex.Collections;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// A <c>PIVOT</c>, <c>input PIVOT (agg(value) FOR column IN ([a], [b])) AS p</c>: its input's rows grouped by every column the
/// operator does not name, with one column for each name in its <c>IN</c> list holding the aggregate over the group's rows
/// whose <c>FOR</c> column holds that value. Binder.Pivot.cs says what SQL Server gives and refuses.
/// </summary>
/// <param name="Syntax">The operator.</param>
/// <param name="Input">The scope of its input: the sources of the table source or join it pivots, seen by it alone.</param>
/// <param name="Read">The input's columns, as a star over it lists them, or why they can't be listed.</param>
/// <param name="Grouping">The input's columns the operator groups by, in order: all but the aggregated and the <c>FOR</c> column.</param>
/// <param name="Aggregated">The column the aggregate reads; null when the operator is unresolved.</param>
/// <param name="For">The <c>FOR</c> column, whose values the <c>IN</c> names are converted to; null when the operator is unresolved.</param>
/// <param name="Unresolved">
/// Why the operator isn't known, as a sentence: SQL Server refuses it, with its error number, or may, by how names compare. Null when it is known.
/// </param>
/// <param name="Columns">The grouping columns' names, then the <c>IN</c> list's as written; null when unresolved or the input's columns can't be listed.</param>
public sealed record PivotTable(
    PivotedTableReference Syntax,
    QueryScope Input,
    StarExpansion Read,
    EquatableArray<StarColumn> Grouping,
    StarColumn? Aggregated,
    StarColumn? For,
    string? Unresolved,
    EquatableArray<string>? Columns)
    : RelationSymbol(Syntax?.Alias?.Value ?? "", Columns);
