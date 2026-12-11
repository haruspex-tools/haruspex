using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;

namespace Haruspex.TestSupport;

/// <summary>
/// What SQL Server's <c>json</c> type keeps of each number in a JSON text, as observed on SQL Server 2025 RTM-CU10 at compatibility
/// levels 160 and 170, whatever the session's options (<c>JsonTypeNumberObservationTests</c>): the oracle the generated check is
/// tested against. A number written without an exponent, of at most 38 digits, is kept as written. One written with an exponent is
/// read as the nearest double, and that double's exact value is kept rounded half away from zero to 10 decimal places, as a
/// <c>decimal(38,10)</c>; where that is 10^28 or more in size, the text is refused (error 1007).
/// Why: docs/decisions/0195-a-json-parameter-s-numbers-are-checked-as-the-json-type-keeps-them.md.
/// </summary>
internal static partial class JsonTypeNumbers
{
    /// <summary>The most a <c>decimal(38,10)</c> holds, in units of 10^-10: below 10^38 of them.</summary>
    private static readonly BigInteger Limit = BigInteger.Pow(10, 38);

    /// <summary>A string, which is skipped, or a number, with its exponent when it has one.</summary>
    [GeneratedRegex("""
        "(?:[^"\\]|\\.)*"|-?\d+(?:\.\d+)?(?:[eE](?<exponent>[+-]?\d+))?
        """)]
    private static partial Regex Token();

    /// <summary>
    /// What the type keeps of a number token: the text it keeps, or null when it refuses it (error 1007). A token of more than 38 digits
    /// without an exponent, which <c>JSON.stringify</c> never writes, is not modelled here.
    /// </summary>
    public static string? Kept(string token)
    {
        if (!token.Contains('e', StringComparison.OrdinalIgnoreCase))
        {
            if (token.Count(char.IsAsciiDigit) - (token.TrimStart('-').StartsWith("0.", StringComparison.Ordinal) ? 1 : 0) > 38)
                throw new NotSupportedException($"{token} has more than 38 digits, which this model doesn't cover.");
            return token == "-0" ? "0" : token;
        }

        var value = double.Parse(token, NumberStyles.Float, CultureInfo.InvariantCulture);
        var units = Rounded(value);
        if (BigInteger.Abs(units) >= Limit)
            return null;
        var digits = BigInteger.Abs(units).ToString(CultureInfo.InvariantCulture).PadLeft(11, '0');
        return (units.Sign < 0 ? "-" : "") + digits[..^10] + "." + digits[^10..];
    }

    /// <summary>
    /// Whether the type keeps the value of every number in <paramref name="text"/>: each is kept, either as written or as a text that
    /// reads back as the same double.
    /// </summary>
    public static bool KeepsEvery(string text) =>
        Token().Matches(text).Where(m => m.Groups["exponent"].Success).All(m => Kept(m.Value) is { } kept
            && double.Parse(kept, NumberStyles.Float, CultureInfo.InvariantCulture) == double.Parse(m.Value, NumberStyles.Float, CultureInfo.InvariantCulture));

    /// <summary>A double's exact value in units of 10^-10, rounded half away from zero.</summary>
    private static BigInteger Rounded(double value)
    {
        var bits = BitConverter.DoubleToInt64Bits(value);
        var exponent = (int)((bits >> 52) & 0x7FF);
        var mantissa = bits & ((1L << 52) - 1);
        if (exponent == 0)
            exponent = 1;
        else
            mantissa |= 1L << 52;
        var power = exponent - 1075;
        var scaled = new BigInteger(mantissa) * BigInteger.Pow(10, 10);
        BigInteger units;
        if (power >= 0)
        {
            units = scaled << power;
        }
        else
        {
            var divisor = BigInteger.One << -power;
            units = BigInteger.DivRem(scaled, divisor, out var remainder);
            if (remainder * 2 >= divisor)
                units += 1;
        }

        return value < 0 || (value == 0 && double.IsNegative(value)) ? -units : units;
    }
}
