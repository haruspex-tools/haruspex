using System.Globalization;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What a procedure's reads of a JSON parameter keep, refuse and lose, observed and kept as tests: what the schema inferred from
/// those reads rests on (docs/decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md). The schema refuses
/// only a value a read certain to run fails on, or one no read keeps, so each rule below is one of those: what a read keeps, what it
/// fails on, and when a read is certain to run. Observed on SQL Server 2025 RTM-CU10, at compatibility levels 160 and 170 alike.
/// </summary>
public class ParameterReadObservationTests(SqlServerFixture server)
{
    /// <summary>The outcome of <paramref name="call"/> after <paramref name="setup"/>, as <see cref="CallOutcome.ToString"/> writes it.</summary>
    private async Task<string> Run(string call, params string[] setup) => (await ObservedCall.Run(server, setup, call)).ToString();

    /// <summary>
    /// <c>OPENJSON … WITH</c> converts a value from its JSON text, as a string is converted: so an integer column takes <c>"3"</c>
    /// and <c>""</c>, and refuses <c>3.0</c> and <c>1e3</c>, which a cast of the number would take. An object or an array is NULL
    /// under lax, and an error under strict, whatever the column's type.
    /// </summary>
    [Theory]
    [InlineData("int", "3", "lax", "a: 3")]
    [InlineData("int", "\"3\"", "lax", "a: 3")]
    [InlineData("int", "\" 3 \"", "lax", "a: 3")]
    [InlineData("int", "\"\"", "lax", "a: 0")]
    [InlineData("int", "3.0", "lax", " ! 245")]
    [InlineData("int", "1e3", "lax", " ! 245")]
    [InlineData("int", "true", "lax", " ! 245")]
    [InlineData("int", "\"abc\"", "lax", " ! 245")]
    [InlineData("int", "2147483648", "lax", " ! 248")]
    [InlineData("int", "-2147483648", "lax", "a: -2147483648")]
    [InlineData("tinyint", "-1", "lax", " ! 244")]
    [InlineData("int", "null", "strict", "a: null")]
    [InlineData("int", "{\"x\":1}", "lax", "a: null")]
    [InlineData("int", "[1]", "lax", "a: null")]
    [InlineData("int", "{\"x\":1}", "strict", " ! 13624")]
    [InlineData("bigint", "9007199254740993", "lax", "a: 9007199254740993")]
    [InlineData("bigint", "\"9007199254740993\"", "lax", "a: 9007199254740993")]
    [InlineData("bigint", "1e3", "lax", " ! 8114")]
    [InlineData("bigint", "9223372036854775808", "lax", " ! 8115")]
    [InlineData("bit", "true", "lax", "a: True")]
    [InlineData("bit", "false", "lax", "a: False")]
    [InlineData("bit", "3", "lax", "a: True")]
    [InlineData("bit", "99999999999999999999", "lax", "a: True")]
    [InlineData("bit", "\"true\"", "lax", "a: True")]
    [InlineData("bit", "3.5", "lax", " ! 245")]
    [InlineData("decimal(5,2)", "1.23456", "lax", "a: 1.23")]
    [InlineData("decimal(5,2)", "\"3.5\"", "lax", "a: 3.50")]
    [InlineData("decimal(5,2)", "999.994", "lax", "a: 999.99")]
    // Rounded past its range: an error under this session's ARITHABORT on, NULL under a caller's ARITHABORT off. Lost either way.
    [InlineData("decimal(5,2)", "999.995", "lax", " ! 8115")]
    [InlineData("decimal(5,2)", "1000", "lax", " ! 8115")]
    [InlineData("decimal(5,2)", "1e-7", "lax", " ! 8114")]
    [InlineData("decimal(5,2)", "true", "lax", " ! 8114")]
    [InlineData("money", "1e3", "lax", " ! 235")]
    [InlineData("float", "1e3", "lax", "a: 1000")]
    [InlineData("float", "\"3.5\"", "lax", "a: 3.5")]
    [InlineData("float", "true", "lax", " ! 8114")]
    [InlineData("date", "\"2024-01-31\"", "lax", "a: 01/31/2024 00:00:00")]
    [InlineData("date", "\"2024-01-31T10:20:30\"", "lax", "a: 01/31/2024 00:00:00")]
    [InlineData("date", "3", "lax", " ! 241")]
    [InlineData("date", "true", "lax", " ! 241")]
    // A number's text may be a date: 2024 and 20240131 are, 10 isn't. So a date column keeps some numbers.
    [InlineData("datetime2", "20240131", "lax", "a: 01/31/2024 00:00:00")]
    [InlineData("date", "2024", "lax", "a: 01/01/2024 00:00:00")]
    [InlineData("time", "1200", "lax", "a: 00:00:00")]
    [InlineData("date", "10", "lax", " ! 241")]
    [InlineData("uniqueidentifier", "\"6f9619ff-8b86-d011-b42d-00c04fd430c8\"", "lax", "a: 6f9619ff-8b86-d011-b42d-00c04fd430c8")]
    [InlineData("uniqueidentifier", "3", "lax", " ! 8169")]
    [InlineData("uniqueidentifier", "12345678901234567890123456789012", "lax", " ! 8169")]
    [InlineData("uniqueidentifier", "true", "lax", " ! 8169")]
    [InlineData("nvarchar(5)", "\"abcdefgh\"", "lax", "a: abcde")]
    [InlineData("nvarchar(5)", "1e3", "lax", "a: 1e3")]
    [InlineData("nvarchar(5)", "true", "lax", "a: true")]
    [InlineData("nvarchar(5)", "123456", "lax", "a: 12345")]
    [InlineData("varchar(5)", "-12345", "lax", "a: -1234")]
    [InlineData("varchar(5)", "0.30000000000000004", "lax", "a: 0.300")]
    [InlineData("varchar(4)", "true", "lax", "a: true")]
    [InlineData("varchar(1)", "false", "lax", "a: f")]
    [InlineData("varchar(3)", "true", "lax", "a: tru")]
    // Three characters as written, so a bound on the number's value would refuse one the column keeps.
    [InlineData("varchar(3)", "1e3", "lax", "a: 1e3")]
    [InlineData("nvarchar(max)", "{\"x\":1}", "lax", "a: null")]
    public async Task A_with_column_converts_a_value_from_its_json_text(string type, string value, string mode, string outcome) =>
        Assert.Equal(outcome, await Run($"DECLARE @p nvarchar(max) = N'{{\"a\":{value}}}'; SELECT a FROM OPENJSON(@p) WITH (a {type} '{mode} $.a');"));

