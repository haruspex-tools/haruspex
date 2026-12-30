using Haruspex.DifferentialTests.Server;
using Haruspex.Ir;

namespace Haruspex.DifferentialTests;

// The functions that read a value's bits (LEFT_SHIFT, RIGHT_SHIFT, BIT_COUNT, GET_BIT, SET_BIT), BASE64_ENCODE, BASE64_DECODE,
// TERTIARY_WEIGHTS and COLLATIONPROPERTY: their types, when each is NULL, what each refuses and when it fails.
// docs/built-in-functions.md, "Bit and encoding functions", gives the rules these rest on.
public partial class FunctionObservationTests
{
    /// <summary>The caller's options under which arithmetic gives NULL where it would fail.</summary>
    private const string OptionsOff = "SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; ";

    /// <summary>A row of one value of each type the bit and Base64 functions read, and some they refuse.</summary>
    private const string BytesRow = """
        (SELECT CAST(1 AS tinyint) AS ti, CAST(1 AS smallint) AS si, CAST(1 AS int) AS i, CAST(1 AS bigint) AS bi, CAST(1 AS bit) AS bt, CAST(5 AS binary(4)) AS b,
                CAST(0x0102 AS varbinary(8)) AS vb, CAST(0x01 AS varbinary(6000)) AS b6000, CAST(0x01 AS varbinary(6001)) AS b6001, CAST(0x0102 AS varbinary(max)) AS mb,
                CAST(1 AS rowversion) AS rv, CAST(1 AS decimal(9,2)) AS d, CAST(1 AS float) AS f, CAST('QQ==' AS char(8)) AS c, CAST('QQ==' AS varchar(10)) AS s,
                CAST('QQ==' AS varchar(5000)) AS s5000, CAST('QQ==' AS varchar(max)) AS vm, CAST(N'QQ==' AS nvarchar(10)) AS ns) AS x
        """;

    /// <summary>A variable of <paramref name="bytes"/> bytes of <c>varbinary(max)</c>, named <c>@m</c>.</summary>
    private static string Long(int bytes) => $"DECLARE @m varbinary(max) = CAST(REPLICATE(CAST('a' AS varchar(max)), {bytes}) AS varbinary(max)); ";

    [Fact]
    public async Task The_bit_functions_keep_their_values_type_and_are_null_only_for_a_null_argument()
    {
        // The value's own type, binary(4) too; varbinary(8000) of varbinary(max). GET_BIT is a bit.
        Assert.Equal(
            "a tinyint, b smallint, c int, d bigint, e binary(4), f varbinary(8), g varbinary(8000)",
            await Describe($"SELECT LEFT_SHIFT(ti, 1) AS a, RIGHT_SHIFT(si, ti) AS b, LEFT_SHIFT(i, bi) AS c, RIGHT_SHIFT(bi, si) AS d, LEFT_SHIFT(b, 1) AS e, RIGHT_SHIFT(vb, 1) AS f, LEFT_SHIFT(mb, 1) AS g FROM {BytesRow}"));
        Assert.Equal(
            "a tinyint, b smallint, c int, d bigint, e binary(4), f varbinary(8), g varbinary(8000)",
            await Describe($"SELECT SET_BIT(ti, 1) AS a, SET_BIT(si, ti, 0) AS b, SET_BIT(i, bi, bt) AS c, SET_BIT(bi, si, bi) AS d, SET_BIT(b, 1) AS e, SET_BIT(vb, 1, ti) AS f, SET_BIT(mb, 1) AS g FROM {BytesRow}"));
        Assert.Equal(
            "a bit, b bit, c bit, d bit, e bit, f bit, g bit",
            await Describe($"SELECT GET_BIT(ti, 1) AS a, GET_BIT(si, ti) AS b, GET_BIT(i, bi) AS c, GET_BIT(bi, si) AS d, GET_BIT(b, 1) AS e, GET_BIT(vb, 1) AS f, GET_BIT(mb, 1) AS g FROM {BytesRow}"));

        // NULL when any argument is, the bit to set too.
        Assert.Equal(
            "a,b,c,d,e,f,g: null,null,null,null,null,null,null",
            (await Run([], """
                DECLARE @n int = NULL, @b varbinary(8) = NULL, @bit bit = NULL;
                SELECT LEFT_SHIFT(@n, 1) AS a, RIGHT_SHIFT(1, @n) AS b, GET_BIT(@b, 1) AS c, GET_BIT(1, @n) AS d, SET_BIT(@b, 1) AS e, SET_BIT(1, @n) AS f, SET_BIT(1, 1, @bit) AS g;
                """)).ToString());

        // And otherwise a value: a shift past the width gives 0 and a negative one goes the other way, so neither overflows.
        Assert.Equal(
            "a,b,c,d,e,f,g,h: -2147483648,0,1,4611686018427387904,0x00000014,1,13,4",
            (await Run([], """
                SELECT LEFT_SHIFT(1, 31) AS a, LEFT_SHIFT(1, 32) AS b, LEFT_SHIFT(2, -1) AS c, RIGHT_SHIFT(CAST(-9223372036854775808 AS bigint), 1) AS d,
                       CONVERT(varchar(20), LEFT_SHIFT(CAST(5 AS binary(4)), 2), 1) AS e, CAST(GET_BIT(5, 2) AS int) AS f, SET_BIT(5, 3) AS g, SET_BIT(5, 0, 0) AS h;
                """)).ToString());
    }

