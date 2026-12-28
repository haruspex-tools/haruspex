namespace Haruspex.TestSupport;

/// <summary>A procedure's statement that asks a source for a column it hasn't, where another column may have the source's name.</summary>
/// <param name="Error">The error SQL Server refuses the procedure with, or null where it creates and runs it.</param>
/// <param name="Sql">The statement.</param>
public sealed record ColumnNamedLikeSource(int? Error, string Sql)
{
    /// <summary>Whether haruspex warns that the server can't find the column.</summary>
    public bool IsWarnedOf { get; init; }

    /// <summary>The error where the database compares names by case, where that differs.</summary>
    public int? ErrorByCase { get; init; }
}