    /// <summary>
    /// A value a <c>WITH</c> column can't convert fails the call with the session's <c>ANSI_WARNINGS</c> and <c>ARITHABORT</c> on, and
    /// again with both off, where an overflow would be NULL instead (decision 0038): a string that isn't a number, a date or a GUID,
    /// at any length; a number with a fraction at an integer type; a boolean at a number, date or GUID type; and a number at a GUID.
    /// <c>"-"</c> converts, to 0 at an integer type and to NULL at a <c>decimal</c> under both off, so a string that must not convert
    /// is written in letters.
    /// </summary>
    [Theory]
    [InlineData("int", "\"x\"", " ! 245")]
    [InlineData("int", "\"xxxxx\"", " ! 245")]
    [InlineData("int", "0.5", " ! 245")]
    [InlineData("int", "true", " ! 245")]
    [InlineData("smallint", "\"x\"", " ! 245")]
    [InlineData("tinyint", "0.5", " ! 245")]
    [InlineData("bigint", "\"x\"", " ! 8114")]
    [InlineData("bigint", "0.5", " ! 8114")]
    [InlineData("bigint", "true", " ! 8114")]
    [InlineData("bit", "\"x\"", " ! 245")]
    [InlineData("bit", "0.5", " ! 245")]
    [InlineData("bit", "-0.5", " ! 245")]
    [InlineData("bit", "1.5", " ! 245")]
    [InlineData("decimal(5,2)", "\"x\"", " ! 8114")]
    [InlineData("decimal(5,2)", "true", " ! 8114")]
    [InlineData("numeric(10,0)", "\"xx\"", " ! 8114")]
    [InlineData("money", "\"x\"", " ! 235")]
    [InlineData("money", "true", " ! 235")]
    [InlineData("smallmoney", "\"x\"", " ! 293")]
    [InlineData("float", "\"x\"", " ! 8114")]
    [InlineData("real", "true", " ! 8114")]
    [InlineData("date", "\"x\"", " ! 241")]
    [InlineData("datetime", "\"x\"", " ! 241")]
    [InlineData("datetime2", "true", " ! 241")]
    [InlineData("datetimeoffset", "\"x\"", " ! 241")]
    [InlineData("time", "\"x\"", " ! 241")]
    [InlineData("uniqueidentifier", "\"x\"", " ! 8169")]
    [InlineData("uniqueidentifier", "1", " ! 8169")]
    [InlineData("uniqueidentifier", "true", " ! 8169")]
    [InlineData("int", "\"-\"", "a: 0")]
    public async Task A_value_a_with_column_can_t_convert_fails_whatever_the_session_s_options(string type, string value, string outcome)
    {
        var read = $"DECLARE @p nvarchar(max) = N'{{\"a\":{value}}}'; SELECT a FROM OPENJSON(@p) WITH (a {type} '$.a');";
        Assert.Equal(outcome, await Run("SET ANSI_WARNINGS ON; SET ARITHABORT ON; " + read));
        Assert.Equal(outcome, await Run("SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; " + read));
    }

    /// <summary>The caller's three combinations of <c>ANSI_WARNINGS</c> and <c>ARITHABORT</c> with either on, each as the batch that sets it.</summary>
    private static readonly string[] Sessions =
    [
        "SET ANSI_WARNINGS ON; SET ARITHABORT ON; ",
        "SET ANSI_WARNINGS ON; SET ARITHABORT OFF; ",
        "SET ANSI_WARNINGS OFF; SET ARITHABORT ON; ",
    ];

    private const string BothOff = "SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; ";

