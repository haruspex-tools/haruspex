using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using Haruspex.DifferentialTests.Server;
using Haruspex.Ir;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Which type a <c>WITH</c> column may change to and still keep what it kept of a key (<see cref="IrSqlTypes.ReadTakes"/>), held to the server both
/// ways: every ordered pair of the types over every value. A pair said to be taken loses none of them; one that isn't loses a value, or is
/// listed as not proved.
/// </summary>
public class KeyReadTypeObservationTests(SqlServerFixture server)
{
    private static readonly string[] Types =
    [
        "bit", "tinyint", "smallint", "int", "bigint", "decimal(5,0)", "decimal(9,2)", "decimal(9,4)", "decimal(18,4)", "decimal(19,4)", "decimal(38,0)", "decimal(38,10)",
        "smallmoney", "money", "real", "float", "date", "time(0)", "time(7)", "smalldatetime", "datetime", "datetime2(0)", "datetime2(3)", "datetime2(7)",
        "datetimeoffset(0)", "datetimeoffset(3)", "datetimeoffset(7)", "uniqueidentifier", "char(5)", "char(50)", "varchar(5)", "varchar(50)", "varchar(max)", "nchar(5)", "nchar(50)",
        "nvarchar(5)", "nvarchar(50)", "nvarchar(max)", "binary(4)", "binary(50)", "varbinary(4)", "varbinary(50)", "varbinary(max)",
    ];

    /// <summary>Numbers, booleans and text at the edges of the types, as JSON.</summary>
    private static readonly string[] Values =
    [
        "0", "1", "-1", "255", "256", "32767", "32768", "99999", "100000", "214748", "214749", "16777217", "2147483647", "2147483648", "9007199254740993", "99999999999999", "922337203685477",
        "922337203685478", "9223372036854775807", "9223372036854775808", "0.1", "0.5", "1.5", "1.23", "1.234", "1.23456", "1234567.89", "99999.9999", "999999999999999999999999999999", "1e3", "1e-7", "1e300", "1.0", "-0", "true", "false",
        .. Texts.Select(t => JsonSerializer.Serialize(t, Unescaped)),
    ];

    /// <summary>Characters as themselves, which some reads take otherwise than their escapes.</summary>
    private static readonly JsonSerializerOptions Unescaped = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static IEnumerable<string> Texts =>
    [
        "", "-", " ", "1", " 1 ", "+1", "01", new string('0', 60) + "1", "1" + new string(' ', 60), "1.5", "1.5" + new string('0', 60), "1e3", "1,000", "$1", "£1", "€1", "₪1", "true", "TRUE", "false", "yes", "x", "abcdef",
        "é", "日", "ŭ", "🌱", "a ", "2024-01-31", "2024-01-31T10:20:30", "2024-01-31 10:20:30", "2024-01-31T10:20:30.1234567", "2024-01-31T10:20:30.123", "2024-01-31T10:20:30Z", "2024-01-31T10:20:30.5+02:00",
        "2024-01-31T10:20:29.6", "2024-01-31" + new string(' ', 60), "10:20:30" + new string(' ', 60), "0001-01-01", "1900-01-01", "2079-12-31", "9999-12-31T23:59:59.9999999", "20240131", "01/02/2024", "31/01/2024", "10:20:30", "10:20:30.1234567", "24:00:00", "6f9619ff-8b86-d011-b42d-00c04fd430c8",
        "{6f9619ff-8b86-d011-b42d-00c04fd430c8}", "6f9619ff-8b86-d011-b42d-00c04fd430c8" + new string('z', 60), .. Enumerable.Range(3, 3).Select(n => Convert.ToBase64String([.. Enumerable.Range(1, n).Select(b => (byte)b)])), "AQI", "0x01", Convert.ToBase64String(new byte[48]), Convert.ToBase64String(new byte[60]), "9007199254740993", "0.1", "99999999999",
    ];