    [Fact]
    public async Task Bit_count_is_a_bigint_from_0_to_the_bits_its_value_has()
    {
        Assert.Equal(
            "a bigint, b bigint, c bigint, d bigint, e bigint, f bigint, g bigint",
            await Describe($"SELECT BIT_COUNT(ti) AS a, BIT_COUNT(si) AS b, BIT_COUNT(i) AS c, BIT_COUNT(bi) AS d, BIT_COUNT(b) AS e, BIT_COUNT(vb) AS f, BIT_COUNT(mb) AS g FROM {BytesRow}"));

        // Every bit of each type set, and none: the bounds are reached, at the widest integer and at 8,000 bytes too.
        Assert.Equal(
            "a,b,c,d,e,f: 8,16,32,64,32,64 | g,h,i,j: 0,0,0,null",
            (await Run([], """
                DECLARE @none int = NULL;
                SELECT BIT_COUNT(CAST(255 AS tinyint)) AS a, BIT_COUNT(CAST(-1 AS smallint)) AS b, BIT_COUNT(-1) AS c, BIT_COUNT(CAST(-1 AS bigint)) AS d,
                       BIT_COUNT(CAST(0xFFFFFFFF AS binary(4))) AS e, BIT_COUNT(CAST(0xFFFFFFFFFFFFFFFF AS varbinary(8))) AS f;
                SELECT BIT_COUNT(0) AS g, BIT_COUNT(CAST(0 AS bigint)) AS h, BIT_COUNT(0x) AS i, BIT_COUNT(@none) AS j;
                """)).ToString());
        Assert.Equal(
            "a,b: 64000,64000",
            (await Run([], """
                DECLARE @m varbinary(max) = CONVERT(varbinary(max), REPLICATE(CAST('FF' AS varchar(max)), 8000), 2);
                SELECT BIT_COUNT(@m) AS a, BIT_COUNT(CAST(@m AS varbinary(8000))) AS b;
                """)).ToString());
    }

    [Theory]
    [InlineData("tinyint", "CAST(255 AS tinyint)")]
    [InlineData("smallint", "CAST(-1 AS smallint)")]
    [InlineData("int", "-1")]
    [InlineData("bigint", "CAST(-1 AS bigint)")]
    [InlineData("binary(4)", "0xFFFFFFFF")]
    [InlineData("varbinary(8)", "0xFFFFFFFFFFFFFFFF")]
    [InlineData("varbinary(max)", "CONVERT(varbinary(max), REPLICATE(CAST('FF' AS varchar(max)), 8000), 2)")]
    public async Task Bit_count_of_a_value_with_every_bit_set_is_the_greatest_haruspex_claims(string type, string every)
    {
        // The bound claimed, against the server's own count: one too low is a false claim, and one too high is looser than it need be.
        var document = InferProcedure.Infer("dbo.*", ("p.sql", $"CREATE PROCEDURE dbo.p @x {type} AS SELECT BIT_COUNT(@x) AS n;"));
        var row = Assert.IsType<IrRef>(Assert.IsType<IrArray>(Assert.Single(Assert.Single(document.Objects).Results!).Type).Items);
        var claimed = Assert.IsType<IrScalar>(Assert.Single(document.Types[row.Name].Fields).Type).Facets!.Max!.Value;
        Assert.Equal($"n: {claimed}", (await Run([], $"DECLARE @x {type} = {every}; SELECT BIT_COUNT(@x) AS n;")).ToString());
    }

