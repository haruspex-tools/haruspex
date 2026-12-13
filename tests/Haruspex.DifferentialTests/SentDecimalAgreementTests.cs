using System.Globalization;
using System.Numerics;
using Haruspex.DifferentialTests.Server;
using Haruspex.Emit.Valibot;
using Haruspex.Emit.Zod;
using Haruspex.Ir;

namespace Haruspex.DifferentialTests;

/// <summary>
/// The check of a decimal's places on what is sent agrees with the server, on values from a seed, which
/// <c>HARUSPEX_SENT_DECIMAL_SEED</c> sets (6202 when unset) and every failure names: each is given to the parameters' schema of the
/// Zod module and of the Valibot one, whose verdicts must be the same, and sent through the mssql driver as a parameter and, as
/// JSON, to <c>OPENJSON … WITH</c>. The types are decimals of every size (some of a precision and scale from the seed), money and smallmoney. The values
/// are weighted to where a check goes wrong: the double nearest a value on the step and its neighbours, half a step from it, and
/// values far smaller than a step.
/// </summary>
/// <remarks>
/// A value refused is one the server changes or refuses, and one accepted arrives as it was sent, as a parameter only below 2^51
/// units of the last place (<see cref="DriverKeeps"/>). Past that the driver's own arithmetic may change a value that is on the step,
/// which no check of places can see: <see cref="Past_two_to_the_51_units_of_the_last_place_the_driver_may_change_a_value_on_the_step"/>
/// observes it. JSON is sent as text, so there the sweep goes to every size the type holds.
/// Why: docs/decisions/0202-a-decimal-sent-is-held-to-its-places-exactly.md.
/// </remarks>
public class SentDecimalAgreementTests(SqlServerFixture server)
{
    /// <summary>The units of the last place below which the driver was observed to send every value on the step as it is.</summary>
    private static readonly BigInteger DriverKeeps = BigInteger.Pow(2, 51);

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
            new("decimal(15,4)", 15, 4),
            new("decimal(18,6)", 18, 6),
            new("decimal(19,0)", 19, 0),
            new("decimal(38,0)", 38, 0),
            new("decimal(38,10)", 38, 10),
            new("decimal(38,38)", 38, 38),
        ];
        while (types.Count < 20)
        {
            var precision = random.Next(1, 39);
            var scale = random.Next(0, precision + 1);
            if (!types.Exists(t => t.Precision == precision && t.Scale == scale))
                types.Add(new($"decimal({precision},{scale})", precision, scale));
        }

        return types;
    }

    /// <summary>Values near the steps of <paramref name="type"/>, each on one less than <paramref name="limit"/> units of the last place from zero.</summary>
    private static List<double> Values(Random random, DecimalType type, BigInteger limit)
    {
        var most = BigInteger.Min(limit, BigInteger.Pow(10, type.Precision)) - 2;
        if (type.Sql == "smallmoney")
            most = BigInteger.Min(most, int.MaxValue - 1);
        else if (type.Sql == "money")
            most = BigInteger.Min(most, 9_000_000_000_000_000_000);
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
            : new MssqlDriver.Typed("Decimal", sent.Value, [sent.Type.Precision, sent.Type.Scale]);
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
        var seed = Environment.GetEnvironmentVariable("HARUSPEX_SENT_DECIMAL_SEED") is { Length: > 0 } text ? int.Parse(text, CultureInfo.InvariantCulture) : 6202;
        var random = new Random(seed);
        var types = Types(random);
        List<Sent> sent =
        [
            .. types.SelectMany(t => Values(random, t, DriverKeeps).Select(v => new Sent(t, v, Json: false))),
            .. types.SelectMany(t => Values(random, t, BigInteger.Pow(10, t.Precision)).Select(v => new Sent(t, v, Json: true))),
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

            // Text with an exponent in JSON is refused by the conversion (error 8114), aloud; and the greatest values of a wide type are past it as
            // the nearest double, which the server refuses too (8115). Neither is changed.
            var aloud = s.Json && z.Error?.Number is 8114 or 8115;
            if (z.Accepted == true ? !kept && !aloud : kept)
                wrong.Add($"{z.Name}: {(z.Accepted == true ? "accepted" : "refused")}, and it arrives as {arrived ?? $"error {z.Error?.Code} {z.Error?.Number}"}");
        }

        Assert.True(wrong.Count == 0, $"Seed {seed}: {wrong.Count} of {sent.Count} wrong, the first:\n{string.Join('\n', wrong.Take(20))}");
        Assert.True(accepted > sent.Count / 10 && refused > sent.Count / 10, $"Seed {seed}: {accepted} accepted and {refused} refused, too few of one to say anything.");
    }

    /// <summary>
    /// A limit, as observed: the driver writes a decimal as <c>Math.round(value * 10 ** scale)</c>, in doubles, so from about 2^51
    /// units of the last place the digits it sends may not be the value's, though the value is on the step and both libraries accept
    /// it. The same value as JSON is sent as text, and arrives as it is.
    /// </summary>
    [Fact]
    public async Task Past_two_to_the_51_units_of_the_last_place_the_driver_may_change_a_value_on_the_step()
    {
        var wide = new DecimalType("decimal(38,30)", 38, 30);
        var price = new DecimalType("money", 19, 4, ", 2");
        List<Sent> sent = [new(wide, 0.1, false), new(price, 7827744917143.57, false), new(wide, 0.1, true), new(price, 7827744917143.57, true)];

        var (zod, valibot) = await Run([wide, price], sent);

        Assert.All(zod.Concat(valibot), r => Assert.True(r.Accepted, r.Name));
        Assert.Equal(
            ["0.100000000000000009025336901632", "7827744917143.5696", "0.100000000000000000000000000000", "7827744917143.5700"],
            zod.Select(Arrived));
    }
}
