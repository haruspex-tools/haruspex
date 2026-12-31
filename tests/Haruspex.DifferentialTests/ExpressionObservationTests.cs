using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What SQL Server gives for the common expressions haruspex types: <c>COALESCE</c>, <c>ISNULL</c>, <c>CAST</c> and
/// <c>CONVERT</c> (with a style too), <c>TRY_CAST</c>, <c>CONCAT</c>, <c>CONCAT_WS</c>, string <c>+</c>, decimal arithmetic,
/// <c>SUM</c>, and the literals they are built from. Types are read as the server describes them
/// (<c>sys.dm_exec_describe_first_result_set</c>); what can be NULL, and what is cut short, is read from values. The rules
/// rest on these (Haruspex.SqlServer.Inference's README.md, "Expressions"). Observed on SQL Server 2025 RTM-CU10.
/// </summary>
public partial class ExpressionObservationTests(SqlServerFixture server)
{
    private Task<CallOutcome> Run(string call, bool errorsAsMessages = false) =>
        ObservedCall.Run(server, [], call, errorsAsMessages);

    /// <summary>A row of every type the expressions below read, each value given, so that a column's type is its own.</summary>
    private const string Row = """
        (SELECT CAST('a' AS varchar(5)) AS a, CAST(N'b' AS nvarchar(10)) AS b, CAST('c' AS char(4)) AS c, CAST(N'n' AS nchar(3)) AS nc,
                CAST('m' AS varchar(max)) AS vm, CAST(N'm' AS nvarchar(max)) AS nm, CAST('v' AS varchar(8000)) AS v8, CAST(N'w' AS nvarchar(4000)) AS n4,
                CAST(1 AS decimal(10,2)) AS d, CAST(1 AS decimal(19,4)) AS d2, CAST(1 AS numeric(10,2)) AS nd, CAST(1 AS money) AS m,
                CAST(1 AS int) AS i, CAST(1 AS smallint) AS si, CAST(1 AS tinyint) AS ti, CAST(1 AS bigint) AS bi, CAST(1 AS bit) AS bt, CAST(1 AS float) AS f,
                CAST('2026-11-10' AS date) AS dd, CAST('2026-11-10' AS datetime2(3)) AS dt) AS x
        """;

    /// <summary>The server's description of a query's columns: <c>name type</c>, comma-separated.</summary>
    private Task<string> Describe(string select) => FirstResultSet.Describe(server, select);

    // ---- literals ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_literals_type_is_its_own_digits_or_characters()
    {
        // A decimal literal is numeric of its own digits: the scale counts the digits after the point, trailing zeros too, and
        // the precision adds the digits before it, less leading zeros. An integer literal beyond int is numeric too. A string
        // literal is varchar or nvarchar of its length, at least 1. Negated, 2147483648 is int's least value, an int.
        Assert.Equal(
            "a numeric(2,1), b numeric(1,1), c numeric(4,3), d numeric(5,2), e numeric(2,2), f numeric(3,2), g numeric(10,0), h int, i varchar(3), j nvarchar(2), k varchar(1), "
            + "l int, m int, n numeric(10,0), o numeric(38,0), p numeric(38,0)",
            await Describe("SELECT 2.5 AS a, 0.5 AS b, 1.234 AS c, 100.00 AS d, 0.05 AS e, 007.10 AS f, 2147483648 AS g, 2147483647 AS h, 'abc' AS i, N'ab' AS j, '' AS k, -2147483648 AS l, -(2147483648) AS m, -2147483649 AS n, -(-2147483648) AS o, - -2147483648 AS p"));
    }

    [Theory]
    [InlineData("Latin1_General_100_CI_AS", "varchar(8000), varchar(max), varchar(4001), varchar(max), nvarchar(4000), nvarchar(max), nvarchar(4000), nvarchar(max)")]
    [InlineData("Latin1_General_100_CI_AS_SC_UTF8", "varchar(8000), varchar(max), varchar(max), varchar(max), nvarchar(4000), nvarchar(max), nvarchar(4000), nvarchar(max)")]
    [InlineData("Japanese_CI_AS", "varchar(8000), varchar(max), varchar(max), varchar(max), nvarchar(4000), nvarchar(max), nvarchar(4000), nvarchar(max)")]
    public async Task A_string_literal_past_8000_bytes_is_of_max(string collation, string types)
    {
        // Its bytes are counted in the database's code page: 4001 kana are 4001 question marks in Latin1, 8002 bytes in Shift JIS
        // and 12003 in UTF-8. An N'' literal counts UTF-16 code units, two for a character beyond the basic plane.
        static string Of(char c, int length) => new(c, length);
        string[] literals =
        [
            $"'{Of('a', 8000)}'", $"'{Of('a', 8001)}'", $"'{Of('\u3042', 4001)}'", $"'{Of('\u3042', 8001)}'", $"N'{Of('\u3042', 4000)}'", $"N'{Of('\u3042', 4001)}'",
            $"N'{string.Concat(Enumerable.Repeat("\U0001F600", 2000))}'", $"N'{string.Concat(Enumerable.Repeat("\U0001F600", 2001))}'",
        ];
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(collation);
        await using var session = await scratch.SessionAsync(token);
        var described = new List<string>();
        foreach (var literal in literals)
        {
            await using var command = session.Command("SELECT system_type_name FROM sys.dm_exec_describe_first_result_set(@query, NULL, 0);");
            command.Parameters.AddWithValue("@query", $"SELECT {literal} AS a;");
            described.Add((string)await command.ExecuteScalarAsync(token));
        }

        Assert.Equal(types, string.Join(", ", described));
    }

