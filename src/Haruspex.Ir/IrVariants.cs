using Haruspex.Collections;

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
/// object refuses no key, since it may hold any, and none of its keys is refused on its account, but its fields are still followed.
/// </para>
/// <para>
/// A sibling that may hold any key has none to list: a record, whose keys are data, an open object, any JSON, an unknown, or a type of the
/// application's own. Beside one, a closed object refuses every key it doesn't list (<see cref="IrVariantKeys.Closed"/>): stripped, the
/// map <c>{"101":2,"102":1}</c> would come out of an object whose one key may be absent as <c>{}</c>. A value with a key nobody knows
/// is then the sibling's, or refused, which is seen where lost data isn't
/// (docs/decisions/0239-an-object-beside-one-of-any-keys-is-closed-there.md).
/// </para>
/// <para>
/// What a sibling may hold at a place is asked of every kind that has one there: an array's items stand beside a tuple's, an object's
/// field beside a record's values, and anything beside what any JSON holds.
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
/// <param name="checks">
/// Whether the target checks values. One that only describes them can't close an object, and to it JSON text is a string whatever it holds,
/// so nothing in the text tells two variants apart.
/// </param>
public sealed class IrVariants(IReadOnlyDictionary<string, IrObjectType> types, IrTypeGraph graph, bool checks = true)
{
    /// <summary>What <paramref name="type"/> refuses wherever a union is inside it, or null where it refuses nothing. References aren't followed but inside a union.</summary>
    public IrVariantKeys? Of(IrType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return Of(type, [], new Around([], InText: false)).Refusal;
    }

