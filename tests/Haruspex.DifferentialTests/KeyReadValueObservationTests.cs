using System.Globalization;
using System.Text.Json;
using Haruspex.DifferentialTests.Server;
using Haruspex.Ir;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What a <c>WITH</c> column does with one value of a key (<see cref="IrSqlTypes.Reading"/>), held to the server for every type and every value the
/// comparison with a baseline may name (<see cref="IrReadWitnesses"/>): a refusal rests on it, so it may say nothing, and never the wrong thing.
/// </summary>
public class KeyReadValueObservationTests(SqlServerFixture server)
{
    private static readonly string[] Types =
    [
        "bit", "tinyint", "smallint", "int", "bigint", "decimal(5,0)", "decimal(9,2)", "decimal(18,4)", "decimal(38,10)", "smallmoney", "money", "real", "float",
        "date", "time(0)", "time(3)", "time(7)", "smalldatetime", "datetime", "datetime2(0)", "datetime2(3)", "datetime2(7)", "datetimeoffset(0)", "datetimeoffset(3)", "datetimeoffset(7)",
        "uniqueidentifier", "char(5)", "char(50)", "varchar(5)", "varchar(50)", "varchar(max)", "nchar(50)", "nvarchar(5)", "nvarchar(50)", "nvarchar(max)", "varbinary(4)", "varbinary(50)", "varbinary(max)",
    ];

    /// <summary>What was seen: what the server gave, as text its type is compared by, or null where it failed or gave none.</summary>
    private sealed record Seen(bool Failed, bool IsNull, bool Kept);

    [Theory]
    [InlineData("nvarchar(max)", "")]
    [InlineData("nvarchar(max)", "SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; ")]
    [InlineData("json", "")]
    public async Task A_read_does_with_a_value_what_it_is_said_to(string parameter, string options)
    {
        var scalars = Types.Select(KeyReadTypeObservationTests.ReadAs).ToArray();
        string[] values = [IrReadWitnesses.Nothing, .. IrReadWitnesses.For(scalars).Distinct()];
        await using var database = await server.ScratchAsync();
        await using var connection = await database.OpenAsync(TestContext.Current.CancellationToken);
        var wrong = new List<string>();
        var said = new HashSet<IrReadOutcome>();
        for (var t = 0; t < Types.Length; t++)
        {
            await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // The batch is this class's own, over its own types and values.
            command.CommandText = Batch(Types[t], parameter, options, values);
#pragma warning restore CA2100
            await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
            while (await reader.ReadAsync(TestContext.Current.CancellationToken))
            {
                var value = values[reader.GetInt32(0)];
                var seen = new Seen(reader.GetBoolean(1), reader.GetBoolean(2), reader.GetBoolean(3));
                var outcome = IrSqlTypes.Reading(scalars[t], value);
                said.Add(outcome);
                var right = outcome switch
                {
                    IrReadOutcome.Keeps => seen is { Failed: false, IsNull: false, Kept: true },
                    IrReadOutcome.Changes => seen is { Failed: false, IsNull: false, Kept: false },
                    IrReadOutcome.Loses => !seen.Kept,
                    IrReadOutcome.MakesUp => seen is { Failed: false, IsNull: false },
                    IrReadOutcome.Fails => seen.Failed || (options.Length > 0 && seen.IsNull),
                    _ => true,
                };
                if (!right)
                    wrong.Add($"{Types[t]} {value[..Math.Min(value.Length, 60)]}: said {outcome}, and {seen}");
            }
        }

        Assert.True(wrong.Count == 0, string.Join('\n', wrong));
        Assert.Equal(Enum.GetValues<IrReadOutcome>().Length, said.Count);
    }