    [Theory]
    [InlineData("'", "varchar", 8000)]
    [InlineData("N'", "nvarchar", 4000)]
    public async Task What_is_built_from_a_string_literal_of_max_is_max_and_not_cut(string open, string type, int most)
    {
        // Two literals that aren't max are cut at 8000 bytes under +, however long they are together, and one that is max isn't.
        // LEN and DATALENGTH of max are bigint. ISNULL cuts to its first argument's type as ever.
        string Literal(int length) => open + new string('x', length) + "'";
        var (half, longer) = (Literal((most / 2) + 500), Literal(most + 1));
        var select = $"SELECT {half} + {half} AS cut, a + {longer} AS plus, {half} + {half} + {longer} AS late, CONCAT({longer}, 'b') AS joined, UPPER({longer}) AS upper, "
            + $"REPLICATE({longer}, 2) AS twice, LEFT({longer}, 5) AS start, COALESCE(a, {longer}) AS filled, IIF(i = 2, 'a', {longer}) AS either, ISNULL(a, {longer}) AS first FROM {Row}";

        Assert.Equal(
            $"cut {type}({most}), plus {type}(max), late {type}(max), joined {type}(max), upper {type}(max), twice {type}(max), start {type}(max), filled {type}(max), either {type}(max), first varchar(5)",
            await Describe(select));
        Assert.Equal(
            $"cut,plus,late,joined,upper,twice,start,filled,either,first: {most},{most + 2},{(2 * most) + 1},{most + 2},{most + 1},{2 * (most + 1)},5,1,{most + 1},1",
            (await Run($"SELECT LEN(cut) AS cut, LEN(plus) AS plus, LEN(late) AS late, LEN(joined) AS joined, LEN(upper) AS upper, LEN(twice) AS twice, LEN(start) AS start, LEN(filled) AS filled, LEN(either) AS either, LEN(first) AS first FROM ({select}) AS q;")).ToString());
        Assert.Equal("l bigint, d bigint", await Describe($"SELECT LEN({longer}) AS l, DATALENGTH({longer}) AS d"));
    }

    [Fact]
    public async Task A_values_column_of_long_string_literals_is_max_when_any_is_and_else_cut_beside_a_national_one()
    {
        static string Column(string first, string second) => $"(VALUES ({first}), ({second})) AS v (a)";
        var (x5000, x8001, n4001) = ($"'{new string('x', 5000)}'", $"'{new string('x', 8001)}'", $"N'{new string('x', 4001)}'");
        (string Column, string Type, int Longest)[] forms =
        [
            (Column(x8001, "'b'"), "varchar(max)", 8001), (Column(x8001, "N'b'"), "nvarchar(max)", 8001), (Column(n4001, "'b'"), "nvarchar(max)", 4001),
            (Column(x5000, n4001), "nvarchar(max)", 5000), (Column(x5000, "N'b'"), "nvarchar(4000)", 4000), (Column(x5000, "'b'"), "varchar(5000)", 5000),
        ];
        foreach (var (column, type, longest) in forms)
        {
            Assert.Equal($"a {type}", await Describe($"SELECT a FROM {column}"));
            Assert.Equal($"n: {longest}", (await Run($"SELECT MAX(LEN(a)) AS n FROM {column};")).ToString());
        }
    }

    [Fact]
    public async Task A_binary_literal_is_varbinary_of_its_bytes()
    {
        // Two hex digits a byte, an odd one padded with a leading zero (0xA1B is 0x0A1B); 0x holds no byte but is varbinary(1);
        // past 8000 bytes, varbinary(max). The x may be upper case.
        var bytes8000 = "0x" + new string('0', 16000);
        Assert.Equal(
            "b varbinary(2), e varbinary(1), odd varbinary(2), upper varbinary(1), most varbinary(8000), past varbinary(max)",
            await Describe($"SELECT 0x0A1B AS b, 0x AS e, 0xA1B AS odd, 0X0a AS upper, {bytes8000} AS most, {bytes8000}00 AS past"));
        Assert.Equal("e,odd,never: 0,0x0A1B,0", (await Run("SELECT DATALENGTH(0x) AS e, CONVERT(varchar(10), 0xA1B, 1) AS odd, CASE WHEN 0x IS NULL THEN 1 ELSE 0 END AS never;")).ToString());
    }

    // ---- COALESCE and ISNULL -----------------------------------------------------------------------------------------

