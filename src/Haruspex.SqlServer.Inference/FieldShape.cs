using Haruspex.Collections;
using Haruspex.Ir;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// A field of an object shape, as inference works with it before naming (<see cref="IrField"/>). Its name is null only for a column of
/// a rowset's row that has none (<see cref="IrField.Unnamed"/>).
/// </summary>
/// <remarks>
/// Two fields are equal when they claim the same: their columns (<see cref="From"/>) and their <see cref="Description"/> are left
/// out, since where a value came from, and what the database says of it, is no claim. Otherwise two shapes the same but for the columns they read would stay apart where a union or a join merges equal
/// shapes, and the IR would claim more variants than the SQL gives.
/// </remarks>
internal sealed record FieldShape(string? Name, Shape Type, IrPresence Presence, EquatableArray<IrNullReason> NullableBecause)
{
    /// <summary>Its value's shape, never an <see cref="OpaqueShape"/>.</summary>
    public Shape Type { get; init => field = value.Stated(); } = Type.Stated();

    /// <summary>The table columns its value is read from (<see cref="IrField.From"/>): the first's, where equal fields are merged.</summary>
    public EquatableArray<IrSourceColumn> From { get; init; } = [];

    /// <summary>
    /// The database's description of the one column the field is, unchanged (<see cref="IrField.Description"/>); where equal fields
    /// are merged, kept only where both give the same.
    /// </summary>
    public string? Description { get; init; }

    /// <summary>
    /// Why the key may be left out whatever its value (<see cref="IrPresence.Optional"/>), for a path's note, when it is not that
    /// a declared schema doesn't require it: <c>result</c> in a REST endpoint's envelope, which a reply with no body leaves out.
    /// Like <see cref="Description"/>, no claim, so left out of equality.
    /// </summary>
    public string? LeftOutBecause { get; init; }

    /// <summary>
    /// The SQL type a rowset's column is sent as, which says whether a declared result set changes its values; null where it isn't
    /// known. No claim, so left out of equality.
    /// </summary>
    public SentType? Sent { get; init; }

    /// <summary>
    /// Of <see cref="NullableBecause"/>, the reasons whose NULL SQL Server may let through a declared result set's <c>NOT NULL</c>, for a rowset's column
    /// (<see cref="Typer.LetThrough"/>). In equality, which costs no merge: two fields with the same reasons at the same places have the same ones of these.
    /// </summary>
    public EquatableArray<IrNullReason> LetThrough { get; init; } = [];

    /// <summary>Whether a strict read not certain to run would require the key (<see cref="IrField.MayBeRequired"/>): a claim, so in equality.</summary>
    public bool MayBeRequired { get; init; }

    /// <summary>How a key of a parameter's JSON is read (<see cref="IrField.Reads"/>): what may be sent rests on it, so in equality.</summary>
    public EquatableArray<IrKeyRead> Reads { get; init; } = [];

    /// <summary>Whether the two claim the same, whatever columns they read.</summary>
    public bool Equals(FieldShape? other) =>
        other is not null && Name == other.Name && Type == other.Type && Presence == other.Presence && NullableBecause == other.NullableBecause && LetThrough == other.LetThrough && MayBeRequired == other.MayBeRequired && Reads == other.Reads;

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Name, Type, Presence, NullableBecause, LetThrough, MayBeRequired, Reads);
}
