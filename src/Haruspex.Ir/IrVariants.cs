namespace Haruspex.Ir;

/// <summary>
/// Tells the variants of a union apart: what each must refuse so that a value is taken by its own variant. A schema library tries a
/// union's variants in turn and returns the first that accepts the value, and an object schema strips the keys it doesn't know. So a
/// variant would accept another's object and drop its keys: a key left out when null is optional, so even a variant with more keys accepts
/// an object of fewer, and no order prevents it. The one place that says what to refuse, for every target to write in its own way.
/// </summary>
/// <remarks>
/// <para>
/// An object refuses the keys that only its siblings' objects have at the same place, and this goes on, at every depth, into each of its
/// fields with the siblings' fields of that name, into an array's items with the siblings' items, and into what JSON text holds.
/// Two branches with the same top-level keys whose nested <c>FOR JSON</c> lists differ are told apart by the nested objects' keys. An open
/// object refuses no key, since it may hold any, and none of its keys is refused on its account, but its fields are still followed. A
/// sibling of another kind at the same place has no keys to tell apart.
/// </para>
/// <para>
/// A union among the siblings stands for each of its variants, and a union that has siblings of its own refuses, in each of its variants,
/// what those have too: <c>JSON_QUERY</c> over a <c>CASE</c> of two subqueries, or a <c>JSON_ARRAY</c> of differing objects, puts a union
/// below a variant's top level.
/// </para>
/// <para>
/// A target writes a refusal in place, so a cycle of recursive types is gone into once: at another object of a cycle one of whose objects
/// is being told apart around it, the keys are refused and the fields are followed no further. Following them would come back to the same
/// question, or to so many that the output would grow out of hand. Below that, a nested object of a recursive variant is told apart only by
/// what its own type's schema refuses, so it can still lose keys: with <c>{ kids: A[], a? }</c> and <c>{ kids: B[], b? }</c>, a <c>B</c>
/// value where neither it nor its children have a <c>b</c> is taken by the first, and each grandchild's <c>b</c> is stripped. Writing the
/// whole cycle would need a schema of its own for each refusing copy, which no fixture or corpus has yet needed.
/// </para>
/// </remarks>
/// <param name="types">The document's named types.</param>
/// <param name="graph">The types as a graph, which knows the cycles.</param>
/// <param name="followText">
/// Whether what JSON text holds tells two variants apart. A target that parses the text says yes; to one that leaves it a string, it is a
/// string whatever it holds.
/// </param>
public sealed class IrVariants(IReadOnlyDictionary<string, IrObjectType> types, IrTypeGraph graph, bool followText = true)
{
    /// <summary>What <paramref name="type"/> refuses wherever a union is inside it, or null where it refuses nothing. References aren't followed but inside a union.</summary>
    public IrVariantKeys? Of(IrType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return Of(type, [], []).Refusal;
    }

    /// <summary>
    /// What <paramref name="mine"/> refuses beside <paramref name="others"/>, the types a value at its place may have instead, and
    /// whether that is more than it refuses beside none.
    /// </summary>
    /// <param name="mine">The type.</param>
    /// <param name="others">Its siblings.</param>
    /// <param name="seen">The object types being told apart around it.</param>
    private (IrVariantKeys? Refusal, bool More) Of(IrType mine, List<IrType> others, HashSet<string> seen)
    {
        others = [.. others.SelectMany(Flat).Distinct()];
        switch (mine)
        {
            case IrUnion union:
            {
                // What its own variants already tell apart adds nothing: two objects of a cycle often hold the same union, and each
                // round it would ask the same again.
                var own = Flat(union).ToHashSet();
                others = [.. others.Where(o => !own.Contains(o))];
                var alone = Union(union, [], seen);
                if (others.Count == 0)
                    return (alone, false);
                var beside = Union(union, others, seen);
                return IrVariantKeys.Same(alone, beside) ? (alone, false) : (beside, true);
            }

            case IrRef reference when types.TryGetValue(reference.Name, out var target):
            {
                var refused = Object(reference.Name, target, others, seen);
                return (refused, refused is not null);
            }

            case IrArray array:
                return Inside(array.Items, [.. others.OfType<IrArray>().Select(a => a.Items)], seen);

            case IrJsonText { Content: { } content }:
                return Inside(content, followText ? [.. others.OfType<IrJsonText>().Select(t => t.Content).OfType<IrType>()] : [], seen);

            default:
                return (Node([.. IrTypeTree.Children(mine).Select(c => Of(c.Type, [], seen).Refusal)]), false);
        }
    }

    private (IrVariantKeys? Refusal, bool More) Inside(IrType mine, List<IrType> others, HashSet<string> seen)
    {
        var (refusal, more) = Of(mine, others, seen);
        return (Node([refusal]), more);
    }

    private IrVariantKeys? Union(IrUnion union, List<IrType> outer, HashSet<string> seen) =>
        Node([.. union.Variants.Select((variant, i) => Of(variant, [.. union.Variants.Where((_, j) => j != i), .. outer], seen).Refusal)]);

    private static IrVariantKeys? Node(IReadOnlyList<IrVariantKeys?> children) => children.All(c => c is null) ? null : new IrVariantKeys(children);

    private IrVariantKeys? Object(string name, IrObjectType target, List<IrType> others, HashSet<string> seen)
    {
        // Rows as the mssql driver keys them: columns without a name under one key, "" (IrKeyedRow, decision 0159).
        var siblings = others.OfType<IrRef>().Select(r => r.Name).Where(other => other != name && types.ContainsKey(other)).Distinct(StringComparer.Ordinal)
            .Select(other => (types[other].Open, Fields: Keyed(types[other]))).ToList();
        if (siblings.Count == 0)
            return null;

        var cut = seen.Any(other => graph.OnOneCycle(other, name));
        var within = cut ? seen : [.. seen, name];
        var mine = Keyed(target);
        var fields = mine.Select(f =>
        {
            var theirs = cut ? [] : siblings.SelectMany(s => s.Fields.Where(t => t.Key == f.Key).Take(1)).Select(t => t.Field.Type).ToList();
            if (theirs.Count > 0 && Of(f.Field.Type, theirs, within) is (var refusal, true))
                return new IrVariantField(f.Key, f.Field, asDeclared: false, () => refusal);
            return new IrVariantField(f.Key, f.Field, asDeclared: true, () => Of(f.Field.Type, [], within).Refusal);
        }).ToList();

        List<string> keys = target.Open
            ? []
            : [.. siblings.Where(s => !s.Open).SelectMany(s => s.Fields.Select(f => f.Key)).Where(k => !mine.Any(f => f.Key == k)).Distinct(StringComparer.Ordinal)];
        return keys.Count == 0 && fields.All(f => f.AsDeclared) ? null : new IrVariantKeys(keys, fields);
    }

    private static List<(string Key, IrField Field)> Keyed(IrObjectType type) => [.. IrKeyedRow.Fields(type).Select(f => (f.Name ?? IrKeyedRow.Key, f))];

    private static IEnumerable<IrType> Flat(IrType type) => type is IrUnion union ? union.Variants.SelectMany(Flat) : [type];
}