    [Fact]
    public async Task The_bit_functions_refuse_what_they_cannot_read_and_fail_outside_a_values_bits()
    {
        // 8116 when the query compiles: a value that is neither an integer nor binary, an offset that isn't an integer, a bit to set
        // that is neither, and a bare NULL anywhere.
        foreach (var refused in new[]
        {
            "LEFT_SHIFT(bt, 1)", "LEFT_SHIFT(rv, 1)", "LEFT_SHIFT(d, 1)", "LEFT_SHIFT(s, 1)", "LEFT_SHIFT(i, bt)", "LEFT_SHIFT(i, NULL)",
            "RIGHT_SHIFT(bt, 1)", "RIGHT_SHIFT(i, d)", "RIGHT_SHIFT(NULL, 1)",
            "BIT_COUNT(bt)", "BIT_COUNT(rv)", "BIT_COUNT(d)", "BIT_COUNT(f)", "BIT_COUNT(NULL)",
            "GET_BIT(bt, 1)", "GET_BIT(d, 1)", "GET_BIT(i, d)", "GET_BIT(i, bt)", "GET_BIT(i, NULL)",
            "SET_BIT(bt, 1)", "SET_BIT(s, 1)", "SET_BIT(i, d)", "SET_BIT(i, 1, d)", "SET_BIT(i, 1, s)", "SET_BIT(i, 1, NULL)",
        })
        {
            Assert.Equal((refused, 8116), (refused, (await Run([], $"SELECT {refused} AS a FROM {BytesRow};")).Error));
        }

        // When it runs, and under the caller's options too: an offset outside the value's bits (9838), a bit that is neither 0 nor 1
        // (9839) and a value past 8,000 bytes (8152). None is NULL.
        foreach (var options in new[] { "", OptionsOff })
        {
            foreach (var (call, error) in new[] { ("GET_BIT(1, 32)", 9838), ("GET_BIT(1, -1)", 9838), ("SET_BIT(1, 32)", 9838), ("SET_BIT(1, 1, 2)", 9839), ("SET_BIT(0x01, 8)", 9838) })
                Assert.Equal((options, call, error), (options, call, (await Run([], $"{options}SELECT {call} AS a;")).Error));
            foreach (var call in new[] { "BIT_COUNT(@m)", "GET_BIT(@m, 1)", "DATALENGTH(SET_BIT(@m, 1))", "DATALENGTH(LEFT_SHIFT(@m, 1))", "DATALENGTH(RIGHT_SHIFT(@m, 1))" })
            {
                Assert.Null((await Run([], $"{options}{Long(8000)}SELECT {call} AS a;")).Error);
                Assert.Equal((options, call, 8152), (options, call, (await Run([], $"{options}{Long(8001)}SELECT {call} AS a;")).Error));
            }
        }
    }

    [Fact]
    public async Task A_bit_or_base64_call_that_fails_is_an_error_in_a_conversion_a_null_test_and_a_taken_branch()
    {
        await server.RequireAsync();

        // As SQRT (3623) and DECOMPRESS (9826) fail: TRY_CONVERT and TRY_CAST catch only their own conversion, and ISNULL, COALESCE,
        // CASE and IIF read a value that is never there, so the error is what comes back, not NULL or the other value.
        foreach (var (call, error) in new[] { ("GET_BIT(@v, 99)", 9838), ("SET_BIT(@v, 99)", 9838), ("BASE64_DECODE(@text)", server.Refusal(ServerFeature.Base64, 9803)), ("SQRT(@negative)", 3623), ("DECOMPRESS(@bytes)", 9826) })
        {
            foreach (var around in new[]
            {
                "TRY_CONVERT(varbinary(100), {0})", "TRY_CAST({0} AS varbinary(100))", "ISNULL({0}, 0x00)", "COALESCE({0}, 0x00)",
                "CASE WHEN @v = 1 THEN {0} END", "IIF(@v = 1, {0}, NULL)", "CASE WHEN {0} IS NULL THEN 1 ELSE 0 END",
            })
            {
                // SQRT is a float, which doesn't convert to varbinary beside it.
                var expression = string.Format(System.Globalization.CultureInfo.InvariantCulture, error == 3623 ? around.Replace("varbinary(100)", "int", StringComparison.Ordinal).Replace("0x00", "0", StringComparison.Ordinal) : around, call);
                Assert.Equal((expression, error), (expression, (await Run([], $"DECLARE @v int = 1, @text varchar(10) = '*', @negative float = -1, @bytes varbinary(10) = 0x01; SELECT {expression} AS a;")).Error));
            }
        }

        // A branch that isn't taken doesn't run.
        Assert.Equal(
            "a,b: null,null",
            (await Run([], "DECLARE @v int = 1; SELECT CASE WHEN @v = 2 THEN GET_BIT(@v, 99) END AS a, IIF(@v = 2, SET_BIT(@v, 99), NULL) AS b;")).ToString());
        Assert.Equal(
            server.Has(ServerFeature.Base64) ? "c: null" : $" ! {ServerFeature.Base64.Error}",
            (await Run([], "DECLARE @v int = 1; SELECT CASE WHEN @v = 2 THEN BASE64_DECODE('*') END AS c;")).ToString());
    }

