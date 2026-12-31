using System.Globalization;
using System.Text.Json;
using Haruspex.DifferentialTests.Server;
using Haruspex.Ir;

namespace Haruspex.DifferentialTests;

/// <summary>
/// An <c>OUTPUT</c> parameter comes back as a column of its type does, and takes what an input one of its type takes: through the
/// functions generated over Zod and over Valibot, in processes whose time zones are not UTC, with the pool's <c>useUTC</c> on and off. The
/// dates and times are edges of each type and values from a seed, which <c>HARUSPEX_OUTPUT_DATE_SEED</c> sets (207 when unset) and every
/// failure names. Why: docs/decisions/0207-a-date-or-time-output-parameter-is-bound-as-its-own-type.md.
/// </summary>
public class OutputParameterTests(SqlServerFixture server)
{
    private static int Seed => Environment.GetEnvironmentVariable("HARUSPEX_OUTPUT_DATE_SEED") is { Length: > 0 } text ? int.Parse(text, CultureInfo.InvariantCulture) : 207;

    /// <summary>
    /// Zones a call runs in: west of UTC, where a date read as local midnight is the day before; east of it by a quarter of an hour; and
    /// one whose offset before 1972 had seconds, where the driver miscounts the days of its <c>SmallDateTime</c>. Every process starts in the
    /// last, since the driver takes the start of 1900 from the zone it loads in.
    /// </summary>
    private static readonly string[] Zones = ["America/New_York", "Asia/Kathmandu", "Africa/Monrovia"];

    private const string Schemas = "IF SCHEMA_ID(N'rota') IS NULL EXEC (N'CREATE SCHEMA rota');";

    /// <summary>A date or time type, or an alias of one, and the form its text takes.</summary>
    private sealed record DateType(string Sql, bool HasDay = true, bool HasClock = true, int Digits = 0, bool HasOffset = false)
    {
        public string Name => new([.. Sql.Select(c => char.IsAsciiLetterOrDigit(c) ? c : '_')]);
    }

    private static readonly DateType[] DateTypes =
    [
        new("date", HasClock: false),
        new("time(0)", HasDay: false),
        new("time(3)", HasDay: false, Digits: 3),
        new("time(7)", HasDay: false, Digits: 7),
        new("smalldatetime"),
        new("datetime", Digits: 3),
        new("datetime2(0)"),
        new("datetime2(3)", Digits: 3),
        new("datetime2(7)", Digits: 7),
        new("datetimeoffset(0)", HasOffset: true),
        new("datetimeoffset(4)", Digits: 4, HasOffset: true),
        new("datetimeoffset(7)", Digits: 7, HasOffset: true),
        new("rota.moment", Digits: 5),
    ];

    private const string Alias = "CREATE TYPE rota.moment FROM datetime2(5);";

    private static IrDocument Infer(IEnumerable<string> batches) =>
        InferProcedure.Infer("rota.*", [("schema.sql", "CREATE SCHEMA rota;"), .. batches.Select((b, i) => ($"{i}.sql", b))]);

    private static string Function(IrDocument document, string id) =>
        document.Objects.Single(o => o.Id == id).Name is var name ? char.ToLowerInvariant(name[0]) + name[1..] : "";

    private static Dictionary<string, object?> Params(params (string Key, object? Value)[] values) => values.ToDictionary(v => v.Key, v => v.Value);

    private async Task<IReadOnlyList<GeneratedFunctions.Response>> Run(IrDocument document, string[] batches, bool valibot, bool useUtc, IReadOnlyList<GeneratedFunctions.Call> calls) =>
        await GeneratedFunctions.RunAsync(server, document, [Schemas, .. batches], calls, TestContext.Current.CancellationToken, valibot: valibot, useUtc: useUtc, startZone: "Africa/Monrovia");

    private static string Shown(GeneratedFunctions.Response response) =>
        response.Error is { } error ? $"{error.Name} {error.Code} {error.Number} {error.Message} {string.Join("; ", error.Issues.Select(i => i.Message))}" : $"{response.Value}";

    private static string Compact(GeneratedFunctions.Response response) => response.Value is { } value ? JsonSerializer.Serialize(value) : Shown(response);

    private static JsonElement Row(GeneratedFunctions.Response response)
    {
        Assert.True(response.Value is not null, $"{response.Name}: {Shown(response)}");
        var value = response.Value.Value;
        return Assert.Single((value.ValueKind == JsonValueKind.Array ? value : value.GetProperty("result")).EnumerateArray());
    }

#pragma warning disable CA5394 // A seeded Random gives the same values on every run, which is the point; nothing here is secret.

