using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Inference;

/// <summary>A column a write stores a value in.</summary>
/// <param name="Name">The name the write knows it by: a view's or a CTE's own, where it writes through one.</param>
/// <param name="Table">The table it is a column of.</param>
/// <param name="Column">The table's column.</param>
internal sealed record StoredColumn(string Name, ITable Table, Column Column);