    [Fact]
    public async Task Base64_encode_is_varchar_8000_or_max_past_6000_bytes_and_reads_a_null_flag_as_0()
    {
        await server.NeedsAsync(ServerFeature.Base64);
        // varbinary(6000) makes 8,000 characters; a longer type, max. Whatever the flag, an int or a bit.
        Assert.Equal(
            "a varchar(8000), b varchar(8000), c varchar(8000), d varchar(max), e varchar(max), f varchar(8000), g varchar(8000)",
            await Describe($"SELECT BASE64_ENCODE(b) AS a, BASE64_ENCODE(vb, 1) AS b, BASE64_ENCODE(b6000, i) AS c, BASE64_ENCODE(b6001) AS d, BASE64_ENCODE(mb, bt) AS e, BASE64_ENCODE(b, bt) AS f, BASE64_ENCODE(b, NULL) AS g FROM {BytesRow}"));

        // NULL only for a NULL value: a NULL flag is read as 0, which pads and writes + and /.
        Assert.Equal(
            "a,b,c,d,e,f: +/8=,-_8,+/8=,+/8=,null,",
            (await Run([], """
                DECLARE @n int = NULL, @b varbinary(8) = NULL;
                SELECT BASE64_ENCODE(0xFBFF) AS a, BASE64_ENCODE(0xFBFF, 1) AS b, BASE64_ENCODE(0xFBFF, @n) AS c, BASE64_ENCODE(0xFBFF, NULL) AS d, BASE64_ENCODE(@b) AS e, BASE64_ENCODE(0x) AS f;
                """)).ToString());
        Assert.Equal("a,b: 8000,8004", (await Run([], Long(6000) + "SELECT LEN(BASE64_ENCODE(CAST(@m AS varbinary(6000)))) AS a, LEN(BASE64_ENCODE(@m + 0x01)) AS b;")).ToString());

        foreach (var refused in new[] { "BASE64_ENCODE(s)", "BASE64_ENCODE(i)", "BASE64_ENCODE(b, ti)", "BASE64_ENCODE(b, bi)", "BASE64_ENCODE(b, d)", "BASE64_ENCODE(b, s)" })
            Assert.Equal((refused, 8116), (refused, (await Run([], $"SELECT {refused} AS a FROM {BytesRow};")).Error));
    }

    [Fact]
    public async Task Base64_decode_is_varbinary_8000_or_max_and_text_that_is_not_base64_is_an_error()
    {
        await server.NeedsAsync(ServerFeature.Base64);
        Assert.Equal(
            "a varbinary(8000), b varbinary(8000), c varbinary(max)",
            await Describe($"SELECT BASE64_DECODE(c) AS a, BASE64_DECODE(s) AS b, BASE64_DECODE(vm) AS c FROM {BytesRow}"));
        Assert.Equal(
            "a,b,c: 0x41,null,0x",
            (await Run([], "DECLARE @n varchar(10) = NULL; SELECT CONVERT(varchar(20), BASE64_DECODE('QQ=='), 1) AS a, BASE64_DECODE(@n) AS b, CONVERT(varchar(20), BASE64_DECODE(''), 1) AS c;")).ToString());

        // Text that isn't Base64 is an error, not NULL, under the caller's options too; a national string is refused.
        Assert.Equal(9803, (await Run([], "SELECT BASE64_DECODE('*') AS a;")).Error);
        Assert.Equal(9803, (await Run([], OptionsOff + "SELECT BASE64_DECODE('*') AS a;")).Error);
        foreach (var refused in new[] { "BASE64_DECODE(ns)", "BASE64_DECODE(b)", "BASE64_DECODE(i)" })
            Assert.Equal((refused, 8116), (refused, (await Run([], $"SELECT {refused} AS a FROM {BytesRow};")).Error));
    }

