using System.Globalization;
using System.Numerics;

namespace Haruspex.Emit.TypeScript;

/// <summary>
/// What a number becomes in JavaScript, which reads every number, in JSON or in source, as the nearest double. The lowering
/// asks it whether a bound keeps its digits, to say so in a note; the printer, to write the number as JavaScript reads it
/// (<c>JavaScriptNumbers</c>).
/// </summary>
internal static class Doubles
{
    /// <summary>
    /// Whether the double nearest <paramref name="value"/>, written in its shortest form, is <paramref name="value"/> again:
    /// what ESLint's <c>no-loss-of-precision</c> asks of a literal. Any decimal of up to 15 significant digits does.
    /// </summary>
    public static bool KeepsItsDigits(string value) => Rational(Shortest(value)) == Rational(value);

    /// <summary>The shortest digits that read back as the double nearest <paramref name="value"/> (.NET's <c>R</c> format).</summary>
    public static string Shortest(string value) =>
        double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture);

    /// <summary>A decimal number as an exact fraction, unscaled digits and a power of ten, with trailing zeros removed.</summary>
    public static (BigInteger Digits, int Exponent) Rational(string text)
    {
        var e = text.IndexOfAny(['e', 'E']);
        var exponent = e < 0 ? 0 : int.Parse(text[(e + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        var mantissa = e < 0 ? text : text[..e];
        var point = mantissa.IndexOf('.', StringComparison.Ordinal);
        if (point >= 0)
        {
            exponent -= mantissa.Length - point - 1;
            mantissa = mantissa.Remove(point, 1);
        }

        var digits = BigInteger.Parse(mantissa, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        while (!digits.IsZero && digits % 10 == 0)
        {
            digits /= 10;
            exponent++;
        }

        return digits.IsZero ? (BigInteger.Zero, 0) : (digits, exponent);
    }

    /// <summary>
    /// A double's shortest round-trip digits (from .NET's <c>R</c> format) as JavaScript's <c>Number.prototype.toString</c>
    /// writes them: plain digits for a magnitude of at least 10^-6 and below 10^21, and an exponent beyond it (ECMAScript,
    /// Number::toString).
    /// </summary>
    public static string JavaScript(string shortest)
    {
        var (digits, exponent) = Rational(shortest);
        var negative = digits.Sign < 0;
        var s = BigInteger.Abs(digits).ToString(CultureInfo.InvariantCulture);
        var k = s.Length;
        var n = exponent + k;
        var text = n switch
        {
            _ when k <= n && n <= 21 => s + new string('0', n - k),
            > 0 and <= 21 => s[..n] + "." + s[n..],
            > -6 and <= 0 => "0." + new string('0', -n) + s,
            _ => (k == 1 ? s : s[..1] + "." + s[1..]) + "e" + (n - 1 >= 0 ? "+" : "-") + Math.Abs(n - 1).ToString(CultureInfo.InvariantCulture),
        };
        return negative ? "-" + text : text;
    }
}