    /// <summary>
    /// A number past a <c>WITH</c> column's range, the nearest on each side: past an integer type's ends, and a 5 in the place after a
    /// decimal's or money's last, which rounds away from the range. It fails the call where <c>ANSI_WARNINGS</c> or <c>ARITHABORT</c>
    /// is on, and with both off the call goes on (the column gives NULL, or a value it read before:
    /// <see cref="With_both_options_off_an_overflowing_with_column_gives_null_or_the_value_it_last_read"/>). So a declaration that
    /// allows one is warned of only where the project declares a session with either on (6n-e).
    /// </summary>
    [Theory]
    [InlineData("tinyint", "256", 244)]
    [InlineData("tinyint", "-1", 244)]
    [InlineData("smallint", "32768", 244)]
    [InlineData("smallint", "-32769", 244)]
    [InlineData("int", "2147483648", 248)]
    [InlineData("int", "-2147483649", 248)]
    [InlineData("bigint", "9223372036854775808", 8115)]
    [InlineData("bigint", "-9223372036854775809", 8115)]
    [InlineData("decimal(5,2)", "999.995", 8115)]
    [InlineData("decimal(5,2)", "-999.995", 8115)]
    [InlineData("numeric(5,0)", "99999.5", 8115)]
    [InlineData("numeric(5,0)", "-99999.5", 8115)]
    [InlineData("decimal(38,0)", "99999999999999999999999999999999999999.5", 8115)]
    [InlineData("money", "922337203685477.58075", 8115)]
    [InlineData("money", "-922337203685477.58085", 8115)]
    [InlineData("smallmoney", "214748.36475", 8115)]
    [InlineData("smallmoney", "-214748.36485", 8115)]
    [InlineData("real", "3.4028236e38", 8115)]
    [InlineData("real", "-3.4028236e38", 8115)]
    [InlineData("float", "1.7976931348623159e308", 8115)]
    public async Task A_number_past_a_with_columns_range_fails_only_where_ansi_warnings_or_arithabort_is_on(string type, string value, int error)
    {
        var read = $"DECLARE @p nvarchar(max) = N'{{\"a\":{value}}}'; SELECT a FROM OPENJSON(@p) WITH (a {type} '$.a');";
        foreach (var session in Sessions)
            Assert.Equal($" ! {error}", await Run(session + read));
        Assert.DoesNotContain("!", await Run(BothOff + read), StringComparison.Ordinal);
    }

    /// <summary>
    /// The nearest value inside each range converts, under every combination: each end, and a decimal's or money's end with a 4 in
    /// the place after, which rounds back to it.
    /// </summary>
    [Theory]
    [InlineData("tinyint", "255")]
    [InlineData("tinyint", "0")]
    [InlineData("bigint", "9223372036854775807")]
    [InlineData("bigint", "-9223372036854775808")]
    [InlineData("decimal(5,2)", "999.994")]
    [InlineData("decimal(5,2)", "-999.994")]
    [InlineData("numeric(5,0)", "99999.4")]
    [InlineData("money", "922337203685477.58074")]
    [InlineData("money", "-922337203685477.58084")]
    [InlineData("smallmoney", "214748.36474")]
    [InlineData("smallmoney", "-214748.36484")]
    [InlineData("real", "3.4028235e38")]
    [InlineData("real", "-3.4028235e38")]
    [InlineData("bit", "2")]
    [InlineData("bit", "-1")]
    public async Task The_nearest_number_inside_a_with_columns_range_converts_whatever_the_options(string type, string value)
    {
        var read = $"DECLARE @p nvarchar(max) = N'{{\"a\":{value}}}'; SELECT a FROM OPENJSON(@p) WITH (a {type} '$.a');";
        foreach (var session in Sessions.Append(BothOff))
            Assert.DoesNotContain("!", await Run(session + read), StringComparison.Ordinal);
    }

    /// <summary>
    /// A number written with an exponent, as <c>JSON.stringify</c> writes one of 1e21 or more and one under 1e-6 (Node 24:
    /// <c>1e+21</c>, <c>1e-7</c>), fails at every integer, <c>bit</c>, decimal and money type, whatever the options: the column
    /// converts the JSON text, as a string is converted, and these types take no exponent in a string. <c>real</c> and <c>float</c>
    /// take it.
    /// </summary>
    [Theory]
    [InlineData("tinyint", "1e+21", " ! 245")]
    [InlineData("int", "-1e+21", " ! 245")]
    [InlineData("int", "1e-7", " ! 245")]
    [InlineData("bit", "1e+21", " ! 245")]
    [InlineData("bit", "-1e+21", " ! 245")]
    [InlineData("bigint", "1e+21", " ! 8114")]
    [InlineData("decimal(5,2)", "1e-7", " ! 8114")]
    [InlineData("numeric(5,2)", "1e-7", " ! 8114")]
    [InlineData("decimal(38,10)", "1e-7", " ! 8114")]
    [InlineData("decimal(38,10)", "1e+21", " ! 8114")]
    [InlineData("decimal(22,0)", "1e+21", " ! 8114")]
    [InlineData("decimal(38,0)", "-1e+21", " ! 8114")]
    [InlineData("money", "1e-7", " ! 235")]
    [InlineData("smallmoney", "1e-7", " ! 293")]
    [InlineData("real", "1e+21", "a: 1E+21")]
    [InlineData("float", "1e-7", "a: 1E-07")]
    public async Task A_number_written_with_an_exponent_fails_at_every_exact_numeric_type_whatever_the_options(string type, string value, string outcome)
    {
        var read = $"DECLARE @p nvarchar(max) = N'{{\"a\":{value}}}'; SELECT a FROM OPENJSON(@p) WITH (a {type} '$.a');";
        foreach (var session in Sessions.Append(BothOff))
            Assert.Equal(outcome, await Run(session + read));
    }

