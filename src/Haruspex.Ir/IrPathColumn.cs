namespace Haruspex.Ir;

/// <summary>
/// A column of a row by its place, counting every column from one as SQL Server's <c>column_ordinal</c> does: <c>[#2]</c>. The
/// segment of a column without a name (<see cref="IrField.Unnamed"/>, 0.44), which no key names. Why:
/// docs/decisions/0159-an-unnamed-column-is-typed-in-its-place.md.
/// </summary>
/// <param name="Position">The column's place in the row, from one.</param>
public sealed record IrPathColumn(int Position) : IrPathSegment;
