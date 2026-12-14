using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Haruspex.Emit.TypeScript.Printing;
using Haruspex.Ir;

namespace Haruspex.Tests.Emit.Zod;

/// <summary>
/// The generated check of a <c>json</c> parameter's text refuses exactly the numbers SQL Server's <c>json</c> type would change or
/// refuse, for every double a caller may pass (<see cref="JsonTypeNumbers"/>, the observed rule): its scanner finds each number outside
/// strings, and the parameters schema's verdict in Node, against the pinned Zod, equals the declaration's and the type's together on
/// the text <c>JSON.stringify</c> writes. The doubles are ±0, the subnormal and greatest doubles, the 40 doubles each side of <c>1e-6</c>,
/// <c>1e-10</c>, <c>1.5e-10</c>, <c>5e-11</c>, <c>1e21</c>, <c>1e23</c> and <c>1e28</c>, each tie at the tenth place below 1e-6 and its
/// neighbours, multiples of <c>1e-10</c> below 1e-6, ones of few digits from 1e21 up, where a number may be written exactly halfway between two doubles, and
/// random ones from a seed, which <c>HARUSPEX_JSON_NUMBER_SEED</c> sets (6195 when unset) and every failure names.
/// The helper is also held to the rule on numbers written as only <c>JSON.rawJSON</c> writes them (<see cref="JsonNumberTexts"/>).
/// Why: docs/decisions/0195-a-json-parameter-s-numbers-are-checked-as-the-json-type-keeps-them.md and
/// docs/decisions/0214-a-json-number-is-judged-by-what-the-type-keeps-of-it.md.
/// </summary>
public class JsonTypeNumbersTests
{
    /// <summary>Each number declared, alone, nullable, and with bounds that let a refused number through.</summary>
    internal static readonly string[] Declarations =
    [
        """{ "type": "number" }""",
        """{ "type": ["number", "null"] }""",
        """{ "type": "number", "minimum": -1e30, "maximum": 1e30 }""",
    ];

    [Fact]
    public void A_json_parameter_s_generated_check_refuses_exactly_what_the_json_type_changes_or_refuses()
    {
        var seed = Environment.GetEnvironmentVariable("HARUSPEX_JSON_NUMBER_SEED") is { Length: > 0 } text ? int.Parse(text, CultureInfo.InvariantCulture) : 6195;
        var values = Values(new Random(seed));
        var wrong = DeclaredAgreement.Differences(Declarations, values, jsonType: true);
        Assert.True(wrong.Count == 0, $"Seed {seed}: {wrong.Count} verdicts differ, the first:\n{string.Join('\n', wrong.Take(20))}");
    }

    [Fact]
    public void A_json_parameter_s_inferred_json_is_checked_as_its_declared_json_is()
    {
        var wrong = DeclaredAgreement.Differences([Declarations[0]], Values(new Random(6195)), jsonType: true, inferred: true);
        Assert.True(wrong.Count == 0, $"{wrong.Count} verdicts differ, the first:\n{string.Join('\n', wrong.Take(20))}");
    }

    [Fact]
    public void An_nvarchar_parameter_s_json_is_not_checked_for_the_json_type()
    {
        // The type keeps every number of nvarchar text as written (JsonTypeNumberObservationTests), so the check is the json type's only.
        var wrong = DeclaredAgreement.Differences([Declarations[0]], [1e-11, 1e29, 1.0000000000000002e+28], jsonType: false);
        Assert.Empty(wrong);
    }

