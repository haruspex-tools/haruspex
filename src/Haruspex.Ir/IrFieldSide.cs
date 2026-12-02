using Haruspex.Collections;

namespace Haruspex.Ir;

/// <summary>
/// A field as one of the two databases a combined document describes gives it (0.25): what <see cref="IrField.Sides"/> holds,
/// so that a reader can say how the combined field was made from the two, without either database's own document.
/// </summary>
public sealed record IrFieldSide
{
    /// <param name="presence">Whether that database always sends the key, or leaves it out when null; never optional.</param>
    /// <param name="nullableBecause">Why that database's value can be null; empty when it is never null there.</param>
    /// <param name="sql">The value's SQL type there, when it is a scalar (<see cref="IrScalar.Sql"/>); null for any other type.</param>
    public IrFieldSide(IrPresence presence, EquatableArray<IrNullReason> nullableBecause, string? sql)
    {
        Presence = presence;
        NullableBecause = nullableBecause;
        Sql = sql;
    }

    /// <summary>
    /// Whether that database always sends the key, or leaves it out when null. <see cref="IrPresence.Optional"/> throws: a key
    /// that may be left out whatever its value is only ever a combined field's, never one database's
    /// (docs/decisions/0165-types-that-hold-only-what-a-schema-allows-are-written-by-hand.md).
    /// </summary>
    public IrPresence Presence
    {
        get;
        init
        {
            if (value == IrPresence.Optional)
                throw new ArgumentException("A side is one database's own field, which is never optional; only a combined field is.", nameof(value));
            field = value;
        }
    }

    /// <summary>Why that database's value can be null; empty when it is never null there.</summary>
    public EquatableArray<IrNullReason> NullableBecause { get; init; }

    /// <summary>The value's SQL type there, when it is a scalar (<see cref="IrScalar.Sql"/>); null for any other type.</summary>
    public string? Sql { get; init; }

    /// <summary>The table columns the value is read from there (<see cref="IrField.From"/>).</summary>
    public EquatableArray<IrSourceColumn> From { get; init; } = [];

    /// <summary>The field of one database as a side: the side of a combined field it was combined from. A combined field throws.</summary>
    public static IrFieldSide Of(IrField field)
    {
        ArgumentNullException.ThrowIfNull(field);
        return new IrFieldSide(field.Presence, field.NullableBecause, (field.Type as IrScalar)?.Sql) { From = field.From };
    }
}
