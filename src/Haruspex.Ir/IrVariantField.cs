namespace Haruspex.Ir;

/// <summary>A field of an object that a union tells apart from its siblings, with what the field's type refuses there (<see cref="IrVariantKeys"/>).</summary>
public sealed class IrVariantField
{
    private readonly Lazy<IrVariantKeys?> refusal;

    internal IrVariantField(string key, IrField field, bool asDeclared, Func<IrVariantKeys?> refusal)
    {
        Key = key;
        Field = field;
        AsDeclared = asDeclared;
        this.refusal = new Lazy<IrVariantKeys?>(refusal);
    }

    /// <summary>The key a reader by name finds the field under.</summary>
    public string Key { get; }

    /// <summary>The field.</summary>
    public IrField Field { get; }

    /// <summary>Whether the field refuses no more here than in its object's own schema, which a target may then refer to.</summary>
    public bool AsDeclared { get; }

    /// <summary>
    /// What the field's type refuses. It is worked out when it is read: a field that comes back to its own object through a union has
    /// refusals inside refusals without end, so a target that writes an object out in full names such a field by its object instead.
    /// </summary>
    public IrVariantKeys? Refusal => refusal.Value;
}