    /// <summary>
    /// A <c>SET</c> of <c>ANSI_WARNINGS</c> or <c>ARITHABORT</c> off in a procedure overrides what its caller set, for the rest of it
    /// and the procedures it calls (0038): with both set off the overflow runs whatever the caller set; with one, it runs for a caller
    /// with the other off, and fails for one with the other on. <c>SET ANSI_DEFAULTS OFF</c> sets <c>ANSI_WARNINGS</c> off as one
    /// does, and leaves <c>ARITHABORT</c> as it was.
    /// </summary>
    [Fact]
    public async Task A_set_of_either_option_off_in_the_body_or_a_callee_overrides_the_callers()
    {
        string[] procedures =
        [
            "CREATE PROCEDURE dbo.hx_both @p nvarchar(max) AS SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; SELECT a FROM OPENJSON(@p) WITH (a tinyint '$.a');",
            "CREATE PROCEDURE dbo.hx_aw @p nvarchar(max) AS SET ANSI_WARNINGS OFF; SELECT a FROM OPENJSON(@p) WITH (a tinyint '$.a');",
            "CREATE PROCEDURE dbo.hx_aa @p nvarchar(max) AS SET ARITHABORT OFF; SELECT a FROM OPENJSON(@p) WITH (a tinyint '$.a');",
            "CREATE PROCEDURE dbo.hx_callee @p nvarchar(max) AS EXEC dbo.hx_both @p = @p;",
            "CREATE PROCEDURE dbo.hx_defaults @p nvarchar(max) AS SET ANSI_DEFAULTS OFF; SELECT a FROM OPENJSON(@p) WITH (a tinyint '$.a');",
            "CREATE PROCEDURE dbo.hx_defaults_aa @p nvarchar(max) AS SET ANSI_DEFAULTS OFF; SET ARITHABORT OFF; SELECT a FROM OPENJSON(@p) WITH (a tinyint '$.a');",
        ];
        const string call = "EXEC dbo.{0} @p = N'{{\"a\":256}}';";
        foreach (var session in Sessions.Append(BothOff))
        {
            Assert.DoesNotContain("!", await Run(session + string.Format(CultureInfo.InvariantCulture, call, "hx_both"), procedures), StringComparison.Ordinal);
            Assert.DoesNotContain("!", await Run(session + string.Format(CultureInfo.InvariantCulture, call, "hx_callee"), procedures), StringComparison.Ordinal);
            Assert.DoesNotContain("!", await Run(session + string.Format(CultureInfo.InvariantCulture, call, "hx_defaults_aa"), procedures), StringComparison.Ordinal);
        }

        // ANSI_DEFAULTS OFF sets ANSI_WARNINGS off and leaves ARITHABORT as the caller set it.
        Assert.Equal(" ! 244", await Run("SET ANSI_WARNINGS ON; SET ARITHABORT ON; " + string.Format(CultureInfo.InvariantCulture, call, "hx_defaults"), procedures));
        Assert.DoesNotContain("!", await Run("SET ANSI_WARNINGS ON; SET ARITHABORT OFF; " + string.Format(CultureInfo.InvariantCulture, call, "hx_defaults"), procedures), StringComparison.Ordinal);

        Assert.Equal(" ! 244", await Run("SET ANSI_WARNINGS ON; SET ARITHABORT ON; " + string.Format(CultureInfo.InvariantCulture, call, "hx_aw"), procedures));
        Assert.DoesNotContain("!", await Run("SET ANSI_WARNINGS ON; SET ARITHABORT OFF; " + string.Format(CultureInfo.InvariantCulture, call, "hx_aw"), procedures), StringComparison.Ordinal);
        Assert.Equal(" ! 244", await Run("SET ANSI_WARNINGS ON; SET ARITHABORT ON; " + string.Format(CultureInfo.InvariantCulture, call, "hx_aa"), procedures));
        Assert.DoesNotContain("!", await Run("SET ANSI_WARNINGS OFF; SET ARITHABORT ON; " + string.Format(CultureInfo.InvariantCulture, call, "hx_aa"), procedures), StringComparison.Ordinal);
    }

    /// <summary>
    /// A <c>json</c> parameter keeps each number written out, so a <c>WITH</c> column reading it never sees an exponent: <c>1e-7</c>
    /// converts at a decimal or money, <c>1e+21</c> is an overflow at an integer type and converts at a decimal that holds it, and
    /// only <c>bit</c> still fails on it whatever the options. A number past a range overflows as through text, and a fraction fails at
    /// an integer type and <c>bit</c>. The same holds where a string parameter is passed to a callee's <c>json</c> one.
    /// </summary>
    [Theory]
    [InlineData("int", "1e+21", " ! 248", "")]
    [InlineData("tinyint", "256", " ! 244", "")]
    [InlineData("decimal(5,2)", "999.995", " ! 8115", "")]
    [InlineData("decimal(9,3)", "1e-7", "a: 0.000", "a: 0.000")]
    [InlineData("money", "1e-7", "a: 0.0000", "a: 0.0000")]
    [InlineData("smallmoney", "1e-7", "a: 0.0000", "a: 0.0000")]
    [InlineData("decimal(38,0)", "1e+21", "a: 1000000000000000000000", "a: 1000000000000000000000")]
    // Text too short for a number doesn't cut it, as a read of nvarchar text does: an integer is an asterisk, and any other an error.
    [InlineData("varchar(5)", "12345", "a: 12345", "a: 12345")]
    [InlineData("varchar(5)", "1234567", "a: *", "a: *")]
    [InlineData("varchar(5)", "-1234.5", " ! 8115", "")]
    [InlineData("varchar(5)", "1e-7", " ! 8115", "")]
    [InlineData("varchar(10)", "1e+21", " ! 8115", "")]
    [InlineData("varchar(3)", "true", "a: tru", "a: tru")]
    [InlineData("bit", "1e+21", " ! 245", " ! 245")]
    [InlineData("bit", "0.5", " ! 245", " ! 245")]
    [InlineData("int", "0.5", " ! 245", " ! 245")]
    public async Task A_json_parameter_writes_its_numbers_out_so_an_exponent_fails_only_at_bit(string type, string value, string on, string off)
    {
        string[] procedures =
        [
            $"CREATE PROCEDURE dbo.hx_json @p json AS SELECT a FROM OPENJSON(@p) WITH (a {type} '$.a');",
            "CREATE PROCEDURE dbo.hx_text @p nvarchar(max) AS EXEC dbo.hx_json @p = @p;",
        ];
        foreach (var procedure in new[] { "hx_json", "hx_text" })
        {
            var call = $"EXEC dbo.{procedure} @p = N'{{\"a\":{value}}}';";
            foreach (var session in Sessions)
                Assert.Equal(on, await Run(session + call, procedures));
            var both = await Run(BothOff + call, procedures);
            if (off.Length > 0)
                Assert.Equal(off, both);
            else
                Assert.DoesNotContain("!", both, StringComparison.Ordinal);
        }
    }