    /// <summary>
    /// Texts of <paramref name="type"/>'s form, whatever a caller might write: the ends of the types, the days a clock changes and days that don't
    /// exist, with every count of digits. The parameters' schema says which of them may be sent.
    /// </summary>
    private static List<string> Texts(Random random, DateType type)
    {
        string[] days =
        [
            "0001-01-01", "0001-01-02", "0099-12-31", "1582-10-10", "1752-12-31", "1753-01-01", "1899-12-31", "1900-01-01", "1900-03-01", "1969-12-31",
            "1970-01-01", "1972-01-07", "2024-02-29", "2026-02-30", "2026-03-08", "2026-11-01", "2079-06-06", "2079-06-07", "9999-12-31",
        ];
        string[] clocks = ["00:00:00", "02:30:00", "12:00:00", "23:59:00", "23:59:59", "24:00:00"];
        string[] fractions = ["", ".0", ".9", ".99", ".997", ".999", ".0005", ".9999", ".00001", ".123456", ".0000001", ".1234567", ".9999999"];
        string[] offsets = ["Z", "+05:30", "-05:00", "+14:00", "-14:00", "-00:30", "+05:45", "+00:00", "+14:01", "-23:59"];

        string Any(string[] of) => of[random.Next(of.Length)];
        string Text(string day, string clock, string fraction, string offset) =>
            (type.HasDay ? day : "") + (type.HasDay && type.HasClock ? "T" : "") + (type.HasClock ? clock + fraction : "") + (type.HasOffset ? offset : "");

        List<string> texts =
        [
            .. days.SelectMany(d => new[] { Text(d, "00:00:00", "", Any(offsets)), Text(d, Any(clocks), Any(fractions), Any(offsets)), Text(d, "23:59:00", "", Any(offsets)) }),
            .. clocks.SelectMany(c => fractions.Select(f => Text(Any(days), c, f, Any(offsets)))),
            .. offsets.Select(o => Text("2026-11-16", Any(clocks), "", o)),
        ];
        for (var k = 0; k < 60; k++)
        {
            var day = new DateTime(1, 1, 1).AddDays(random.Next(k % 2 == 0 ? 3_652_059 : 65_000) + (k % 2 == 0 ? 0 : 693_595)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var clock = $"{random.Next(24):00}:{random.Next(60):00}:{(type.Sql == "smalldatetime" ? 0 : random.Next(60)):00}";
            var fraction = type.Digits == 0 ? "" : $".{random.Next(10_000_000):0000000}"[..(random.Next(type.Digits) + 2)];
            if (type.Sql == "datetime" && fraction.Length == 4)
                fraction = fraction[..3] + "037"[random.Next(3)];
            var offset = random.Next(-14 * 60, (14 * 60) + 1);
            texts.Add(Text(day, clock, fraction, $"{(offset < 0 ? '-' : '+')}{Math.Abs(offset) / 60:00}:{Math.Abs(offset) % 60:00}"));
        }

        return [.. texts.Distinct()];
    }

#pragma warning restore CA5394

    /// <summary>
    /// Whatever the parameters' schema takes arrives as the server makes it of its text, which is how an input parameter is sent: the same
    /// value, whole, or an error where that is an error. What comes back is the date a column of the type gives, its digits past a
    /// millisecond with it, and with <c>useUTC</c> on, that instant in UTC.
    /// </summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task A_date_or_time_arrives_as_its_text_does_and_comes_back_as_a_column_does(bool valibot, bool useUtc)
    {
        var random = new Random(Seed);
        string[] batches =
        [
            Alias,
            .. DateTypes.SelectMany(t => new[]
            {
                $"CREATE PROCEDURE rota.take_{t.Name} @v {t.Sql} AS SELECT CONVERT(varchar(50), @v, 121) AS arrived;",
                $"CREATE PROCEDURE rota.keep_{t.Name} @v {t.Sql} OUTPUT AS SELECT CONVERT(varchar(50), @v, 121) AS arrived, @v AS held;",
            }),
        ];
        var document = Infer(batches);
        var sent = DateTypes.SelectMany(t => Texts(random, t).Select((text, i) => (Type: t, Text: text, Zone: Zones[i % Zones.Length]))).ToList();
        GeneratedFunctions.Call Call(string how, DateType type, string text, string zone) =>
            new($"{how} {text} as {type.Sql} in {zone}", Function(document, $"rota.{how}_{type.Name}"), Params(("v", text)), TimeZone: zone);

        var responses = await Run(document, batches, valibot, useUtc, [.. sent.SelectMany(s => new[] { Call("take", s.Type, s.Text, s.Zone), Call("keep", s.Type, s.Text, s.Zone) })]);

        var wrong = new List<string>();
        var (kept, refused) = (new Dictionary<DateType, int>(), new Dictionary<DateType, int>());
        foreach (var (s, pair) in sent.Zip(responses.Chunk(2)))
        {
            var (take, keep) = (pair[0], pair[1]);
            if (take.Error is not null || keep.Error is not null)
            {
                refused[s.Type] = refused.GetValueOrDefault(s.Type) + 1;
                if (take.Error?.Name != keep.Error?.Name)
                    wrong.Add($"{keep.Name}: {Shown(keep)}, and as an input one: {Shown(take)}");

                // The schema refuses what the type can't hold, so the driver never does.
                if (keep.Error?.Code == "EPARAM")
                    wrong.Add($"{keep.Name}: {Shown(keep)}");
                continue;
            }

            kept[s.Type] = kept.GetValueOrDefault(s.Type) + 1;
            var row = Row(keep);
            var (expected, arrived) = (Row(take).GetProperty("arrived").GetString()!, row.GetProperty("arrived").GetString());
            if (arrived != expected)
                wrong.Add($"{keep.Name}: it arrives as {arrived}, and as an input one, {expected}");
            var (back, past) = (keep.Value!.Value.GetProperty("output").GetProperty("v").GetString()!, keep.Past!["output.v"]);
            var (held, heldPast) = (row.GetProperty("held").GetString(), keep.Past!["result.0.held"]);
            if ((back, past) != (held, heldPast))
                wrong.Add($"{keep.Name}: it comes back as {back} and {past}, and the column as {held} and {heldPast}");
            if (useUtc && Instant(back).AddTicks(past) != Instant(s.Type.HasDay ? expected : $"1970-01-01 {expected}"))
                wrong.Add($"{keep.Name}: it comes back as {back} and {past}, and it is {expected}");
        }

        Assert.True(wrong.Count == 0, $"Seed {Seed}: {wrong.Count} wrong of {sent.Count}, the first:\n{string.Join('\n', wrong.Take(20))}");
        Assert.All(DateTypes, t => Assert.True(kept.GetValueOrDefault(t) >= 30 && refused.GetValueOrDefault(t) >= 1, $"Seed {Seed}: {kept.GetValueOrDefault(t)} of {t.Sql} kept and {refused.GetValueOrDefault(t)} refused, too few to say anything."));

        static DateTime Instant(string text) =>
            DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).UtcDateTime;
    }

