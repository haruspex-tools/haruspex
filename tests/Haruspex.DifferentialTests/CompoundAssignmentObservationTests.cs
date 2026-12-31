using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// A compound assignment, <c>@v op= e</c>, is <c>@v = @v op (e)</c> converted to the variable's declared type as SET converts:
/// the right side is one operand, the operation is typed as the operator types it, and only then is the value converted, so a
/// conversion may fail where the operation didn't. Each family below has a case the server refuses or that overflows. Inference
/// types the compound form as its written-out form (CompoundAssignmentTests; decision 0224). Observed on SQL Server 2025
/// RTM-CU10.
/// </summary>
public class CompoundAssignmentObservationTests(SqlServerFixture server)
{
    private const string Rows = """
        CREATE TABLE dbo.obs_compound (id int NOT NULL PRIMARY KEY, n int NOT NULL, s varchar(3) NOT NULL, m int NULL);
        INSERT INTO dbo.obs_compound VALUES (1, 1, 'a', 1), (2, 2, 'b', NULL), (3, 3, 'c', 3);
        """;

    private Task<CallOutcome> Run(string call, params string[] setup) => ObservedCall.Run(server, setup, call);

    /// <summary>What the batch's one result holds, <c>a,b: 1,2</c>, or the number of the error that fails it.</summary>
    private async Task<string> Outcome(string call, params string[] setup) =>
        await Run(call, setup) is var outcome && outcome.Error is { } error ? error.ToString(System.Globalization.CultureInfo.InvariantCulture) : outcome.ToString();

    [Fact]
    public async Task The_right_side_is_one_operand() => Assert.Equal("a,b,c: 10,1,10", await Outcome("""
            DECLARE @a int = 10, @b int = 10, @c int = 10;
            SET @a -= 1 - 1; SET @b /= 2 * 5; SET @c *= -2 + 3;
            SELECT @a AS a, @b AS b, @c AS c;
            """));

    [Fact]
    public async Task Arithmetic_is_converted_to_the_declared_type_after_the_operation()
    {
        // numeric 2.5, -0.7 and 4.5, each truncated as a conversion to int; decimal(10,5) rounded to two places.
        Assert.Equal("a,b,c,d,e: 2,0,4,1.67,0.33", await Outcome("""
            DECLARE @a int = 1, @b int = 1, @c int = 3, @d decimal(5,2) = 1.25, @e decimal(5,2) = 1;
            SET @a += 1.5; SET @b -= 1.7; SET @c *= 1.5; SET @d *= 1.333; SET @e /= 3;
            SELECT @a AS a, @b AS b, @c AS c, @d AS d, @e AS e;
            """));
        Assert.Equal("m,d: 1.0000,2020-01-02", await Outcome("""
            DECLARE @m money = 5, @d datetime = '2020-01-01';
            SET @m %= 2; SET @d += 1;
            SELECT @m AS m, CONVERT(varchar(10), @d, 23) AS d;
            """));

        // The operation is int; only the conversion to tinyint and smallint overflows.
        Assert.Equal("220", await Outcome("DECLARE @t tinyint = 250; SET @t += 10; SELECT @t AS t;"));
        Assert.Equal("220", await Outcome("DECLARE @t tinyint = 1; SET @t -= 2; SELECT @t AS t;"));
        Assert.Equal("220", await Outcome("DECLARE @t smallint = 200; SET @t *= 200; SELECT @t AS t;"));

        // The operation itself overflows, divides by zero, or is refused.
        Assert.Equal("8115", await Outcome("DECLARE @i int = 2147483647; SET @i += 1; SELECT @i AS i;"));
        Assert.Equal("8115", await Outcome("DECLARE @d decimal(5,2) = 999.99; SET @d += 1; SELECT @d AS d;"));
        Assert.Equal("8134", await Outcome("DECLARE @i int = 1; SET @i /= 0; SELECT @i AS i;"));
        Assert.Equal("8134", await Outcome("DECLARE @i int = 1; SET @i %= 0; SELECT @i AS i;"));
        Assert.Equal("402", await Outcome("DECLARE @f float = 5; SET @f %= 2; SELECT @f AS f;"));
        Assert.Equal("206", await Outcome("DECLARE @d date = '2020-01-01'; SET @d += 1; SELECT @d AS d;"));
        Assert.Equal("206", await Outcome("DECLARE @d datetime2 = '2020-01-01'; SET @d += 1; SELECT @d AS d;"));
    }

