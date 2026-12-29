using Haruspex.Emit.Zod.Model;
using static Haruspex.Emit.Zod.Model.ZodExpression;

namespace Haruspex.Emit.Zod.Lowering;

/// <summary>
/// A union without the variants it doesn't need: a variant that another variant already accepts every value of adds
/// nothing, so it is left out, and a union left with one variant is that variant. <c>z.union([z.string().max(60),
/// z.string().max(13)])</c> is <c>z.string().max(60)</c>, and <c>z.union([z.number(), z.number()])</c> is <c>z.number()</c>.
/// </summary>
/// <remarks>
/// Leaving a variant out changes neither what the schema accepts nor the inferred type (<c>string | "SPARE"</c> is
/// <c>string</c>), so it claims exactly what it did. The test of "accepts every value of" is deliberately narrow: equal
/// variants, a bare <c>z.number()</c> over any number with value checks, whole numbers between two bounds over
/// any whole numbers between them, and a string with at most a maximum length over a
/// string or an enum whose every value fits. Anything it doesn't recognise is kept, which is longer but never wrong. Objects
/// are never compared: a <c>z.object</c> strips keys it doesn't know, so which variant takes a value matters to what comes
/// out (see <see cref="TypeLowering"/>'s union).
/// </remarks>
internal static class Unions
{
    private static readonly HashSet<string> ValueChecks = new(StringComparer.Ordinal) { "min", "max", "gt", "lt", "multipleOf", "length", "regex" };

    /// <summary>The union of <paramref name="variants"/>, tried in order, without those another variant covers.</summary>
    public static ZodExpression Of(IEnumerable<ZodExpression> variants)
    {
        var all = variants.ToList();
        var kept = all.Where((variant, i) => !Enumerable.Range(0, all.Count).Any(j => j != i && Covers(all[j], variant) && (!Covers(variant, all[j]) || j < i))).ToList();
        return kept.Count == 1 ? kept[0] : new Union([.. kept]);
    }