    /// <summary>The pairs no value here is lost by and that aren't said to be taken, each as <c>from to</c>.</summary>
    private static readonly string[] NotProved =
    [
        // A float holds most decimals as the number nearest to them, so it isn't said to keep one, though each converts back.
        "decimal(5,0) real", "decimal(5,0) float", "decimal(9,2) float", "decimal(9,4) float", "decimal(18,4) float", "decimal(19,4) float",

        // A time read with a date is of 1900-01-01.
        "time(0) datetime2(0)", "time(0) datetime2(3)", "time(0) datetime2(7)", "time(0) datetimeoffset(0)", "time(0) datetimeoffset(3)", "time(0) datetimeoffset(7)",
        "time(7) datetime2(7)", "time(7) datetimeoffset(7)",

        // A fixed length pads what it holds, or a read of nvarchar(max) as nchar doesn't, so the text or the bytes may be longer.
        "varchar(5) nchar(5)", "varchar(5) nchar(50)", "varchar(50) nchar(50)", "nvarchar(5) nchar(5)", "nvarchar(5) nchar(50)", "nvarchar(50) nchar(50)",
        "binary(4) binary(50)", "varbinary(4) binary(4)", "varbinary(4) binary(50)", "varbinary(50) binary(50)",

        // A binary's padding is lost, or kept as zeros, by the type it changes to.
        "binary(4) varbinary(4)", "binary(4) varbinary(50)", "binary(50) varbinary(50)",

        // From a parameter of the type json, a varbinary(max) read of "" doesn't end.
        "binary(4) varbinary(max)", "binary(50) varbinary(max)", "varbinary(4) varbinary(max)", "varbinary(50) varbinary(max)",

        // From a parameter of the type json, bytes read as none from a character a code page doesn't hold.
        "binary(4) varchar(max)", "binary(50) varchar(max)", "varbinary(4) varchar(max)", "varbinary(50) varchar(max)", "varbinary(max) varchar(max)",

        // Text of a limited length, which every Base64 of so few bytes tried here is within.
        "binary(4) varchar(50)", "binary(4) nchar(50)", "binary(4) nvarchar(50)", "varbinary(4) varchar(50)", "varbinary(4) nchar(50)", "varbinary(4) nvarchar(50)",
    ];

    [Theory]
    [InlineData("nvarchar(max)", "")]
    [InlineData("nvarchar(max)", "SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; ")]
    [InlineData("json", "")]
    public async Task A_read_is_said_to_take_another_s_values_exactly_where_none_is_lost(string parameter, string options)
    {
        await using var database = await server.ScratchAsync();
        await using var connection = await database.OpenAsync(TestContext.Current.CancellationToken);
        for (var t = 0; t < Types.Length; t++)
            await RunAsync(connection, Reads(t, parameter, options));

        var scalars = Types.Select(ReadAs).ToArray();
        var wrong = new List<string>();
        var unproved = new List<string>();
        for (var from = 0; from < Types.Length; from++)
        {
            for (var to = 0; to < Types.Length; to++)
            {
                if (from == to)
                    continue;
                var lost = await LostAsync(connection, from, to);
                var taken = IrSqlTypes.ReadTakes(accepting: scalars[to], given: scalars[from]);
                var pair = $"{Types[from]} {Types[to]}";
                if (taken && lost.Count > 0)
                    wrong.Add($"{pair}: said to be taken, and loses {string.Join(", ", lost.Take(5))}");
                if (!taken && lost.Count == 0)
                    unproved.Add(pair);
            }
        }

        Assert.Empty(wrong);

        // The other two fail on more, so they lose nothing in some pairs more.
        if (parameter != "json" && options.Length == 0)
            Assert.Equal(NotProved.Order(StringComparer.Ordinal), unproved.Order(StringComparer.Ordinal));
    }

    /// <summary>The value is wrong, and still one the column's type has: haruspex's claim, a <c>tinyint</c> or null, holds.</summary>
    [Fact]
    public async Task With_both_options_off_a_value_out_of_range_repeats_the_one_read_before_it()
    {
        await using var database = await server.ScratchAsync();
        await using var connection = await database.OpenAsync(TestContext.Current.CancellationToken);
        await RunAsync(connection, "SET ANSI_WARNINGS OFF; SET ARITHABORT OFF;");

        await using var command = connection.CreateCommand();
        command.CommandText = """SELECT w.v FROM OPENJSON(N'[{"v":256},{"v":5},{"v":256},{"v":null},{"v":256}]') WITH (v tinyint '$.v') AS w;""";
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var read = new List<int?>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
            read.Add(await reader.IsDBNullAsync(0, TestContext.Current.CancellationToken) ? null : reader.GetByte(0));

        Assert.Equal([null, 5, 5, null, null], read);
    }

    /// <summary>The scalar the IR has for a <c>WITH</c> column of the type.</summary>
    internal static IrScalar ReadAs(string type)
    {
        var document = InferProcedure.Infer("dbo.p", ("p.sql", $"CREATE PROCEDURE dbo.p @p nvarchar(max) AS SELECT v FROM OPENJSON(@p) WITH (v {type} '$.v');"));
        // A document of one object and one of a list of them are two types, whose key is read alike.
        var reads = document.Types.Values.SelectMany(t => t.Fields).SelectMany(f => f.Reads).Distinct().ToList();
        return reads is [{ Type: { } scalar }] ? scalar : throw new InvalidOperationException($"{type} is read as {IrClaimText.Reads([.. reads])}.");
    }