    /// <summary>A procedure that reads its parameter's one value with a <c>WITH</c> column of <c>tinyint</c>.</summary>
    private const string ReadsOneTinyint = "CREATE PROCEDURE dbo.hx_qty @p nvarchar(max) AS SELECT a FROM OPENJSON(@p) WITH (a tinyint '$.a');";

    /// <summary>
    /// A known server behaviour: with both options off, a <c>WITH</c> column whose number overflows gives the value it last read in an
    /// earlier row of the same run. Where the run has read none, it gives NULL, or the value an earlier run of the statement last read.
    /// An earlier run's value may be there only under the same plan
    /// (<see cref="A_new_plan_forgets_the_value_an_overflowing_with_column_last_read"/>), and isn't certain even then: the server
    /// was seen to forget it while it kept the plan. Either is a value of the column's type, or NULL, so no type haruspex gives rests
    /// on which; but nothing may claim it is NULL.
    /// </summary>
    [Fact]
    public async Task With_both_options_off_an_overflowing_with_column_gives_null_or_the_value_it_last_read()
    {
        // The rows of one run. RECOMPILE in the first, since under a plan it ran with before, its first row may be 3, not NULL.
        Assert.Equal("a: null;3", await Run(BothOff + "SELECT a FROM OPENJSON(N'[{\"a\":256},{\"a\":3}]') WITH (a tinyint '$.a') OPTION (RECOMPILE);"));
        Assert.Equal("a: 7;7;7;7;3", await Run(BothOff + "SELECT a FROM OPENJSON(N'[{\"a\":7},{\"a\":256},{\"a\":-1},{\"a\":1000},{\"a\":3}]') WITH (a tinyint '$.a');"));

        // Two runs: nearly always 255 again, and now and then NULL.
        var twice = await Run(BothOff + "EXEC dbo.hx_qty @p = N'{\"a\":255}'; EXEC dbo.hx_qty @p = N'{\"a\":256}';", ReadsOneTinyint);
        Assert.True(twice is "a: 255 | a: 255" or "a: 255 | a: null", twice);
    }

    /// <summary>
    /// A value an earlier run read is never there under a new plan: after <c>sp_recompile</c> of the procedure, an overflow gives NULL
    /// though the call before read 255.
    /// </summary>
    [Fact]
    public async Task A_new_plan_forgets_the_value_an_overflowing_with_column_last_read() =>
        Assert.Equal(
            "a: 255 | a: null",
            await Run(BothOff + "EXEC dbo.hx_qty @p = N'{\"a\":255}'; EXEC sp_recompile N'dbo.hx_qty'; EXEC dbo.hx_qty @p = N'{\"a\":256}';", ReadsOneTinyint));

    /// <summary>
    /// A <c>varchar(n)</c> column counts bytes of its collation's code page, so under UTF-8 a string of n characters may be cut, and
    /// one it keeps whole is never more than n characters long: a maximum of n characters never refuses a string it keeps.
    /// </summary>
    [Theory]
    [InlineData("\"éé\"", "a,b: éé,4")]
    [InlineData("\"ééé\"", "a,b: éé,4")]
    [InlineData("\"abcde\"", "a,b: abcde,5")]
    public async Task A_varchar_column_counts_bytes_so_a_string_it_keeps_has_at_most_n_characters(string value, string outcome) =>
        Assert.Equal(outcome, await Run($$"""
            DECLARE @p nvarchar(max) = N'{"a":{{value}}}';
            SELECT a, DATALENGTH(a) AS b FROM OPENJSON(@p) WITH (a varchar(5) COLLATE Latin1_General_100_CI_AS_SC_UTF8 '$.a');
            """));