    /// <summary>What the procedure sets comes back, over a value sent, over NULL and where the parameter is left out, which has no key then; and so does NULL.</summary>
    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public async Task A_date_or_time_the_procedure_sets_comes_back_and_so_does_null(bool valibot, bool useUtc)
    {
        string[] batches = [Alias, .. DateTypes.Select(t => $"CREATE PROCEDURE rota.set_{t.Name} @v {t.Sql} = NULL OUTPUT, @to varchar(50) = NULL AS SET @v = @to; SELECT @v AS held;")];
        var document = Infer(batches);
        var calls = new List<GeneratedFunctions.Call>();
        foreach (var type in DateTypes)
        {
            // The server converts this text in the procedure, where time and date each take their part of it.
            const string To = "2026-11-17T21:05:00";
            var from = (type.HasDay ? "2026-11-16" : "") + (type.HasDay && type.HasClock ? "T" : "") + (type.HasClock ? "08:30:00" : "") + (type.HasOffset ? "+05:30" : "");
            foreach (var (how, values) in new[]
            {
                ("changed", Params(("v", from), ("to", To))), ("set from NULL", Params(("v", null), ("to", To))), ("set to NULL", Params(("v", from))),
                ("left NULL", Params(("v", null))), ("left out", Params(("to", To))),
            })
            {
                calls.Add(new($"{type.Sql} {how}", Function(document, $"rota.set_{type.Name}"), values, TimeZone: "America/New_York"));
            }
        }

        var responses = await Run(document, batches, valibot, useUtc, calls);

        Assert.All(responses, response =>
        {
            var held = Row(response).GetProperty("held").GetString();
            Assert.Equal(response.Name.EndsWith("NULL", StringComparison.Ordinal) && !response.Name.EndsWith("from NULL", StringComparison.Ordinal), held is null);
            var output = response.Value!.Value.GetProperty("output");
            if (response.Name.EndsWith("left out", StringComparison.Ordinal))
                Assert.Empty(output.EnumerateObject());
            else
                Assert.Equal((response.Name, held), (response.Name, Assert.Single(output.EnumerateObject()).Value.GetString()));
        });
    }