    /// <summary>
    /// A batch that puts each value read as the type in a temporary table of its own, NULL where the read fails. A null is read before each: with
    /// both options off, a <c>WITH</c> column gives for a value out of its range what the same statement read last, not NULL (observed:
    /// <see cref="With_both_options_off_a_value_out_of_range_repeats_the_one_read_before_it"/>).
    /// </summary>
    private static string Reads(int type, string parameter, string options)
    {
        // Never run: a varbinary(max) read of "" in a value of the type json doesn't end (stopped after a minute, 2025 CU10). It counts as failed.
        bool Endless(string value) => parameter == "json" && Types[type] == "varbinary(max)" && value == "\"\"";
        var values = string.Join(", ", Values.Select((v, i) => string.Create(CultureInfo.InvariantCulture, $"({i}, {(Endless(v) ? "NULL" : $"N'{{\"v\":{v}}}'")})")));
        const string nothing = """{"v":null}""";
        return string.Create(CultureInfo.InvariantCulture, $"""
            {options}SET NOCOUNT ON;
            CREATE TABLE #r{type} (i int NOT NULL PRIMARY KEY, v {Stored(Types[type])} NULL);
            DECLARE @values TABLE (i int NOT NULL PRIMARY KEY, document nvarchar(max) NULL);
            INSERT @values (i, document) VALUES {values};
            DECLARE @p {parameter}, @step int = 0, @v {Types[type]}, @nothing nvarchar(max) = N'{nothing}';
            WHILE @step < 2 * {Values.Length}
            BEGIN
                BEGIN TRY
                    SELECT @v = NULL, @p = NULL;
                    SELECT @p = CASE @step % 2 WHEN 0 THEN @nothing ELSE document END FROM @values WHERE i = @step / 2;
                    IF @p IS NOT NULL
                        SELECT @v = w.v FROM OPENJSON(@p) WITH (v {Types[type]} '$.v') AS w;
                END TRY
                BEGIN CATCH
                    SET @v = NULL;
                END CATCH;
                IF @step % 2 = 1
                    INSERT #r{type} (i, v) VALUES (@step / 2, @v);
                SET @step += 1;
            END;
            SET ANSI_WARNINGS ON; SET ARITHABORT ON;
            """);
    }

    /// <summary>
    /// The values the one read keeps and the other fails on or keeps less of. Text keeps a value where it is the key's own text, as
    /// <c>nvarchar(max)</c> reads it; for any other pair, what the other keeps converted back must be what the one kept.
    /// </summary>
    private static async Task<List<string>> LostAsync(SqlConnection connection, int from, int to)
    {
        var whole = Array.IndexOf(Types, "nvarchar(max)");
        string Back(string value) => Bytes($"TRY_CONVERT({Types[from]}, {value})", Types[from]);
        var kept = IsText(Types[to]) && !IsText(Types[from])
            ? $"{Bytes("CAST(b.v AS nvarchar(max))", "nvarchar(max)")} = {Bytes("w.v", "nvarchar(max)")}"
            : $"{Back("b.v")} = {Back("a.v")}";

        // A value of the type json gives '*' for a number a varchar is too short for, which keeps nothing of it.
        var read = IsText(Types[from]) ? $"{Back("a.v")} = {Back("w.v")}" : "a.v IS NOT NULL";
        try
        {
            await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // The batches are this class's own, over its own types and values.
            command.CommandText = string.Create(CultureInfo.InvariantCulture, $"SELECT a.i FROM #r{from} AS a JOIN #r{to} AS b ON b.i = a.i JOIN #r{whole} AS w ON w.i = a.i WHERE {read} AND CASE WHEN {kept} THEN 1 ELSE 0 END = 0 ORDER BY a.i;");
#pragma warning restore CA2100
            await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
            var lost = new List<string>();
            while (await reader.ReadAsync(TestContext.Current.CancellationToken))
                lost.Add(Values[reader.GetInt32(0)]);
            return lost;
        }
        catch (SqlException e) when (e.Number is 529 or 206)
        {
            return ["every value, as the types don't convert"];
        }
    }

    private static bool IsText(string type) => type.Contains("char", StringComparison.Ordinal);

    /// <summary>
    /// The type of the column a read is kept in: one without a length for an <c>nchar</c>, since a table fills one that a read of
    /// <c>nvarchar(max)</c> gives, which has no spaces after it, with the character of no value.
    /// </summary>
    private static string Stored(string type) => type.StartsWith("nchar", StringComparison.Ordinal) ? "nvarchar(max)" : type;

    /// <summary>A value's own bytes, which say more than <c>=</c> does.</summary>
    private static string Bytes(string value, string type) => type is "float" or "real" ? $"CAST(CONVERT(varchar(50), {value}, 3) AS varbinary(max))" : $"CAST({value} AS varbinary(max))";

    private static async Task RunAsync(SqlConnection connection, string batch)
    {
        await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // As above.
        command.CommandText = batch;
#pragma warning restore CA2100
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }
}