    /// <summary>
    /// <c>JSON_VALUE</c> keeps a scalar's text, and gives NULL under lax, or an error under strict, for an object or an array;
    /// <c>JSON_QUERY</c> and an <c>AS JSON</c> column keep an object or an array and give NULL, or an error, for a scalar.
    /// </summary>
    [Theory]
    [InlineData("JSON_VALUE(@p, '$.a')", "{\"a\":1e3}", "a: 1e3")]
    [InlineData("JSON_VALUE(@p, '$.a')", "{\"a\":true}", "a: true")]
    [InlineData("JSON_VALUE(@p, '$.a')", "{\"a\":{\"x\":1}}", "a: null")]
    [InlineData("JSON_VALUE(@p, 'strict $.a')", "{\"a\":[1]}", " ! 13623")]
    [InlineData("JSON_VALUE(@p, 'strict $.a')", "{\"a\":null}", "a: null")]
    [InlineData("JSON_QUERY(@p, '$.a')", "{\"a\":\"x\"}", "a: null")]
    [InlineData("JSON_QUERY(@p, 'strict $.a')", "{\"a\":3}", " ! 13624")]
    [InlineData("JSON_QUERY(@p, '$.a')", "{\"a\":[1,{\"y\":2}]}", "a: [1,{\"y\":2}]")]
    [InlineData("(SELECT a FROM OPENJSON(@p) WITH (a nvarchar(max) '$.a' AS JSON))", "{\"a\":3}", "a: null")]
    [InlineData("(SELECT a FROM OPENJSON(@p) WITH (a nvarchar(max) 'strict $.a' AS JSON))", "{\"a\":3}", " ! 13624")]
    [InlineData("(SELECT a FROM OPENJSON(@p) WITH (a nvarchar(max) '$.a' AS JSON))", "{\"a\":{}}", "a: {}")]
    public async Task Json_value_keeps_a_scalar_and_json_query_an_object_or_array(string read, string json, string outcome) =>
        Assert.Equal(outcome, await Run($"DECLARE @p nvarchar(max) = N'{json}'; SELECT {read} AS a;"));

    /// <summary>
    /// <c>OPENJSON</c> reads only an object or an array: any other text fails the call, under a parameter of each type, and NULL
    /// gives no rows. A <c>json</c> parameter refuses a scalar as soon as it is given one. With <c>WITH</c>, an array's items are
    /// rows, an object is one row, and an empty array or object is no row, so a strict column never fails on it.
    /// </summary>
    [Theory]
    [InlineData("nvarchar(max)", "N'[{\"a\":1},{\"a\":2}]'", "a: 1;2")]
    [InlineData("nvarchar(max)", "N'{\"a\":1}'", "a: 1")]
    [InlineData("nvarchar(max)", "N'[]'", "a: ")]
    [InlineData("nvarchar(max)", "N'{}'", "a: ")]
    [InlineData("nvarchar(max)", "N'3'", " ! 13609")]
    [InlineData("nvarchar(max)", "N'\"x\"'", " ! 13609")]
    [InlineData("nvarchar(max)", "N'null'", " ! 13609")]
    [InlineData("nvarchar(max)", "NULL", "a: ")]
    [InlineData("varchar(max)", "'3'", " ! 13609")]
    [InlineData("json", "N'[{\"a\":1}]'", "a: 1")]
    [InlineData("json", "N'3'", " ! 13609")]
    [InlineData("json", "N'null'", " ! 13609")]
    public async Task Openjson_with_reads_an_object_or_an_array_of_objects_and_fails_on_anything_else(string type, string argument, string outcome) =>
        Assert.Equal(outcome, await Run(
            $"EXEC dbo.obs_lines @p = {argument};",
            $"CREATE PROCEDURE dbo.obs_lines @p {type} AS SELECT a FROM OPENJSON(@p) WITH (a int 'strict $.a');"));

    /// <summary>
    /// Under a lax path an item of the array that isn't an object is a row of NULLs, so whatever it held is lost; under a strict one
    /// it fails the call.
    /// </summary>
    [Theory]
    [InlineData("lax", "a: 1;null;null;null")]
    [InlineData("strict", " ! 13608")]
    public async Task An_item_that_is_not_an_object_is_a_row_of_nulls_under_lax_and_an_error_under_strict(string mode, string outcome) =>
        Assert.Equal(outcome, await Run($"DECLARE @p nvarchar(max) = N'[{{\"a\":1}},3,[1],null]'; SELECT a FROM OPENJSON(@p) WITH (a int '{mode} $.a');"));

    /// <summary>
    /// A key is found only as it is cased, and of two keys alike the first is read, by every read and under strict without an
    /// error. A <c>WITH</c> column with no path reads the key spelled as the column is named.
    /// </summary>
    [Theory]
    [InlineData("{\"Sku\":\"a\"}", "SELECT JSON_VALUE(@p, '$.sku') AS a;", "a: null")]
    [InlineData("{\"Sku\":\"a\"}", "SELECT JSON_VALUE(@p, 'strict $.sku') AS a;", " ! 13608")]
    [InlineData("{\"Sku\":\"a\",\"sku\":\"b\"}", "SELECT JSON_VALUE(@p, '$.sku') AS a;", "a: b")]
    [InlineData("{\"a\":1,\"a\":2}", "SELECT JSON_VALUE(@p, 'strict $.a') AS a;", "a: 1")]
    [InlineData("{\"a\":\"x\",\"a\":{\"y\":1}}", "SELECT JSON_QUERY(@p, '$.a') AS a;", "a: null")]
    [InlineData("{\"a\":1,\"a\":2}", "SELECT a FROM OPENJSON(@p) WITH (a int 'strict $.a');", "a: 1")]
    [InlineData("{\"Qty\":7,\"qty\":8}", "SELECT qty AS a FROM OPENJSON(@p) WITH (qty int);", "a: 8")]
    [InlineData("{\"order id\":7}", "SELECT [order id] AS a FROM OPENJSON(@p) WITH ([order id] int);", "a: 7")]
    [InlineData("{\"a.b\":7,\"a\":{\"b\":8}}", "SELECT JSON_VALUE(@p, '$.\"a.b\"') AS a;", "a: 7")]
    public async Task A_key_is_found_as_it_is_cased_and_the_first_of_two_is_read(string json, string read, string outcome) =>
        Assert.Equal(outcome, await Run($"DECLARE @p nvarchar(max) = N'{json}'; {read}"));