    [Fact]
    public async Task Coalesce_takes_the_type_of_highest_precedence_and_isnull_the_first_arguments()
    {
        // COALESCE: strings are nvarchar if any argument is, varchar if any is varying, of the longest length (max if any is);
        // exact numbers are a decimal wide enough for every argument (an int variable or column counts as decimal(10,0), an
        // integer literal as decimal of its own digits, smallint (5,0), bigint (19,0)), named as its first decimal argument is
        // (decimal or numeric); integers the widest; a date with a datetime2 is the datetime2. ISNULL is its first argument's
        // type, or the second's when the first is the NULL literal.
        Assert.Equal(
            "e1 varchar(5), e2 varchar(16), e3 nvarchar(10), e4 decimal(10,2), e5 decimal(12,2), e6 decimal(11,2), e7 decimal(19,4), e8 decimal(21,2), "
            + "e9 decimal(10,2), e10 numeric(10,2), e11 numeric(2,1), e12 decimal(10,2), e13 smallint, e14 bigint, e15 varchar(5), e16 nvarchar(5), "
            + "e17 varchar(max), e18 datetime2(3), e19 varchar(5), e20 int, e21 tinyint, e22 numeric(10,2), e23 decimal(10,2), e24 int",
            await Describe($"""
                DECLARE @iv int = 1;
                SELECT ISNULL(a, 'a longer literal') AS e1, COALESCE(a, 'a longer literal') AS e2, COALESCE(a, b) AS e3, COALESCE(d, 12345) AS e4,
                       COALESCE(d, @iv) AS e5, COALESCE(d, 123456789) AS e6, COALESCE(i, d2) AS e7, COALESCE(d, bi) AS e8, COALESCE(d, nd) AS e9,
                       COALESCE(nd, d) AS e10, COALESCE(1, 2.5) AS e11, COALESCE(d, si) AS e12, COALESCE(ti, si) AS e13, COALESCE(i, bi) AS e14,
                       COALESCE(c, a) AS e15, COALESCE(nc, a) AS e16, COALESCE(vm, a) AS e17, COALESCE(dt, dd) AS e18, COALESCE(a, NULL) AS e19,
                       ISNULL(NULL, 1) AS e20, ISNULL(ti, 1000) AS e21, ISNULL(nd, 0) AS e22, ISNULL(d, 1.234) AS e23, COALESCE(ti, 1) AS e24
                FROM {Row}
                """));
    }

    [Fact]
    public async Task Isnull_converts_its_second_argument_to_the_firsts_type_cutting_a_string_short()
    {
        // ISNULL's value is converted to its first argument's type, so a longer string is cut short without an error, where
        // COALESCE keeps it whole. Each is NULL only when every argument is.
        Assert.Equal(
            "i,c,n,z: a lon,a longer literal,null,0",
            (await Run("DECLARE @short varchar(5) = NULL; SELECT ISNULL(@short, 'a longer literal') AS i, COALESCE(@short, 'a longer literal') AS c, COALESCE(@short, NULL) AS n, COALESCE(@short, NULL, 0) AS z;")).ToString());
    }

    [Fact]
    public async Task Coalesce_reads_a_subquery_twice_so_it_can_be_null_where_isnull_cannot()
    {
        // COALESCE(x, y) is CASE WHEN x IS NOT NULL THEN x ELSE y END, which evaluates a subquery x twice: the test may see a
        // value and the result NULL. A subquery that is NULL half the time, read 2,000 times, makes COALESCE NULL about a
        // quarter of the time though its last argument is 0. ISNULL of it was never NULL.
        var outcome = await Run("""
            SELECT SUM(CASE WHEN c IS NULL THEN 1 ELSE 0 END) AS coalesce_nulls, SUM(CASE WHEN i IS NULL THEN 1 ELSE 0 END) AS isnull_nulls
            FROM (SELECT COALESCE((SELECT CASE WHEN CRYPT_GEN_RANDOM(1) < 0x80 THEN 1 END), 0) AS c,
                         ISNULL((SELECT CASE WHEN CRYPT_GEN_RANDOM(1) < 0x80 THEN 1 END), 0) AS i
                  FROM (SELECT TOP (2000) 1 AS n FROM sys.all_columns AS a CROSS JOIN sys.all_columns AS b) AS s) AS r;
            """);
        var counts = outcome.Sets[0]["coalesce_nulls,isnull_nulls: ".Length..].Split(',').Select(int.Parse).ToArray();
        Assert.True(counts[0] > 100, outcome.ToString());
        Assert.Equal(0, counts[1]);

        // An aggregate is computed once for its group, and COALESCE reads that value: never NULL with a last argument 0.
        Assert.Equal(
            "coalesce_nulls: 0",
            (await Run("""
                SELECT SUM(CASE WHEN c IS NULL THEN 1 ELSE 0 END) AS coalesce_nulls
                FROM (SELECT COALESCE(MAX(CASE WHEN CRYPT_GEN_RANDOM(1) < 0x80 THEN 1 END), 0) AS c
                      FROM (SELECT TOP (2000) ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS n FROM sys.all_columns AS a CROSS JOIN sys.all_columns AS b) AS s
                      GROUP BY n) AS r;
                """)).ToString());
    }

    // ---- CAST and CONVERT --------------------------------------------------------------------------------------------

