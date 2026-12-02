using Haruspex.Collections;

namespace Haruspex.Ir;

/// <summary>
/// A field as one of the two databases a combined document describes gives it (0.25): what <see cref="IrField.Sides"/> holds,
/// so that a reader can say how the combined field was made from the two, without either database's own document.
/// </summary>
public sealed record IrFieldSide
{
    /// <param name="presence">Whether that database always sends the key, or leaves it out when null; not optional.</param>
    /// <param name="nullableBecause">Why that database's value can be null; empty when it is never null there.</param>
    /// <param name="sql">The value's SQL type there, when it is a scalar (<see cref="IrScalar.Sql"/>); null for any other type.</param>
    public IrFieldSide(IrPresence presence, EquatableArray<IrNullReason> nullableBecause, string? sql)
    {
        Presence = presence;
        NullableBecause = nullableBecause;
        Sql = sql;
    }

    /// <summary>
    /// Whether that database always sends the key, or leaves it out when null. <see cref="IrPresence.Optional"/> throws, as the
    /// IR's schema refuses it in a side at this version (docs/decisions/0165-types-that-hold-only-what-a-schema-allows-are-written-by-hand.md),
    /// though since 0.28 a database's own field may be optional, a key its declared JSON schema doesn't require. Combining leaves
    /// out an object whose field would need such a side, until the format allows one.
    /// </summary>
    public IrPresence Presence
    {
        get;
        init
        {
            if (value == IrPresence.Optional)
                throw new ArgumentException("A side can't say optional at this version of the IR.", nameof(value));
            field = value;
        }
    }

    /// <summary>Why that database's value can be null; empty when it is never null there.</summary>
    public EquatableArray<IrNullReason> NullableBecause { get; init; }

    /// <summary>The value's SQL type there, when it is a scalar (<see cref="IrScalar.Sql"/>); null for any other type.</summary>
    public string? Sql { get; init; }

    /// <summary>The table columns the value is read from there (<see cref="IrField.From"/>).</summary>
    public EquatableArray<IrSourceColumn> From { get; init; } = [];

    /// <summary>The field of one database as a side: the side of a combined field it was combined from. An optional field throws.</summary>
    public static IrFieldSide Of(IrField field)
    {
        ArgumentNullException.ThrowIfNull(field);
        return new IrFieldSide(field.Presence, field.NullableBecause, (field.Type as IrScalar)?.Sql) { From = field.From };
    }
}