    /// <summary>
    /// A strict read that runs fails the call when its key is missing: each form the inference takes as certain to run, given
    /// <c>{"b":1}</c>, or <c>[{"a":1},{"b":1}]</c> for a row source.
    /// </summary>
    [Theory]
    [InlineData("SET @v = JSON_VALUE(@p, 'strict $.a');")]
    [InlineData("SET @v = JSON_QUERY(@p, 'strict $.a');")]
    [InlineData("DECLARE @w nvarchar(100) = JSON_VALUE(@p, 'strict $.a');")]
    [InlineData("SELECT @v = JSON_VALUE(@p, 'strict $.a');")]
    [InlineData("SELECT JSON_VALUE(@p, 'strict $.a') AS a;")]
    [InlineData("SELECT a FROM OPENJSON(@p) WITH (a int 'strict $.a');")]
    [InlineData("SELECT b FROM OPENJSON(@p) WITH (a int 'strict $.a', b int '$.b');")]
    [InlineData("SELECT COUNT(*) AS n FROM OPENJSON(@p) WITH (a int 'strict $.a');")]
    [InlineData("INSERT @t (a) SELECT a FROM OPENJSON(@p) WITH (a int 'strict $.a');")]
    [InlineData("SELECT a INTO #t FROM OPENJSON(@p) WITH (a int 'strict $.a');")]
    [InlineData("SELECT a FROM OPENJSON(@p, '$.lines') WITH (a int 'strict $.a');", "{\"lines\":[{\"a\":1},{\"b\":1}]}")]
    public async Task A_strict_read_certain_to_run_fails_on_a_missing_key(string statement, string json = "[{\"a\":1},{\"b\":1}]") =>
        Assert.Equal(13608, (await ObservedCall.Run(server, [Body(statement)], $"EXEC dbo.obs_reads @p = N'{json}', @f = 0;")).Error);

    /// <summary>
    /// A strict read that doesn't run doesn't fail: a branch not taken, a loop not entered, a statement after <c>RETURN</c> or
    /// skipped by <c>GOTO</c>, a <c>CASE</c> branch not taken, a second argument of
    /// <c>ISNULL</c> or <c>COALESCE</c>, and <c>OPENJSON</c> under <c>TOP</c>, a <c>WHERE</c> that keeps no row, <c>EXISTS</c>, or
    /// a join or an <c>APPLY</c> from an empty table. None is certain to run, so none makes a key required.
    /// </summary>
    [Theory]
    [InlineData("IF @f = 1 SET @v = JSON_VALUE(@p, 'strict $.a');")]
    [InlineData("WHILE @f = 1 BEGIN SET @v = JSON_VALUE(@p, 'strict $.a'); SET @f = 0; END;")]
    [InlineData("RETURN; SET @v = JSON_VALUE(@p, 'strict $.a');")]
    [InlineData("GOTO done; SET @v = JSON_VALUE(@p, 'strict $.a'); done: SET @v = N'x';")]
    [InlineData("SET @v = CASE WHEN @f = 1 THEN JSON_VALUE(@p, 'strict $.a') END;")]
    [InlineData("SET @v = ISNULL(N'x', JSON_VALUE(@p, 'strict $.a'));")]
    [InlineData("SET @v = COALESCE(N'x', JSON_VALUE(@p, 'strict $.a'));")]
    [InlineData("SELECT TOP (1) a FROM OPENJSON(@p) WITH (a int 'strict $.a');")]
    [InlineData("SELECT a FROM OPENJSON(@p) WITH (a int 'strict $.a') WHERE 1 = 0;")]
    [InlineData("IF EXISTS (SELECT 1 FROM OPENJSON(@p) WITH (a int 'strict $.a')) SET @v = N'x';")]
    [InlineData("SELECT j.a FROM @t AS t CROSS JOIN OPENJSON(@p) WITH (a int 'strict $.a') AS j;")]
    [InlineData("SELECT j.a FROM @t AS t CROSS APPLY OPENJSON(@p) WITH (a int 'strict $.a') AS j;")]
    public async Task A_strict_read_that_does_not_run_does_not_fail(string statement) =>
        Assert.Null((await ObservedCall.Run(server, [Body(statement)], "EXEC dbo.obs_reads @p = N'[{\"a\":1},{\"b\":1}]', @f = 0;")).Error);

    /// <summary>
    /// <c>SET ROWCOUNT</c> stops a query after its rows, from a literal or a variable, so neither a strict read nor a conversion of a
    /// later item runs: it ends what is certain to run, as <c>TOP</c> does. A caller's own session's <c>SET ROWCOUNT</c> reaches
    /// inside the procedure the same way, which the inference doesn't follow: it assumes the caller's session runs with
    /// <c>ROWCOUNT</c> 0, as the generated function's does, as it assumes <c>ARITHABORT</c>.
    /// </summary>
    [Theory]
    [InlineData("SET ROWCOUNT 1; SELECT a FROM OPENJSON(@p) WITH (a int 'strict $.a');", "[{\"a\":1},{\"b\":1}]")]
    [InlineData("DECLARE @n int = 1; SET ROWCOUNT @n; SELECT a FROM OPENJSON(@p) WITH (a int 'strict $.a');", "[{\"a\":1},{\"b\":1}]")]
    [InlineData("SET ROWCOUNT 1; INSERT @t (a) SELECT a FROM OPENJSON(@p) WITH (a int 'strict $.a');", "[{\"a\":1},{\"b\":1}]")]
    [InlineData("SET ROWCOUNT 1; SELECT a FROM OPENJSON(@p) WITH (a int '$.a', q int '$.q');", "[{\"a\":1},{\"q\":true}]")]
    public async Task Set_rowcount_stops_openjson_before_a_later_item_fails(string statement, string json) =>
        Assert.Null((await ObservedCall.Run(server, [Body(statement)], $"EXEC dbo.obs_reads @p = N'{json}', @f = 0;")).Error);

