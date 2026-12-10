using System.Globalization;
using System.Numerics;

namespace Haruspex.Ir;

/// <summary>Numbers as the IR writes them in facets, plain decimal text, compared exactly.</summary>
internal static class IrNumbers
{
    /// <summary>Two numbers as exact decimal text, compared exactly, never through a double: below zero, zero or above.</summary>
    public static int Compare(string left, string right)
    {
        var (a, aScale) = Unscaled(left);
        var (b, bScale) = Unscaled(right);
        var scale = Math.Max(aScale, bScale);
        return (a * BigInteger.Pow(10, scale - aScale)).CompareTo(b * BigInteger.Pow(10, scale - bScale));
    }

    /// <summary>
    /// Whether <paramref name="value"/> divided by <paramref name="step"/> is a whole number, both exact decimal text and the step above
    /// zero: both are scaled to the more places of the two, and one whole number divides the other (decision 0194).
    /// </summary>
    public static bool IsMultipleOf(string value, string step)
    {
        var (a, aScale) = Unscaled(value);
        var (b, bScale) = Unscaled(step);
        var scale = Math.Max(aScale, bScale);
        return a * BigInteger.Pow(10, scale - aScale) % (b * BigInteger.Pow(10, scale - bScale)) == 0;
    }

    /// <summary>The greatest step of which both steps are multiples, as exact decimal text: what two sets of multiples share.</summary>
    public static string GreatestCommonStep(string left, string right)
    {
        var (a, b, scale) = Common(left, right);
        return Plain(BigInteger.GreatestCommonDivisor(a, b), scale);
    }

    /// <summary>The least step that is a multiple of both, as exact decimal text: the multiples both sets hold.</summary>
    public static string LeastCommonStep(string left, string right)
    {
        var (a, b, scale) = Common(left, right);
        return Plain(a / BigInteger.GreatestCommonDivisor(a, b) * b, scale);
    }

    /// <summary>Half of a number, as exact decimal text: never a multiple of a step that is the number itself.</summary>
    public static string Half(string value)
    {
        var (a, scale) = Unscaled(value);
        return Plain(a * 5, scale + 1);
    }

    /// <summary>
    /// The multiple of <paramref name="step"/> nearest <paramref name="value"/> toward <paramref name="up"/>'s side: the least at or
    /// above it, or the greatest at or below it, as exact decimal text.
    /// </summary>
    public static string MultipleFrom(string value, string step, bool up)
    {
        var (a, b, scale) = Common(value, step);
        var quotient = BigInteger.DivRem(a, b, out var remainder);
        if (remainder != 0 && (up ? a > 0 : a < 0))
            quotient += up ? 1 : -1;
        return Plain(quotient * b, scale);
    }

    /// <summary><paramref name="value"/> plus <paramref name="by"/> (<paramref name="up"/>) or minus it, as exact decimal text.</summary>
    public static string Add(string value, string by, bool up)
    {
        var (a, b, scale) = Common(value, by);
        return Plain(up ? a + b : a - b, scale);
    }

    /// <summary>Two numbers as whole numbers at the more places of the two, and those places.</summary>
    private static (BigInteger Left, BigInteger Right, int Scale) Common(string left, string right)
    {
        var (a, aScale) = Unscaled(left);
        var (b, bScale) = Unscaled(right);
        var scale = Math.Max(aScale, bScale);
        return (a * BigInteger.Pow(10, scale - aScale), b * BigInteger.Pow(10, scale - bScale), scale);
    }

    /// <summary>A whole number of units of <c>10^-scale</c> as plain decimal text, with no trailing zeros after the point.</summary>
    private static string Plain(BigInteger units, int scale)
    {
        var magnitude = BigInteger.Abs(units).ToString(CultureInfo.InvariantCulture).PadLeft(scale + 1, '0');
        var text = scale == 0 ? magnitude : (magnitude[..^scale] + "." + magnitude[^scale..]).TrimEnd('0').TrimEnd('.');
        return units.Sign < 0 ? "-" + text : text;
    }

    private static (BigInteger Value, int Scale) Unscaled(string text)
    {
        var point = text.IndexOf('.', StringComparison.Ordinal);
        var digits = point < 0 ? text : text[..point] + text[(point + 1)..];
        return (BigInteger.Parse(digits, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture), point < 0 ? 0 : text.Length - point - 1);
    }
}
