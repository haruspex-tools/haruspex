using Haruspex.Ir;

namespace Haruspex.Emit.TypeScript;

/// <summary>
/// Whether JSON a generated function writes may be JSON SQL Server's <c>json</c> type refuses for more than a number: more than 128
/// levels of nesting (error 13645), a key of more than 7998 bytes (13646) or a scalar at the top (13609). Where it may, the text is
/// checked before it is sent.
/// </summary>
/// <remarks>
/// A type this wrongly says can't pass a limit goes unchecked without a word, while one it wrongly says may costs only a check that
/// finds nothing. So it answers no only for a kind of type named here, whose values the schemas build afresh from what the type
/// declares, and yes for any other, one the IR gains later included. Why:
/// docs/decisions/0210-json-a-function-writes-is-checked-for-the-json-type-s-limits.md.
/// </remarks>
internal static class JsonTypeLimits
{
    /// <summary>The most levels of nesting the <c>json</c> type takes.</summary>
    private const int MostLevels = 128;

    /// <summary>
    /// A key of no more UTF-16 units than this is within the 7998 bytes the <c>json</c> type takes: <c>JSON.stringify</c> writes a unit
    /// in at most 6 bytes, an escape such as <c>\u0001</c>.
    /// </summary>
    private const int MostUnitsOfAnyKey = 7998 / 6;

    /// <summary>Whether JSON written for <paramref name="content"/> may pass one of the limits.</summary>
    /// <param name="content">What a parameter's JSON holds, declared or inferred.</param>
    /// <param name="types">The document's named types.</param>
    public static bool MayPass(IrType content, IReadOnlyDictionary<string, IrObjectType> types) =>
        MayBeScalar(content) || !(Levels(content, types, new Dictionary<string, int?>(StringComparer.Ordinal)) <= MostLevels);

    /// <summary>Whether a value at the top may be a scalar. A type whose values may be anything has no <see cref="Levels"/>, so it needn't be named.</summary>
    private static bool MayBeScalar(IrType type) => type switch
    {
        IrScalar or IrJsonText => true,
        IrUnion union => union.Variants.Any(MayBeScalar),
        _ => false,
    };

    /// <summary>The most levels of nesting a value of <paramref name="type"/> has, or null where its nesting or its keys have no limit known here.</summary>
    /// <param name="type">The type.</param>
    /// <param name="types">The document's named types.</param>
    /// <param name="found">Each named type met and its levels: null while they are being found, so a type that reaches itself has none.</param>
    private static int? Levels(IrType type, IReadOnlyDictionary<string, IrObjectType> types, Dictionary<string, int?> found)
    {
        switch (type)
        {
            // JSON text inside the value is a string there, whatever it holds.
            case IrScalar or IrJsonText:
                return 0;
            case IrArray array:
                return 1 + Levels(array.Items, types, found);
            case IrTuple tuple:
                return 1 + Most(tuple.Items.Select(item => Levels(item.Type, types, found)));
            case IrUnion union:
                return Most(union.Variants.Select(variant => Levels(variant, types, found)));
            case IrRef reference:
                if (found.TryGetValue(reference.Name, out var levels))
                    return levels;
                found[reference.Name] = null;

                // An open object's schema keeps the keys it doesn't list, each with any value.
                return found[reference.Name] = types.TryGetValue(reference.Name, out var target) && !target.Open && target.Fields.All(field => field.Name is { Length: <= MostUnitsOfAnyKey })
                    ? 1 + Most(target.Fields.Select(field => Levels(field.Type, types, found)))
                    : null;

            // A map's keys are the caller's; any JSON, a value not known and one an application's own schema gives may be anything.
            default:
                return null;
        }
    }

    /// <summary>The greatest of <paramref name="levels"/>, 0 of none, or null where any is null.</summary>
    private static int? Most(IEnumerable<int?> levels) => levels.Aggregate((int?)0, (most, next) => most is { } m && next is { } n ? Math.Max(m, n) : null);
}
