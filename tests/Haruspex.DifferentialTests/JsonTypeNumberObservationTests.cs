using System.Data;
using System.Globalization;
using System.Text.Json.Nodes;
using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What SQL Server's <c>json</c> type keeps of a number, observed on SQL Server 2025 RTM-CU10: by the rules <see cref="JsonTypeNumbers"/>
/// states, however the number is written. Alike at compatibility levels 160 and 170, under each
/// session option that bears on numbers, through a <c>json</c> parameter sent as <c>nvarchar(max)</c> as the generated function sends it
/// and in the server's own conversion, in an object, an array and nested. The generated check is tested against those rules, so they
/// are held to each row here. An <c>nvarchar(max)</c> parameter keeps every number as written.
/// Why: docs/decisions/0195-a-json-parameter-s-numbers-are-checked-as-the-json-type-keeps-them.md and
/// docs/decisions/0214-a-json-number-is-judged-by-what-the-type-keeps-of-it.md.
/// </summary>
public class JsonTypeNumberObservationTests(SqlServerFixture server)
{
    /// <summary>Each number sent and what the type keeps of it; null where it refuses it, with error 13648 past 128 characters and 1007 otherwise.</summary>
    private static readonly (string Sent, string? Kept)[] Rows =
    [
        ("1e-11", "0.0000000000"),
        ("-1e-11", "0.0000000000"),
        ("5e-324", "0.0000000000"),
        ("4.9999999999999995e-11", "0.0000000000"),
        ("5e-11", "0.0000000001"),
        ("1e-10", "0.0000000001"),
        ("1.5e-10", "0.0000000001"),
        ("2.5e-10", "0.0000000003"),
        ("1.234e-7", "0.0000001234"),
        ("1.2345678901e-7", "0.0000001235"),
        ("-1.5e-7", "-0.0000001500"),
        ("9.999999999999997e-7", "0.0000010000"),
        ("1E-11", "0.0000000000"),
        ("1e+5", "100000.0000000000"),
        ("0.000001", "0.000001"),
        ("999999999999999900000", "999999999999999900000"),
        ("1.50", "1.50"),
        ("-0", "0"),
        ("1e+21", "1000000000000000000000.0000000000"),
        ("1e+23", "99999999999999991611392.0000000000"),
        ("1e+27", "1000000000000000013287555072.0000000000"),
        ("9.999999999999997e+27", "9999999999999997384096481280.0000000000"),
        ("1e+28", "9999999999999999583119736832.0000000000"),
        ("-1e+28", "-9999999999999999583119736832.0000000000"),
        ("1.0000000000000002e+28", null),
        ("-1.0000000000000002e+28", null),
        ("1e+29", null),
        ("1e+37", null),
        ("1.7976931348623157e+308", null),

        // Zeros and places are no part of the value: what is kept is the double's.
        ("1.00000000000e-1", "0.1000000000"),
        ("1000000e-11", "0.0000100000"),
        ("123456789012e-12", "0.1234567890"),
        ("0.00000000001e1", "0.0000000001"),
        ("1.23456789012e0", "1.2345678901"),
        ("12345.6789e3", "12345678.9000000004"),
        ("1e-400", "0.0000000000"),
        ("0e400", "0.0000000000"),
        ("-0.00", "0.00"),

        // Without an exponent: 38 digits are kept as written, and more are rounded as written, not as a double.
        ("0.00000000000000000000000000000000000001", "0.00000000000000000000000000000000000001"),
        ("0.000000000000000000000000000000000000001", "0.0000000000"),
        ("1.00000000000000000000000000000000000000", "1.0000000000"),
        ("0.12345678915000000000000000000000000000000", "0.1234567892"),
        ("0.12345678915e0", "0.1234567891"),
        ("99999999999999999999999999999999999999", "99999999999999999999999999999999999999"),
        ("100000000000000000000000000000000000000", null),
        ("10000000000000000000000000000.0000000000", "9999999999999999583119736832.0000000000"),
        ("4951760157141521649352310784.00000000001", "4951760157141521649352310784.0000000000"), // Now halfway between two doubles.
        ("4951760157141522748863938559.99999999996", "4951760157141522748863938560.0000000000"),

        // Halfway between two doubles: the one nearer zero, whichever is even.
        ("3.8e+22", "37999999999999995805696.0000000000"),
        ("9.5e+21", "9499999999999998951424.0000000000"),
        ("-9.5e+21", "-9499999999999998951424.0000000000"),
        ("3.80000000000000000000000000e+22", "37999999999999995805696.0000000000"), // Zeros at the end aren't counted.
        ("95000000000000000000000000e-4", "9499999999999998951424.0000000000"),
        ("9007199254740993e0", "9007199254740992.0000000000"),
        ("9007199254740995e0", "9007199254740994.0000000000"),
        ("9007199254740993001e-3", "9007199254740994.0000000000"),

        // 128 characters, and 129.
        ("1.000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000", "1.0000000000"),
        ("1.0000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000", null),
        ("1.000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000e-1", "0.1000000000"),
        ("1.0000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000e-1", null),
    ];

