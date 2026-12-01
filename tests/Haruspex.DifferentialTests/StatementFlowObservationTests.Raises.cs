namespace Haruspex.DifferentialTests;

public partial class StatementFlowObservationTests
{
    // ---- which IF conditions can raise an error at run time: the rules Typer.NeverRaises rests on (decision 0161) ----------------

    private const string Quiet = "@a bit, @t tinyint, @s smallint, @i int, @b bigint, @c char(3), @v varchar(3), @vm varchar(max), @n nchar(3), @nv nvarchar(3), @nm nvarchar(max), @d date, @e date, @m decimal(5,2), @f decimal(5,2), @u uniqueidentifier, @g uniqueidentifier, @y varbinary(4), @z varbinary(4)";

    /// <summary>Arguments at the ends of each type's range, and strings of every width and of characters outside a code page.</summary>
    private const string Ends = "1, 255, -32768, 2147483647, -9223372036854775808, 'abc', 'é', REPLICATE(CAST('x' AS varchar(max)), 9000), N'abé', N'中文', N'😀', '0001-01-01', '9999-12-31', -999.99, 999.99, NEWID(), NEWID(), 0x00, 0xFFFFFFFF";

    [Theory]
    [InlineData("@a = @b OR @t < @i OR @s >= @b OR @i <> @t OR @b = @a")]
    [InlineData("@t = 300 OR @a = 5 OR @s = -1 OR @b < 2147483647 OR @t = NULL")]
    [InlineData("@c = @nv OR @v < @nm OR @vm > @n OR @nv = @c OR @nm <= @vm")]
    [InlineData("@v = N'中' OR @nv = 'é' OR @vm = N'' OR @c < N'😀'")]
    [InlineData("@d < @e OR @m = @f OR @u = @g OR @y > @z")]
    [InlineData("@t IN (@i, @b, 300, NULL) OR @s BETWEEN @b AND @t OR @v BETWEEN @nm AND N'中'")]
    [InlineData("@v LIKE @nv OR @nm LIKE N'[[]%' OR NOT (@c LIKE '%[a-')")]
    [InlineData("COALESCE(@t, @b, 0) = 0 OR COALESCE(@v, @nm, N'') = N'' OR ISNULL(@v, @nm) = N'' OR ISNULL(@n, @nm) = N''")]
    [InlineData("ISNULL(@t, 0) = 0 OR ISNULL(@a, @b) = 0 OR ISNULL(@b, @t) = 0 OR ISNULL(@s, -32768) = 0")]
    [InlineData("NOT (@i IS NULL AND @nv IS NOT NULL) OR @m IS NULL")]
    public async Task Comparisons_that_convert_nothing_or_only_widen_never_raise(string condition)
    {
        // Integers and bits compare by widening the narrower; strings by converting a varchar to nvarchar, which can't fail; two
        // values of one type convert nothing. ISNULL converts its second argument to its first's type, which cuts a string short
        // without an error, and takes an integer of no wider a type, or a literal in range. None raises at the ends of each
        // range, under any setting of ARITHABORT and ANSI_WARNINGS.
        string[] setup = [$"CREATE PROCEDURE dbo.obs_quiet {Quiet} AS IF {condition} SELECT 1 AS t; ELSE SELECT 0 AS t;"];

        foreach (var setting in new[] { "ON", "OFF" })
        {
            foreach (var arguments in new[] { Ends, string.Join(", ", Enumerable.Repeat("NULL", Arguments(Ends).Count())) })
            {
                var called = await Run(setup, $"SET ARITHABORT {setting}; SET ANSI_WARNINGS {setting}; {Declared(arguments)} EXEC dbo.obs_quiet {Variables()};");
                Assert.True(called.Error is null, $"{condition}, {setting}: error {called.Error}");
            }
        }
    }

    [Theory]
    [InlineData("@nv = @i", "N'abc', 1", 245)]
    [InlineData("@v = 1", "'abc', 1", 245)]
    [InlineData("@v = @d", "'abc', '2020-01-01'", 241)]
    [InlineData("@u = @v", "'6F9619FF-8B86-D011-B42D-00C04FC964FF', 'abc'", 8169)]
    [InlineData("ISNULL(@t, @i) = 0", "NULL, 300", 220)]
    [InlineData("ISNULL(@t, 300) = 0", "NULL, 1", 220)]
    [InlineData("ISNULL(@i, @b) = 0", "NULL, 9223372036854775807", 8115)]
    [InlineData("@i + @i > 0", "1, 2147483647", 8115)]
    [InlineData("CAST(@i AS tinyint) = 1", "1, 300", 220)]
    [InlineData("ABS(@i) > 0", "1, -2147483648", 8115)]
    [InlineData("(SELECT v FROM (VALUES (1), (2)) AS t (v)) = @i", "1, 1", 512)]
    [InlineData("EXISTS (SELECT 1 WHERE 1 / @i = 1)", "1, 0", 8134)]
    [InlineData("@nv LIKE N'a' ESCAPE N'ab'", "N'a', 1", 506)]
    public async Task Conditions_that_convert_by_precedence_overflow_or_read_a_subquery_raise(string condition, string arguments, int error)
    {
        // A string compared with a number, date or GUID is converted to it and may not be one; ISNULL into a narrower integer,
        // arithmetic, CAST and a function may overflow; a subquery may give several rows or raise for its own reasons; an ESCAPE of
        // two characters is refused when the LIKE runs. Under the default settings each raises its error.
        var parameters = condition.Contains("@nv", StringComparison.Ordinal) ? "@nv nvarchar(10), @i int"
            : condition.Contains("@u", StringComparison.Ordinal) ? "@u uniqueidentifier, @v varchar(10)"
            : condition.Contains("@d", StringComparison.Ordinal) ? "@v varchar(10), @d date"
            : condition.Contains("@v", StringComparison.Ordinal) ? "@v varchar(10), @i int"
            : condition.Contains("@t", StringComparison.Ordinal) ? "@t tinyint, @i int"
            : condition.Contains("@b", StringComparison.Ordinal) ? "@i int, @b bigint"
            : "@x int, @i int";
        string[] setup = [$"CREATE PROCEDURE dbo.obs_raises {parameters} AS IF {condition} SELECT 1 AS t; ELSE SELECT 0 AS t;"];

        Assert.Equal(error, await Fails(setup, $"EXEC dbo.obs_raises {arguments};"));
    }

    /// <summary>Each argument held in a variable of its parameter's type, since EXEC takes only constants and variables.</summary>
    private static string Declared(string arguments) =>
        string.Concat(Quiet.Split(", ").Zip(Arguments(arguments), (parameter, value) => $"DECLARE {parameter.Replace("@", "@p_", StringComparison.Ordinal)} = {value}; "));

    private static string Variables() => string.Join(", ", Quiet.Split(", ").Select(p => p.Split(' ')[0].Replace("@", "@p_", StringComparison.Ordinal)));

    /// <summary>The arguments, split at the commas between them and not at those inside a call.</summary>
    private static IEnumerable<string> Arguments(string arguments)
    {
        var depth = 0;
        var start = 0;
        for (var i = 0; i < arguments.Length; i++)
        {
            depth += arguments[i] switch { '(' => 1, ')' => -1, _ => 0 };
            if (depth == 0 && arguments[i] == ',')
            {
                yield return arguments[start..i].Trim();
                start = i + 1;
            }
        }

        yield return arguments[start..].Trim();
    }
}