    /// <summary>
    /// Reads each value as the type, and says whether it failed, gave NULL, and gave the value sent. The same statement reads a null before each,
    /// since with both options off a column repeats the last value it read where one is out of range.
    /// </summary>
    private static string Batch(string type, string parameter, string options, string[] values)
    {
        // Never run: a varbinary(max) read of "" in a value of the type json doesn't end (stopped after a minute, 2025 CU10).
        var rows = values.Select((v, i) => (Value: v, Index: i)).Where(x => !(parameter == "json" && type == "varbinary(max)" && x.Value == IrReadWitnesses.Nothing))
            .Select(x => string.Create(CultureInfo.InvariantCulture, $"({x.Index}, N'{{\"v\":{x.Value}}}', N'{Raw(x.Value)}')"));
        const string nothing = """{"v":null}""";
        return string.Create(CultureInfo.InvariantCulture, $"""
            {options}SET NOCOUNT ON;
            DECLARE @values TABLE (i int NOT NULL PRIMARY KEY, document nvarchar(max) NOT NULL, raw nvarchar(max) NOT NULL);
            INSERT @values (i, document, raw) VALUES {string.Join(", ", rows)};
            DECLARE @seen TABLE (i int NOT NULL, failed bit NOT NULL, isnull bit NOT NULL, kept bit NOT NULL);
            DECLARE @i int = 0, @p {parameter}, @raw nvarchar(max), @v {type}, @failed bit, @nothing {parameter} = N'{nothing}', @document {parameter}, @step int;
            WHILE @i < {values.Length}
            BEGIN
                SELECT @raw = NULL, @v = NULL, @failed = 0;
                SELECT @p = document, @raw = raw FROM @values WHERE i = @i;
                IF @raw IS NOT NULL
                BEGIN
                    BEGIN TRY
                        SET @step = 0;
                        WHILE @step < 2
                        BEGIN
                            SET @document = CASE @step WHEN 0 THEN @nothing ELSE @p END;
                            SELECT @v = w.v FROM OPENJSON(@document) WITH (v {type} '$.v') AS w;
                            SET @step += 1;
                        END;
                    END TRY
                    BEGIN CATCH
                        SELECT @v = NULL, @failed = 1;
                    END CATCH;
                    INSERT @seen (i, failed, isnull, kept) VALUES (@i, @failed, IIF(@v IS NULL, 1, 0), CASE WHEN {Kept(type)} THEN 1 ELSE 0 END);
                END;
                SET @i += 1;
            END;
            SET ANSI_WARNINGS ON; SET ARITHABORT ON;
            SELECT i, failed, isnull, kept FROM @seen ORDER BY i;
            """);
    }

    /// <summary>The text of a value: a string's own, any other's as written.</summary>
    private static string Raw(string value) => JsonDocument.Parse(value).RootElement is { ValueKind: JsonValueKind.String } text ? text.GetString() ?? "" : value;

    /// <summary>Whether <c>@v</c> is the value <c>@raw</c> writes, each converted to the widest type of its kind.</summary>
    private static string Kept(string type) => type.Split('(')[0] switch
    {
        "bit" => "CAST(@v AS nvarchar(5)) = CASE @raw WHEN N'true' THEN N'1' WHEN N'false' THEN N'0' ELSE @raw END",
        "char" or "varchar" or "nchar" or "nvarchar" => "CAST(RTRIM(CAST(@v AS nvarchar(max))) AS varbinary(max)) = CAST(@raw AS varbinary(max))",
        "date" => "@raw NOT LIKE N'%:%' AND @v = TRY_CONVERT(date, @raw)",
        "time" => "@raw NOT LIKE N'%-%' AND @raw NOT LIKE N'%+%' AND @v = TRY_CONVERT(time(7), @raw)",
        "datetime" => "CONVERT(datetime2(3), @v) = TRY_CONVERT(datetime2(7), @raw) AND @raw NOT LIKE N'%+%'",
        "smalldatetime" or "datetime2" => "@v = TRY_CONVERT(datetime2(7), @raw) AND @raw NOT LIKE N'%+%'",
        "datetimeoffset" => "@v = TRY_CONVERT(datetimeoffset(7), @raw)",
        "uniqueidentifier" => "@v = TRY_CONVERT(uniqueidentifier, @raw)",
        "varbinary" => "(SELECT CAST(@v AS varbinary(max)) FOR XML PATH(''), BINARY BASE64) = @raw",
        _ => "TRY_CONVERT(decimal(38,10), @v) = TRY_CONVERT(decimal(38,10), @raw)",
    };
}