    /// <summary>
    /// Each text and what the helper says of it: null where the type keeps every number's value; else the start of what it says, which
    /// names the first number it would change.
    /// </summary>
    private static readonly (string Text, string? Said)[] Texts =
    [
        // Small numbers: kept where the text has at most 10 decimal places.
        ("""{"v":1e-11}""", "The json type rounds 1e-11 "),
        ("""{"v":-1e-11}""", "The json type rounds -1e-11 "),
        ("""{"v":1.5e-7}""", null),
        ("""{"v":1e-10}""", null),
        ("""{"v":1.234e-7}""", null),
        ("""{"v":1.2345678901e-7}""", "The json type rounds 1.2345678901e-7 "),
        ("""{"v":9.999999999999997e-7}""", "The json type rounds 9.999999999999997e-7 "),
        ("""{"v":0.000001}""", null),
        ("""{"v":5e-324}""", "The json type rounds 5e-324 "),

        // Large numbers: the double kept, up to 1e28.
        ("""{"v":1e+21}""", null),
        ("""{"v":1e+23}""", null),
        ("""{"v":1e+28}""", null),
        ("""{"v":-1e+28}""", null),
        ("""{"v":1.0000000000000002e+28}""", "The json type refuses 1.0000000000000002e+28, "),
        ("""{"v":-1.0000000000000002e+28}""", "The json type refuses -1.0000000000000002e+28, "),
        ("""{"v":1.7976931348623157e+308}""", "The json type refuses 1.7976931348623157e+308, "),

        // Halfway between two doubles, where the type takes the one nearer zero.
        ("""{"v":3.8e+22}""", "The json type would store 3.8e+22 as 3.7999999999999996e+22, a slightly different number"),
        ("""{"v":-9.5e+21}""", "The json type would store -9.5e+21 as -9.499999999999999e+21, a slightly different number"),
        ("""{"v":3.9e+22}""", null),
        ("[3.80000000000000000000000000e+22]", "The json type would store 3.80000000000000000000000000e+22 as 3.7999999999999996e+22, "),
        ("[95000000000000000000000000e-4]", "The json type would store 95000000000000000000000000e-4 as 9.499999999999999e+21, "),

        // Zeros and places are no part of the value, and a number is rounded whatever its exponent, or with none past 38 digits.
        ("[1.00000000000e-1,10e-2,1000000e-11,1234567890123e-12]", "The json type rounds 1234567890123e-12 "),
        ("[1.2345678901e0,1.23456789012e0]", "The json type rounds 1.23456789012e0 "),
        ("[0.12345678901234567890123456789012345678,0.123456789012345678901234567890123456789]", "The json type rounds 0.123456789012345678901234567890123456789 "),
        ("[1.00000000000000000000000000000000000000,9999999999.99999999999999999999999999999]", null), // JavaScript reads the second as 1e10 too.
        // The eleventh place moves the number off halfway between two doubles, so without it JavaScript reads another.
        ("[4951760157141521649352310784.00000000001]", "The json type rounds 4951760157141521649352310784.00000000001 "),
        ("[4951760157141522748863938559.99999999996]", "The json type rounds 4951760157141522748863938559.99999999996 "),
        ("[0e400,-0.0e-400,1e-400]", "The json type rounds 1e-400 "),
        ("[1e-99999999999999999999]", "The json type rounds 1e-99999999999999999999 "),
        ($"[1.{new string('0', 126)},1.{new string('0', 127)}]", $"The json type refuses 1.{new string('0', 127)}, a number of more than 128 characters (error 13648)"),

        // A capital E, an exponent with no sign or with one, -0, and plain numbers.
        ("""{"v":1E-11}""", "The json type rounds 1E-11 "),
        ("""{"v":1E+29}""", "The json type refuses 1E+29, "),
        ("""{"v":1e29}""", "The json type refuses 1e29, "),
        ("""{"v":1e-7}""", null),
        ("""[0,-0,1.5,-2,999999999999999900000]""", null),

        // Numbers inside strings, keys like numbers, escaped quotes and backslashes, and \u escapes, are not numbers.
        ("""{"v":"1e-11"}""", null),
        ("""{"1e-11":1}""", null),
        ("""{"a\"1e-11":1}""", null),
        ("""{"v":"\\\"1e-11"}""", null),
        ("""{"v":"\\","w":1e-11}""", "The json type rounds 1e-11 "),
        ("{\"\\u0022 1e-11\":2}", null),
        ("{\"v\":\"\\u005c\\\" 1e29\"}", null),
        ("""["\\\\",1e-11]""", "The json type rounds 1e-11 "),

        // Nested arrays and objects, and the first number it would change named.
        ("""[[1,[2,[1e-11]]]]""", "The json type rounds 1e-11 "),
        ("""[[1,[2,[1e-7]]]]""", null),
        ("""{"a":[1,{"v":1e+29}]}""", "The json type refuses 1e+29, "),
        ("""[1e-7,1e-11,1e+29]""", "The json type rounds 1e-11 "),
    ];