    /// <summary>
    /// A value the type can't hold, a year before 1, an instant outside the years 1 to 9999 in UTC or an offset past 14 hours, is refused by the schema before the
    /// connection is touched: the caller's transaction takes the next call and holds what came before.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_value_out_of_range_is_refused_and_the_caller_s_transaction_goes_on(bool valibot)
    {
        string[] batches =
        [
            "CREATE TABLE rota.seen (id int NOT NULL);",
            "CREATE PROCEDURE rota.note AS INSERT rota.seen (id) VALUES (1); SELECT COUNT(*) AS n FROM rota.seen;",
            "CREATE PROCEDURE rota.keep @v datetimeoffset(7) OUTPUT AS SELECT 1 AS n;",
        ];
        var responses = await Run(
            Infer(batches),
            batches,
            valibot,
            useUtc: true,
            [new("before", "note"), new("early", "keep", Params(("v", "0001-01-01T00:00:00+14:00"))), new("late", "keep", Params(("v", "9999-12-31T23:59:59-14:00"))), new("far", "keep", Params(("v", "2026-11-16T08:30:00+15:00"))), new("after", "note"),
                new("first", "keep", Params(("v", "0001-01-01T14:00:00+14:00"))), new("last", "keep", Params(("v", "9999-12-31T09:59:59.9999999-14:00"))), new("last minute", "keep", Params(("v", "9999-12-31T23:58:59.9999999-00:01")))]);

        Assert.Equal(1, Row(responses[0]).GetProperty("n").GetInt32());
        Assert.All(responses.Skip(1).Take(3), refused => Assert.Equal((refused.Name, "HaruspexParameterError"), (refused.Name, refused.Error?.Name)));
        Assert.Equal(2, Row(responses[4]).GetProperty("n").GetInt32());

        // The first and the last instants the type holds are taken.
        Assert.All(responses.Skip(5), taken => Assert.Equal((taken.Name, null), (taken.Name, taken.Error?.Message)));
    }

    /// <summary>The other scalar types, and an alias of one: what each is sent, as JSON, and what the procedure sets it to, as SQL. The money is one the
    /// driver reads whole in a column too: it reads a great one there as a number of more places.</summary>
    private static readonly (string Type, string Sent, string Set)[] Others =
    [
        ("bigint", "\"9007199254740993\"", "-9223372036854775808"),
        ("int", "7", "-8"),
        ("smallint", "7", "-8"),
        ("tinyint", "7", "255"),
        ("bit", "true", "0"),
        ("decimal(9,2)", "1.25", "-9999999.99"),
        ("decimal(38,30)", "0.1", "0.2"),
        ("money", "12.3456", "-0.0001"),
        ("smallmoney", "1.0001", "-0.0001"),
        ("float", "0.1", "1e300"),
        ("real", "0.5", "0.25"),
        ("char(5)", "\"ab\"", "'cd'"),
        ("varchar(5)", "\"ab \"", "'cd '"),
        ("varchar(max)", "\"ab\"", "REPLICATE(CONVERT(varchar(max), 'x'), 9000)"),
        ("nchar(5)", "\"ab\"", "N'ŵd'"),
        ("nvarchar(5)", "\"ŵ\"", "N'ŷ '"),
        ("nvarchar(max)", "\"ŵ\"", "REPLICATE(CONVERT(nvarchar(max), N'ŵ'), 5000)"),
        ("sysname", "\"ab\"", "N'cd'"),
        ("binary(4)", "{\"bytes\":\"AQI=\"}", "0x03"),
        ("varbinary(4)", "{\"bytes\":\"AQI=\"}", "0x03"),
        ("varbinary(max)", "{\"bytes\":\"AQI=\"}", "0x030405"),
        ("rowversion", "{\"bytes\":\"AAAAAAAAAQI=\"}", "0x0000000000000304"),
        ("uniqueidentifier", "\"0f8fad5b-d9cb-469f-a165-70867728950e\"", "'7c9e6679-7425-40de-944b-e07fc1f90ae7'"),
        ("vector(3)", "[1,2,3]", "'[0.5,0.25,-1]'"),
        ("rota.places", "7", "8"),
    ];

