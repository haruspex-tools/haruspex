using System.Data;
using System.Data.Common;
using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Which JSON text SQL Server's <c>json</c> type takes and which it refuses, observed on SQL Server 2025 RTM-CU10 at compatibility
/// levels 160 and 170, alike, sent as <c>nvarchar(max)</c> as the generated function sends it; and that the generated check never
/// refuses text the server takes, in the Zod module and the Valibot one.
/// Why: docs/decisions/0203-a-json-value-s-text-is-checked-for-what-the-server-was-seen-to-refuse.md.
/// </summary>
public class JsonTextObservationTests(SqlServerFixture server)
{
    private static string Invariant(FormattableString text) => FormattableString.Invariant(text);

    /// <summary>Puts the test's own database at <paramref name="level"/>, with the procedures the modules are written for and a type to send many texts in.</summary>
    private static async Task PrepareAsync(ScratchDatabase scratch, int level, CancellationToken token)
    {
        await scratch.ExecuteAsync(Invariant($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        foreach (var batch in (string[])[.. JsonTextSchemas.Sql, "CREATE TYPE dbo.many_texts AS TABLE (i int NOT NULL PRIMARY KEY, t nvarchar(max) NOT NULL);"])
            await scratch.ExecuteAsync(batch, token);
    }

    [Theory]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_json_parameter_takes_text_up_to_each_limit_and_refuses_it_past(int level)
    {
        await server.NeedsAsync(ServerFeature.JsonType);
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await PrepareAsync(scratch, level, token);
        await using var connection = await scratch.OpenAsync(token);
        var outcomes = new List<string>();
        foreach (var edge in JsonTexts.Edges)
            outcomes.Add(Invariant($"{level} {edge.Name}: {await Sent(connection, "dbo.take_json", new SqlParameter("@j", SqlDbType.NVarChar, -1) { Value = edge.Text }, token)}"));

        Assert.Equal(JsonTexts.Edges.Select(e => Invariant($"{level} {e.Name}: {(e.Refused is { } error ? Invariant($"{error}") : "taken")}")), outcomes);
    }

    [Theory]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_table_type_s_json_column_takes_and_refuses_what_a_json_parameter_does_then_8061(int level)
    {
        await server.NeedsAsync(ServerFeature.JsonType);
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await PrepareAsync(scratch, level, token);
        await using var connection = await scratch.OpenAsync(token);
        var outcomes = new List<string>();
        foreach (var edge in JsonTexts.Edges)
        {
            using var rows = new DataTable();
            rows.Columns.Add("j", typeof(string));
            rows.Rows.Add(edge.Text);
            outcomes.Add(Invariant($"{level} {edge.Name}: {await Sent(connection, "dbo.take_rows", new SqlParameter("@rows", SqlDbType.Structured) { TypeName = "dbo.json_rows", Value = rows }, token)}"));
        }

        Assert.Equal(JsonTexts.Edges.Select(e => Invariant($"{level} {e.Name}: {(e.Refused is { } error ? Invariant($"{error} then 8061") : "taken")}")), outcomes);
    }

    /// <summary>
    /// The server answers with the length of the string it read, so the whole text arrived. It doesn't hand the text back, which took
    /// longer. The call takes 2 to 3 seconds on a quiet server. On 14 Dec 2026, with two other runs on one short of memory, it passed
    /// the client's 30 seconds, blocked by nothing: the server was reading and writing its pages. So it is given longer.
    /// </summary>
    [Fact]
    public async Task A_json_parameter_takes_a_string_of_20_million_characters()
    {
        await server.NeedsAsync(ServerFeature.JsonType);
        const int Length = 20_000_000;
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync("ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = 170;", token);
        await scratch.ExecuteAsync("CREATE PROCEDURE dbo.measure_json @j json AS SELECT DATALENGTH(value) / 2 FROM OPENJSON(@j);", token);
        await using var connection = await scratch.OpenAsync(token);
        await using var command = connection.CreateCommand();
        command.CommandText = "dbo.measure_json";
        command.CommandType = CommandType.StoredProcedure;
        command.CommandTimeout = 300;
        command.Parameters.Add(new SqlParameter("@j", SqlDbType.NVarChar, -1) { Value = "[\"" + new string('a', Length) + "\"]" });

        Assert.Equal(Length, Convert.ToInt32(await command.ExecuteScalarAsync(token), CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Random texts, from the seed <c>HARUSPEX_JSON_TEXT_SEED</c> sets (203 when unset): the generated check refuses none the server
    /// takes, and lets through, of those the server refuses, only the two kinds decision 0203 names: a number slightly past 1e28, and
    /// nesting inside a repeated key's value.
    /// </summary>
    [Theory]
    [InlineData(160)]
    [InlineData(170)]
    public async Task The_generated_check_refuses_no_text_the_server_takes_and_lets_through_only_what_the_decision_names(int level)
    {
        await server.NeedsAsync(ServerFeature.JsonType);
        var token = TestContext.Current.CancellationToken;
        var seed = Environment.GetEnvironmentVariable("HARUSPEX_JSON_TEXT_SEED") is { Length: > 0 } set ? int.Parse(set, CultureInfo.InvariantCulture) : 203;
        var texts = JsonTexts.Random(seed, 20_000);
        var zod = JsonTextSchemas.Says(valibot: false, column: false, texts);
        var valibot = JsonTextSchemas.Says(valibot: true, column: false, texts);
        Assert.Equal(zod, valibot);
        Assert.Equal(zod, JsonTextSchemas.Says(valibot: false, column: true, texts));
        Assert.Equal(zod, JsonTextSchemas.Says(valibot: true, column: true, texts));

        await using var scratch = await server.ScratchAsync();
        await PrepareAsync(scratch, level, token);
        var errors = await Converted(scratch, texts, token);
        var wrong = new List<string>();
        var taken = 0;
        for (var i = 0; i < texts.Count; i++)
        {
            taken += errors[i] is null ? 1 : 0;
            if (errors[i] is null && zod[i] is { } said)
                wrong.Add($"refused what the server takes ({said}): {texts[i]}");
            if (errors[i] is { } error && zod[i] is null && error != 13606 && !(error == 1007 && JustPast1e28(texts[i])))
                wrong.Add(Invariant($"let through what the server refuses ({error}): {texts[i]}"));
        }

        Assert.True(wrong.Count == 0, Invariant($"Seed {seed}, level {level}: {wrong.Count} verdicts are wrong, the first:\n{string.Join('\n', wrong.Take(10))}"));

        // The texts are a test of both verdicts only while the server gives both often.
        Assert.InRange(taken, texts.Count / 4, texts.Count * 3 / 4);
        Assert.Superset(new HashSet<int?> { null, 1007, 13609, 13645, 13646, 13648 }, errors.ToHashSet());
    }

    /// <summary>Whether a number in <paramref name="text"/> reads as the double after 1e28, the one the check leaves to the server.</summary>
    private static bool JustPast1e28(string text) =>
        System.Text.RegularExpressions.Regex.Matches(text, @"-?\d+(?:\.\d+)?(?:[eE][+-]?\d+)?")
            .Any(m => Math.Abs(double.Parse(m.Value, CultureInfo.InvariantCulture)) == 1.0000000000000002e28);

    /// <summary>The error each text is refused with when the server converts it to <c>json</c>, or null where it takes it.</summary>
    private static async Task<List<int?>> Converted(ScratchDatabase scratch, List<string> texts, CancellationToken token)
    {
        using var table = new DataTable();
        table.Columns.Add("i", typeof(int));
        table.Columns.Add("t", typeof(string));
        for (var i = 0; i < texts.Count; i++)
            table.Rows.Add(i, texts[i]);
        await using var connection = await scratch.OpenAsync(token);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SET NOCOUNT ON;
            DECLARE @out TABLE (i int PRIMARY KEY, error int);
            DECLARE @i int, @t nvarchar(max), @j json;
            DECLARE texts CURSOR LOCAL FAST_FORWARD FOR SELECT i, t FROM @texts;
            OPEN texts;
            FETCH NEXT FROM texts INTO @i, @t;
            WHILE @@FETCH_STATUS = 0
            BEGIN
                BEGIN TRY
                    SET @j = @t;
                    INSERT @out VALUES (@i, NULL);
                END TRY
                BEGIN CATCH
                    INSERT @out VALUES (@i, ERROR_NUMBER());
                END CATCH;
                FETCH NEXT FROM texts INTO @i, @t;
            END;
            SELECT error FROM @out ORDER BY i;
            """;
        command.Parameters.Add(new SqlParameter("@texts", SqlDbType.Structured) { TypeName = "dbo.many_texts", Value = table });
        command.CommandTimeout = 300;
        var errors = new List<int?>();
        await using var reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
            errors.Add(await reader.IsDBNullAsync(0, token) ? null : reader.GetInt32(0));
        return errors;
    }

    /// <summary>"taken", or the errors' numbers in order.</summary>
    private static async Task<string> Sent(DbConnection connection, string procedure, SqlParameter parameter, CancellationToken token)
    {
        await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // The test's own procedure.
        command.CommandText = procedure;
#pragma warning restore CA2100
        command.CommandType = CommandType.StoredProcedure;
        command.Parameters.Add(parameter);
        try
        {
            await command.ExecuteNonQueryAsync(token);
            return "taken";
        }
        catch (SqlException e)
        {
            return string.Join(" then ", e.Errors.Cast<SqlError>().Where(x => x.Number != 3621).Select(x => Invariant($"{x.Number}")));
        }
    }
}
