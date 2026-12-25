namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>Columns no two rows share the values of.</summary>
/// <param name="Columns">The columns.</param>
/// <param name="Filter">The column that a filtered index needs to be NOT NULL for a row to count, or null when every row does.</param>
/// <param name="Rule">The name of the constraint or index, for a table made from a seed.</param>
internal sealed record TableKey(IReadOnlyList<string> Columns, string? Filter = null, string? Rule = null);