    [Fact]
    public async Task With_ansi_warnings_and_arithabort_off_an_overflow_or_a_division_by_zero_is_null() =>
        // The conversion's overflow (@t) as well as the operation's (@j, @i).
        Assert.Equal("i,t,j: null,null,null", await Outcome("""
            SET ANSI_WARNINGS OFF; SET ARITHABORT OFF;
            DECLARE @i int = 1, @t tinyint = 250, @j int = 2147483647;
            SET @i /= 0; SET @t += 10; SET @j += 1;
            SET ANSI_WARNINGS ON; SET ARITHABORT ON;
            SELECT @i AS i, @t AS t, @j AS j;
            """));

    [Fact]
    public async Task A_null_operand_or_a_null_variable_gives_null_but_string_plus_with_concat_null_yields_null_off()
    {
        Assert.Equal("a,b,c,d: null,null,null,null", await Outcome("""
            DECLARE @a int = 1, @b int, @c varchar(10) = 'a', @d bit = 1;
            SET @a += NULL; SET @b += 1; SET @c += NULL; SET @d ^= NULL;
            SELECT @a AS a, @b AS b, @c AS c, CAST(@d AS int) AS d;
            """));

        // As + is: the other string kept. || is NULL under either setting.
        Assert.Equal("s,t: a,x", await Outcome("""
            SET CONCAT_NULL_YIELDS_NULL OFF;
            DECLARE @s varchar(10), @t varchar(10) = 'x';
            SET @s += 'a'; SET @t += NULL;
            SET CONCAT_NULL_YIELDS_NULL ON;
            SELECT @s AS s, @t AS t;
            """));
        const string Bars = "SET CONCAT_NULL_YIELDS_NULL OFF; DECLARE @u varchar(5) = 'ab'; SET @u ||= NULL; SET CONCAT_NULL_YIELDS_NULL ON; SELECT @u AS u;";
        Assert.Equal(server.OrRefused(Bars, "u: null", ""), await Outcome(Bars));
    }

    [Fact]
    public async Task A_string_is_cut_to_the_declared_length_in_the_variable_s_collation()
    {
        Assert.Equal("a,b,c,d: bread,ab   |,fiancé,aO", await Outcome("""
            DECLARE @a varchar(5) = 'bread', @b char(5) = 'ab', @c nvarchar(6) = N'fiancé', @d varchar(10) = 'a';
            SET @a += 's'; SET @b += 'c'; SET @c += N'e'; SET @d += N'Ω';
            SELECT @a AS a, @b + '|' AS b, @c AS c, @d AS d;
            """));
        Assert.Equal("a: 9001", await Outcome("DECLARE @a varchar(max) = 'a'; SET @a += REPLICATE(CONVERT(varchar(max), 'b'), 9000); SELECT DATALENGTH(@a) AS a;"));
        const string Bars = """
            DECLARE @a varchar(5) = 'cake', @b varchar(max) = 'a';
            SET @a ||= 'shop'; SET @b ||= REPLICATE(CONVERT(varchar(max), 'b'), 9000);
            SELECT @a AS a, DATALENGTH(@b) AS b;
            """;
        Assert.Equal(server.OrRefused(Bars, "a,b: cakes,9001", ""), await Outcome(Bars));

        // The value takes the variable's collation, not the operand's.
        Assert.Equal("c: same", await Outcome($"""
            DECLARE @s varchar(10) = 'a';
            SET @s += 'B' COLLATE Latin1_General_CS_AS;
            SELECT CASE WHEN CONVERT(sysname, SQL_VARIANT_PROPERTY(@s, 'Collation')) = CONVERT(sysname, DATABASEPROPERTYEX(DB_NAME(), 'Collation')) THEN 'same' ELSE 'other' END AS c;
            """));

        // A number converts the string, as + does; an int too long for the declared length is '*'.
        Assert.Equal("a,b: 0,*", await Outcome("DECLARE @a varchar(10) = '1', @b varchar(2) = '99'; SET @a -= 1; SET @b += 1; SELECT @a AS a, @b AS b;"));
        Assert.Equal("245", await Outcome("DECLARE @s varchar(10) = 'a'; SET @s += 1; SELECT @s AS s;"));
        const string Number = "DECLARE @i int = 1; SET @i ||= 2; SELECT @i AS i;";
        Assert.Equal(server.OrRefused(Number, "402", ""), await Outcome(Number));
    }

