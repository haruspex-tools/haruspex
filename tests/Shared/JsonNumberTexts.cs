using System.Globalization;
using System.Numerics;

namespace Haruspex.TestSupport;

/// <summary>
/// Number texts JSON allows, from a seed, weighted to where SQL Server's <c>json</c> type changes what it does with one
/// (<see cref="JsonTypeNumbers"/>): the tenth decimal place, 38 digits, 128 characters, 1e28, and halfway between two doubles. Each
/// is spelled in one of many ways: zeros added at the end, the point anywhere, and an exponent of either sign that makes up for it.
/// <c>JSON.stringify</c> writes none of these but the plainest; <c>JSON.rawJSON</c> writes them all.
/// </summary>
internal static class JsonNumberTexts
{
#pragma warning disable CA5394 // A seeded Random gives the same texts on every run, which is the point; nothing here is secret.
    /// <summary><paramref name="count"/> different texts.</summary>
    public static IReadOnlyList<string> Of(Random random, int count)
    {
        var texts = new HashSet<string>(StringComparer.Ordinal);
        while (texts.Count < count)
            texts.Add(One(random));
        return [.. texts];
    }

    private static string One(Random random) => random.Next(11) switch
    {
        0 => Spelled(random, random.Next(1, 100_000), -random.Next(16)), // Few digits, as a person writes them.
        1 => Spelled(random, Digits(random, random.Next(1, 25)), random.Next(50) - 30),
        2 => Spelled(random, Digits(random, random.Next(8, 16)), -10), // To ten places, and past them.
        3 => Spelled(random, (Digits(random, random.Next(8, 14)) * 10) + Pick(random, 0, 1, 4, 5, 6, 9), -11),
        4 => Plain(random, Digits(random, random.Next(36, 42)), random.Next(42)), // 38 digits, and a few either side.
        5 => Plain(random, Digits(random, 100), 0) + "." + new string('0', random.Next(22, 32)) + Pick(random, "", "e0", "e-80"), // 128 characters, and a few either side.
        6 => Spelled(random, BigInteger.Pow(10, 28) + (Digits(random, random.Next(1, 14)) * Pick(random, 1, -1)), 0), // Either side of 1e28, and of halfway from it to the next double.
        7 => Spelled(random, random.Next(1, 10_000), random.Next(-400, 400)), // Any size.
        8 => Pick(random, "0", "-0", "0.0", "-0.000") + Pick(random, "", "e0", "e-5", "E+400", "e-400"),
        _ => Halfway(random),
    };

    /// <summary>Halfway between two doubles or beside it, in as few digits as that takes or with more added.</summary>
    private static string Halfway(Random random)
    {
        // An odd number of 54 bits times a power of two. One with fives in it is written in fewer digits, once they meet the twos.
        var fives = BigInteger.Pow(5, random.Next(16));
        var odd = (((BigInteger.One << 53) / fives) + random.NextInt64((long)((BigInteger.One << 53) / fives))) | 1;
        var power = random.Next(-20, 40);
        var (digits, exponent) = power >= 0 ? ((odd * fives) << power, 0) : (odd * fives * BigInteger.Pow(5, -power), power);
        while ((digits % 10).IsZero)
            (digits, exponent) = (digits / 10, exponent + 1);
        if (random.Next(3) == 0)
        {
            var added = random.Next(1, 12);
            (digits, exponent) = ((digits * BigInteger.Pow(10, added)) + Pick(random, -1, 1), exponent - added);
        }

        return Spelled(random, digits, exponent);
    }

    private static BigInteger Digits(Random random, int count) =>
        BigInteger.Parse(string.Concat(Enumerable.Range(0, count).Select(i => (char)('0' + random.Next(i == 0 ? 1 : 0, 10)))), CultureInfo.InvariantCulture);

    /// <summary><paramref name="digits"/> × 10^-<paramref name="places"/>, without an exponent.</summary>
    private static string Plain(Random random, BigInteger digits, int places)
    {
        var text = digits.ToString(CultureInfo.InvariantCulture).PadLeft(places + 1, '0');
        return Pick(random, "", "-") + (places == 0 ? text : text[..^places] + "." + text[^places..]);
    }

    /// <summary><paramref name="digits"/> × 10^<paramref name="exponent"/>, spelled one way of many.</summary>
    private static string Spelled(Random random, BigInteger digits, int exponent)
    {
        var zeros = Pick(random, 0, 0, 0, 1, 3, random.Next(30));
        (digits, exponent) = (digits * BigInteger.Pow(10, zeros), exponent - zeros);
        if (exponent is <= 0 and > -60 && random.Next(4) == 0)
            return Plain(random, digits, -exponent);
        var places = Pick(random, 0, digits.ToString(CultureInfo.InvariantCulture).Length - 1, random.Next(25));
        var power = exponent + places;
        return Plain(random, digits, places) + Pick(random, "e", "E") + (power < 0 ? "-" : Pick(random, "", "+")) + Pick(random, "", "", "0", "00")
            + Math.Abs(power).ToString(CultureInfo.InvariantCulture);
    }

    private static T Pick<T>(Random random, params T[] of) => of[random.Next(of.Length)];
#pragma warning restore CA5394
}
