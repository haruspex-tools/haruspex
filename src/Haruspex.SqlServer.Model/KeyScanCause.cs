namespace Haruspex.SqlServer.Model;

/// <summary>
/// What a table has that lets SQL Server scan for a key compared with a variable or a literal, with no hint to say so
/// (docs/decisions/0242-a-scan-can-repeat-or-miss-a-row.md). A table has one or none here: the first found says why.
/// </summary>
/// <param name="Kind">What it is.</param>
/// <param name="Name">The name of the columnstore index or of the view, as the source writes it; the index's, where a package doesn't say what it is of.</param>
public sealed record KeyScanCause(KeyScanKind Kind, string Name);
