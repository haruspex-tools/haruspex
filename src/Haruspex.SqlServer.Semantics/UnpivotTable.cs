using Haruspex.Collections;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// An <c>UNPIVOT</c>, <c>input UNPIVOT (value FOR name IN (a, b)) AS u</c>: for each input row, one row for each column in its
/// <c>IN</c> list whose value is not NULL, holding the input's other columns, that value, and the column's name. Binder.Pivot.cs
/// says what SQL Server gives and refuses.
/// </summary>
/// <param name="Syntax">The operator.</param>
/// <param name="Input">The scope of its input: the sources of the table source or join it turns into rows, seen by it alone.</param>
/// <param name="Read">The input's columns, as a star over it lists them, or why they can't be listed.</param>
/// <param name="Kept">The input's columns not in the <c>IN</c> list, in order.</param>
/// <param name="Listed">The <c>IN</c> list's columns, in the list's order.</param>
/// <param name="Refused">Why SQL Server refuses the operator, with its error number; null when it doesn't.</param>
/// <param name="Columns">The kept columns' names, then the value column's and the name column's; null when refused or the input's columns can't be listed.</param>
public sealed record UnpivotTable(
    UnpivotedTableReference Syntax,
    QueryScope Input,
    StarExpansion Read,
    EquatableArray<StarColumn> Kept,
    EquatableArray<StarColumn> Listed,
    string? Refused,
    EquatableArray<string>? Columns)
    : RelationSymbol(Syntax?.Alias?.Value ?? "", Columns);
