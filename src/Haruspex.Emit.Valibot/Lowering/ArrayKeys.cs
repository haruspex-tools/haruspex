using System.Collections.Frozen;
using Haruspex.Emit.Valibot.Model;
using Haruspex.Ir;

namespace Haruspex.Emit.Valibot.Lowering;

/// <summary>
/// Whether Valibot's own check of an object would take an array for one: it takes any value whose keys fit, and an array has keys too.
/// Such an object is written against arrays (<see cref="ValibotExpression.ObjectSchema.RefusesArrays"/>). An array lacks every key but
/// those below, and a required key it lacks refuses it, so an object with one such key needs nothing more, as most have. Where that
/// can't be decided, the object is written against arrays
/// (docs/decisions/0215-a-valibot-object-refuses-an-array.md).
/// </summary>
internal static class ArrayKeys
{
    /// <summary>
    /// The keys every array has but its items': its length, and what it inherits, methods and all. A key of one of these names is there
    /// whatever its type, which a schema of any value takes (observed on Node 24: <c>ValibotObservationTests</c>).
    /// </summary>
    public static FrozenSet<string> Members { get; } = FrozenSet.ToFrozenSet(
    [
        "length", "at", "concat", "copyWithin", "entries", "every", "fill", "filter", "find", "findIndex", "findLast", "findLastIndex", "flat", "flatMap",
        "forEach", "includes", "indexOf", "join", "keys", "lastIndexOf", "map", "pop", "push", "reduce", "reduceRight", "reverse", "shift", "slice", "some",
        "sort", "splice", "toReversed", "toSorted", "toSpliced", "unshift", "values", "with",
        "constructor", "hasOwnProperty", "isPrototypeOf", "propertyIsEnumerable", "toLocaleString", "toString", "valueOf",
        "__defineGetter__", "__defineSetter__", "__lookupGetter__", "__lookupSetter__", "__proto__",
    ], StringComparer.Ordinal);

    /// <summary>Whether an array could have <paramref name="key"/>: a member's name, or an item's index, written as JavaScript writes one.</summary>
    public static bool Has(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return Members.Contains(key) || (key.Length > 0 && key.All(char.IsAsciiDigit) && (key.Length == 1 || key[0] != '0'));
    }

    /// <summary>Whether the object of <paramref name="type"/> would take an array.</summary>
    public static bool Fit(IrObjectType type) =>
        IrKeyedRow.Fields(type).All(f => TypeLowering.LeftOut(f) || f.Type is IrImport || Has(f.Name ?? IrKeyedRow.Key));

    /// <summary>Whether an object whose every key must be there would take an array, by its <paramref name="required"/> keys.</summary>
    public static bool Fit(IEnumerable<string> required) => required.All(Has);

    /// <summary>Whether an object of <paramref name="parameters"/>' properties would take an array.</summary>
    public static bool Fit(IEnumerable<(IrParameter Parameter, ValibotProperty Property)> parameters) =>
        parameters.All(p => MayBeLeftOut(p.Property.Value) || p.Parameter.Type is IrImport || p.Parameter.JsonContent is IrImport || Has(p.Property.Key));

    /// <summary>Whether a property of this schema may be left out: Valibot asks the schema itself, or the first of a pipe.</summary>
    private static bool MayBeLeftOut(ValibotExpression value) => value switch
    {
        ValibotExpression.Noted noted => MayBeLeftOut(noted.Expression),
        ValibotExpression.Pipe pipe => MayBeLeftOut(pipe.Schema),
        ValibotExpression.JsonSent sent => MayBeLeftOut(sent.Content),
        ValibotExpression.Call call => call.Function == "optional",
        _ => false,
    };
}