    [Fact]
    public async Task Cast_and_convert_are_of_the_target_type_whatever_the_style()
    {
        // The target type as written: numeric without arguments is (18,0), a string type without a length is 30 long in CAST and
        // CONVERT. A style changes the characters, not the type.
        Assert.Equal(
            "c1 decimal(19,2), c2 decimal(19,2), c3 int, c4 varchar(5), c5 bigint, c6 smallint, c7 datetime2(0), c8 date, c9 bit, "
            + "c10 varchar(10), c11 varchar(30), c12 nvarchar(50), c13 varchar(30), c14 numeric(18,0), c15 nchar(2), c16 float, c17 int, c18 decimal(19,2)",
            await Describe($"""
                SELECT CAST(d AS decimal(19,2)) AS c1, CONVERT(decimal(19,2), i) AS c2, CAST(b AS int) AS c3, CAST(i AS varchar(5)) AS c4, CAST(i AS bigint) AS c5,
                       CAST(i AS smallint) AS c6, CAST(dd AS datetime2(0)) AS c7, CAST(dt AS date) AS c8, CAST(i AS bit) AS c9, CONVERT(varchar(10), dd, 23) AS c10,
                       CONVERT(varchar(30), dt, 120) AS c11, CONVERT(nvarchar(50), dt, 126) AS c12, CONVERT(varchar, dd, 112) AS c13, CAST(d AS numeric) AS c14,
                       CAST(b AS nchar(2)) AS c15, CAST(i AS float) AS c16, TRY_CAST(b AS int) AS c17, TRY_CONVERT(decimal(19,2), d2) AS c18
                FROM {Row}
                """));
    }

    [Fact]
    public async Task A_null_style_makes_convert_and_try_convert_null_whatever_they_convert()
    {
        // A NULL style, from a variable or the literal, gives NULL whatever is converted: a date into text, text into text, an int
        // into an int, where the style means nothing, JSON built here and text converted into json. A literal style gives the text.
        Assert.Equal(
            "a,b,c,d,e,f,g,h,k: null,null,null,null,null,null,null,2026-01-02 03:04:05,null",
            (await Run("""
                DECLARE @s int = NULL, @d datetime2(0) = '2026-01-02T03:04:05';
                SELECT CONVERT(varchar(30), @d, @s) AS a, TRY_CONVERT(varchar(30), @d, @s) AS b, CONVERT(varchar(30), N'x', @s) AS c,
                       CONVERT(int, 5, @s) AS d, TRY_CONVERT(int, 5, @s) AS e, CONVERT(varchar(30), @d, NULL) AS f, CONVERT(varbinary(4), 'ab', NULL) AS g,
                       CONVERT(varchar(30), @d, 120) AS h, CONVERT(nvarchar(max), (SELECT 1 AS a FOR JSON PATH), @s) AS k;
                """)).ToString());

        const string Json = "DECLARE @s int = NULL; SELECT CONVERT(json, (SELECT 1 AS a FOR JSON PATH, WITHOUT_ARRAY_WRAPPER), @s) AS l;";
        Assert.Equal(server.Has(ServerFeature.JsonType) ? "l: null" : " ! 243", (await Run(Json)).ToString());
    }

    [Fact]
    public async Task An_overflow_is_an_error_by_default_and_null_under_the_callers_ansi_warnings_and_arithabort_off()
    {
        // A conversion that overflows, integer arithmetic past its type, a division by zero and a SUM past its type fail the
        // call by default (8115, 8134, 220, 232); with ANSI_WARNINGS and ARITHABORT off, which only the caller's session can
        // set for a procedure, each is NULL. So is ISNULL's second argument when it overflows the first's type. A decimal
        // rounded to fewer places can gain a digit: 99.999 as decimal(4,2) is 100.00, which needs three.
        const string Overflows = """
            DECLARE @big decimal(38,2) = 99999999999999999999999999999999999.99, @i int = 2147483647, @z int = 0, @ti tinyint = NULL, @dt2 datetime2 = '0001-01-01';
            SELECT CAST(@big AS decimal(19,2)) AS dec, @i + 1 AS intadd, @i / @z AS div0, ISNULL(@ti, 1000) AS isnull_ti, CAST(99.999 AS decimal(4,2)) AS rounded,
                   CAST(-1 AS tinyint) AS neg_ti, CAST(CAST(-999.99 AS decimal(5,2)) AS varchar(6)) AS dec_varchar, CAST(123 AS nvarchar(2)) AS int_nvarchar,
                   CAST('99999999999' AS int) AS str_int, CAST(@dt2 AS datetime) AS dt2_dt,
                   (SELECT SUM(v) FROM (VALUES (2147483647), (1)) AS s (v)) AS sum_int;
            """;
        Assert.Equal(
            "dec,intadd,div0,isnull_ti,rounded,neg_ti,dec_varchar,int_nvarchar,str_int,dt2_dt,sum_int: null,null,null,null,null,null,null,null,null,null,null",
            (await Run($"SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; {Overflows}")).ToString());
        Assert.Equal(8115, (await Run($"SET ANSI_WARNINGS ON; {Overflows}")).Error);
    }

    [Fact]
    public async Task A_failed_conversion_is_an_error_even_under_ansi_warnings_and_arithabort_off()
    {
        // Only an overflow becomes NULL: a string that is not a number or a date, or a GUID too long for its string, fails.
        const string Off = "SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; ";
        Assert.Equal(245, (await Run(Off + "SELECT CAST('abc' AS int) AS x;")).Error);
        Assert.Equal(241, (await Run(Off + "SELECT CONVERT(date, '31/02/2026', 103) AS x;")).Error);
        Assert.Equal(8170, (await Run(Off + "SELECT CAST(NEWID() AS varchar(10)) AS x;")).Error);
    }

