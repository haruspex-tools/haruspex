using System.Globalization;
using System.Text.Json.Nodes;

namespace Haruspex.Tests.Emit.Zod;

/// <summary>
/// The generated check of a parameter's declared bounds gives the declaration's own verdict, for every double a caller may pass:
/// each schema's verdict in Node, against the pinned Zod, on a double, equals <see cref="DeclaredSchemaCheck"/>'s on the text the
/// generated function sends, which <c>JSON.stringify</c> writes (<see cref="DeclaredAgreement"/>). The doubles are
/// the bounds' own and their neighbours, the edges of what a double holds, and random ones from a seed, which
/// <c>HARUSPEX_BOUNDS_SEED</c> sets (6189 when unset) and every failure names.
/// Why: docs/decisions/0189-a-declared-parameter-s-bounds-are-checked-before-it-is-sent.md.
/// </summary>
public class DeclaredBoundsAgreementTests
{
    /// <summary>
    /// Each declared number: the bounds HAR2107's remedies write, bounds a double keeps the digits of, bounds whose nearest double is
    /// written otherwise (so that the check is the double next to it), both forms on one side, and bounds at a double's edges.
    /// </summary>
    internal static readonly string[] Numbers =
    [
        """{ "type": "number", "minimum": 0 }""",
        """{ "type": "number", "exclusiveMinimum": 0 }""",
        """{ "type": "number", "maximum": 255 }""",
        """{ "type": "number", "minimum": 0, "exclusiveMaximum": 256 }""",
        """{ "type": "number", "minimum": 0.1 }""",
        """{ "type": "number", "exclusiveMaximum": 0.1 }""",
        """{ "type": "number", "minimum": -999.99, "maximum": -1e-6 }""",
        """{ "type": "number", "minimum": 1e-6, "maximum": 999999999999999868928 }""",
        """{ "type": "number", "minimum": -999999999999999868928, "exclusiveMaximum": 999999999999999868928 }""",
        """{ "type": "number", "exclusiveMinimum": -1E+21, "maximum": 1e21 }""",
        """{ "type": "number", "minimum": 0.30000000000000001 }""",
        """{ "type": "number", "exclusiveMinimum": 0.30000000000000001, "exclusiveMaximum": 0.30000000000000004 }""",
        """{ "type": "number", "maximum": 0.29999999999999999 }""",
        """{ "type": "number", "minimum": 2.5, "exclusiveMinimum": 2.5 }""",
        """{ "type": "number", "maximum": 7, "exclusiveMaximum": 7.5 }""",
        """{ "type": "number", "minimum": -5e-324, "maximum": 5e-324 }""",
        """{ "type": "number", "exclusiveMinimum": 2.4703282292062328e-324 }""",
        """{ "type": "number", "maximum": 1.7976931348623157e308, "minimum": -1.7976931348623157e308 }""",
        """{ "type": "number", "minimum": 9007199254740993, "maximum": 9007199254740995 }""",
        """{ "type": "number", "maximum": 0.30000000000000001 }""",
        """{ "type": "number", "exclusiveMaximum": 0.0000010000000000000001 }""",
        """{ "type": "number", "minimum": -0.30000000000000001 }""",
        """{ "type": "number", "exclusiveMinimum": -0.0000010000000000000001 }""",
        """{ "type": "number", "maximum": 1e-330, "exclusiveMinimum": -1E-401 }""",
    ];

    [Fact]
    public void A_declared_bound_s_generated_check_gives_the_declaration_s_verdict_on_the_text_sent()
    {
        var seed = Environment.GetEnvironmentVariable("HARUSPEX_BOUNDS_SEED") is { Length: > 0 } text ? int.Parse(text, CultureInfo.InvariantCulture) : 6189;
        var values = Values(new Random(seed));
        var wrong = DeclaredAgreement.Differences(Numbers, values);
        Assert.True(wrong.Count == 0, $"Seed {seed}: {wrong.Count} verdicts differ, the first:\n{string.Join('\n', wrong.Take(20))}");
    }

    /// <summary>
    /// The doubles asked about: each bound's nearest double and the two either side; the edges of what a double holds; integers
    /// around 2^53; and random ones, as bits (any magnitude), as short decimals near each bound, and as short decimals of any size.
    /// </summary>
#pragma warning disable CA5394 // A seeded Random gives the same values on every run, which is the point; nothing here is secret.
    internal static List<double> Values(Random random)
    {
        var values = new List<double> { 0, -0.0, double.Epsilon, -double.Epsilon, double.MaxValue, -double.MaxValue, 1e21, -1e21, 1e-7, -1e-7, 1e-6 };
        for (var n = -3; n <= 3; n++)
        {
            values.Add(9007199254740992 + (n * 1.0));
            values.Add(-9007199254740992 + (n * 1.0));
        }

        var bounds = Numbers.SelectMany(n => JsonNode.Parse(n)!.AsObject().Where(m => m.Key != "type").Select(m => m.Value!.ToJsonString())).Distinct().ToList();
        foreach (var bound in bounds)
        {
            var nearest = double.Parse(bound, NumberStyles.Float, CultureInfo.InvariantCulture);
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

            for (var k = 0; k < 200; k++)
            {
                // A short decimal within a few units of the bound's last digits, as a caller might write one.
                var places = random.Next(0, 18);
                var offset = (random.NextDouble() - 0.5) * Math.Pow(10, -places) * Math.Max(1, Math.Abs(nearest));
                values.Add(double.Parse((nearest + offset).ToString("G" + random.Next(1, 18).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture), CultureInfo.InvariantCulture));
            }
        }

        for (var k = 0; k < 2000; k++)
        {
            var bits = (ulong)random.NextInt64() ^ ((ulong)random.Next(2) << 63);
            var any = BitConverter.UInt64BitsToDouble(bits);
            if (double.IsFinite(any))
                values.Add(any);
            var digits = random.Next(1, 18);
            var scale = random.Next(-30, 30);
            values.Add(double.Parse($"{(random.NextDouble() - 0.5).ToString("F" + digits.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)}e{scale}", NumberStyles.Float, CultureInfo.InvariantCulture));
        }

        return [.. values.Where(double.IsFinite)];
    }
#pragma warning restore CA5394
}
