using System.Text.Json;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What SQL Server does with a table-valued parameter sent through the mssql driver: which rows it takes, how it matches the
/// columns, and which of the type's constraints and defaults apply to a row sent. What a generated function sends, and what its
/// schema checks before sending, rest on these (decision 0076). Each runs in a database of its own whose types are committed
/// first: a type created in the transaction a call runs in deadlocks the call that sends it (observed, 1205).
/// </summary>
public partial class ParameterObservationTests
{
    /// <summary>Each call, run against <paramref name="definitions"/> (types and procedures in schema <c>obs</c>), created and committed first.</summary>
    private async Task<IReadOnlyList<MssqlDriver.Response>> SentTables(string[] definitions, params MssqlDriver.Call[] calls)
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await server.ScratchAsync();
        await database.ExecuteAsync("CREATE SCHEMA obs;", token);
        foreach (var definition in definitions)
            await database.ExecuteAsync(definition, token);
        return await MssqlDriver.RunAsync(server, null, [], calls, token, database);
    }

    /// <summary>A call of <paramref name="procedure"/> with its one table-valued parameter <c>@t</c>, or left out when <paramref name="table"/> is null.</summary>
    private static MssqlDriver.Call Sending(string name, string procedure, object? table, bool leftOut = false) =>
        new(name, ParseJson: false, Procedure: procedure, Parameters: leftOut ? null : new Dictionary<string, object?> { ["t"] = table });

    /// <summary>A table of the type <c>obs.<paramref name="type"/></c>, its columns declared as given, in that order.</summary>
    private static MssqlDriver.TableValue Table(string type, (string Name, string Type)[] columns, params object?[][] rows) =>
        new(new MssqlDriver.Table("obs", type, [.. columns.Select(c => Column(c.Name, c.Type))], rows));

    private static MssqlDriver.TableColumn Column(string name, string type) =>
        type.IndexOf('(', StringComparison.Ordinal) is var open and > 0
            ? new(name, type[..open], [.. type[(open + 1)..^1].Split(',').Select(a => a.Trim() == "MAX" ? (object)"MAX" : int.Parse(a, System.Globalization.CultureInfo.InvariantCulture))])
            : new(name, type);

    private const string Pair = "CREATE TYPE obs.pair AS TABLE (k int NOT NULL, d int NULL);";
    private const string ReadPairs = "CREATE PROCEDURE obs.read_pairs @t obs.pair READONLY AS SELECT k, d FROM @t ORDER BY k;";

    private static string Rows(MssqlDriver.Response response) => JsonSerializer.Serialize(Assert.Single(response.Recordsets).Rows);

    [Fact]
    public async Task A_table_valued_parameter_can_be_left_out_or_empty_but_not_null()
    {
        var responses = await SentTables(
            [Pair, ReadPairs],
            Sending("left out", "obs.read_pairs", null, leftOut: true),
            Sending("empty", "obs.read_pairs", Table("pair", [("k", "Int"), ("d", "Int")])),
            Sending("null", "obs.read_pairs", null));

        Assert.Equal(("[]", "[]"), (Rows(responses[0]), Rows(responses[1])));
        Assert.Equal(206, responses[2].Error?.Number);
    }

    [Fact]
    public async Task Columns_are_matched_by_place_not_by_name()
    {
        // Sent as d then k, the first value goes into k, the type's first column: no error, the values swapped.
        var response = Assert.Single(await SentTables([Pair, ReadPairs], Sending("swapped", "obs.read_pairs", Table("pair", [("d", "Int"), ("k", "Int")], [1, 9]))));

        Assert.Null(response.Error);
        Assert.Equal("""[{"k":1,"d":9}]""", Rows(response));
    }

    [Fact]
    public async Task A_column_left_out_fails_the_call()
    {
        var response = Assert.Single(await SentTables([Pair, ReadPairs], Sending("one column", "obs.read_pairs", Table("pair", [("k", "Int")], [1]))));

        Assert.Equal(500, response.Error?.Number);
    }

    [Theory]
    [InlineData("a NOT NULL column with a default", "grade tinyint NOT NULL DEFAULT 1", 515)]
    [InlineData("a nullable column with a default", "grade tinyint NULL DEFAULT 1", null)]
    public async Task A_default_never_applies_to_a_row_a_table_valued_parameter_is_sent(string column, string declared, int? refused)
    {
        // NULL sent for the column is NULL, or refused: the default applies only to a column an INSERT leaves out, and every
        // column of a row sent is given.
        var response = Assert.Single(await SentTables(
            [$"CREATE TYPE obs.graded AS TABLE (tag varchar(5) NOT NULL, {declared});", "CREATE PROCEDURE obs.read_graded @t obs.graded READONLY AS SELECT tag, grade FROM @t;"],
            Sending(column, "obs.read_graded", Table("graded", [("tag", "VarChar(5)"), ("grade", "TinyInt")], ["a", null]))));

        if (refused is { } number)
            Assert.Equal([number, 8061], response.Error?.Preceding);
        else
            Assert.Equal("""[{"tag":"a","grade":null}]""", Rows(response));
    }

    [Theory]
    [InlineData("PRIMARY KEY (k)")]
    [InlineData("UNIQUE (k)")]
    public async Task A_table_valued_parameter_s_key_refuses_a_duplicate_row(string key)
    {
        var response = Assert.Single(await SentTables(
            [$"CREATE TYPE obs.keyed AS TABLE (k int NOT NULL, d int NULL, {key});", "CREATE PROCEDURE obs.read_keyed @t obs.keyed READONLY AS SELECT k, d FROM @t;"],
            Sending("twice", "obs.read_keyed", Table("keyed", [("k", "Int"), ("d", "Int")], [1, 1], [1, 2]))));

        // The driver's own error has no number; the server's come before it: the key's, then the table's (8061).
        Assert.Null(response.Error?.Number);
        Assert.Equal([2627, 8061], response.Error?.Preceding);
    }

    [Fact]
    public async Task A_key_that_ignores_duplicates_drops_a_duplicate_row_a_table_valued_parameter_is_sent()
    {
        var response = Assert.Single(await SentTables(
            ["CREATE TYPE obs.echo AS TABLE (k int NOT NULL PRIMARY KEY WITH (IGNORE_DUP_KEY = ON), d int NULL);", "CREATE PROCEDURE obs.read_echo @t obs.echo READONLY AS SELECT k, d FROM @t;"],
            Sending("twice", "obs.read_echo", Table("echo", [("k", "Int"), ("d", "Int")], [1, 1], [1, 2]))));

        Assert.Null(response.Error);
        Assert.Equal("""[{"k":1,"d":1}]""", Rows(response));
    }

    [Fact]
    public async Task A_check_on_a_table_type_refuses_a_row_that_breaks_it()
    {
        var response = Assert.Single(await SentTables(
            ["CREATE TYPE obs.counted AS TABLE (qty smallint NOT NULL CHECK (qty > 0));", "CREATE PROCEDURE obs.read_counted @t obs.counted READONLY AS SELECT qty FROM @t;"],
            Sending("zero", "obs.read_counted", Table("counted", [("qty", "SmallInt")], [0]))));

        Assert.Equal([547, 8061], response.Error?.Preceding);
    }

    [Fact]
    public async Task A_value_longer_than_its_column_fails_the_call_with_8037()
    {
        // Not cut short, as a scalar parameter sent as max is: the column is declared with the table, which the server refuses.
        var response = Assert.Single(await SentTables(
            ["CREATE TYPE obs.noted AS TABLE (note nvarchar(5) NULL);", "CREATE PROCEDURE obs.read_noted @t obs.noted READONLY AS SELECT note FROM @t;"],
            Sending("long", "obs.read_noted", Table("noted", [("note", "NVarChar(5)")], ["abcdefg"]))));

        Assert.Equal([8037, 8061], response.Error?.Preceding);
    }

    [Theory]
    [InlineData("int", "Int", 1.7, "1")]
    [InlineData("tinyint", "TinyInt", 1.7, "1")]
    [InlineData("smallint", "SmallInt", 1.7, "1")]
    [InlineData("decimal(9,2)", "Decimal(9,2)", 1.239, "1.24")]
    [InlineData("money", "Money", 1.23456, "1.2345")]
    [InlineData("varchar(10)", "VarChar(10)", "a\u03A9b", "a?b")]
    [InlineData("varchar(10)", "NVarChar(10)", "a\u03A9b", "aOb")]
    [InlineData("varchar(4) COLLATE Chinese_PRC_CI_AS", "VarChar(4)", "\u00E9\u00E9\u00E9\u00E9", "\u00E9\u00E9")]
    [InlineData("varchar(4) COLLATE Latin1_General_100_CI_AS_SC_UTF8", "VarChar(4)", "\u00E9\u00E9\u00E9\u00E9", "\u00E9\u00E9")]
    [InlineData("time(0)", "VarChar(MAX)", "10:20:30.6", "10:20:31")]
    [InlineData("datetime2(0)", "VarChar(MAX)", "2026-11-16T10:20:30.6", "2026-11-16T10:20:31")]
    [InlineData("datetime2(0)", "VarChar(MAX)", "2026-11-16T10:20:30+05:30", "2026-11-16T10:20:30")]
    [InlineData("datetimeoffset(0)", "VarChar(MAX)", "2026-11-16T10:20:30.6+05:30", "2026-11-16T10:20:31+05:30")]
    [InlineData("datetimeoffset(0)", "VarChar(MAX)", "2026-11-16T10:20:30", "2026-11-16T10:20:30+00:00")]
    [InlineData("datetime", "VarChar(MAX)", "2026-11-16T10:20:30.002", "2026-11-16T10:20:30.003")]
    [InlineData("smalldatetime", "VarChar(MAX)", "2026-11-16T10:20:45", "2026-11-16T10:21:00")]
    [InlineData("datetime", "DateTime", "2026-11-16T10:20:30+05:30", "2026-11-16T04:50:30")]
    [InlineData("smalldatetime", "SmallDateTime", "2026-11-16T10:20:00+05:30", "2026-11-16T04:50:00")]
    [InlineData("decimal(38,19)", "Decimal(38,19)", 1234567890123456.75, "1234567890123456.6658494353142448128")]
    [InlineData("money", "Money", 123456789012345.67, "123456789012345.6768")]
    [InlineData("decimal(38,30)", "Decimal(38,30)", 0.1, "0.100000000000000009025336901632")]
    public async Task A_row_s_value_outside_its_column_s_type_is_changed_without_an_error(string declared, string sent, object value, string kept)
    {
        // A value longer than its column is declared fails the call (8037, above). One that takes more bytes in the column's collation than as it
        // was sent, as four é do sent in a code page of a byte each, is cut; the rest are changed as a scalar parameter's are.
        var response = Assert.Single(await SentTables(
            [$"CREATE TYPE obs.held AS TABLE (v {declared} NULL);", $"CREATE PROCEDURE obs.read_held @t obs.held READONLY AS SELECT CONVERT(nvarchar(100), v{(declared == "money" ? ", 2" : declared.Contains("date", StringComparison.Ordinal) ? ", 126" : "")}) AS v FROM @t;"],
            Sending(declared, "obs.read_held", Table("held", [("v", sent)], [value]))));

        Assert.Null(response.Error);
        Assert.Equal(kept, Assert.Single(Assert.Single(response.Recordsets).Rows).GetProperty("v").GetString());
    }

    [Theory]
    [InlineData("decimal(38,30)", "0.1", "0.100000000000000000000000000000")]
    [InlineData("money", "123456789012345.67", "123456789012345.6700")]
    public async Task A_decimal_of_many_digits_in_a_row_arrives_as_its_text_is_written(string declared, string sent, string kept)
    {
        // As a parameter's does (MssqlDriverObservationTests.A_decimal_the_driver_writes_may_arrive_as_another_number_and_its_text_never_does).
        var response = Assert.Single(await SentTables(
            [$"CREATE TYPE obs.held AS TABLE (v {declared} NULL);", $"CREATE PROCEDURE obs.read_held @t obs.held READONLY AS SELECT CONVERT(nvarchar(100), v{(declared == "money" ? ", 2" : "")}) AS v FROM @t;"],
            Sending(declared, "obs.read_held", Table("held", [("v", "VarChar(41)")], [sent]))));

        Assert.Null(response.Error);
        Assert.Equal(kept, Assert.Single(Assert.Single(response.Recordsets).Rows).GetProperty("v").GetString());
    }

    [Theory]
    [InlineData("datetime", 241)]
    [InlineData("smalldatetime", 295)]
    public async Task An_offset_in_the_text_of_a_row_s_datetime_or_smalldatetime_fails_the_call(string declared, int refused)
    {
        // Refused, not dropped as datetime2 drops it. Given to the driver's own date type instead, it moves the time (above).
        var response = Assert.Single(await SentTables(
            [$"CREATE TYPE obs.held AS TABLE (v {declared} NULL);", "CREATE PROCEDURE obs.read_held @t obs.held READONLY AS SELECT v FROM @t;"],
            Sending(declared, "obs.read_held", Table("held", [("v", "VarChar(MAX)")], ["2026-11-16T10:20:00+05:30"]))));

        Assert.Equal([refused, 8061], response.Error?.Preceding);
    }

    [Theory]
    [InlineData("date", "Date", "2026-11-16", "2026-11-16")]
    [InlineData("date", "Date", "2026-11-16T02:20:30+05:30", "2026-11-15")]
    [InlineData("datetime2(0)", "DateTime2(0)", "2026-11-16T10:20:30", "2026-11-16T15:20:30")]
    [InlineData("datetime2(0)", "DateTime2(0)", "2026-11-16T10:20:30+05:30", "2026-11-16T04:50:30")]
    [InlineData("datetimeoffset(0)", "DateTimeOffset(0)", "2026-11-16T10:20:30", "2026-11-16T10:20:30-05:00")]
    [InlineData("datetimeoffset(0)", "DateTimeOffset(0)", "2026-11-16T10:20:30+05:30", "2026-11-15T23:50:30-05:00")]
    [InlineData("datetime", "DateTime", "2026-11-16T10:20:30", "2026-11-16T15:20:30")]
    [InlineData("smalldatetime", "SmallDateTime", "2026-11-16T10:20:00", "2026-11-16T15:20:00")]
    [InlineData("time(0)", "Time(0)", "10:20:30", "refused by the driver")]
    [InlineData("date", "VarChar(MAX)", "2026-11-16", "2026-11-16")]
    [InlineData("datetime2(0)", "VarChar(MAX)", "2026-11-16T10:20:30", "2026-11-16T10:20:30")]
    [InlineData("datetimeoffset(0)", "VarChar(MAX)", "2026-11-16T10:20:30+05:30", "2026-11-16T10:20:30+05:30")]
    [InlineData("datetime", "VarChar(MAX)", "2026-11-16T10:20:30", "2026-11-16T10:20:30")]
    [InlineData("smalldatetime", "VarChar(MAX)", "2026-11-16T10:20:00", "2026-11-16T10:20:00")]
    [InlineData("time(0)", "VarChar(MAX)", "10:20:30", "10:20:30")]
    public async Task Text_bound_as_the_driver_s_own_date_type_is_moved_without_an_error_and_bound_as_text_is_not(string declared, string bound, string sent, string kept)
    {
        // In a process in New York. The driver reads the text as a JavaScript Date and sends that moment, in UTC or with New York's
        // offset, which a date alone survives and a time alone can't be read as; bound as text, the server reads it as it was written.
        var column = Column("v", bound);
        var responses = await SentTables(
            [
                $"CREATE TYPE obs.dated AS TABLE (v {declared} NULL);",
                "CREATE PROCEDURE obs.read_dated @t obs.dated READONLY AS SELECT CONVERT(nvarchar(100), v, 126) AS v FROM @t;",
                $"CREATE PROCEDURE obs.read_date @v {declared} AS SELECT CONVERT(nvarchar(100), @v, 126) AS v;",
            ],
            Sending("row", "obs.read_dated", Table("dated", [("v", bound)], [sent])) with { TimeZone = "America/New_York" },
            new MssqlDriver.Call("parameter", ParseJson: false, Procedure: "obs.read_date", Parameters: new Dictionary<string, object?> { ["v"] = new MssqlDriver.Typed(column.Type, sent, column.Args) }, TimeZone: "America/New_York"));

        Assert.All(responses, r => Assert.Equal((r.Name, kept), (r.Name, r.Error is { Number: null } ? "refused by the driver" : Assert.Single(Assert.Single(r.Recordsets).Rows).GetProperty("v").GetString())));
    }

    [Fact]
    public async Task A_binary_value_longer_than_its_column_fails_the_call_on_the_server()
    {
        // Why a row's schema holds a binary column to its length: sent as a generated function declares it, VarBinary(n), a longer
        // value is refused, not cut. The function's own schema refuses it before this point
        // (A_binary_column_is_sent_as_varbinary_of_its_length_padded_to_a_fixed_one_and_a_longer_value_fails_the_call).
        static MssqlDriver.BytesValue Bytes(params byte[] value) => new(Convert.ToBase64String(value));
        string[] blobs =
        [
            "CREATE TYPE obs.blobs AS TABLE (k int NOT NULL, fixed_bytes binary(4) NULL, some_bytes varbinary(10) NULL);",
            "CREATE PROCEDURE obs.read_blobs @t obs.blobs READONLY AS SELECT k FROM @t;",
        ];
        (string, string)[] columns = [("k", "Int"), ("fixed_bytes", "VarBinary(4)"), ("some_bytes", "VarBinary(10)")];

        // Each alone: the refusal rolls back the transaction the calls share.
        var fixedTooLong = Assert.Single(await SentTables(blobs, Sending("fixed too long", "obs.read_blobs", Table("blobs", columns, [1, Bytes(1, 2, 3, 4, 5, 6), null]))));
        var varyingTooLong = Assert.Single(await SentTables(blobs, Sending("varying too long", "obs.read_blobs", Table("blobs", columns, [1, null, Bytes(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11)]))));

        Assert.Equal([8037, 8061], fixedTooLong.Error?.Preceding);
        Assert.Equal([8037, 8061], varyingTooLong.Error?.Preceding);
    }

    [Fact]
    public async Task A_datetime_column_rounds_a_row_s_thousandths_to_0_3_or_7_without_an_error()
    {
        // Sent as text, as a generated function sends a row's datetime (decision 0055): the server rounds a fraction to the
        // three-hundredths of a second it holds, as it does a scalar parameter's, so .xx0, .xx3 and .xx7 arrive as sent and
        // every other thousandth moves, .999 into the next second.
        string[] stamps =
        [
            "CREATE TYPE obs.stamps AS TABLE (k int NOT NULL, at datetime NOT NULL);",
            "CREATE PROCEDURE obs.read_stamps @t obs.stamps READONLY AS SELECT CONVERT(varchar(30), at, 126) AS at FROM @t ORDER BY k;",
        ];
        string[] sent = [".1", ".12", ".120", ".123", ".127", ".997", ".001", ".002", ".005", ".008", ".998", ".999"];
        object?[][] rows = [.. sent.Select((fraction, i) => new object?[] { i, "2026-11-19T10:20:30" + fraction })];

        var response = Assert.Single(await SentTables(stamps, Sending("stamps", "obs.read_stamps", Table("stamps", [("k", "Int"), ("at", "VarChar(MAX)")], rows))));

        // Each value's time of day, as style 126 writes it (no fraction for .000).
        Assert.Equal(
            "10:20:30.100 10:20:30.120 10:20:30.120 10:20:30.123 10:20:30.127 10:20:30.997 | 10:20:30 10:20:30.003 10:20:30.007 10:20:30.007 10:20:30.997 10:20:31",
            string.Join(" ", JsonSerializer.Deserialize<JsonElement>(Rows(response)).EnumerateArray()
                .Select((r, i) => (i == 6 ? "| " : "") + r.GetProperty("at").GetString()![11..])));
    }

    [Fact]
    public async Task A_bigint_outside_its_range_in_a_row_is_refused_by_the_driver_before_the_server_sees_it()
    {
        // Sent as the string of its digits, as a generated function sends a row's bigint: one past the range fails in the driver
        // (tedious validates the parameter, EREQUEST), with no number from the server and no error before it. So the JSON
        // Schema's note names the driver.
        string[] totals =
        [
            "CREATE TYPE obs.totals AS TABLE (total bigint NOT NULL);",
            "CREATE PROCEDURE obs.read_totals @t obs.totals READONLY AS SELECT CAST(total AS varchar(20)) AS total FROM @t;",
        ];
        var fits = Assert.Single(await SentTables(totals, Sending("greatest", "obs.read_totals", Table("totals", [("total", "BigInt")], ["9223372036854775807"]))));
        var past = Assert.Single(await SentTables(totals, Sending("past it", "obs.read_totals", Table("totals", [("total", "BigInt")], ["9223372036854775808"]))));

        Assert.Equal("""[{"total":"9223372036854775807"}]""", Rows(fits));
        Assert.Equal((null, "EREQUEST", 0, "Input parameter 't' could not be validated"), (past.Error?.Number, past.Error?.Code, past.Error?.Preceding.Count, past.Error?.Message));
    }

    [Theory]
    [InlineData("an identity column", "id int IDENTITY", "Int", 1077)]
    [InlineData("a computed column", "doubled AS v * 2", "Int", 271)]
    [InlineData("a rowversion column", "stamp rowversion", "VarBinary(8)", 273)]
    public async Task A_type_with_a_column_the_server_fills_can_t_be_sent_even_with_no_rows(string kind, string declared, string sent, int refused)
    {
        // Every column must be sent (500 otherwise), and this one can't be, not even in an empty table; only left out does the call
        // run. Left out first: the refusal ends the transaction the calls share.
        var responses = await SentTables(
            [$"CREATE TYPE obs.filled AS TABLE (v int NULL, {declared});", "CREATE PROCEDURE obs.count_filled @t obs.filled READONLY AS SELECT count(*) AS n FROM @t;"],
            Sending("left out", "obs.count_filled", null, leftOut: true),
            Sending(kind, "obs.count_filled", Table("filled", [("v", "Int"), ("other", sent)])));

        Assert.Equal("""[{"n":0}]""", Rows(responses[0]));
        Assert.Equal([refused, 8061], responses[1].Error?.Preceding);
    }

    [Fact]
    public async Task A_table_type_s_column_takes_the_database_s_collation()
    {
        var response = Assert.Single(await SentTables(
            ["CREATE TYPE obs.tagged AS TABLE (tag varchar(5) NOT NULL);"],
            new MssqlDriver.Call("collation", ParseJson: false, Batch: """
                SELECT CAST(CASE WHEN c.collation_name = (SELECT d.collation_name FROM sys.databases AS d WHERE d.name = DB_NAME()) THEN 1 ELSE 0 END AS bit) AS same
                FROM sys.table_types AS t JOIN sys.columns AS c ON c.object_id = t.type_table_object_id
                WHERE t.name = N'tagged';
                """)));

        Assert.Equal("""[{"same":true}]""", Rows(response));
    }
}
