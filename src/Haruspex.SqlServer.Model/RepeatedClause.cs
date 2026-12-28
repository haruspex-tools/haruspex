using Haruspex.Diagnostics;

namespace Haruspex.SqlServer.Model;

/// <summary>A clause a column's definition has twice, which SQL Server refuses the table for (8148, 8150).</summary>
/// <param name="Column">The column.</param>
/// <param name="Clause">The clause, as T-SQL spells it: <c>UNIQUE</c>; <see cref="Nullability"/> for <c>NULL</c> or <c>NOT NULL</c>, whichever each is.</param>
/// <param name="At">Where the second is written.</param>
public sealed record RepeatedClause(string Column, string Clause, SourceLocation At)
{
    /// <summary>The clause of a column that says <c>NULL</c> or <c>NOT NULL</c> twice.</summary>
    public const string Nullability = "NULL or NOT NULL";
}