    /// <summary>Whether every value <paramref name="narrower"/> accepts, <paramref name="wider"/> accepts too.</summary>
    public static bool Covers(ZodExpression wider, ZodExpression narrower)
    {
        if (wider == narrower)
            return true;
        var (wideRoot, wideChecks) = Chain(Bare(wider));
        var (narrowRoot, narrowChecks) = Chain(Bare(narrower));
        if (wideRoot is null || narrowRoot is null || !narrowChecks.All(ChecksTheValue))
            return false;

        // Any number Zod accepts: every builder below accepts only finite numbers, as z.number() does.
        if (wideRoot is { Method: "number" } && wideChecks.Count == 0)
            return narrowRoot is { Method: "number" or "int" or "int32" } or { Method: "literal", Arguments: [not ZodExpression.Boolean, ..] };

        if (wideRoot is { Method: "number" })
            return CoversWhole(wideChecks, narrowRoot, narrowChecks);

        // A string sent, whose length is checked in UTF-16 code units, which a code point takes one or two of: so a maximum of code
        // units is one of code points, and never the other way.
        if (wideRoot is { Method: "string" } && wideChecks.Count > 0 && wideChecks.All(c => Units(c) is not null) && wideChecks.Min(Units) is { } limit)
        {
            return narrowRoot switch
            {
                { Method: "enum", Arguments: [ArrayLiteral items] } => items.Items.All(i => i is Text text && text.Value.Length <= limit),
                { Method: "string" } => narrowChecks.Any(c => Units(c) <= limit),
                _ => false,
            };
        }

        if (wideRoot is { Method: "string" } && wideChecks.All(c => c.Method == "max"))
        {
            var most = wideChecks.Select(Length).DefaultIfEmpty(int.MaxValue).Min();
            return narrowRoot switch
            {
                // Zod counts a string's length in code points (observed: ZodObservationTests), as .NET's runes do, a lone surrogate
                // being one.
                { Method: "enum", Arguments: [ArrayLiteral items] } => items.Items.All(i => i is Text text && text.Value.EnumerateRunes().Count() <= most),
                { Method: "string" } => narrowChecks.Any(c => (c.Method is "max" or "length" && Length(c) <= most) || Units(c) <= most) || most == int.MaxValue,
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
        if (Range(new Call(root.Target, "number", []), wide) is not { Whole: true } held || !wide.All(c => c is { Method: "min" or "max" } or { Method: "refine", Arguments: [WholeNumber, ..] }))
            return false;
        if (Listed(root) is { } listed)
            return listed.All(n => double.IsInteger(n) && n >= held.Least && n <= held.Greatest);
        return Range(root, narrow) is { Whole: true } own && own.Least >= held.Least && own.Greatest <= held.Greatest;
    }

    /// <summary>What a number's checks hold it to: its bounds, exclusive ones read as inclusive, and whether it is whole; null for no number.</summary>
    private static (double Least, double Greatest, bool Whole)? Range(Call root, List<Call> checks)
    {
        const double Safe = 9007199254740991;
        (double Least, double Greatest, bool Whole) range;
        switch (root.Method)
        {
            case "number":
                range = (double.NegativeInfinity, double.PositiveInfinity, false);
                break;
            case "int":
                range = (-Safe, Safe, true);
                break;
            case "int32":
                range = (int.MinValue, int.MaxValue, true);
                break;
            default:
                return null;
        }

        foreach (var check in checks)
        {
            range = check switch
            {
                { Method: "min" or "gt", Arguments: [Number least, ..] } => range with { Least = Math.Max(range.Least, Value(least)) },
                { Method: "max" or "lt", Arguments: [Number greatest, ..] } => range with { Greatest = Math.Min(range.Greatest, Value(greatest)) },
                { Method: "refine", Arguments: [WholeNumber, ..] } => range with { Whole = true },
                _ => range,
            };
        }

        return range;
    }

    /// <summary>The numbers a schema lists; null when it isn't a list of numbers.</summary>
    private static List<double>? Listed(Call root) =>
        root is { Method: "literal", Arguments: [ArrayLiteral list] } && list.Items.All(i => i is Number) ? [.. list.Items.Cast<Number>().Select(Value)] : null;

    private static double Value(Number number) => double.Parse(number.Value, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// Whether a method only narrows the values its builder takes: a named check of the value, or a <c>.refine</c> that
    /// stands for such a check: the exact one of a number's step (<c>.multipleOf</c>), a whole number's, and that of a string's code units
    /// (<c>.max</c>). Any other refine keeps its variant.
    /// </summary>
    private static bool ChecksTheValue(Call check) =>
        ValueChecks.Contains(check.Method) || check is { Method: "refine", Arguments: [MultipleOfStep or WholeNumber or UnitsAtMost, ..] };

    /// <summary>The most UTF-16 code units a check allows, or null for any other check.</summary>
    private static int? Units(Call check) => check is { Method: "refine", Arguments: [UnitsAtMost most, ..] } ? most.Units : null;

    /// <summary>The expression without its notes, which don't change what it accepts.</summary>
    private static ZodExpression Bare(ZodExpression expression) => expression is Noted noted ? Bare(noted.Expression) : expression;

    /// <summary>A chain on <c>z</c>: the builder called on it, and the checks after it; no builder for anything else.</summary>
    private static (Call? Root, List<Call> Checks) Chain(ZodExpression expression)
    {
        var checks = new List<Call>();
        while (expression is Call { Target: not Name } call)
        {
            checks.Insert(0, call);
            expression = call.Target;
        }

        return expression is Call { Target: Name { Path: ZodModule.ZodName } } root ? (root, checks) : (null, checks);
    }

    private static int Length(Call check) =>
        check.Arguments is [Number number] && int.TryParse(number.Value, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : int.MaxValue;
}