    [Fact]
    public async Task A_conversion_that_cannot_overflow_keeps_every_value()
    {
        // At the edges of their types: an integer into a decimal with as many integer digits, a decimal into one with more
        // integer digits and fewer places (rounded), a date or time of every kind into a shorter string (cut short, as a
        // string is, with or without a style), and a number into a string long enough for its sign, digits and point.
        Assert.Equal(
            "a,b,c,d,e,f,g,h: -2147483648,1000000000000000.00,9223372036854775807,2026-,2026-11-10T,-0.5,-2147483648,-999.99",
            (await Run("""
                SET ANSI_WARNINGS OFF; SET ARITHABORT OFF;
                SELECT CAST(CAST(-2147483648 AS int) AS decimal(10,0)) AS a, CAST(CAST(999999999999999.9999 AS decimal(19,4)) AS decimal(19,2)) AS b,
                       CAST(CAST(9223372036854775807 AS bigint) AS decimal(19,0)) AS c, CONVERT(varchar(5), CAST('2026-11-10' AS date), 23) AS d,
                       CONVERT(nvarchar(11), CAST('2026-11-10T12:34:56' AS datetime2(7)), 126) AS e, CAST(CAST(-0.5 AS decimal(1,1)) AS varchar(4)) AS f,
                       CAST(CAST(-2147483648 AS int) AS varchar(11)) AS g, CAST(CAST(-999.99 AS decimal(5,2)) AS nvarchar(7)) AS h;
                """)).ToString());
        Assert.Equal(
            "a,b,c,d,e: 2026,12,2026,Nov,10",
            (await Run("""
                SET ANSI_WARNINGS OFF; SET ARITHABORT OFF;
                SELECT CONVERT(varchar(4), CAST('2026-11-10T01:02:03' AS datetime), 120) AS a, CAST(CAST('12:34:56' AS time) AS varchar(2)) AS b,
                       CAST(CAST('2026-11-10 12:00 +01:00' AS datetimeoffset) AS varchar(4)) AS c, CAST(CAST('2026-11-10 12:00' AS smalldatetime) AS nvarchar(3)) AS d,
                       CONVERT(varchar(2), CAST('2026-11-10' AS datetime2), 103) AS e;
                """)).ToString());
    }

    [Fact]
    public async Task Try_cast_and_try_convert_are_null_when_the_conversion_fails()
    {
        Assert.Equal(
            "a,b,c,d: null,null,null,5",
            (await Run("SELECT TRY_CAST('abc' AS int) AS a, TRY_CAST(1000 AS tinyint) AS b, TRY_CONVERT(date, '31/02/2026', 103) AS c, TRY_CAST(5 AS bigint) AS d;")).ToString());
    }

    // ---- strings ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Concat_is_as_long_as_its_arguments_together_up_to_8000_bytes_and_never_null()
    {
        // CONCAT and CONCAT_WS are nvarchar if any argument is (the separator included), and as long as their arguments
        // together, plus the separator between each two, NULL counting nothing; max if any is max; otherwise at most 8000
        // bytes (4000 characters for nvarchar), past which the value is cut short. Neither is ever NULL, whatever is NULL. A
        // string + is described the same way (a NULL literal counts 1), and is NULL when an operand is.
        Assert.Equal(
            "s1 nvarchar(15), s2 varchar(max), s3 varchar(8000), s4 nvarchar(4000), s5 varchar(6), s6 varchar(5), s7 nvarchar(15), s8 nvarchar(19), s9 varchar(14), "
            + "s10 nvarchar(13), s11 varchar(6), s12 nvarchar(4000), s13 varchar(6), s14 nvarchar(15), s15 varchar(9), s16 varchar(8000), s17 nvarchar(4000), "
            + "s18 varchar(max), s19 nvarchar(max), s20 varchar(6), s21 varchar(5), s22 varchar(9)",
            await Describe($"""
                SELECT CONCAT(a, b) AS s1, CONCAT(vm, a) AS s2, CONCAT(v8, a) AS s3, CONCAT(n4, a) AS s4, CONCAT(a, 'x') AS s5, CONCAT(a, NULL) AS s6,
                       CONCAT(a, b, NULL) AS s7, CONCAT_WS('-', a, b, CAST('z' AS varchar(2))) AS s8, CONCAT_WS('--', a, CAST('y' AS varchar(7))) AS s9,
                       CONCAT_WS(N'-', a, CAST('y' AS varchar(7))) AS s10, CONCAT_WS('-', a, NULL) AS s11, CONCAT(v8, n4) AS s12,
                       a + 'x' AS s13, a + b AS s14, a + c AS s15, v8 + a AS s16, n4 + b AS s17, vm + a AS s18, a + nm AS s19, a + NULL AS s20,
                       'abc' + 'de' AS s21, CONCAT(a, c) AS s22
                FROM {Row}
                """));
        Assert.Equal(
            "c8000,p8000,c4000,cnull,wsnull,wsallnull,wsnullsep,plusnull: 8000,8000,4000,,a-c,,ab,null",
            (await Run("""
                SELECT LEN(CONCAT(REPLICATE(CAST('a' AS varchar(8000)), 8000), 'bbb')) AS c8000, DATALENGTH(REPLICATE(CAST('a' AS varchar(8000)), 8000) + 'bbb') AS p8000,
                       LEN(CONCAT(REPLICATE(CAST(N'a' AS nvarchar(4000)), 4000), N'b')) AS c4000, CONCAT(NULL, NULL) AS cnull, CONCAT_WS('-', 'a', NULL, 'c') AS wsnull,
                       CONCAT_WS('-', NULL, NULL) AS wsallnull, CONCAT_WS(NULL, 'a', 'b') AS wsnullsep, 'a' + NULL AS plusnull;
                """)).ToString());
    }

