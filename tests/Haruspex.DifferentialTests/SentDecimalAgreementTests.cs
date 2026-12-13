using System.Globalization;
using System.Numerics;
using System.Text.Json;
using Haruspex.DifferentialTests.Server;
using Haruspex.Emit.Valibot;
using Haruspex.Emit.Zod;
using Haruspex.Ir;

namespace Haruspex.DifferentialTests;

/// <summary>
/// The check of a decimal's places on what is sent agrees with the server, on values from a seed, which
/// <c>HARUSPEX_SENT_DECIMAL_SEED</c> sets (6202 when unset) and every failure names: each is given to the parameters' schema of the
/// Zod module and of the Valibot one, whose verdicts must be the same, and sent through the mssql driver as a parameter, bound as a
/// generated function binds it, and, as JSON, to <c>OPENJSON … WITH</c>. The types are decimals of every size (some of a precision and scale from the seed), money and smallmoney. The values
/// are weighted to where a check goes wrong: the double nearest a value on the step and its neighbours, half a step from it, and
/// values far smaller than a step.
/// </summary>
/// <remarks>
/// A value refused is one the server changes or refuses, and one accepted arrives as it was sent, whatever its size: a decimal of more
/// than 15 digits is sent as text, since the driver's own arithmetic may change one past 2^51 units of the last place
/// (<see cref="MssqlDriverObservationTests.A_decimal_the_driver_writes_may_arrive_as_another_number_and_its_text_never_does"/>).
/// Why: docs/decisions/0202-a-decimal-sent-is-held-to-its-places-exactly.md and
/// docs/decisions/0204-a-number-sent-to-a-decimal-is-its-shortest-text.md.
/// </remarks>
public class SentDecimalAgreementTests(SqlServerFixture server)
{
    private static int Seed => Environment.GetEnvironmentVariable("HARUSPEX_SENT_DECIMAL_SEED") is { Length: > 0 } text ? int.Parse(text, CultureInfo.InvariantCulture) : 6202;