    /// <summary>Every other type a function can bind as an <c>OUTPUT</c> parameter, in and back: what it is sent, what it is set to, and NULL each way.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Any_other_type_comes_back_as_a_column_does(bool valibot)
    {
        await server.RequireAsync();
        var others = Others.Where(t => server.HasAllIn(t.Type)).ToArray();
        string[] batches =
        [
            "CREATE TYPE rota.places FROM int;",
            .. others.SelectMany((t, i) => new[]
            {
                $"CREATE PROCEDURE rota.keep_{i} @v {t.Type} OUTPUT AS SELECT @v AS held;",
                $"CREATE PROCEDURE rota.change_{i} @v {t.Type} OUTPUT AS SET @v = CASE WHEN @v IS NULL THEN {t.Set} END; SELECT @v AS held;",
            }),
        ];
        var document = Infer(batches);
        var calls = others.SelectMany((t, i) =>
        {
            var (keep, change) = (Function(document, $"rota.keep_{i}"), Function(document, $"rota.change_{i}"));
            var (sent, nothing) = (Params(("v", JsonDocument.Parse(t.Sent).RootElement)), Params(("v", null)));
            return new GeneratedFunctions.Call[] { new($"{t.Type} kept", keep, sent), new($"{t.Type} set", change, nothing), new($"{t.Type} kept NULL", keep, nothing), new($"{t.Type} set to NULL", change, sent) };
        }).ToList();

        var responses = await Run(document, batches, valibot, useUtc: true, calls);

        Assert.All(responses, response =>
        {
            var held = Row(response).GetProperty("held");
            Assert.Equal(response.Name.EndsWith("NULL", StringComparison.Ordinal), held.ValueKind == JsonValueKind.Null);
            var output = response.Value!.Value.GetProperty("output").GetProperty("v");
            Assert.True(JsonElement.DeepEquals(held, output), $"{response.Name}: it comes back as {output}, and the column as {held}");
        });
    }

    /// <summary>
    /// The types no driver type is known to receive, each with a default that fits it and the value the procedure sets, which is lost.
    /// </summary>
    private static readonly (string Type, string Default, string Set)[] NotReceived =
    [
        ("xml", "NULL", "N'<a/>'"),
        ("xml", "N'<b/>'", "N'<a/>'"),
        ("json", "NULL", "N'{}'"),
        ("json", "N'[]'", "N'{}'"),
        ("sql_variant", "NULL", "1"),
        ("sql_variant", "bare", "1"),
        ("rota.anything", "0x01", "1"),
        ("hierarchyid", "NULL", "'/1/'"),
        ("hierarchyid", "'/2/'", "'/1/'"),
        ("geography", "NULL", "'POINT(1 1)'"),
        ("geography", "'POINT(2 2)'", "'POINT(1 1)'"),
        ("geometry", "NULL", "'POINT(1 1)'"),
        ("geometry", "'POINT(2 2)'", "'POINT(1 1)'"),
        ("text", "NULL", "'a'"),
        ("ntext", "N'b'", "N'a'"),
    ];