    [Fact]
    public void The_helper_finds_each_number_outside_strings_and_says_which_the_json_type_would_change()
    {
        var results = Run([.. Texts.Select(c => c.Text)]);

        var wrong = Texts.Zip(results, (c, said) => (c.Text, Expected: c.Said, Said: said))
            .Where(r => r.Expected is null ? r.Said is not null : r.Said is null || !r.Said.StartsWith(r.Expected, StringComparison.Ordinal))
            .Select(r => $"{r.Text}: said {r.Said ?? "nothing"}, expected {r.Expected ?? "nothing"}")
            .ToList();
        Assert.True(wrong.Count == 0, string.Join('\n', wrong));
    }

    [Fact]
    public void The_helper_says_of_a_number_written_any_way_what_the_type_does_to_it()
    {
        var seed = Environment.GetEnvironmentVariable("HARUSPEX_JSON_NUMBER_SEED") is { Length: > 0 } text ? int.Parse(text, CultureInfo.InvariantCulture) : 6195;
        var numbers = JsonNumberTexts.Of(new Random(seed), 30_000);

        var results = Run([.. numbers.Select(n => "[" + n + "]")]);

        // Where the type was observed to do either (Keeps is null), the helper says nothing, since a refusal could be wrong.
        var wrong = numbers.Zip(results, (number, said) => (Number: number, Said: said, Keeps: JsonTypeNumbers.Keeps(number)))
            .Where(r => (r.Keeps ?? true) != (r.Said is null))
            .Select(r => $"{r.Number}: said {r.Said ?? "nothing"}, the type keeps {string.Join(" or ", JsonTypeNumbers.MayKeep(r.Number).Select(k => k ?? "nothing"))}")
            .ToList();
        Assert.True(wrong.Count == 0, $"Seed {seed}: {wrong.Count} differ, the first:\n{string.Join('\n', wrong.Take(20))}");
        Assert.InRange(results.Count(r => r is null), 6_000, 24_000); // Enough of each answer to compare.
    }