    /// <summary>The sessions: the default, and each option that bears on numbers set against it.</summary>
    private static readonly string[] Sessions =
    [
        "",
        "SET ANSI_WARNINGS OFF; SET ARITHABORT OFF;",
        "SET NUMERIC_ROUNDABORT ON;",
        "SET NUMERIC_ROUNDABORT ON; SET ARITHABORT ON;",
        "SET ARITHIGNORE ON; SET ARITHABORT OFF; SET ANSI_WARNINGS OFF;",
        "SET LANGUAGE Deutsch;",
    ];

    /// <summary>Where the number goes in the text: an object's value, an array's item, and nested.</summary>
    private static readonly (string Before, string After)[] Places = [("{\"v\":", "}"), ("[", "]"), ("{\"a\":[1,{\"v\":", "}]}")];

    private const string KeepText = "CREATE PROCEDURE dbo.keep_text @j nvarchar(max) AS SELECT @j AS kept;";

    private const string Procedures = $"""
        CREATE PROCEDURE dbo.keep @j json AS SELECT CAST(@j AS nvarchar(max)) AS kept;
        GO
        {KeepText}
        """;

    [Fact]
    public void The_rule_the_check_is_tested_against_gives_each_row()
    {
        foreach (var (sent, kept) in Rows)
            Assert.Equal((sent, kept), (sent, Assert.Single(JsonTypeNumbers.MayKeep(sent))));
    }

