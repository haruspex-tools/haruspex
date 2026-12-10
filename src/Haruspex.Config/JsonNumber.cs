using System.Globalization;
using System.Numerics;
using System.Text;

namespace Haruspex.Config;

/// <summary>
/// The exact value a JSON number's text writes, however large, small or long: its sign, its significant digits and the power of
/// ten after them. It is never rounded, as a <c>decimal</c> would round <c>1e-30</c> to 0 and a <c>double</c> <c>0.1</c> to a
/// binary fraction, so two numbers compare as the values their texts write, which is what a JSON Schema validator compares.
/// </summary>
/// <param name="Digits">The significant digits, without leading or trailing zeros; empty for zero.</param>
/// <param name="Exponent">The power of ten the digits are multiplied by.</param>
/// <param name="Negative">Whether the value is below zero; never true for zero, since JSON's <c>-0</c> is the value 0.</param>
internal readonly record struct JsonNumber(string Digits, BigInteger Exponent, bool Negative) : IComparable<JsonNumber>
{
    /// <summary>Whether the value is zero.</summary>
    public bool IsZero => Digits.Length == 0;

    /// <summary>Whether the value is a whole number: zero, or one whose last significant digit is at or past the units.</summary>
    public bool IsInteger => IsZero || Exponent >= 0;

    /// <summary>
    /// Whether the value divided by <paramref name="step"/> is an integer, exactly, as draft 2020-12 defines <c>multipleOf</c>: both
    /// are scaled to the lesser of their exponents, so the question is whether one whole number divides another. A validator that
    /// divides doubles finds 0.07 no multiple of 0.01; this doesn't. Null where <paramref name="step"/> isn't above 0, which isn't a
    /// schema, or where the exponents are more than <see cref="MostPlaces"/> apart, which would need a number of that many digits.
    /// </summary>
    public bool? IsMultipleOf(JsonNumber step)
    {
        if (step.IsZero || step.Negative)
            return null;
        if (IsZero)
            return true;
        var gap = Exponent - step.Exponent;
        if (BigInteger.Abs(gap) > MostPlaces)
            return null;
        var value = BigInteger.Parse(Digits, CultureInfo.InvariantCulture);
        var by = BigInteger.Parse(step.Digits, CultureInfo.InvariantCulture);
        if (gap >= 0)
            value *= BigInteger.Pow(10, (int)gap);
        else
            by *= BigInteger.Pow(10, (int)-gap);
        return value % by == 0;
    }

    /// <summary>How far apart two exponents may be for <see cref="IsMultipleOf"/> to answer: far past any step a declaration writes.</summary>
    private const int MostPlaces = 4096;

    /// <summary>
    /// The value of a JSON number's text (<c>-?int(.frac)?([eE][+-]?digits)?</c>), or null for text that isn't one. The exponent
    /// is read as a whole number of any size, so no text is too large or too small to read.
    /// </summary>
    public static JsonNumber? Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var i = 0;
        var negative = i < text.Length && text[i] == '-';
        if (negative)
            i++;
        var digits = new StringBuilder();
        var fraction = 0;
        var start = i;
        while (i < text.Length && char.IsAsciiDigit(text[i]))
            digits.Append(text[i++]);
        if (i == start)
            return null;
        if (i < text.Length && text[i] == '.')
        {
            i++;
            var fractionStart = i;
            while (i < text.Length && char.IsAsciiDigit(text[i]))
                digits.Append(text[i++]);
            fraction = i - fractionStart;
            if (fraction == 0)
                return null;
        }

        BigInteger exponent = 0;
        if (i < text.Length && text[i] is 'e' or 'E')
        {
            i++;
            var signed = i < text.Length && text[i] is '+' or '-';
            var exponentStart = signed ? i + 1 : i;
            var end = exponentStart;
            while (end < text.Length && char.IsAsciiDigit(text[end]))
                end++;
            if (end == exponentStart || end != text.Length)
                return null;
            exponent = BigInteger.Parse(text.AsSpan(i, end - i), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            i = end;
        }

        if (i != text.Length)
            return null;

        // Leading zeros change nothing; each trailing zero moves into the exponent, so one value has one form.
        var all = digits.ToString().TrimStart('0');
        var significant = all.TrimEnd('0');
        if (significant.Length == 0)
            return new JsonNumber("", 0, false);
        return new JsonNumber(significant, exponent - fraction + (all.Length - significant.Length), negative);
    }

    /// <summary>The value as plain decimal text, without an exponent: <c>1e-3</c> is <c>0.001</c>, <c>-12e2</c> is <c>-1200</c>.</summary>
    /// <remarks>Its length grows with the exponent, so a caller bounds the exponent before asking.</remarks>
    public string ToPlainDecimal()
    {
        if (IsZero)
            return "0";
        var sign = Negative ? "-" : "";
        var exponent = (int)Exponent;
        if (exponent >= 0)
            return sign + Digits + new string('0', exponent);
        var point = Digits.Length + exponent;
        return point > 0
            ? sign + Digits[..point] + "." + Digits[point..]
            : sign + "0." + new string('0', -point) + Digits;
    }

    /// <summary>Compares two values exactly: by sign, then by the place of the first significant digit, then digit by digit.</summary>
    public int CompareTo(JsonNumber other)
    {
        var sign = Sign;
        if (sign != other.Sign)
            return sign.CompareTo(other.Sign);
        if (sign == 0)
            return 0;
        return sign * CompareMagnitude(other);
    }

    private int Sign => IsZero ? 0 : Negative ? -1 : 1;

    /// <summary>Compares two non-zero magnitudes: the one whose first digit stands in a higher place is larger, else the digits decide.</summary>
    private int CompareMagnitude(JsonNumber other)
    {
        var place = (Exponent + Digits.Length).CompareTo(other.Exponent + other.Digits.Length);
        if (place != 0)
            return place;
        var common = Math.Min(Digits.Length, other.Digits.Length);
        var digits = string.CompareOrdinal(Digits, 0, other.Digits, 0, common);
        return digits != 0 ? Math.Sign(digits) : Digits.Length.CompareTo(other.Digits.Length);
    }

    public static bool operator <(JsonNumber left, JsonNumber right) => left.CompareTo(right) < 0;

    public static bool operator <=(JsonNumber left, JsonNumber right) => left.CompareTo(right) <= 0;

    public static bool operator >(JsonNumber left, JsonNumber right) => left.CompareTo(right) > 0;

    public static bool operator >=(JsonNumber left, JsonNumber right) => left.CompareTo(right) >= 0;
}