    [Fact]
    public async Task Tertiary_weights_is_two_bytes_a_character_and_null_unless_its_collation_has_them()
    {
        Assert.Equal(
            "a varbinary(16), b varbinary(20), c varbinary(8000), d varbinary(max), e varbinary(2)",
            await Describe($"SELECT TERTIARY_WEIGHTS(c) AS a, TERTIARY_WEIGHTS(s) AS b, TERTIARY_WEIGHTS(s5000) AS c, TERTIARY_WEIGHTS(vm) AS d, TERTIARY_WEIGHTS('') AS e FROM {BytesRow}"));

        // The server's default collation has none, so every string gives NULL; one of the SQL collations that prefer capitals has.
        Assert.Equal(
            "a,b,c,d: null,null,1,null",
            (await Run([], """
                DECLARE @n varchar(10) = NULL;
                SELECT TERTIARY_WEIGHTS('a' COLLATE SQL_Latin1_General_CP1_CI_AS) AS a, TERTIARY_WEIGHTS('a' COLLATE Latin1_General_100_CI_AS) AS b,
                       IIF(TERTIARY_WEIGHTS('a' COLLATE SQL_Latin1_General_Pref_CP1_CI_AS) IS NULL, 0, 1) AS c, TERTIARY_WEIGHTS(@n COLLATE SQL_Latin1_General_Pref_CP1_CI_AS) AS d;
                """)).ToString());
        foreach (var refused in new[] { "TERTIARY_WEIGHTS(ns)", "TERTIARY_WEIGHTS(i)", "TERTIARY_WEIGHTS(b)", "TERTIARY_WEIGHTS(NULL)" })
            Assert.Equal((refused, 8116), (refused, (await Run([], $"SELECT {refused} AS a FROM {BytesRow};")).Error));
    }

    [Fact]
    public async Task Collationproperty_is_sql_variant() =>
        Assert.Equal("a sql_variant, b sql_variant", await Describe("SELECT COLLATIONPROPERTY('Latin1_General_100_CI_AS', 'CodePage') AS a, COLLATIONPROPERTY('Latin1_General_100_CI_AS', 'obs_none') AS b"));

    [Fact]
    public async Task The_bit_base64_and_collation_functions_are_there_at_every_compatibility_level()
    {
        const string Calls = """
            LEFT_SHIFT(1, 1) AS a, RIGHT_SHIFT(1, 1) AS b, BIT_COUNT(1) AS c, GET_BIT(1, 1) AS d, SET_BIT(1, 1) AS e,
            TERTIARY_WEIGHTS('a') AS h, COLLATIONPROPERTY('Latin1_General_100_CI_AS', 'CodePage') AS i
            """;
        const string Base64 = "SELECT BASE64_ENCODE(0x01) AS f, BASE64_DECODE('QQ==') AS g;";
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        var outcomes = new List<string>();
        foreach (var level in server.Levels(100, 110, 120, 130, 140, 150, 160, 170))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            await scratch.ExecuteAsync($"CREATE OR ALTER PROCEDURE dbo.obs_level AS SELECT {Calls};", token);
            outcomes.Add($"{level}: {await Outcome(scratch, $"SELECT {Calls};", token)} {await Outcome(scratch, "EXEC dbo.obs_level;", token)} "
                + $"{await Outcome(scratch, Base64, token)} {await Outcome(scratch, $"CREATE OR ALTER PROCEDURE dbo.obs_base64 AS {Base64}", token)}");
        }

        var base64 = server.Has(ServerFeature.Base64) ? "ok ok" : "195 195";
        Assert.Equal(server.Levels(100, 110, 120, 130, 140, 150, 160, 170).Select(level => $"{level}: ok ok {base64}"), outcomes);
    }
}