    [Fact]
    public async Task Fixed_length_strings_plus_is_fixed_length()
    {
        // char + char is char, and nchar if either is nchar, as long as both together up to 8000 bytes (4000 characters),
        // where the value is cut too; a varying operand makes it varying (Concat_is_as_long_as_its_arguments_…).
        Assert.Equal(
            "d char(6), e nchar(6), f char(8000), g nchar(4000), h nchar(6)",
            await Describe($"SELECT c3 + c3 AS d, nc3 + c3 AS e, c5k + c5k AS f, n3k + n3k AS g, c3 + nc3 AS h FROM (SELECT CAST('a' AS char(3)) AS c3, CAST(N'a' AS nchar(3)) AS nc3, CAST('a' AS char(5000)) AS c5k, CAST(N'a' AS nchar(3000)) AS n3k) AS x"));
        Assert.Equal("n: 8000", (await Run("SELECT DATALENGTH(c + c) AS n FROM (SELECT CAST('a' AS char(5000)) AS c) AS x;")).ToString());
    }

    [Fact]
    public async Task With_concat_null_yields_null_off_a_string_plus_null_is_the_string() =>
        // The setting is ON by default, and OFF is deprecated: it only makes + less often NULL, so a claim that + is NULL
        // when an operand may be holds under either.
        Assert.Equal("x: a", (await Run("SET CONCAT_NULL_YIELDS_NULL OFF; SELECT 'a' + NULL AS x;")).ToString());

    // ---- bitwise operators, shifts and || ----------------------------------------------------------------------------

    [Fact]
    public async Task Bitwise_operators_shifts_and_concatenation_are_null_when_an_operand_is_and_never_overflow()
    {
        // A shift past the type's width gives 0, a negative one shifts the other way, >> fills with zeros and << into the sign
        // bit is negative: no error and no NULL. ~ flips every bit of its type.
        Assert.Equal(
            "t8,t1,i31,i32,r1,r2,l3,r3,b63,nt,ns,ni,nb,nbt: 0,254,-2147483648,0,4,2147483644,0,16,-9223372036854775808,255,-1,-1,-1,False",
            (await Run("""
                SELECT CAST(1 AS tinyint) << 8 AS t8, CAST(255 AS tinyint) << 1 AS t1, 1 << 31 AS i31, 1 << 32 AS i32, 8 >> 1 AS r1, -8 >> 1 AS r2,
                       1 << -1 AS l3, 8 >> -1 AS r3, CAST(1 AS bigint) << 63 AS b63,
                       ~CAST(0 AS tinyint) AS nt, ~CAST(0 AS smallint) AS ns, ~0 AS ni, ~CAST(0 AS bigint) AS nb, ~CAST(1 AS bit) AS nbt;
                """)).ToString());

        // Each is NULL when an operand is; || even with CONCAT_NULL_YIELDS_NULL off, where + keeps the string. || cuts at 8000
        // bytes without an error.
        Assert.Equal(
            "a,o,s,n,plus: null,null,null,null,a",
            (await Run("""
                SET CONCAT_NULL_YIELDS_NULL OFF;
                DECLARE @i int = NULL, @s nvarchar(5) = NULL;
                SELECT @i & 1 AS a, 1 | @i AS o, 1 << @i AS s, ~@i AS n, N'a' + @s AS plus;
                """)).ToString());
        const string Bars = """
            SET CONCAT_NULL_YIELDS_NULL OFF;
            DECLARE @s nvarchar(5) = NULL, @v varchar(8000) = REPLICATE('a', 8000), @w nvarchar(4000) = REPLICATE(N'b', 4000);
            SELECT N'a' || @s AS c, @s || 1 AS b, LEN(@v || 'x') AS l8, LEN(@w || N'y') AS l4;
            """;
        Assert.Equal(server.OrRefused(Bars, "c,b,l8,l4: null,null,8000,4000", " ! "), (await Run(Bars)).ToString());

        // A string beside an integer is converted to its type: past it, an overflow, NULL under the caller's options (244 by
        // default); not a number, an error either way (245).
        Assert.Equal("x: null", (await Run("SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; SELECT '300' & CAST(1 AS tinyint) AS x;")).ToString());
        Assert.Equal(244, (await Run("SELECT '300' & CAST(1 AS tinyint) AS x;")).Error);
        Assert.Equal(245, (await Run("SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; SELECT 'x' & 1 AS x;")).Error);
    }