    [Fact]
    public async Task A_json_parameter_keeps_rewrites_or_refuses_each_number_alike_at_levels_160_and_170_whatever_the_session()
    {
        await server.NeedsAsync(ServerFeature.JsonType);
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        foreach (var batch in Procedures.Split("\nGO\n"))
            await scratch.ExecuteAsync(batch, token);
        var wrong = new List<string>();
        foreach (var level in server.Levels(160, 170))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level.ToString(CultureInfo.InvariantCulture)};", token);
            foreach (var session in Sessions)
            {
                await using var connection = await scratch.OpenAsync(token);
                if (session.Length > 0)
                {
                    await using var set = connection.CreateCommand();
#pragma warning disable CA2100 // The test's own batch.
                    set.CommandText = session;
#pragma warning restore CA2100
                    await set.ExecuteNonQueryAsync(token);
                }

                foreach (var (sent, expected) in Rows)
                {
                    foreach (var (before, after) in Places)
                    {
                        var kept = await CallAsync(connection.CreateCommand(), "dbo.keep", before + sent + after, token);
                        var want = expected is null ? Refusal(sent) : before + expected + after;
                        if (kept != want)
                            wrong.Add($"level {level.ToString(CultureInfo.InvariantCulture)}, {(session.Length == 0 ? "default session" : session)}: {before}{sent}{after} gave {kept}, not {want}");
                    }
                }
            }
        }

        Assert.True(wrong.Count == 0, string.Join('\n', wrong));
    }

    [Fact]
    public async Task An_nvarchar_parameter_keeps_every_number_as_written()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync(KeepText, token);
        await using var connection = await scratch.OpenAsync(token);
        foreach (var (sent, _) in Rows)
            Assert.Equal("{\"v\":" + sent + "}", await CallAsync(connection.CreateCommand(), "dbo.keep_text", "{\"v\":" + sent + "}", token));
    }

    /// <summary>
    /// The rule holds for the doubles each side of each boundary and of each number where the rule changes, and for random ones, which
    /// <c>HARUSPEX_JSON_NUMBER_SEED</c> sets (6195 when unset): each converted to the type by the server, written as .NET's shortest
    /// round-trip text, which the type reads as JSON.stringify's; and for numbers written in every other way
    /// (<see cref="JsonNumberTexts"/>).
    /// </summary>
    [Theory]
    [InlineData(160)]
    [InlineData(170)]
    public async Task The_type_keeps_what_the_rule_says_of_numbers_at_each_boundary_and_at_random(int level)
    {
        await server.NeedsAsync(ServerFeature.JsonType);
        var token = TestContext.Current.CancellationToken;
        var seed = Environment.GetEnvironmentVariable("HARUSPEX_JSON_NUMBER_SEED") is { Length: > 0 } text ? int.Parse(text, CultureInfo.InvariantCulture) : 6195;
        var texts = Values(new Random(seed)).Select(v => v.ToString("R", CultureInfo.InvariantCulture)).Concat(JsonNumberTexts.Of(new Random(seed), 4_000)).Distinct(StringComparer.Ordinal).ToList();
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level.ToString(CultureInfo.InvariantCulture)};", token);
        await using var connection = await scratch.OpenAsync(token);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            DECLARE @out TABLE (i int PRIMARY KEY, kept nvarchar(300), error int);
            DECLARE @i int, @t nvarchar(300), @j json;
            DECLARE texts CURSOR LOCAL FAST_FORWARD FOR SELECT CAST([key] AS int), value FROM OPENJSON(@texts);
            OPEN texts;
            FETCH NEXT FROM texts INTO @i, @t;
            WHILE @@FETCH_STATUS = 0
            BEGIN
                BEGIN TRY
                    SET @j = N'[' + @t + N']';
                    INSERT @out VALUES (@i, CAST(@j AS nvarchar(max)), NULL);
                END TRY
                BEGIN CATCH
                    INSERT @out VALUES (@i, NULL, ERROR_NUMBER());
                END CATCH;
                FETCH NEXT FROM texts INTO @i, @t;
            END;
            SELECT i, kept, error FROM @out ORDER BY i;
            """;
        command.Parameters.Add("@texts", SqlDbType.NVarChar, -1).Value = new JsonArray([.. texts.Select(t => (JsonNode)t)]).ToJsonString();
        command.CommandTimeout = 300;
        var wrong = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync(token))
        {
            while (await reader.ReadAsync(token))
            {
                var sent = texts[reader.GetInt32(0)];
                var kept = await reader.IsDBNullAsync(1, token) ? $"error {reader.GetInt32(2).ToString(CultureInfo.InvariantCulture)}" : reader.GetString(1)[1..^1];
                var rule = JsonTypeNumbers.MayKeep(sent).Select(k => k ?? Refusal(sent)).ToList();
                if (!rule.Contains(kept))
                    wrong.Add($"{sent}: the server keeps {kept}, the rule says {string.Join(" or ", rule)}");
            }
        }

        Assert.True(wrong.Count == 0, $"Seed {seed.ToString(CultureInfo.InvariantCulture)}, {texts.Count.ToString(CultureInfo.InvariantCulture)} texts: {wrong.Count.ToString(CultureInfo.InvariantCulture)} differ, the first:\n{string.Join('\n', wrong.Take(20))}");
    }

    /// <summary>The error the type refuses a number with, where it does.</summary>
    private static string Refusal(string sent) => sent.Length > 128 ? "error 13648" : "error 1007";

    /// <summary>
    /// The kept text of a call of <paramref name="procedure"/> with <paramref name="json"/> as <c>nvarchar(max)</c>, by
    /// <paramref name="command"/>, a new command on the test's connection, or the error's number.
    /// </summary>
    private static async Task<string> CallAsync(SqlCommand command, string procedure, string json, CancellationToken token)
    {
        await using var disposed = command;
#pragma warning disable CA2100 // The test's own procedure.
        command.CommandText = procedure;
#pragma warning restore CA2100
        command.CommandType = CommandType.StoredProcedure;
        command.Parameters.Add("@j", SqlDbType.NVarChar, -1).Value = json;
        try
        {
            return (string)await command.ExecuteScalarAsync(token);
        }
        catch (SqlException e)
        {
            return $"error {e.Number.ToString(CultureInfo.InvariantCulture)}";
        }
    }

    /// <summary>The 40 doubles each side of each boundary, both signs, and random ones of every magnitude.</summary>
#pragma warning disable CA5394 // A seeded Random gives the same values on every run, which is the point; nothing here is secret.
    private static List<double> Values(Random random)
    {
        var values = new List<double> { 0, double.Epsilon, double.MaxValue };
        foreach (var edge in (double[])[1e-6, 1e-10, 1.5e-10, 5e-11, 1e21, 1e23, 1e28])
        {
            foreach (var signed in (double[])[edge, -edge])
            {
                var (below, above) = (signed, signed);
                values.Add(signed);
                for (var step = 0; step < 40; step++)
                {
                    below = Math.BitDecrement(below);
                    above = Math.BitIncrement(above);
                    values.Add(below);
                    values.Add(above);
                }
            }
        }

        for (var k = 0; k < 400; k++)
        {
            values.Add(BitConverter.UInt64BitsToDouble((ulong)random.NextInt64() ^ ((ulong)random.Next(2) << 63)));
            values.Add(Math.Pow(10, -6 - (12 * random.NextDouble())) * (random.Next(2) == 0 ? 1 : -1));
            values.Add(Math.Pow(10, 21 + (9 * random.NextDouble())) * (random.Next(2) == 0 ? 1 : -1));
        }

        return [.. values.Where(double.IsFinite)];
    }
#pragma warning restore CA5394
}
