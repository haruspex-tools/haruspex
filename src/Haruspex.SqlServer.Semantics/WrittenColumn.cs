using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// A column of a CTE or derived table written through (<see cref="WrittenThrough"/>): the name it gives a column of the table
/// written, unchanged, or a column of another source of a join, which the write doesn't change.
/// </summary>
/// <param name="Name">The source's name for it.</param>
/// <param name="Column">The table's column; null for a column of another source of a join.</param>
public sealed record WrittenColumn(string Name, Column? Column);
