using System.Globalization;
using System.Numerics;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Compares numbers' texts by the values they write, whatever their digits or exponent. Not as .NET's <c>decimal</c>, which rounds
/// what it can't hold (<c>1E-46</c> parses to 0) and so would call a value the server rounded away kept.
/// </summary>
internal static class ExactNumber
{
    /// <summary>Whether two numbers' texts (<c>1.50</c>, <c>-3</c>, <c>1E-46</c>) write the same value, exactly.</summary>
    public static bool Same(string left, string right) => Of(left) == Of(right);

    /// <summary>The shortest text that writes <paramref name="value"/>, as JavaScript writes it, but with no exponent: <c>0.0000001</c>.</summary>
    public static string Plain(double value)
    {
        var (digits, exponent) = Of(value.ToString("R", CultureInfo.InvariantCulture));
        var text = BigInteger.Abs(digits).ToString(CultureInfo.InvariantCulture);
        text = exponent >= 0 ? text + new string('0', exponent) : text.PadLeft(1 - exponent, '0').Insert(Math.Max(text.Length + exponent, 1), ".");
        return (digits.Sign < 0 ? "-" : "") + text;
    }

    /// <summary>How many units of the last of <paramref name="scale"/> places a text's value is, or null for one between two.</summary>
    public static BigInteger? Units(string text, int scale)
    {
        var (digits, exponent) = Of(text);
        return exponent + scale < 0 ? null : digits * BigInteger.Pow(10, exponent + scale);
    }

    /// <summary>A number's value as its significant digits, with no trailing zero, and the power of ten after them.</summary>
    private static (BigInteger Digits, int Exponent) Of(string text)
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
        if (digits.IsZero)
            return (BigInteger.Zero, 0);
        for (; digits % 10 == 0; digits /= 10)
            exponent++;
        return (digits, exponent);
    }
}
