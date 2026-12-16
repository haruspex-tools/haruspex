namespace Haruspex.Ir;

/// <summary>
/// Every value is one of the items followed by any number of spaces (U+0020): exact but for the trailing spaces SQL Server ignores
/// in comparisons, as under a binary collation.
/// </summary>
public sealed record IrPaddedMatch : IrValueMatch;
