using Haruspex.Collections;

namespace Haruspex.Ir;

/// <summary>A field of an object type.</summary>
/// <param name="Name">
/// The key or column name; null for a result column SQL Server sends without one (0.44), which only a rowset's row has
/// (<see cref="Unnamed"/>). A column's name is never empty, since SQL Server refuses one (1038). Why:
/// docs/decisions/0159-an-unnamed-column-is-typed-in-its-place.md.
/// </param>
/// <param name="Type">The value's type when it is not null.</param>
/// <param name="Presence">Whether the key is always there, or left out when the value is null.</param>
/// <param name="NullableBecause">
/// Why the value can be null. Empty means it is proved never null; that is the only way to say non-null,
/// so a nullable flag can never disagree with its reasons.
/// </param>
public sealed record IrField(string? Name, IrType Type, IrPresence Presence, EquatableArray<IrNullReason> NullableBecause)
{
    /// <summary>Whether the value can be null: true exactly when <see cref="NullableBecause"/> gives a reason.</summary>
    public bool Nullable => NullableBecause.Count > 0;

    /// <summary>
    /// Whether it is a column without a name (0.44): the column SQL Server sends with an empty name and describes with none, which
    /// a reader takes by its place in the row. How a reader that keys a row by name receives it is that reader's convention, not
    /// the document's (<see cref="IrKeyedRow"/>).
    /// </summary>
    public bool Unnamed => Name is null;

    /// <summary>
    /// The table columns the value is read from, in the order the SQL first reads them (0.25): the start of its derivation, which
    /// <see cref="NullableBecause"/> continues. Empty when it reads none directly: a literal, a parameter, a count of rows, or a
    /// column of a view, a derived table or a CTE, which is not traced through. Where a claim came from, not a claim, so
    /// <see cref="IrComparison"/> reports no change in it.
    /// </summary>
    public EquatableArray<IrSourceColumn> From { get; init; } = [];

    /// <summary>
    /// In a document combining two databases (<see cref="IrSource.Baseline"/>), the field as each gave it, before they were
    /// combined (0.25); null in a document of one database, and in a combined one where both gave the field exactly as it is
    /// here, which the sides would only repeat. Where a claim came from, not a claim.
    /// </summary>
    public IrFieldSides? Sides { get; init; }

    /// <summary>
    /// The database's description of the one column this field is, unchanged (0.33), from an extended property the config file names; null when it has none. Documentation, not a claim, so
    /// <see cref="IrComparison"/> reports no change in it. Why: docs/decisions/0128-a-column-s-description-reaches-the-fields-that-are-that-column.md.
    /// </summary>
    public string? Description { get; init; }
}
