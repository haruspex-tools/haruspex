using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;

namespace Haruspex.TestSupport;

/// <summary>
/// What SQL Server's <c>json</c> type keeps of each number in a JSON text, as observed on SQL Server 2025 RTM-CU10 at compatibility
/// levels 160 and 170, whatever the session's options (<c>JsonTypeNumberObservationTests</c>): the oracle the generated check is
/// tested against.
/// <list type="bullet">
/// <item>One of more than 128 characters is refused (error 13648).</item>
/// <item>One written without an exponent, of at most 38 digits, is kept as written. The 0 alone before a point isn't counted.</item>
/// <item>One written without an exponent in more digits is rounded as written, half away from zero, to 10 decimal places, as a
/// <c>decimal(38,10)</c>; where that takes 10^28 or more, it is read as one written with an exponent is.</item>
/// <item>One written with an exponent is read as the nearest double, and that double's exact value is kept rounded half away from
/// zero to 10 decimal places; where that is 10^28 or more in size, the text is refused (error 1007).</item>
/// <item>One exactly halfway between two doubles is read as the one nearer zero, where IEEE 754's default, which JavaScript and .NET
/// follow, is the even one. In 20 digits or more, zeros at either end not counted, one at halfway or above it by less than a thousandth of the gap is read as either.</item>
/// </list>
/// Why: docs/decisions/0214-a-json-number-is-judged-by-what-the-type-keeps-of-it.md.
/// </summary>
internal static partial class JsonTypeNumbers
{
    /// <summary>The most a <c>decimal(38,10)</c> holds, in units of 10^-10: below 10^38 of them.</summary>
    private static readonly BigInteger Limit = BigInteger.Pow(10, 38);

    /// <summary>A string, which is skipped, or a number, in its parts.</summary>
    [GeneratedRegex("""
        "(?:[^"\\]|\\.)*"|(?<number>-?(?<whole>\d+)(?:\.(?<fraction>\d+))?(?:[eE](?<exponent>[+-]?\d+))?)
        """)]
    private static partial Regex Token();

    /// <summary>
    /// What the type keeps of a number token: the text it keeps, or null when it refuses it. Two where it was observed to read such a
    /// token as either of two doubles.
    /// </summary>
    public static IReadOnlyList<string?> MayKeep(string token)
    {
        if (token.Length > 128)
            return [null];
        var parts = Token().Match(token);
        var (whole, fraction, negative) = (parts.Groups["whole"].Value, parts.Groups["fraction"].Value, token.StartsWith('-'));
        var digits = BigInteger.Parse(whole + fraction, NumberStyles.None, CultureInfo.InvariantCulture);
        if (!parts.Groups["exponent"].Success)
        {
            if (whole.Length + fraction.Length - (whole == "0" ? 1 : 0) <= 38)
                return [digits.IsZero ? token.TrimStart('-') : token];
            var units = Rounded(digits * BigInteger.Pow(10, 10), BigInteger.Pow(10, fraction.Length));
            if (units < Limit)
                return [Text(units, negative)];
        }

        return [.. Read(token, digits, fraction.Length, parts.Groups["exponent"].Value).Select(d => Text(d, negative)).Distinct()];
    }

    /// <summary>
    /// Whether the type keeps <paramref name="token"/>'s value: what it keeps reads back as the same double, and only zero is kept as
    /// zero. Null where it was observed to do either.
    /// </summary>
    public static bool? Keeps(string token)
    {
        var sent = Parse(token);
        var zero = !Token().Match(token).Groups["number"].Value.Split('e', 'E')[0].Any(c => c is >= '1' and <= '9');
        var verdicts = MayKeep(token).Select(kept => kept is not null && Parse(kept) == sent && (sent != 0 || zero)).Distinct().ToList();
        return verdicts is [var verdict] ? verdict : null;
    }

    /// <summary>
    /// Whether the type keeps the value of every number in <paramref name="text"/>. Only for text whose numbers it was observed to keep or
    /// not, as every one <c>JSON.stringify</c> writes of a JavaScript number is.
    /// </summary>
    public static bool KeepsEvery(string text) =>
        Token().Matches(text).Where(m => m.Groups["number"].Success).All(m => Keeps(m.Value) ?? throw new NotSupportedException($"What the type keeps of {m.Value} isn't known."));

    private static double Parse(string token) => double.Parse(token, NumberStyles.Float, CultureInfo.InvariantCulture);

    /// <summary>
    /// The doubles the server may read the token as, of no sign: one, but for a token of 20 digits or more, zeros at either end not counted, at halfway or very little above it. The
    /// token's value is <paramref name="digits"/> × 10^(exponent - <paramref name="places"/>).
    /// </summary>
    private static IReadOnlyList<double> Read(string token, BigInteger digits, int places, string exponent)
    {
        var nearest = Math.Abs(Parse(token));
        if (nearest is 0 or > 1e30)
            return [nearest];

        // The token's value and the doubles either side of it, as fractions of one denominator.
        var power = (exponent.Length == 0 ? 0 : int.Parse(exponent, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture)) - places;
        var (number, over) = power >= 0 ? (digits * BigInteger.Pow(10, power), BigInteger.One) : (digits, BigInteger.Pow(10, -power));
        var (lower, upper) = (nearest, Math.BitIncrement(nearest));
        if (Fraction(nearest) is var (n, d) && n * over > number * d)
            (lower, upper) = (Math.BitDecrement(nearest), nearest);
        var ((low, lowOver), (high, highOver)) = (Fraction(lower), Fraction(upper));
        var shared = BigInteger.Max(lowOver, highOver);
        (low, high) = (low * (shared / lowOver) * over, high * (shared / highOver) * over);
        var above = (2 * number * shared) - low - high; // Twice how far the value is above halfway.
        if (digits.ToString(CultureInfo.InvariantCulture).TrimEnd('0').Length > 19 && above.Sign >= 0 && above * 1000 < 2 * (high - low))
            return [lower, upper];
        return [above.Sign > 0 ? upper : lower];
    }

    /// <summary>A double of no sign, exactly, as a fraction whose denominator is a power of two.</summary>
    private static (BigInteger Number, BigInteger Over) Fraction(double value)
    {
        var bits = BitConverter.DoubleToInt64Bits(value);
        var exponent = (int)((bits >> 52) & 0x7FF);
        var mantissa = bits & ((1L << 52) - 1);
        if (exponent == 0)
            exponent = 1;
        else
            mantissa |= 1L << 52;
        var power = exponent - 1075;
        return power >= 0 ? (new BigInteger(mantissa) << power, BigInteger.One) : (mantissa, BigInteger.One << -power);
    }

    /// <summary>What is kept of a double, or null where it is 10^28 or more.</summary>
    private static string? Text(double value, bool negative)
    {
        if (value > 1e30)
            return null;
        var (number, over) = Fraction(value);
        var units = Rounded(number * BigInteger.Pow(10, 10), over);
        return units >= Limit ? null : Text(units, negative);
    }

    private static string Text(BigInteger units, bool negative)
    {
        var digits = units.ToString(CultureInfo.InvariantCulture).PadLeft(11, '0');
        return (negative && !units.IsZero ? "-" : "") + digits[..^10] + "." + digits[^10..];
    }

    /// <summary>A fraction of no sign as the nearest whole number, half rounded up.</summary>
    private static BigInteger Rounded(BigInteger number, BigInteger over) => ((2 * number) + over) / (2 * over);
}