    [Fact]
    public async Task Bitwise_operators_are_typed_as_their_operators_and_converted()
    {
        // bit | int is int, then converted: any value not zero is 1.
        Assert.Equal("a,b,c,d,e,f: 1,0,0,1,15,-9223372036854775808", await Outcome("""
            DECLARE @a bit = 0, @b bit = 1, @c bit = 1, @d bit = 1, @e tinyint = 15, @f bigint = 9223372036854775807;
            SET @a |= 2; SET @b &= 2; SET @c ^= 1; SET @d += 1; SET @e &= -1; SET @f ^= -1;
            SELECT CAST(@a AS int) AS a, CAST(@b AS int) AS b, CAST(@c AS int) AS c, CAST(@d AS int) AS d, @e AS e, @f AS f;
            """));
        Assert.Equal("a,b,c,d,e: 1,1,1,0x03,0x0000000F", await Outcome("""
            DECLARE @a varchar(5) = '1', @b int = 3, @c int = 3, @d binary(1) = 0x0F, @e varbinary(4) = 0x0F;
            SET @a |= 1; SET @b &= '1'; SET @c &= 0x01; SET @d &= 3; SET @e |= 3;
            SELECT @a AS a, @b AS b, @c AS c, CONVERT(varchar(10), @d, 1) AS d, CONVERT(varchar(10), @e, 1) AS e;
            """));

        // The conversion overflows, or the operation is refused.
        Assert.Equal("220", await Outcome("DECLARE @t tinyint = 255; SET @t |= 256; SELECT @t AS t;"));
        Assert.Equal("220", await Outcome("DECLARE @t tinyint = 15; SET @t ^= -1; SELECT @t AS t;"));
        Assert.Equal("8115", await Outcome("DECLARE @i int = 1; SET @i |= CAST(4294967296 AS bigint); SELECT @i AS i;"));
        Assert.Equal("402", await Outcome("DECLARE @f float = 1; SET @f &= 1; SELECT @f AS f;"));
        Assert.Equal("402", await Outcome("DECLARE @d decimal(5,0) = 1; SET @d |= 1; SELECT @d AS d;"));
        Assert.Equal("402", await Outcome("DECLARE @i int = 3; SET @i ^= 1.0; SELECT @i AS i;"));
    }

    [Fact]
    public async Task Over_rows_each_row_applies_it_and_over_none_the_value_before_stays()
    {
        Assert.Equal("a,s,m: 6,abc,null", await Outcome("""
            DECLARE @a int = 0, @s varchar(5) = '', @m int = 0;
            SELECT @a += n, @s += s FROM dbo.obs_compound;
            SELECT @m += m FROM dbo.obs_compound;
            SELECT @a AS a, CASE WHEN @s LIKE '%a%' AND @s LIKE '%b%' AND @s LIKE '%c%' AND LEN(@s) = 3 THEN 'abc' END AS s, @m AS m;
            """, Rows));
        Assert.Equal("z,y: 5,null", await Outcome("""
            DECLARE @z int = 5, @y nvarchar(10) = NULL;
            SELECT @z += n FROM dbo.obs_compound WHERE id < 0;
            SELECT @y += s FROM dbo.obs_compound;
            SELECT @z AS z, @y AS y;
            """, Rows));

        // An aggregate's one row is assigned over no rows: MAX is NULL.
        Assert.Equal("a: null", await Outcome("DECLARE @a int = 1; SELECT @a += MAX(n) FROM dbo.obs_compound WHERE id < 0; SELECT @a AS a;", Rows));

        // Twice in one list, both apply on each row.
        Assert.Equal("w: 36", await Outcome("DECLARE @w int = 0; SELECT @w += n, @w += 10 FROM dbo.obs_compound; SELECT @w AS w;", Rows));
    }

    [Fact]
    public async Task An_update_applies_it_to_each_row_read_before_the_row_is_changed() => Assert.Equal("u,v: 6,6", await Outcome("""
            DECLARE @u int = 0, @v int = 0;
            UPDATE dbo.obs_compound SET @u += n;
            UPDATE dbo.obs_compound SET @v += n, n = n + 100;
            SELECT @u AS u, @v AS v;
            """, Rows));

    [Fact]
    public async Task A_variable_set_from_a_column_s_compound_assignment_takes_the_column_s_new_value()
    {
        // SET @v = n += 1 is one clause whose operator is the column's: @v is n + 1 of the last row, not @v + 1.
        Assert.Equal("v,total: 4,9", await Outcome("""
            DECLARE @v int = 100;
            UPDATE dbo.obs_compound SET @v = n += 1 WHERE id = 3;
            UPDATE dbo.obs_compound SET n += 1 WHERE id < 3;
            SELECT @v AS v, (SELECT SUM(n) FROM dbo.obs_compound) AS total;
            """, Rows));

        // A compound assignment can't chain, nor give a declaration its value.
        Assert.Equal("102", await Outcome("DECLARE @v int = 0; UPDATE dbo.obs_compound SET @v += n = 5; SELECT @v AS v;", Rows));
        Assert.Equal("102", await Outcome("DECLARE @x int += 1; SELECT @x AS x;"));
    }
}
