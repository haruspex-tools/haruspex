using System.Globalization;
using System.Numerics;

namespace Haruspex.Tests.Emit.Zod;

/// <summary>
/// The generated check of a parameter's declared <c>multipleOf</c> gives the declaration's own verdict, for every double a caller may
/// pass: each schema's verdict in Node, against the pinned Zod, on a double, equals <see cref="DeclaredSchemaCheck"/>'s on the text the
/// generated function sends (<see cref="DeclaredAgreement"/>). The steps are powers of ten from 100 to 1e-300 and others (0.5, 0.25,
/// 3, 0.3); the doubles are ±0, the least subnormal doubles, each multiple of each step and its neighbours, whole numbers past 2^53
/// and 1e21 (where <c>JSON.stringify</c> writes an exponent), tiny ones written with an exponent, and random ones from a seed, which
/// <c>HARUSPEX_STEP_SEED</c> sets (6194 when unset) and every failure names.
/// Why: docs/decisions/0194-a-declared-step-is-checked-before-it-is-sent.md.
/// </summary>
public class DeclaredStepAgreementTests
{
    /// <summary>The steps written alone on a number, as a declaration writes them.</summary>
    private static readonly string[] Steps =
    [
        "1", "100", "0.1", "0.01", "0.001", "0.0001", "0.00001", "0.000001", "1e-15", "1e-17", "1e-300", "0.5", "0.25", "3", "0.3",
    ];

    /// <summary>
    /// Each declared step: alone on a number; written with an exponent and with a trailing zero; on an integer, a step that is whole
    /// and one that isn't; nullable; with bounds; and beside a list, of which only the multiples are values.
    /// </summary>
    internal static readonly string[] Declarations =
    [
        .. Steps.Select(s => $$"""{ "type": "number", "multipleOf": {{s}} }"""),
        """{ "type": "number", "multipleOf": 1e-2 }""",
        """{ "type": "number", "multipleOf": 0.010 }""",
        """{ "type": "number", "multipleOf": 2.5e2 }""",
        """{ "type": "integer", "multipleOf": 5 }""",
        """{ "type": "integer", "multipleOf": 0.5 }""",
        """{ "type": ["number", "null"], "multipleOf": 0.01 }""",
        """{ "type": "number", "minimum": 0, "maximum": 9999999.99, "multipleOf": 0.01 }""",
        """{ "type": "number", "exclusiveMinimum": -1, "exclusiveMaximum": 1e22, "multipleOf": 3 }""",
        """{ "type": "number", "enum": [1.005, 1.01, 0.07, 3, 0.30000000000000004], "multipleOf": 0.01 }""",
    ];

    [Fact]
    public void A_declared_step_s_generated_check_gives_the_declaration_s_verdict_on_the_text_sent()
    {
        var seed = Environment.GetEnvironmentVariable("HARUSPEX_STEP_SEED") is { Length: > 0 } text ? int.Parse(text, CultureInfo.InvariantCulture) : 6194;
        var wrong = DeclaredAgreement.Differences(Declarations, Values(new Random(seed)));
        Assert.True(wrong.Count == 0, $"Seed {seed}: {wrong.Count} verdicts differ, the first:\n{string.Join('\n', wrong.Take(20))}");
    }

    /// <summary>
    /// The doubles asked about: the edges (±0, the least subnormal doubles, the greatest double, 2^53 and 1e21 with neighbours); for each
    /// step, the double nearest each of a few of its multiples, near 1 and past 2^53, past 1e21 and tiny, with three neighbours each
    /// side, and their negatives; and random ones, as bits (any magnitude), as short decimals, and as random multiples of each step.
    /// </summary>
#pragma warning disable CA5394 // A seeded Random gives the same values on every run, which is the point; nothing here is secret.
    internal static List<double> Values(Random random)
    {
        var values = new List<double> { 0, -0.0, double.Epsilon, -double.Epsilon, double.MaxValue, -double.MaxValue, 1.005, 0.07, 0.30000000000000004, 1e-7, 1.5e-7 };
        foreach (var edge in (double[])[9007199254740992, 9007199254740994, 1e21, 1e22, 1.0500000000000003])
            Around(values, edge);

        string[] multiples = ["1", "7", "105", "1005", "123456789", "4503599627370497", "9007199254740993", "1e21", "1e300", "1e-300"];
        foreach (var step in Steps.Append("5").Append("250"))
        {
            foreach (var m in multiples)
                Around(values, Times(step, m));
        }

        for (var k = 0; k < 1500; k++)
        {
            values.Add(BitConverter.UInt64BitsToDouble((ulong)random.NextInt64() ^ ((ulong)random.Next(2) << 63)));
            var digits = random.Next(1, 18);
            var scale = random.Next(-8, 25);
            values.Add(double.Parse($"{(random.NextDouble() - 0.5).ToString("F" + digits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)}e{scale}", NumberStyles.Float, CultureInfo.InvariantCulture));
            var step = Steps[random.Next(Steps.Length)];
            var factor = random.NextInt64(1, long.MaxValue).ToString(CultureInfo.InvariantCulture);
            var multiple = Times(step, factor[..Math.Min(factor.Length, random.Next(1, 19))]);
            values.Add(random.Next(2) == 0 ? multiple : Math.BitIncrement(multiple));
        }

        return [.. values.Where(double.IsFinite)];
    }
#pragma warning restore CA5394

    /// <summary>A double, its negative, and three neighbours of each on either side.</summary>
    private static void Around(List<double> values, double nearest)
    {
        foreach (var signed in (double[])[nearest, -nearest])
        {
            values.Add(signed);
            var (below, above) = (signed, signed);
            for (var step = 0; step < 3; step++)
            {
                below = Math.BitDecrement(below);
                above = Math.BitIncrement(above);
                values.Add(below);
                values.Add(above);
            }
        }
    }

    /// <summary>The double nearest the exact product of two decimal texts, each digits with an optional point and exponent.</summary>
    private static double Times(string left, string right)
    {
        var (a, aExponent) = Exact(left);
        var (b, bExponent) = Exact(right);
        return double.Parse($"{(a * b).ToString(CultureInfo.InvariantCulture)}e{aExponent + bExponent}", NumberStyles.Float, CultureInfo.InvariantCulture);

        static (BigInteger Digits, int Exponent) Exact(string text)
        {
            var e = text.IndexOf('e', StringComparison.Ordinal);
            var exponent = e < 0 ? 0 : int.Parse(text[(e + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            var mantissa = e < 0 ? text : text[..e];
            var point = mantissa.IndexOf('.', StringComparison.Ordinal);
            var digits = point < 0 ? mantissa : mantissa[..point] + mantissa[(point + 1)..];
            return (BigInteger.Parse(digits, CultureInfo.InvariantCulture), exponent - (point < 0 ? 0 : mantissa.Length - point - 1));
        }
    }
}
