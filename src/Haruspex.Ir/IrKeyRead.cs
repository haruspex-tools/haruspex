namespace Haruspex.Ir;

/// <summary>
/// One way the procedure reads the value of a key of a parameter's inferred JSON (0.49), by itself or through a procedure or function it
/// passes the parameter to. Why: docs/decisions/0253-each-key-of-a-parameter-s-json-lists-its-reads.md.
/// </summary>
/// <param name="By">How it is read.</param>
/// <param name="Type">
/// The scalar it is read as, as a parameter of that SQL type has it. Null for a <see cref="IrKeyReadBy.WithColumn"/> whose type gives no
/// scalar here, such as one haruspex can't resolve, so that what the read keeps isn't known; and always null for
/// <see cref="IrKeyReadBy.Object"/>, which keeps the value whole.
/// </param>
public sealed record IrKeyRead(IrKeyReadBy By, IrScalar? Type)
{
    /// <summary>
    /// The collation a <see cref="IrKeyReadBy.WithColumn"/> writes for its column (<c>COLLATE</c>), as SQL Server spells it, whose code page decides
    /// which characters a <c>char</c> or <c>varchar</c> keeps. Null where the column writes none, whose text is then in the database's own.
    /// </summary>
    public string? Collation { get; init; }

    /// <summary>Whether the read is certain to run in every call that reaches it with the key: of two reads alike but for this, whether either is.</summary>
    public bool Certain { get; init; }

    /// <summary>Whether <paramref name="other"/> reads the value the same way, whether or not each is certain to run: two such are listed as one.</summary>
    public bool Alike(IrKeyRead other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return this with { Certain = other.Certain } == other;
    }
}