    /// <summary>
    /// The empty object gives <c>OPENJSON … WITH</c> no row, at the root or at a lax row path, so its strict columns never run on it;
    /// an object with any other key gives a row, and an array's empty object is a row too. So the empty object is allowed where the
    /// rows require a key, and nothing else that lacks it.
    /// </summary>
    [Theory]
    [InlineData("SELECT a FROM OPENJSON(@p) WITH (a int 'strict $.a');", "{}", null)]
    [InlineData("SELECT a FROM OPENJSON(@p, '$.items') WITH (a int 'strict $.a');", "{\"items\":{}}", null)]
    [InlineData("SELECT a FROM OPENJSON(@p) WITH (a int 'strict $.a');", "{\"b\":1}", 13608)]
    [InlineData("SELECT a FROM OPENJSON(@p) WITH (a int 'strict $.a');", "[{}]", 13608)]
    public async Task An_empty_object_gives_openjson_with_no_row_and_its_strict_columns_never_fail(string statement, string json, int? error) =>
        Assert.Equal(error, (await ObservedCall.Run(server, [Body(statement)], $"EXEC dbo.obs_reads @p = N'{json}', @f = 0;")).Error);

    /// <summary>
    /// A strict read inside <c>TRY</c> fails, but its <c>CATCH</c> takes the error, so the procedure may handle a missing key: a read
    /// there isn't certain to fail the call. (The test's own transaction can't then commit, 3998, which a caller outside one doesn't
    /// meet.)
    /// </summary>
    [Fact]
    public async Task A_strict_read_inside_try_is_caught_by_its_catch()
    {
        var outcome = await ObservedCall.Run(
            server,
            [Body("BEGIN TRY SET @v = JSON_VALUE(@p, 'strict $.a'); END TRY BEGIN CATCH SELECT ERROR_NUMBER() AS caught; END CATCH;")],
            "EXEC dbo.obs_reads @p = N'{\"b\":1}', @f = 0;");

        Assert.Equal(["caught: 13608"], outcome.Sets);
    }

    /// <summary>
    /// A conversion a <c>WITH</c> column fails fails the call when the column isn't selected, or a <c>WHERE</c> removes its row, as
    /// long as the row source runs.
    /// </summary>
    [Theory]
    [InlineData("SELECT b FROM OPENJSON(@p) WITH (a int '$.a', b int '$.b');")]
    [InlineData("SELECT b FROM OPENJSON(@p) WITH (a int '$.a', b int '$.b') WHERE b = 2;")]
    public async Task A_conversion_that_fails_fails_the_call_whether_or_not_its_column_is_read(string statement) =>
        Assert.Equal(245, (await ObservedCall.Run(server, [Body(statement)], "EXEC dbo.obs_reads @p = N'[{\"a\":\"abc\",\"b\":1},{\"a\":1,\"b\":2}]', @f = 0;")).Error);

    /// <summary>
    /// A parameter passed on, or to dynamic SQL, is read there by keys no read in the procedure names, without an error: so a
    /// procedure that does either can't be said to lose a key it doesn't read itself. Assigned, it holds another value after.
    /// </summary>
    [Fact]
    public async Task A_parameter_passed_on_or_assigned_is_read_beyond_what_the_procedure_reads()
    {
        string[] setup =
        [
            "CREATE PROCEDURE dbo.obs_inner @q nvarchar(max) AS SELECT JSON_VALUE(@q, '$.b') AS b;",
            """
            CREATE PROCEDURE dbo.obs_outer @p nvarchar(max) AS
            SELECT JSON_VALUE(@p, '$.a') AS a;
            EXEC dbo.obs_inner @p;
            EXEC sp_executesql N'SELECT JSON_VALUE(@d, ''$.c'') AS c', N'@d nvarchar(max)', @d = @p;
            SET @p = N'{"a":"replaced"}';
            SELECT JSON_VALUE(@p, '$.a') AS a;
            """,
        ];

        Assert.Equal("a: x | b: y | c: z | a: replaced", await Run("""EXEC dbo.obs_outer N'{"a":"x","b":"y","c":"z"}';""", setup));
    }

    /// <summary>
    /// A body can't declare a variable or a table variable of its parameter's name, in any case where names are compared without
    /// case (134): so every reference of that name in the body is the parameter, and the reads are found by the name alone.
    /// </summary>
    [Theory]
    [InlineData("DECLARE @p int;")]
    [InlineData("DECLARE @P int;")]
    [InlineData("DECLARE @p TABLE (a int);")]
    public async Task A_body_can_t_declare_its_parameter_s_name_again(string declare) =>
        Assert.Equal(134, (await ObservedCall.Run(server, [], $"EXEC sys.sp_executesql N'CREATE PROCEDURE dbo.obs_again @p nvarchar(max) AS {declare}';")).Error);

    /// <summary>A procedure of the parameters <c>@p</c> and <c>@f</c> whose body declares <c>@v</c> and <c>@t</c>, then runs <paramref name="statement"/>.</summary>
    private static string Body(string statement) => $"""
        CREATE PROCEDURE dbo.obs_reads @p nvarchar(max), @f bit AS
        DECLARE @v nvarchar(max);
        DECLARE @t TABLE (a int);
        {statement}
        """;
}