    [Fact]
    public void The_helper_compiles_for_an_application_whose_target_has_no_bigint()
    {
        EmitCheckPackage.RequireNode(RepositoryPaths.EmitCheck, "the json type helper was not compiled");
        EmitCheckPackage.EnsureInstalled(RepositoryPaths.EmitCheck);
        var folder = Path.Combine(RepositoryPaths.EmitCheck, "accept", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            // ES2015 is the oldest target the pinned TypeScript takes, and its library is the target's own.
            File.WriteAllText(Path.Combine(folder, "module.ts"), TypeScriptHelpers.JsonTypeHelper + "\nexport { jsonTypeChanges }\n");
            Assert.True(
                EmitCheckPackage.TryRun("node", [Path.Combine("..", "..", "node_modules", "typescript", "bin", "tsc"), "--noEmit", "--ignoreConfig", "--strict", "--noUncheckedIndexedAccess", "--target", "es2015", "--module", "preserve", "--types", "", "module.ts"], folder, out var output, out var why),
                $"tsc refused the helper ({why}):\n{output}");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void No_string_however_long_makes_the_generated_check_throw(bool valibot)
    {
        // The server takes such a string (JsonTextObservationTests). A regular expression over one overflows the JavaScript engine's stack.
        var document = WrittenJsonSchemas.Document(new IrArray(new IrUnion([new IrScalar(IrScalarKind.String, null, null), new IrScalar(IrScalarKind.Number, null, null)])));

        var said = WrittenJsonSchemas.Says(
            document,
            valibot,
            "['x'.repeat(20e6)]", "['\"'.repeat(10e6)]", "['\\\\'.repeat(10e6)]", "['\\n'.repeat(10e6)]",
            "['x'.repeat(20e6), 1e-11]", "['\"'.repeat(10e6), 1e-11]", "['\\\\'.repeat(10e6), 1e-11]");

        Assert.All(said.Take(4), Assert.Empty);
        Assert.All(said.Skip(4), issues => Assert.Equal(["The json type rounds 1e-11 to 10 decimal places"], issues));
    }

    [Fact]
    public void The_helper_says_of_random_texts_what_reading_each_string_as_a_token_says()
    {
        var seed = Environment.GetEnvironmentVariable("HARUSPEX_JSON_NUMBER_SEED") is { Length: > 0 } text ? int.Parse(text, CultureInfo.InvariantCulture) : 6195;
        const int Count = 200_000;

        var results = RunHelper("json-type-agreement.mjs", null, seed.ToString(CultureInfo.InvariantCulture), Count.ToString(CultureInfo.InvariantCulture));

        Assert.Equal([], results.GetProperty("differ").EnumerateArray().Select(d => $"Seed {seed}: {d.GetString()}"));
        Assert.InRange(results.GetProperty("said").GetInt32(), Count / 20, Count / 2); // Enough of each answer to compare.
    }

    /// <summary>
    /// The doubles asked about: the edges, the 40 doubles each side of each boundary and of each number where the rule changes, the
    /// ties at the tenth place below 1e-6 and their neighbours, multiples of <c>1e-10</c>, and random ones of every magnitude.
    /// </summary>
#pragma warning disable CA5394 // A seeded Random gives the same values on every run, which is the point; nothing here is secret.
    internal static List<double> Values(Random random)
    {
        var values = new List<double> { 0, -0.0, double.Epsilon, -double.Epsilon, double.MaxValue, -double.MaxValue, 1e-7, 1.5e-7, 2.5e-10, 3.8e22, -9.5e21, 1.51e22, 2.16e23, 1.28291632e21 };
        foreach (var edge in (double[])[1e-6, 1e-10, 1.5e-10, 5e-11, 1e21, 1e23, 1e28])
            Around(values, edge, 40);
        for (var k = 0; k < 10000; k += 7)
        {
            values.Add(k / 1e10);
            Around(values, (k + 0.5) / 1e10, 1);
        }

        for (var k = 0; k < 2000; k++)
        {
            values.Add(random.Next(10, 1_000) * Math.Pow(10, random.Next(20, 27)));
            values.Add(BitConverter.UInt64BitsToDouble((ulong)random.NextInt64() ^ ((ulong)random.Next(2) << 63)));
            values.Add(Math.Pow(10, -6 - (12 * random.NextDouble())) * (random.Next(2) == 0 ? 1 : -1));
            values.Add(Math.Pow(10, 21 + (9 * random.NextDouble())) * (random.Next(2) == 0 ? 1 : -1));
            values.Add(Math.Pow(10, -6 + (27 * random.NextDouble())) * (random.Next(2) == 0 ? 1 : -1));
            values.Add(random.Next(0, 10000000) / 1e10 * (random.Next(2) == 0 ? 1 : -1));
        }

        return [.. values.Where(double.IsFinite)];
    }
#pragma warning restore CA5394

    /// <summary>A double, its negative, and <paramref name="count"/> neighbours of each on either side.</summary>
    private static void Around(List<double> values, double nearest, int count)
    {
        foreach (var signed in (double[])[nearest, -nearest])
        {
            values.Add(signed);
            var (below, above) = (signed, signed);
            for (var step = 0; step < count; step++)
            {
                below = Math.BitDecrement(below);
                above = Math.BitIncrement(above);
                values.Add(below);
                values.Add(above);
            }
        }
    }

    /// <summary>Runs <c>json-type-numbers.mjs</c> on <paramref name="texts"/> against the helper as the printer writes it.</summary>
    private static List<string?> Run(List<string> texts) =>
        [.. RunHelper("json-type-numbers.mjs", new JsonObject { ["texts"] = new JsonArray([.. texts.Select(t => (JsonNode)t)]) }).EnumerateArray().Select(e => e.ValueKind == JsonValueKind.Null ? null : e.GetString())];

    /// <summary>What <paramref name="script"/> writes, given a folder that holds the helper as the printer writes it, <paramref name="cases"/> where there are any, and <paramref name="arguments"/>.</summary>
    private static JsonElement RunHelper(string script, JsonObject? cases, params string[] arguments)
    {
        EmitCheckPackage.RequireNode(RepositoryPaths.EmitCheck, "the json type helper's verdicts were not observed");
        EmitCheckPackage.EnsureInstalled(RepositoryPaths.EmitCheck);

        // Under accept/, which git ignores, beside the package's own node_modules.
        var folder = Path.Combine(RepositoryPaths.EmitCheck, "accept", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "module.ts"), TypeScriptHelpers.JsonTypeHelper + "\nexport { jsonTypeChanges }\n");
            if (cases is not null)
                File.WriteAllText(Path.Combine(folder, "cases.json"), cases.ToJsonString());
            Assert.True(
                EmitCheckPackage.TryRun("node", [Path.Combine("src", script), folder, .. arguments], RepositoryPaths.EmitCheck, out var output, out var why),
                $"The texts were not run ({why}):\n{output}");
            return JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "results.json"))).RootElement.Clone();
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
