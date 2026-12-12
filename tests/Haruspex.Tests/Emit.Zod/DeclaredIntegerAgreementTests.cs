using System.Globalization;

namespace Haruspex.Tests.Emit.Zod;

/// <summary>
/// The generated check of a parameter's declared integer gives the declaration's own verdict, for every double a caller may pass:
/// each schema's verdict in Node, against the pinned Zod, on a double, equals <see cref="DeclaredSchemaCheck"/>'s on the text the
/// generated function sends (<see cref="DeclaredAgreement"/>). The doubles are whole numbers and the fractions next to each, from
/// zero to the greatest double, past 2^53 and 1e21 (where <c>JSON.stringify</c> writes an exponent) included, and random ones from a
/// seed, which <c>HARUSPEX_INTEGER_SEED</c> sets (6190 when unset) and every failure names.
/// Why: docs/decisions/0190-a-declared-integer-is-checked-whole-before-it-is-sent.md.
/// </summary>
public class DeclaredIntegerAgreementTests
{
    /// <summary>
    /// Each declared integer: alone, with bounds on either side (inclusive, exclusive, fractional, past 2^53 and past 1e21), nullable,
    /// of each format the generated check doesn't already hold to whole numbers, and listing values, fractions among them.
    /// </summary>
    internal static readonly string[] Integers =
    [
        """{ "type": "integer" }""",
        """{ "type": "integer", "minimum": 0, "exclusiveMaximum": 256 }""",
        """{ "type": "integer", "exclusiveMinimum": -0.5, "maximum": 2.5 }""",
        """{ "type": "integer", "minimum": 9007199254740993, "maximum": 1e21 }""",
        """{ "type": "integer", "exclusiveMinimum": -1e300 }""",
        """{ "type": ["integer", "null"] }""",
        """{ "type": "integer", "format": "int64" }""",
        """{ "type": "integer", "format": "int64", "maximum": 9007199254740993 }""",
        """{ "type": "integer", "enum": [1, 1.5, 3, 255.5, 256] }""",
        """{ "type": ["integer", "null"], "enum": [2.5, 256, null] }""",
        """{ "type": "integer", "const": 255 }""",
    ];

    [Fact]
    public void A_declared_integer_s_generated_check_gives_the_declaration_s_verdict_on_the_text_sent()
    {
        var seed = Environment.GetEnvironmentVariable("HARUSPEX_INTEGER_SEED") is { Length: > 0 } text ? int.Parse(text, CultureInfo.InvariantCulture) : 6190;
        var wrong = DeclaredAgreement.Differences(Integers, Values(new Random(seed)));
        Assert.True(wrong.Count == 0, $"Seed {seed}: {wrong.Count} verdicts differ, the first:\n{string.Join('\n', wrong.Take(20))}");
    }

    /// <summary>
    /// The doubles asked about: whole numbers where the grid of doubles changes (around 1, 2^52, 2^53, 1e21 and the greatest double),
    /// the bounds, each with its neighbours, which are fractions below 2^52 and whole numbers above; halves and the least
    /// subnormal doubles; and random ones, as bits (any magnitude), as whole numbers of any size, and as short decimals.
    /// </summary>
#pragma warning disable CA5394 // A seeded Random gives the same values on every run, which is the point; nothing here is secret.
    internal static List<double> Values(Random random)
    {
        var values = new List<double> { 0, -0.0, double.Epsilon, -double.Epsilon, 0.5, -0.5, 1.5, 2.5, 255.5, 1e-7 };
        double[] wholes =
        [
            1, 2, 3, 255, 256, 4503599627370495, 4503599627370496, 4503599627370497, 9007199254740991, 9007199254740992, 9007199254740994,
            Math.Pow(2, 60), 999999999999999868928.0, 1e21, 1e22, 1.5e300, 1e300, double.MaxValue,
        ];
        foreach (var whole in wholes)
        {
            foreach (var sign in (double[])[1, -1])
            {
                var nearest = sign * whole;
                var below = nearest;
                var above = nearest;
                values.Add(nearest);
                for (var step = 0; step < 3; step++)
                {
                    below = Math.BitDecrement(below);
                    above = Math.BitIncrement(above);
                    values.Add(below);
                    values.Add(above);
                }
            }
        }

        for (var k = 0; k < 2000; k++)
        {
            var any = BitConverter.UInt64BitsToDouble((ulong)random.NextInt64() ^ ((ulong)random.Next(2) << 63));
            values.Add(any);
            values.Add(Math.Round(any));
            var digits = random.Next(1, 18);
            var scale = random.Next(-5, 25);
            values.Add(double.Parse($"{(random.NextDouble() - 0.5).ToString("F" + digits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)}e{scale}", NumberStyles.Float, CultureInfo.InvariantCulture));
        }

        return [.. values.Where(double.IsFinite)];
    }
#pragma warning restore CA5394
}