    [Fact]
    public async Task A_shift_of_a_binary_value_keeps_its_type_and_one_past_8000_bytes_is_an_error()
    {
        Assert.Equal(
            "a binary(4), b varbinary(8), c varbinary(8000), d varbinary(1), e binary(4), f varbinary(8), g varbinary(8000)",
            await Describe("""
                SELECT b << 1 AS a, v << 1 AS b, m << 1 AS c, 0x0F << 1 AS d, b >> 1 AS e, v >> 1 AS f, m >> 1 AS g
                FROM (SELECT CAST(5 AS binary(4)) AS b, CAST(0x0102 AS varbinary(8)) AS v, CAST(0x0102 AS varbinary(max)) AS m) AS x
                """));

        // The value keeps its length, its bits shifted as one number, the other way for a negative count and all of them out past
        // the width; NULL when either operand is.
        Assert.Equal(
            "a,b,c,d,e,f,g: 0x0000000A,0x0204,0x0081,0x0081,0x0000,null,null",
            (await Run("""
                DECLARE @v varbinary(8) = 0x0102, @none varbinary(8) = NULL, @n int = NULL;
                SELECT CONVERT(varchar(20), CAST(5 AS binary(4)) << 1, 1) AS a, CONVERT(varchar(20), @v << 1, 1) AS b, CONVERT(varchar(20), @v >> 1, 1) AS c,
                       CONVERT(varchar(20), @v << -1, 1) AS d, CONVERT(varchar(20), @v << 16, 1) AS e, @none << 1 AS f, @v >> @n AS g;
                """)).ToString());

        // varbinary(max) is read as varbinary(8000): a value of 8,000 bytes is shifted, and a longer one is an error, not NULL,
        // under the caller's options too.
        static string Shifted(int bytes, string op) => $"DECLARE @m varbinary(max) = CAST(REPLICATE(CAST('a' AS varchar(max)), {bytes}) AS varbinary(max)); SELECT DATALENGTH(@m {op} 1) AS n;";
        foreach (var op in new[] { "<<", ">>" })
        {
            Assert.Equal("n: 8000", (await Run(Shifted(8000, op))).ToString());
            Assert.Equal(8152, (await Run(Shifted(8001, op))).Error);
            Assert.Equal(8152, (await Run("SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; " + Shifted(8001, op))).Error);
        }

        // There is no compound assignment of a shift (102).
        Assert.Equal(102, (await Run("DECLARE @i int = 1; SET @i <<= 1;")).Error);
        Assert.Equal(102, (await Run("DECLARE @i int = 1; SET @i >>= 1;")).Error);
    }

    [Fact]
    public async Task A_bitwise_operator_reads_a_binary_value_as_the_integer_beside_it()
    {
        // The integer's type or bit, on either side, whatever the binary value's length (every pair: BitwiseGridTests). Its last
        // bytes are read, and a shorter one filled with zeros, so nothing overflows; a bit is the last byte's lowest.
        Assert.Equal(
            "wide,tiny,small,big,empty,bit0,bit1,rv: 4,0,-1,513,7,False,True,1",
            (await Run("""
                DECLARE @rv rowversion = 0x0000000000000001;
                SELECT 7 & 0x0102030405060708090A0B0C AS wide, CAST(0 AS tinyint) | 0x0100 AS tiny, 0xFFFF ^ CAST(0 AS smallint) AS small,
                       0x0201 | CAST(0 AS bigint) AS big, 7 | CAST(0x AS varbinary(4)) AS empty, CAST(0 AS bit) | 0x0100 AS bit0, 0x0101 & CAST(1 AS bit) AS bit1,
                       7 & @rv AS rv;
                """)).ToString());

        // NULL when either operand is.
        Assert.Equal(
            "a,b,c: null,null,null",
            (await Run("DECLARE @v varbinary(4) = NULL, @i int = NULL; SELECT 1 & @v AS a, @v | CAST(1 AS bit) AS b, @i ^ 0x01 AS c;")).ToString());

        // A varbinary(max) of 8,000 bytes is read, and a longer one is an error, not NULL, under the caller's options too.
        static string Read(int bytes, string op) => $"DECLARE @m varbinary(max) = CAST(REPLICATE(CAST('a' AS varchar(max)), {bytes}) AS varbinary(max)); SELECT (CAST(0 AS tinyint) {op} @m) & 0 AS n;";
        foreach (var op in new[] { "&", "|", "^" })
        {
            Assert.Equal("n: 0", (await Run(Read(8000, op))).ToString());
            Assert.Equal(8152, (await Run(Read(8001, op))).Error);
            Assert.Equal(8152, (await Run("SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; " + Read(8001, op))).Error);

            // Two binary values are refused, and a string beside one.
            Assert.Equal(402, (await Run($"SELECT 0x01 {op} 0x01 AS x;")).Error);
            Assert.Equal(402, (await Run($"SELECT 0x01 {op} '1' AS x;")).Error);
        }
    }

