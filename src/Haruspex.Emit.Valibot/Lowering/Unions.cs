using Haruspex.Emit.Valibot.Model;
using static Haruspex.Emit.Valibot.Model.ValibotExpression;

namespace Haruspex.Emit.Valibot.Lowering;

/// <summary>
/// A union without the variants it doesn't need: a variant that another variant already accepts every value of adds
/// nothing, so it is left out, and a union left with one variant is that variant. <c>v.union([v.pipe(v.string(),
/// v.maxLength(60)), v.pipe(v.string(), v.maxLength(13))])</c> is the first alone, and a union of two equal numbers is one.
/// </summary>
/// <remarks>
/// Leaving a variant out changes neither what the schema accepts nor the inferred type (<c>string | "SPARE"</c> is
/// <c>string</c>), so it claims exactly what it did. The test of "accepts every value of" is deliberately narrow: equal
/// variants, a bare finite number over any number with value checks, whole numbers between two bounds over any
/// whole numbers between them, and a string with at most a maximum length over a
/// string or a picklist whose every value fits. Anything it doesn't recognise is kept, which is longer but never wrong. Objects
/// are never compared: a <c>v.object</c> strips keys it doesn't know, so which variant takes a value matters to what comes
/// out (see <see cref="TypeLowering"/>'s union).
/// </remarks>
internal static class Unions
{
    /// <summary>The actions that only narrow what a schema accepts, never change the value or its type.</summary>
    private static readonly HashSet<string> ValueChecks = new(StringComparer.Ordinal)
    {
        "minValue", "maxValue", "gtValue", "ltValue", "integer", "safeInteger", "finite", "minLength", "maxLength", "length", "regex",
    };

    /// <summary>The union of <paramref name="variants"/>, tried in order, without those another variant covers.</summary>
    public static ValibotExpression Of(IEnumerable<ValibotExpression> variants)
    {
        var all = variants.ToList();
        var kept = all.Where((variant, i) => !Enumerable.Range(0, all.Count).Any(j => j != i && Covers(all[j], variant) && (!Covers(variant, all[j]) || j < i))).ToList();
        return kept.Count == 1 ? kept[0] : new Union([.. kept]);
    }

    /// <summary>Whether every value <paramref name="narrower"/> accepts, <paramref name="wider"/> accepts too.</summary>
    public static bool Covers(ValibotExpression wider, ValibotExpression narrower)
    {
        if (wider == narrower)
            return true;
        var (wideRoot, wideChecks) = Chain(Bare(wider));
        var (narrowRoot, narrowChecks) = Chain(Bare(narrower));
        if (wideRoot is null || narrowRoot is null || !narrowChecks.All(c => ValueChecks.Contains(c.Function)))
            return false;

        // Any finite number: a number of a picklist is finite, as every number a check above narrows to is.
        if (wideRoot is { Function: "number" } && wideChecks is [{ Function: "finite" }])
        {
            return (narrowRoot.Function is "number" && narrowChecks.Any(c => c.Function is "finite" or "integer" or "safeInteger"))
                || (narrowRoot is { Function: "picklist", Arguments: [ArrayLiteral numbers] } && numbers.Items.All(i => i is Number));
        }

        if (wideRoot is { Function: "number" })
            return CoversWhole(wideChecks, narrowRoot, narrowChecks);

        if (wideRoot is { Function: "string" } && wideChecks.All(c => c.Function == "maxLength"))
        {
            var limit = wideChecks.Select(Length).DefaultIfEmpty(int.MaxValue).Min();
            return narrowRoot switch
            {
                // Valibot counts a string's length in UTF-16 code units (observed: ValibotObservationTests), as .NET's Length does.
                { Function: "picklist", Arguments: [ArrayLiteral items] } => items.Items.All(i => i is Text text && text.Value.Length <= limit),
                { Function: "string" } => narrowChecks.Any(c => c.Function is "maxLength" or "length" && Length(c) <= limit) || limit == int.MaxValue,
                _ => false,
            };
        }

        return false;
    }

    /// <summary>
    /// Whether whole numbers between two bounds, a bigint read from JSON, take every value of a narrower number: one whose values are
    /// listed, each whole and between them, or one held whole between bounds no wider.
    /// </summary>
    private static bool CoversWhole(List<Call> wide, Call root, List<Call> narrow)
    {
        if (Range(V("number"), wide) is not { Whole: true } held || !wide.All(c => c.Function is "finite" or "minValue" or "maxValue" or "integer"))
            return false;
        if (Listed(root) is { } listed)
            return listed.All(n => double.IsInteger(n) && n >= held.Least && n <= held.Greatest);
        return Range(root, narrow) is { Whole: true } own && own.Least >= held.Least && own.Greatest <= held.Greatest;
    }

    /// <summary>What a number's checks hold it to: its bounds, exclusive ones read as inclusive, and whether it is whole; null for no number.</summary>
    private static (double Least, double Greatest, bool Whole)? Range(Call root, List<Call> checks)
    {
        const double Safe = 9007199254740991;
        if (root.Function != "number")
            return null;
        (double Least, double Greatest, bool Whole) range = (double.NegativeInfinity, double.PositiveInfinity, false);

        foreach (var check in checks)
        {
            range = check switch
            {
                { Function: "minValue" or "gtValue", Arguments: [Number least, ..] } => range with { Least = Math.Max(range.Least, Value(least)) },
                { Function: "maxValue" or "ltValue", Arguments: [Number greatest, ..] } => range with { Greatest = Math.Min(range.Greatest, Value(greatest)) },
                { Function: "integer" } => range with { Whole = true },
                { Function: "safeInteger" } => (Math.Max(range.Least, -Safe), Math.Min(range.Greatest, Safe), true),
                _ => range,
            };
        }

        return range;
    }

    /// <summary>The numbers a schema lists; null when it isn't a list of numbers.</summary>
    private static List<double>? Listed(Call root) =>
        root is { Function: "picklist", Arguments: [ArrayLiteral list] } && list.Items.All(i => i is Number) ? [.. list.Items.Cast<Number>().Select(Value)] : null;

    private static double Value(Number number) => double.Parse(number.Value, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The expression without its notes, which don't change what it accepts.</summary>
    private static ValibotExpression Bare(ValibotExpression expression) => expression is Noted noted ? Bare(noted.Expression) : expression;

    /// <summary>A schema and the actions piped after it; no schema for anything but a call, or a pipe from one.</summary>
    private static (Call? Root, List<Call> Checks) Chain(ValibotExpression expression) => expression switch
    {
        Pipe { Schema: Call root } pipe when pipe.Steps.All(s => s is Call) => (root, [.. pipe.Steps.Cast<Call>()]),
        Pipe => (null, []),
        Call call => (call, []),
        _ => (null, []),
    };

    private static int Length(Call check) =>
        check.Arguments is [Number number, ..] && int.TryParse(number.Value, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : int.MaxValue;
}
