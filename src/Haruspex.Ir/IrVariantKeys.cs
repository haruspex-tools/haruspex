namespace Haruspex.Ir;

/// <summary>
/// What a schema of a type refuses beyond the type's own rules, so that each value a union holds is taken by its own variant and keeps
/// every key (<see cref="IrVariants"/>): a tree of the type's own shape, whose children are those of <see cref="IrTypeTree.Children"/>. A
/// target writes each node's schema with what its refusal says, and a type without one as it writes it anywhere.
/// </summary>
public sealed class IrVariantKeys
{
    internal IrVariantKeys(IReadOnlyList<IrVariantKeys?> children)
    {
        Children = children;
        Keys = [];
        Fields = [];
    }

    internal IrVariantKeys(bool closed, IReadOnlyList<string> keys, IReadOnlyList<IrVariantField> fields)
    {
        Children = [];
        Closed = closed;
        Keys = keys;
        Fields = fields;
    }

    /// <summary>
    /// The refusals of the types directly inside this one, by their place in <see cref="IrTypeTree.Children"/>, each null where that
    /// type refuses nothing: an array's items, each position of a tuple, a record's values, what JSON text holds, and each
    /// variant of a union. Empty for an object.
    /// </summary>
    public IReadOnlyList<IrVariantKeys?> Children { get; }

    /// <summary>
    /// Whether an object refuses every key its type doesn't list, since a sibling may hold any: a value with such a key is the sibling's, and
    /// this object's schema would strip it. It holds here alone; the type's own schema elsewhere still strips.
    /// </summary>
    public bool Closed { get; }

    /// <summary>The keys an object refuses that its type doesn't list, each once, in the order its siblings list them.</summary>
    public IReadOnlyList<string> Keys { get; }

    /// <summary>
    /// Every field of an object, as a reader by name receives it (<see cref="IrKeyedRow"/>), with what it refuses. One that refuses no more
    /// than its type's own schema does is <see cref="IrVariantField.AsDeclared"/>, for a target that writes only what differs.
    /// </summary>
    public IReadOnlyList<IrVariantField> Fields { get; }

    /// <summary>The refusal of the child at <paramref name="index"/>.</summary>
    public IrVariantKeys? Child(int index) => index < Children.Count ? Children[index] : null;

    /// <summary>Whether two refusals of one type say the same.</summary>
    internal static bool Same(IrVariantKeys? first, IrVariantKeys? second)
    {
        if (first is null || second is null)
            return first is null && second is null;
        var fields = Differing(first);
        var others = Differing(second);
        return first.Children.Count == second.Children.Count
            && first.Children.Zip(second.Children).All(p => Same(p.First, p.Second))
            && first.Closed == second.Closed
            && first.Keys.SequenceEqual(second.Keys, StringComparer.Ordinal)
            && fields.Count == others.Count
            && fields.Zip(others).All(p => p.First.Key == p.Second.Key && Same(p.First.Refusal, p.Second.Refusal));
    }

    private static List<IrVariantField> Differing(IrVariantKeys refusal) => [.. refusal.Fields.Where(f => !f.AsDeclared)];
}