    /// <summary>
    /// A call without the parameter applies its default, NULL or not, and hands back the result sets, the other <c>OUTPUT</c> parameters and the
    /// return code; a value for it, or NULL, is refused before the connection is touched. Why: docs/decisions/0208-an-output-parameter-that-can-t-be-received-is-left-out-where-it-has-a-default.md.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Every_type_the_driver_can_t_receive_may_be_left_out_where_it_has_a_default(bool valibot)
    {
        await server.RequireAsync();
        var notReceived = NotReceived.Where(t => server.HasAllIn(t.Type)).ToArray();
        string[] batches =
        [
            "CREATE TYPE rota.anything FROM sql_variant;",
            .. notReceived.Select((t, i) => $"""
                CREATE PROCEDURE rota.tell_{i} @colour nvarchar(20), @log {t.Type} = {t.Default} OUTPUT, @n int OUTPUT, @spare int = 4 OUTPUT AS
                SELECT @colour AS colour, IIF(@log IS NULL, 1, 0) AS without;
                SET @log = {t.Set}; SET @n = 7; SET @spare += 1;
                SELECT @spare AS spare;
                RETURN 3;
                """),
        ];
        var document = Infer(batches);
        var calls = notReceived.SelectMany((t, i) =>
        {
            var function = Function(document, $"rota.tell_{i}");
            return new GeneratedFunctions.Call[]
            {
                new($"{t.Type} = {t.Default} left out", function, Params(("colour", "red"), ("spare", 8))),
                new($"{t.Type} = {t.Default} alone", function, Params(("colour", "red"))),
                new($"{t.Type} = {t.Default} given", function, Params(("colour", "red"), ("log", t.Type == "json" ? "{}" : "<a/>")), Db: "untouchable"),
                new($"{t.Type} = {t.Default} given NULL", function, Params(("colour", "red"), ("log", null)), Db: "untouchable"),
            };
        }).ToList();

        var responses = await Run(document, batches, valibot, useUtc: true, calls);

        foreach (var ((type, @default, _), four) in notReceived.Zip(responses.Chunk(4)))
        {
            var without = @default == "NULL" ? 1 : 0;
            Assert.Equal(
                (type, $$"""{"result1":[{"colour":"red","without":{{without}}}],"result2":[{"spare":9}],"output":{"n":7,"spare":9},"returnValue":3}"""),
                (type, Compact(four[0])));
            Assert.Equal(
                (type, $$"""{"result1":[{"colour":"red","without":{{without}}}],"result2":[{"spare":5}],"output":{"n":7},"returnValue":3}"""),
                (type, Compact(four[1])));
            Assert.All(four.Skip(2), refused => Assert.Equal((refused.Name, "HaruspexParameterError", "log"), (refused.Name, refused.Error?.Name, string.Join(".", refused.Error?.Issues.Single().Path ?? []))));
        }
    }

    /// <summary>
    /// The server takes a procedure whose default doesn't fit its type, or is one the body refuses, and fails each call that leaves the parameter out with its own error. The
    /// IR holds no default, so the function is written, and HAR5206 says that the default applies, not that the call works.
    /// </summary>
    [Theory]
    [InlineData("xml", "N'<a>'", 9400)]
    [InlineData("json", "bare", 13609)]
    [InlineData("hierarchyid", "'bare'", 8114)]
    [InlineData("geography", "'bare'", 8114)]
    [InlineData("xml", "NULL", 50000)]
    public async Task A_default_that_can_t_be_used_fails_the_call_that_leaves_the_parameter_out_with_the_server_s_error(string type, string @default, int error)
    {
        await server.NeedsAnyInAsync($"DECLARE @log {type}");
        string[] batches =
        [
            $"CREATE PROCEDURE rota.tell @log {type} = {@default} OUTPUT AS IF @log IS NULL THROW 50000, N'No log.', 1; SELECT 1 AS n;",
        ];

        var response = Assert.Single(await Run(Infer(batches), batches, valibot: false, useUtc: true, [new("left out", "tell")]));

        Assert.Equal((true, error), (response.Error?.IsRequestError, response.Error?.Number));
    }

    /// <summary>
    /// A CLR procedure's parameter takes a default only of a type that isn't large: none for <c>xml</c> (1096), and one for <c>sql_variant</c>,
    /// with which the call that leaves it out runs. A cursor and a numbered procedure past the first take none either way.
    /// </summary>
    [Fact]
    public async Task A_clr_procedure_s_variant_may_be_left_out_and_its_xml_takes_no_default()
    {
        await using var clr = await server.ClrAsync();
        Assert.Equal(1096, await clr.ErrorAsync("CREATE PROCEDURE dbo.report_xml @log xml = NULL OUTPUT AS EXTERNAL NAME Shelf.[Shelf].ReportXml;"));
        await clr.ExecuteAsync("CREATE PROCEDURE dbo.report_xml @log xml OUTPUT AS EXTERNAL NAME Shelf.[Shelf].ReportXml;");
        await clr.ExecuteAsync("CREATE PROCEDURE dbo.report @log sql_variant = NULL OUTPUT, @n int OUTPUT AS EXTERNAL NAME Shelf.[Shelf].Report;");
        Assert.Equal("n: 7", (await clr.CallAsync("DECLARE @n int; EXEC dbo.report @n = @n OUTPUT; SELECT @n AS n;")).ToString());

        Assert.Equal(102, await clr.ErrorAsync("CREATE PROCEDURE dbo.walk @log cursor VARYING = NULL OUTPUT AS SELECT 1 AS n;"));
        await clr.ExecuteAsync("CREATE PROCEDURE dbo.pair AS SELECT 1 AS n;");
        Assert.Equal(2003, await clr.ErrorAsync("CREATE PROCEDURE dbo.pair;2 @log xml = NULL OUTPUT AS SELECT 2 AS n;"));
    }
}
