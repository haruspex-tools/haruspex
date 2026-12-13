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
