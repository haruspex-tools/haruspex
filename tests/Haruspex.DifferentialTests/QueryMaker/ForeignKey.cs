namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>A foreign key of one column: <paramref name="Column"/> of the table holding it refers to <paramref name="Key"/> of <paramref name="Parent"/>.</summary>
internal sealed record ForeignKey(string Column, string Parent, string Key)
{
    /// <summary>The constraint's name, for a table made from a seed.</summary>
    public string? Rule { get; init; }

    /// <summary>Whether it is disabled, so a row may refer to no parent.</summary>
    public bool Disabled { get; init; }
}
