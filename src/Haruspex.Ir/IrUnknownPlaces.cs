using Haruspex.Collections;

namespace Haruspex.Ir;

/// <summary>
/// What an unknown says of its place: whether the type there is unknown, or known with the claim that it may be null resting on
/// the unknown (docs/decisions/0223-an-unknown-is-counted-where-a-claim-in-the-output-rests-on-it.md). A reader that offers a
/// remedy needs to know which: an imported type for the one, <c>"nullable": false</c> for the other.
/// </summary>
public static class IrUnknownPlaces
{
    /// <summary>
    /// Whether the type at <paramref name="unknown"/>'s place is known: its path in its object's results reaches only types that
    /// aren't unknown. False for a place the path doesn't reach, a parameter's and a node's among them, where the reader keeps
    /// to what it says of an unknown type.
    /// </summary>
    public static bool TypeIsKnown(IrDocument document, IrUnknown unknown)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(unknown);
        return TypeIsKnown(document.Types, document.Objects.FirstOrDefault(o => o.Id == unknown.Object)?.Results, unknown);
    }

    /// <summary>
    /// As <see cref="TypeIsKnown(IrDocument, IrUnknown)"/>, from the object's <paramref name="results"/> and the named
    /// <paramref name="types"/>, for a reader still settling them.
    /// </summary>
    public static bool TypeIsKnown(IReadOnlyDictionary<string, IrObjectType> types, IReadOnlyList<IrResult>? results, IrUnknown unknown)
    {
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(unknown);
        if (results is null
            || !IrPath.TryParse(unknown.Path, out var segments, out _)
            || segments is not [IrPathKey { Key: "results" }, IrPathIndex { Index: var index }, ..]
            || index >= results.Count)
        {
            return false;
        }

        var reached = At(types, results[index].Type, [.. segments.Skip(2)]);
        return reached.Count > 0 && reached.All(t => t is not IrUnknownType);
    }

    /// <summary>Whether an unknown is of its object's results or of a place in them, and not of a parameter.</summary>
    public static bool InResults(IrUnknown unknown)
    {
        ArgumentNullException.ThrowIfNull(unknown);
        return InResults(unknown.Path);
    }

    /// <summary>Whether an unknown is in the type of a recursive function, which every object whose results reach it shares.</summary>
    public static bool IsShared(IrUnknown unknown)
    {
        ArgumentNullException.ThrowIfNull(unknown);
        return IsShared(unknown.Path);
    }

    /// <summary>
    /// Whether a path is an object's results or a place in them, as an unknown's or a claim's path writes it. A place in the type of a
    /// recursive function the results reach (<see cref="IrPathShared"/>) is one too.
    /// </summary>
    internal static bool InResults(string path) => path == "results" || path.StartsWith("results[", StringComparison.Ordinal) || IsShared(path);

    /// <summary>Whether a path is in the type of a recursive function, which begins with the function's name and not with the results.</summary>
    internal static bool IsShared(string path) => path.StartsWith('<');

    /// <summary>
    /// Whether what <paramref name="rest"/> reaches from <paramref name="type"/> rests on an unknown: a type there is unknown, or the reasons that it
    /// may be null name one (decision 0223). False where the path reaches nothing.
    /// </summary>
    internal static bool RestsOnUnknown(IReadOnlyDictionary<string, IrObjectType> types, IrType type, IReadOnlyList<IrPathSegment> rest) =>
        Places(types, type, [], rest).Any(p => p.Type is IrUnknownType || p.NullableBecause.Any(b => b.Rule == IrNullRule.Unknown));

    /// <summary>The types <paramref name="rest"/> reaches from <paramref name="type"/>: each variant of a union, which share a path.</summary>
    internal static List<IrType> At(IReadOnlyDictionary<string, IrObjectType> types, IrType type, IReadOnlyList<IrPathSegment> rest) =>
        [.. Places(types, type, [], rest).Select(p => p.Type)];

    /// <summary>As <see cref="At"/>, each type with why a value there may be null.</summary>
    private static IEnumerable<(IrType Type, EquatableArray<IrNullReason> NullableBecause)> Places(
        IReadOnlyDictionary<string, IrObjectType> types, IrType type, EquatableArray<IrNullReason> because, IReadOnlyList<IrPathSegment> rest)
    {
        if (type is IrUnion union)
            return union.Variants.SelectMany(v => Places(types, v, because, rest));
        if (rest.Count == 0)
            return [(type, because)];

        IrPathSegment[] next = [.. rest.Skip(1)];
        return Step(types, type, because, rest[0]).SelectMany(p => Places(types, p.Type, p.NullableBecause, next));
    }

    /// <summary>What one segment reaches from <paramref name="type"/>, which isn't a union, with why a value there may be null.</summary>
    internal static IEnumerable<(IrType Type, EquatableArray<IrNullReason> NullableBecause)> Step(
        IReadOnlyDictionary<string, IrObjectType> types, IrType type, EquatableArray<IrNullReason> because, IrPathSegment segment) => (segment, type) switch
        {
            (IrPathItems, IrArray array) => [(array.Items, array.ItemsNullableBecause)],
            (IrPathValues, IrRecord record) => [(record.Values, record.ValuesNullableBecause)],
            (IrPathJson, IrJsonText { Content: { } content }) => [(content, because)],
            (IrPathIndex { Index: var i }, IrTuple tuple) when i < tuple.Items.Count => [(tuple.Items[i].Type, tuple.Items[i].NullableBecause)],
            (IrPathKey { Key: var key }, IrRef reference) when types.TryGetValue(reference.Name, out var obj) =>
                obj.Fields.Where(f => f.Name == key).Select(f => (f.Type, f.NullableBecause)),
            (IrPathColumn { Position: var position }, IrRef reference) when types.TryGetValue(reference.Name, out var obj) && position <= obj.Fields.Count =>
                [(obj.Fields[position - 1].Type, obj.Fields[position - 1].NullableBecause)],
            _ => [],
        };
}
