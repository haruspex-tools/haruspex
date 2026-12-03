using Haruspex.Collections;

namespace Haruspex.Ir;

/// <summary>
/// A field as one of the two databases a combined document describes gives it (0.25): what <see cref="IrField.Sides"/> holds,
/// so that a reader can say how the combined field was made from the two, without either database's own document.
/// </summary>
/// <param name="Presence">
/// Whether that database always sends the key, leaves it out when null, or (0.47) may leave it out whatever its value: a key its
/// declared JSON schema doesn't require (0.28), or one some of the baseline's types it stands for send as null and others leave out
/// when null. A document holding a side that says optional is labelled 0.47 (<see cref="IrDocument.Version"/>).
/// Why: docs/decisions/0166-a-side-may-say-optional.md.
/// </param>
/// <param name="NullableBecause">Why that database's value can be null; empty when it is never null there.</param>
/// <param name="Sql">The value's SQL type there, when it is a scalar (<see cref="IrScalar.Sql"/>); null for any other type.</param>
public sealed record IrFieldSide(IrPresence Presence, EquatableArray<IrNullReason> NullableBecause, string? Sql)
{
    /// <summary>The table columns the value is read from there (<see cref="IrField.From"/>).</summary>
    public EquatableArray<IrSourceColumn> From { get; init; } = [];

    /// <summary>
    /// The side that stands for several fields of one database, each of a type a combined type accepts that returns the key: a
    /// candidate's row that meets the rows of each branch of the baseline's procedure (docs/decisions/0078-the-ir-says-where-each-field-came-from.md,
    /// amended). That one field where they give it alike. Otherwise it is always there where each always sends it; left out when
    /// null where each leaves it out when null, or always sends it and never null; and otherwise optional, which is true of each,
    /// since one that may leave the key out whatever its value, or one that sends null beside another that leaves the key out
    /// when null, can only be said so (docs/decisions/0166-a-side-may-say-optional.md). It is null for each reason any gives, read
    /// from each column any reads, and of a SQL type only where each gives the same one, since a value of two SQL types isn't of one.
    /// </summary>
    /// <param name="fields">The fields, at least one.</param>
    public static IrFieldSide Joined(IReadOnlyList<IrField> fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ArgumentOutOfRangeException.ThrowIfZero(fields.Count);
        var sides = fields.Select(Of).Distinct().ToList();
        if (sides.Count == 1)
            return sides[0];

        var sql = sides.Select(s => s.Sql).Distinct().Count() == 1 ? sides[0].Sql : null;
        var because = (EquatableArray<IrNullReason>)[.. sides.SelectMany(s => s.NullableBecause).Distinct()];
        var from = (EquatableArray<IrSourceColumn>)[.. sides.SelectMany(s => s.From).Distinct()];
        var presence = sides.All(s => s.Presence == IrPresence.Always) ? IrPresence.Always
            : sides.All(s => s.Presence == IrPresence.OmittedWhenNull || (s.Presence == IrPresence.Always && s.NullableBecause.Count == 0)) ? IrPresence.OmittedWhenNull
            : IrPresence.Optional;
        return new IrFieldSide(presence, because, sql) { From = from };
    }

    /// <summary>The field of one database as a side: the side of a combined field it was combined from.</summary>
    public static IrFieldSide Of(IrField field)
    {
        ArgumentNullException.ThrowIfNull(field);
        return new IrFieldSide(field.Presence, field.NullableBecause, (field.Type as IrScalar)?.Sql) { From = field.From };
    }
}
