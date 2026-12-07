namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>A foreign key of one column: <paramref name="Column"/> of the table holding it refers to <paramref name="Key"/> of <paramref name="Parent"/>.</summary>
internal sealed record ForeignKey(string Column, string Parent, string Key);