    /// <summary>
    /// What <paramref name="mine"/> refuses beside <paramref name="others"/>, the types a value at its place may have instead, and
    /// whether that is more than it refuses beside none.
    /// </summary>
    /// <param name="mine">The type.</param>
    /// <param name="others">Its siblings.</param>
    /// <param name="around">What it is inside.</param>
    private (IrVariantKeys? Refusal, bool More) Of(IrType mine, List<IrType> others, Around around)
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
                var alone = Union(union, [], around);
                if (others.Count == 0)
                    return (alone, false);
                var beside = Union(union, others, around);
                return IrVariantKeys.Same(alone, beside) ? (alone, false) : (beside, true);
            }

            case IrRef reference when types.TryGetValue(reference.Name, out var target):
            {
                var refused = Object(reference.Name, target, others, around);
                return (refused, refused is not null);
            }

            case IrArray array:
                return Inside(array.Items, [.. others.SelectMany(Items)], around);

            case IrTuple tuple:
            {
                var items = tuple.Items.Select((item, i) => Of(item.Type, [.. others.SelectMany(o => Items(o, i, tuple.Items.Count))], around)).ToList();
                return (Node([.. items.Select(i => i.Refusal)]), items.Any(i => i.More));
            }

            case IrRecord record:
                return Inside(record.Values, [.. others.SelectMany(Values)], around);

            case IrJsonText { Content: { } content }:
                return Inside(content, checks ? [.. others.OfType<IrJsonText>().Select(t => t.Content).OfType<IrType>()] : [], around with { InText = true });

            default:
                return (null, false);
        }
    }

    private (IrVariantKeys? Refusal, bool More) Inside(IrType mine, List<IrType> others, Around around)
    {
        var (refusal, more) = Of(mine, others, around);
        return (Node([refusal]), more);
    }

    private IrVariantKeys? Union(IrUnion union, List<IrType> outer, Around around) =>
        Node([.. union.Variants.Select((variant, i) => Of(variant, [.. union.Variants.Where((_, j) => j != i), .. outer], around).Refusal)]);

    private static IrVariantKeys? Node(IReadOnlyList<IrVariantKeys?> children) => children.All(c => c is null) ? null : new IrVariantKeys(children);

    private IrVariantKeys? Object(string name, IrObjectType target, List<IrType> others, Around around)
    {
        others = [.. others.Where(o => o is not IrRef same || same.Name != name)];

        // Rows as the mssql driver keys them: columns without a name under one key, "" (IrKeyedRow, decision 0159).
        var mine = Keyed(target);
        var cut = around.Objects.Any(other => graph.OnOneCycle(other, name));
        var within = cut ? around : around with { Objects = [.. around.Objects, name] };
        var fields = mine.Select(f =>
        {
            List<IrType> theirs = cut ? [] : [.. others.SelectMany(o => At(o, f.Key))];
            if (theirs.Count > 0 && Of(f.Field.Type, theirs, within) is (var refusal, true))
                return new IrVariantField(f.Key, f.Field, asDeclared: false, () => refusal);
            return new IrVariantField(f.Key, f.Field, asDeclared: true, () => Of(f.Field.Type, [], within).Refusal);
        }).ToList();

        List<string> keys = target.Open
            ? []
            : [.. others.Select(Known).OfType<IrObjectType>().Where(o => !o.Open).SelectMany(Keyed).Select(f => f.Key).Where(k => !mine.Any(f => f.Key == k)).Distinct(StringComparer.Ordinal)];

        // JSON text is checked and stays the text it is, so an object in it that strips a key loses nothing.
        var closed = checks && !around.InText && !target.Open && others.Any(HoldsAnyKey);
        return !closed && keys.Count == 0 && fields.All(f => f.AsDeclared) ? null : new IrVariantKeys(closed, keys, fields);
    }

    /// <summary>The object type <paramref name="type"/> names, or null.</summary>
    private IrObjectType? Known(IrType type) => type is IrRef reference ? types.GetValueOrDefault(reference.Name) : null;

    /// <summary>Whether a value of <paramref name="type"/> may be an object with keys the type doesn't list.</summary>
    private bool HoldsAnyKey(IrType type) => IsAny(type) || type is IrRecord || Known(type) is { Open: true };

    /// <summary>Whether a value of <paramref name="type"/> may be any JSON as far as the document says, so that anything may be inside it.</summary>
    private static bool IsAny(IrType type) => type is IrAnyJson or IrUnknownType or IrImport;

    private static readonly IrAnyJson Any = new();

    /// <summary>What a value of <paramref name="type"/> may hold at <paramref name="key"/>, when it is an object: nothing where it can't have the key.</summary>
    private IEnumerable<IrType> At(IrType type, string key) => type switch
    {
        IrRecord record => [record.Values],
        _ when IsAny(type) => [Any],
        _ when Known(type) is { } target => Keyed(target).Where(f => f.Key == key).Take(1).Select(f => f.Field.Type).DefaultIfEmpty(target.Open ? Any : null).OfType<IrType>(),
        _ => [],
    };

    /// <summary>What a value of <paramref name="type"/> may hold at any key, when it is an object.</summary>
    private IEnumerable<IrType> Values(IrType type) => type switch
    {
        IrRecord record => [record.Values],
        _ when IsAny(type) => [Any],
        _ when Known(type) is { } target => [.. Keyed(target).Select(f => f.Field.Type), .. target.Open ? [Any] : Array.Empty<IrType>()],
        _ => [],
    };

    /// <summary>What a value of <paramref name="type"/> may hold at any position, when it is an array.</summary>
    private static IEnumerable<IrType> Items(IrType type) => type switch
    {
        IrArray array => [array.Items],
        IrTuple tuple => tuple.Items.Select(i => i.Type),
        _ when IsAny(type) => [Any],
        _ => [],
    };

    /// <summary>What a value of <paramref name="type"/> may hold at <paramref name="position"/>, when it is an array of <paramref name="count"/> items.</summary>
    private static IEnumerable<IrType> Items(IrType type, int position, int count) =>
        type is not IrTuple tuple ? Items(type) : tuple.Items.Count == count ? [tuple.Items[position].Type] : [];

    private static List<(string Key, IrField Field)> Keyed(IrObjectType type) => [.. IrKeyedRow.Fields(type).Select(f => (f.Name ?? IrKeyedRow.Key, f))];

    private static IEnumerable<IrType> Flat(IrType type) => type is IrUnion union ? union.Variants.SelectMany(Flat) : [type];

    /// <summary>What a type being told apart is inside.</summary>
    /// <param name="Objects">The object types being told apart around it.</param>
    /// <param name="InText">Whether it is the content of JSON text.</param>
    private sealed record Around(EquatableArray<string> Objects, bool InText);
}
