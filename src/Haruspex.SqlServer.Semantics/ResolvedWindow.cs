using Haruspex.Collections;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>A window with every name resolved: what the function is computed over, or why it isn't known.</summary>
/// <param name="Partitions">Its <c>PARTITION BY</c> expressions, none for the whole result.</param>
/// <param name="Order">Its <c>ORDER BY</c>, or null.</param>
/// <param name="Frame">Its <c>ROWS</c> or <c>RANGE</c> frame, or null for the default.</param>
/// <param name="Unresolved">
/// Why the window isn't known: SQL Server refuses it when the procedure is created, or may, by how names compare. Null when it is known.
/// </param>
public sealed record ResolvedWindow(EquatableArray<ScalarExpression> Partitions, OrderByClause? Order, WindowFrameClause? Frame, string? Unresolved = null)
{
    /// <summary>A window not known, saying why.</summary>
    internal static ResolvedWindow NotKnown(string why) => new([], null, null, why);
}