    /// <summary>A type, the digits and places the driver sends it as, and the style that writes it as text in full.</summary>
    private sealed record DecimalType(string Sql, int Precision, int Scale, string Style = "")
    {
        public string Name => new([.. Sql.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_')]);

        /// <summary>The procedure that gives back, as text, a parameter of the type.</summary>
        public string Take => $"CREATE PROCEDURE shop.take_{Name} @v {Sql} AS SELECT CONVERT(nvarchar(max), @v{Style}) AS v;";

        /// <summary>The procedure that gives back, as text, a column of the type read from JSON.</summary>
        public string Read => $"CREATE PROCEDURE shop.read_{Name} @doc nvarchar(max) AS SELECT CONVERT(nvarchar(max), v{Style}) AS v FROM OPENJSON(@doc) WITH (v {Sql} '$.v');";
    }

    /// <summary>One value sent one way.</summary>
    private sealed record Sent(DecimalType Type, double Value, bool Json);

#pragma warning disable CA5394 // A seeded Random gives the same values on every run, which is the point; nothing here is secret.

    private static List<DecimalType> Types(Random random)
    {
        List<DecimalType> types =
        [
            new("money", 19, 4, ", 2"),
            new("smallmoney", 10, 4, ", 2"),
            new("decimal(1,1)", 1, 1),
            new("decimal(5,2)", 5, 2),
            new("decimal(9,0)", 9, 0),
            new("decimal(9,7)", 9, 7),
            new("decimal(15,0)", 15, 0),
            new("decimal(15,4)", 15, 4),
            new("decimal(15,15)", 15, 15),
            new("decimal(16,0)", 16, 0),
            new("decimal(16,8)", 16, 8),
            new("decimal(16,16)", 16, 16),
            new("decimal(18,6)", 18, 6),
            new("decimal(19,0)", 19, 0),
            new("decimal(38,0)", 38, 0),
            new("decimal(38,10)", 38, 10),
            new("decimal(38,38)", 38, 38),
        ];
        while (types.Count < 25)
        {
            var precision = random.Next(1, 39);
            var scale = random.Next(0, precision + 1);
            if (!types.Exists(t => t.Precision == precision && t.Scale == scale))
                types.Add(new($"decimal({precision},{scale})", precision, scale));
        }

        return types;
    }

    /// <summary>Values near the steps of <paramref name="type"/>, of every size it holds.</summary>
    private static List<double> Values(Random random, DecimalType type)
    {
        var most = Most(type);
        var values = new List<double>();
        foreach (var units in Enumerable.Range(0, 10).Select(k => k switch { 0 => BigInteger.Zero, 1 => BigInteger.One, 2 => most, _ => Units() }))
        {
            var sign = random.Next(2) == 0 ? "" : "-";
            var on = At(sign, units, "", type.Scale);
            values.AddRange([on, Math.BitIncrement(on), Math.BitDecrement(on), At(sign, units, "5", type.Scale), At(sign, units, "0000001", type.Scale), At(sign, units, "4999999", type.Scale)]);
        }

        // Far smaller than a step: the nearer zero, the more surely a tolerance takes it.
        values.AddRange([At("", 1, "", type.Scale + 1), At("-", 1, "", type.Scale + 6), At("", 1, "", type.Scale + 44), double.Epsilon]);
        return [.. values.Distinct()];

        // Of every magnitude, not mostly the greatest.
        BigInteger Units()
        {
            var digits = random.Next(1, most.ToString(CultureInfo.InvariantCulture).Length + 1);
            var text = string.Concat(Enumerable.Range(0, digits).Select(_ => (char)('0' + random.Next(10))));
            return BigInteger.Min(BigInteger.Parse(text, CultureInfo.InvariantCulture), most);
        }

        static double At(string sign, BigInteger units, string past, int scale) =>
            double.Parse($"{sign}{units.ToString(CultureInfo.InvariantCulture)}{past}e-{(scale + past.Length).ToString(CultureInfo.InvariantCulture)}", NumberStyles.Float, CultureInfo.InvariantCulture);
    }

#pragma warning restore CA5394

    private static IrDocument Infer(IEnumerable<DecimalType> types) =>
        InferProcedure.Infer("shop.*", [("schema.sql", "CREATE SCHEMA shop;"), .. types.SelectMany(t => new[] { ($"take_{t.Name}.sql", t.Take), ($"read_{t.Name}.sql", t.Read) })]);

    private static MssqlDriver.Call Call(IrDocument document, Sent sent)
    {
        var id = $"shop.{(sent.Json ? "read" : "take")}_{sent.Type.Name}";
        object value = sent.Json
            ? new MssqlDriver.StringifiedValue(new Dictionary<string, object?> { ["v"] = sent.Value })
            : MssqlDriver.DecimalSent(sent.Value, sent.Type.Precision, sent.Type.Scale);
        return new MssqlDriver.Call(
            $"{sent.Value.ToString("R", CultureInfo.InvariantCulture)} to {sent.Type.Sql}{(sent.Json ? " in JSON" : "")}",
            ParseJson: false,
            Procedure: id,
            Parameters: new Dictionary<string, object?> { [sent.Json ? "doc" : "v"] = value },
            Accepts: document.Objects.Single(o => o.Id == id).Name + "ParamsSchema");
    }

    /// <summary>What each call gave, over the Zod module and over the Valibot one, in a database of its own, whose calls each commit: an error ends only its own.</summary>
    private async Task<(IReadOnlyList<MssqlDriver.Response> Zod, IReadOnlyList<MssqlDriver.Response> Valibot)> Run(List<DecimalType> types, List<Sent> sent)
    {
        var token = TestContext.Current.CancellationToken;
        var document = Infer(types);
        await using var database = await server.ScratchAsync();
        await database.ExecuteAsync("CREATE SCHEMA shop;", token);
        foreach (var type in types)
        {
            await database.ExecuteAsync(type.Take, token);
            await database.ExecuteAsync(type.Read, token);
        }

        var calls = sent.Select(s => Call(document, s)).ToList();
        return (
            await MssqlDriver.RunAsync(server, ZodEmitter.Emit(document).Expected(), [], calls, token, database, transaction: false),
            await MssqlDriver.RunAsync(server, ValibotEmitter.Emit(document).Expected(), [], calls, token, database, transaction: false));
    }

    private static string? Arrived(MssqlDriver.Response response) =>
        response.Error is null ? Assert.Single(Assert.Single(response.Recordsets).Rows).GetProperty("v").GetString() : null;

    [Fact]
    public async Task A_value_sent_is_accepted_exactly_where_the_server_keeps_its_places_and_by_both_libraries_alike()
    {
        var seed = Seed;
        var random = new Random(seed);
        var types = Types(random);
        List<Sent> sent =
        [
            .. types.SelectMany(t => Values(random, t).Select(v => new Sent(t, v, Json: false))),
            .. types.SelectMany(t => Values(random, t).Select(v => new Sent(t, v, Json: true))),
        ];

        var (zod, valibot) = await Run(types, sent);

        var wrong = new List<string>();
        var (accepted, refused) = (0, 0);
        foreach (var (s, z, v) in sent.Zip(zod, valibot))
        {
            var shortest = s.Value.ToString("R", CultureInfo.InvariantCulture);
            var arrived = Arrived(z);
            var kept = arrived is not null && ExactNumber.Same(arrived, shortest);
            if (z.Accepted != v.Accepted)
                wrong.Add($"{z.Name}: Zod {(z.Accepted == true ? "accepts" : "refuses")} it and Valibot doesn't agree");
            if (z.Accepted == true)
                accepted++;
            else
                refused++;

            // Text with an exponent in JSON is refused by the conversion (error 8114), aloud, not changed. A value past the type's range
            // (8115) never gets there.
            var aloud = s.Json && z.Error?.Number == 8114;
            if (z.Accepted == true ? !kept && !aloud : kept)
                wrong.Add($"{z.Name}: {(z.Accepted == true ? "accepted" : "refused")}, and it arrives as {arrived ?? $"error {z.Error?.Code} {z.Error?.Number}"}");
        }

        Assert.True(wrong.Count == 0, $"Seed {seed}: {wrong.Count} of {sent.Count} wrong, the first:\n{string.Join('\n', wrong.Take(20))}");
        Assert.True(accepted > sent.Count / 10 && refused > sent.Count / 10, $"Seed {seed}: {accepted} accepted and {refused} refused, too few of one to say anything.");
    }

    /// <summary>The whole number of units of the last place nearest the ends of the type: no value it holds is further from zero.</summary>
    private static BigInteger Most(DecimalType type) =>
        type.Sql switch { "money" => long.MaxValue, "smallmoney" => int.MaxValue, _ => BigInteger.Pow(10, type.Precision) - 1 };

#pragma warning disable CA5394 // Seeded, as above.

    /// <summary>
    /// Numbers JavaScript writes as a value <paramref name="type"/> holds exactly, half of them of all its digits, where a double's
    /// whole number of the last place is the least likely to be the value's. Every one is one the schemas must accept.
    /// </summary>
    private static List<double> Held(Random random, DecimalType type)
    {
        var most = Most(type);
        var length = most.ToString(CultureInfo.InvariantCulture).Length;
        List<BigInteger> units = [BigInteger.Zero, BigInteger.One, most, -most];
        for (var k = 0; k < 80; k++)
        {
            var digits = string.Concat(Enumerable.Range(0, k % 2 == 0 ? length : random.Next(1, length + 1)).Select(_ => (char)('0' + random.Next(10))));
            units.Add(BigInteger.Parse(digits, CultureInfo.InvariantCulture) * (random.Next(2) == 0 ? 1 : -1));
        }

        return
        [
            .. units.Select(u => double.Parse($"{u.ToString(CultureInfo.InvariantCulture)}e-{type.Scale.ToString(CultureInfo.InvariantCulture)}", NumberStyles.Float, CultureInfo.InvariantCulture))
                .Where(v => ExactNumber.Units(ExactNumber.Plain(v), type.Scale) is { } held && BigInteger.Abs(held) <= most)
                .Distinct(),
        ];
    }

#pragma warning restore CA5394

    /// <summary>
    /// Every number a decimal or <c>money</c> holds, of any size, arrives as JavaScript writes it: as a parameter, as an <c>OUTPUT</c>
    /// parameter's input, whose value comes back as the number sent, and as a table-valued parameter's column, through the functions
    /// generated over either library. NULL goes and comes back as NULL. The types have 15 digits and 16 at no places, some and all:
    /// the sizes either side of the line past which a number is sent as text
    /// (docs/decisions/0204-a-number-sent-to-a-decimal-is-its-shortest-text.md).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Every_number_a_decimal_holds_arrives_as_it_is_written_and_comes_back_the_same(bool valibot)
    {
        var token = TestContext.Current.CancellationToken;
        var random = new Random(Seed);
        var types = Types(random);
        string[] tableTypes = [.. types.Select(t => $"CREATE TYPE shop.list_{t.Name} AS TABLE (id int NOT NULL PRIMARY KEY, v {t.Sql} NULL);")];
        string[] procedures =
        [
            .. types.SelectMany(t => new[]
            {
                t.Take,
                $"CREATE PROCEDURE shop.keep_{t.Name} @v {t.Sql} OUTPUT AS SELECT CONVERT(nvarchar(max), @v{t.Style}) AS v;",
                $"CREATE PROCEDURE shop.list_all_{t.Name} @rows shop.list_{t.Name} READONLY AS SELECT CONVERT(nvarchar(max), v{t.Style}) AS v FROM @rows ORDER BY id;",
            }),
        ];
        var document = InferProcedure.Infer("shop.*", [("schema.sql", "CREATE SCHEMA shop;"), .. tableTypes.Concat(procedures).Select((t, i) => ($"{i}.sql", t))]);
        string Function(string id) => document.Objects.Single(o => o.Id == id).Name is var name ? char.ToLowerInvariant(name[0]) + name[1..] : "";

        var calls = new List<(GeneratedFunctions.Call Call, double?[] Values)>();
        foreach (var type in types)
        {
            double?[] held = [null, .. Held(random, type).Select(v => (double?)v)];
            Assert.True(held.Length > (type.Precision < 3 ? 10 : 40), $"Seed {Seed}: only {held.Length} values of {type.Sql}.");
            foreach (var (how, id) in new[] { ("sent", $"shop.take_{type.Name}"), ("in and back", $"shop.keep_{type.Name}") })
                calls.AddRange(held.Select(v => (new GeneratedFunctions.Call($"{v?.ToString("R", CultureInfo.InvariantCulture) ?? "NULL"} {how}, {type.Sql}", Function(id), new Dictionary<string, object?> { ["v"] = v }), new[] { v })));
            var rows = held.Select((v, i) => new Dictionary<string, object?> { ["id"] = i, ["v"] = v }).ToList();
            calls.Add((new GeneratedFunctions.Call($"a table, {type.Sql}", Function($"shop.list_all_{type.Name}"), new Dictionary<string, object?> { ["rows"] = rows }), held));
        }

        await using var database = await server.ScratchAsync();
        await database.ExecuteAsync("CREATE SCHEMA shop;", token);
        foreach (var type in tableTypes)
            await database.ExecuteAsync(type, token);
        var responses = await GeneratedFunctions.RunAsync(server, document, procedures, [.. calls.Select(c => c.Call)], token, committed: database, valibot: valibot);

        var wrong = calls.Zip(responses).SelectMany(pair => Wrong(pair.First.Values, pair.Second).Select(w => $"{pair.Second.Name}: {w}")).ToList();
        Assert.True(wrong.Count == 0, $"Seed {Seed}: {wrong.Count} wrong, the first:\n{string.Join('\n', wrong.Take(20))}");
    }

    /// <summary>Each value of a call that didn't arrive as its shortest text says, or that came back as another number.</summary>
    private static IEnumerable<string> Wrong(double?[] sent, GeneratedFunctions.Response response)
    {
        if (response.Value is not { } value)
            return [$"{response.Error?.Name} {response.Error?.Number} {response.Error?.Message}"];
        var output = value.ValueKind == JsonValueKind.Object ? value.GetProperty("output").GetProperty("v") : (JsonElement?)null;
        var rows = (output is null ? value : value.GetProperty("result")).EnumerateArray().Select(r => r.GetProperty("v").GetString()).ToList();
        if (rows.Count != sent.Length)
            return [$"{rows.Count} rows of {sent.Length}"];
        var arrived = sent.Zip(rows).Where(p => p.First is { } v ? p.Second is null || !ExactNumber.Same(p.Second, ExactNumber.Plain(v)) : p.Second is not null)
            .Select(p => $"{p.First?.ToString("R", CultureInfo.InvariantCulture) ?? "NULL"} arrives as {p.Second ?? "NULL"}");
        double? back = output is { ValueKind: JsonValueKind.Number } number ? number.GetDouble() : null;
        return output is null || back == sent[0] ? arrived : arrived.Append($"it comes back as {output}");
    }
}