    [Fact]
    public async Task Two_bars_join_two_binary_values_as_plus_does_but_are_null_when_either_is_under_any_options()
    {
        await server.NeedsAsync(ServerFeature.DoubleBar);
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        foreach (var level in server.Levels(100, 110, 120, 130, 140, 150, 160, 170))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            await using var connection = await scratch.OpenAsync(token);
            async Task<CallOutcome> Outcome(string sql)
            {
                await using var command = connection.CreateCommand();
#pragma warning disable CA2100 // Observation tests' own batches.
                command.CommandText = sql;
#pragma warning restore CA2100
                return await ObservedCall.Read(command, errorsAsMessages: false, token);
            }

            foreach (var op in new[] { "||", "+" })
            {
                // Lengths that add to more than 8,000 are 8,000, and cut without an error; max is not cut.
                Assert.Equal(
                    "c: bb binary(5);bv varbinary(5);vb varbinary(5);b8 binary(8000);v8 varbinary(8000);vm varbinary(max);mm varbinary(max);rb varbinary(44)",
                    (await Outcome($"""
                        SELECT name + ' ' + system_type_name AS c FROM sys.dm_exec_describe_first_result_set(N'
                        SELECT b4 {op} b1 AS bb, b1 {op} v4 AS bv, v4 {op} b1 AS vb, b5k {op} b5k AS b8, v8k {op} b1 AS v8, v8k {op} vm AS vm, vm {op} vm AS mm, rv {op} b4 AS rb
                        FROM (SELECT CAST(1 AS binary(1)) AS b1, CAST(1 AS binary(4)) AS b4, CAST(1 AS varbinary(4)) AS v4, CAST(1 AS binary(5000)) AS b5k,
                                     CAST(1 AS varbinary(8000)) AS v8k, CAST(0x01 AS varbinary(max)) AS vm, CAST(1 AS rowversion) AS rv) AS x', NULL, 0) ORDER BY column_ordinal;
                        """)).ToString());
                Assert.Equal(
                    "j,v8,vm: 0x01020A,8000,8001",
                    (await Outcome($"""
                        DECLARE @a varbinary(8) = 0x0102, @v varbinary(8000) = CAST(REPLICATE('a', 8000) AS varbinary(8000)), @m varbinary(max) = 0x01;
                        SELECT CONVERT(varchar(20), @a {op} 0x0A, 1) AS j, DATALENGTH(@v {op} 0x01) AS v8, DATALENGTH(@v {op} @m) AS vm;
                        """)).ToString());
            }

            // With CONCAT_NULL_YIELDS_NULL off, + keeps the value beside a NULL and || does not.
            foreach (var (setting, plus) in new[] { ("ON", "null,null"), ("OFF", "0x01,0x01") })
            {
                Assert.Equal(
                    $"l,r,pl,pr: null,null,{plus}",
                    (await Outcome($"""
                        SET CONCAT_NULL_YIELDS_NULL {setting};
                        DECLARE @n varbinary(4) = NULL;
                        SELECT @n || 0x01 AS l, 0x01 || @n AS r, CONVERT(varchar(20), @n + 0x01, 1) AS pl, CONVERT(varchar(20), 0x01 + @n, 1) AS pr;
                        """)).ToString());
            }

            // Beside anything but a binary value it is refused, where + reads an integer.
            Assert.Equal(402, (await Outcome("SELECT 0x01 || 'a' AS x;")).Error);
            Assert.Equal(402, (await Outcome("SELECT N'a' || 0x01 AS x;")).Error);
            Assert.Equal(402, (await Outcome("SELECT 0x01 || 1 AS x;")).Error);
        }
    }

    [Fact]
    public async Task The_shifts_have_the_same_types_at_every_compatibility_level()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        foreach (var level in server.Levels(100, 110, 120, 130, 140, 150, 160, 170))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            await using var connection = await scratch.OpenAsync(token);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT STRING_AGG(system_type_name, ', ') FROM sys.dm_exec_describe_first_result_set(N'SELECT 1 << 1 AS a, 0x0102 << 1 AS b, CAST(0x01 AS binary(4)) >> 1 AS c, CAST(0x01 AS varbinary(max)) >> 1 AS d', NULL, 0);";
            Assert.Equal((level, "int, varbinary(2), binary(4), varbinary(8000)"), (level, (string?)await command.ExecuteScalarAsync(token)));
        }
    }

    // ---- arithmetic and SUM -----------------------------------------------------------------------------------------

    [Fact]
    public async Task Decimal_arithmetic_has_the_documented_precision_and_scale()
    {
        // p1, s1 and p2, s2: + and - give scale max(s1, s2) and precision that plus max(p1 - s1, p2 - s2) + 1; * gives p1 + p2 + 1,
        // s1 + s2; / gives scale max(6, s1 + p2 + 1) and precision p1 - s1 + s2 plus it. An integer operand is a decimal of its
        // digits as a literal, (10,0) as an int. Numeric if either operand is numeric. Integers keep the wider integer type.
        Assert.Equal(
            "n1 decimal(20,4), n2 decimal(30,6), n3 decimal(34,22), n4 decimal(11,2), n5 int, n6 decimal(21,2), n7 decimal(14,2), n8 smallint, "
            + "n9 decimal(21,6), n10 int, n11 numeric(11,2), n12 numeric(11,2), n13 decimal(12,2), n14 bigint",
            await Describe($"""
                SELECT d + d2 AS n1, d * d2 AS n2, d / d2 AS n3, d - 1 AS n4, i + 1 AS n5, i * d AS n6, d * 100 AS n7, si + ti AS n8, d2 / 3 AS n9, i / 2 AS n10,
                       d + 0.5 AS n11, d + nd AS n12, d * 2 AS n13, i - bi AS n14
                FROM {Row}
                """));
    }

    [Fact]
    public async Task Sum_widens_its_argument()
    {
        // SUM of an integer narrower than bigint is int, of bigint bigint, of decimal(p, s) decimal(38, s), of money money.
        Assert.Equal(
            "a int, b int, c int, d bigint, e decimal(38,2), f decimal(38,4), g money, h float",
            await Describe($"SELECT SUM(ti) AS a, SUM(si) AS b, SUM(i) AS c, SUM(bi) AS d, SUM(d) AS e, SUM(d2) AS f, SUM(m) AS g, SUM(f) AS h FROM {Row}"));
        Assert.Equal(
            "none,nulls: null,null",
            (await Run("SELECT (SELECT SUM(v) FROM (VALUES (1)) AS s (v) WHERE v = 0) AS none, (SELECT SUM(v) FROM (VALUES (CAST(NULL AS int))) AS s (v)) AS nulls;")).ToString());
    }
}
