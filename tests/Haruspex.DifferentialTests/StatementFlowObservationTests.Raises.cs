namespace Haruspex.DifferentialTests;

public partial class StatementFlowObservationTests
{
    // ---- which IF conditions can raise an error at run time: the rules Typer.NeverRaises rests on (decision 0161) ----------------

    private const string Quiet = "@a bit, @t tinyint, @s smallint, @i int, @b bigint, @c char(3), @v varchar(3), @vm varchar(max), @n nchar(3), @nv nvarchar(3), @nm nvarchar(max), @d date, @e date, @m decimal(5,2), @f decimal(5,2), @u uniqueidentifier, @g uniqueidentifier, @y varbinary(4), @z varbinary(4)";

    /// <summary>Arguments at the ends of each type's range, and strings of every width and of characters outside a code page.</summary>
    private const string Ends = "1, 255, -32768, 2147483647, -9223372036854775808, 'abc', 'é', REPLICATE(CAST('x' AS varchar(max)), 9000), N'abé', N'中文', N'😀', '0001-01-01', '9999-12-31', -999.99, 999.99, NEWID(), NEWID(), 0x00, 0xFFFFFFFF";

    [Theory]
    [InlineData("@a = @b", "")]
    [InlineData("@t < @i", "")]
    [InlineData("@s >= @b", "")]
    [InlineData("@i <> @t", "")]
    [InlineData("@b = @a", "")]
    [InlineData("@t = 300", "")]
    [InlineData("@a = 5", "")]
    [InlineData("@s = -1", "")]
    [InlineData("@b < 2147483647", "")]
    [InlineData("@t = NULL", "")]
    [InlineData("@c = @nv", "")]
    [InlineData("@v < @nm", "")]
    [InlineData("@vm > @n", "")]
    [InlineData("@nv = @c", "")]
    [InlineData("@nm <= @vm", "")]
    [InlineData("@v = N'中'", "")]
    [InlineData("@nv = 'é'", "")]
    [InlineData("@vm = N''", "")]
    [InlineData("@c < N'😀'", "")]
    [InlineData("@d < @e", "")]
    [InlineData("@m = @f", "")]
    [InlineData("@u = @g", "")]
    [InlineData("@y > @z", "")]
    [InlineData("@t IN (@i, @b, 300, NULL)", "")]
    [InlineData("@s BETWEEN @b AND @t", "")]
    [InlineData("@v BETWEEN @nm AND N'中'", "")]
    [InlineData("@v LIKE @nv", "")]
    [InlineData("@vm LIKE @c", "")]
    [InlineData("@nm LIKE N'[[]%'", "")]
    [InlineData("NOT (@c LIKE '%[a-')", "")]
    [InlineData("COALESCE(@t, @b, 0) = 0", "@t")]
    [InlineData("COALESCE(@v, @nm, N'') = N''", "@v")]
    [InlineData("COALESCE(@v, @vm) = ''", "@v")]
    [InlineData("ISNULL(@v, @nm) = N''", "@v")]
    [InlineData("ISNULL(@v, @vm) = ''", "@v")]
    [InlineData("ISNULL(@n, @nm) = N''", "@n")]
    [InlineData("ISNULL(@t, 0) = 0", "@t")]
    [InlineData("ISNULL(@a, @b) = 0", "@a")]
    [InlineData("ISNULL(@b, @t) = 0", "@b")]
    [InlineData("ISNULL(@i, @s) = 0", "@i")]
    [InlineData("ISNULL(@s, -32768) = 0", "@s")]
    [InlineData("NOT (@i IS NULL AND @nv IS NOT NULL)", "")]
    [InlineData("@m IS NULL", "")]
    public async Task Comparisons_that_convert_nothing_or_only_widen_never_raise(string condition, string madeNull)
    {
        // Integers and bits compare by widening the narrower; strings by converting a varchar to nvarchar, which can't fail; two
        // values of one type convert nothing. ISNULL converts its second argument to its first's type, which cuts a string short
        // without an error, and takes an integer of no wider a type, or a literal in range; so its first argument is NULL beside
        // the others at the ends of their ranges. A LIKE pattern of a type that isn't max is never cut short. One comparison an
        // IF, since the server stops at the first TRUE of an OR. None raises, under any setting of ARITHABORT and ANSI_WARNINGS.
        string[] setup = [$"CREATE PROCEDURE dbo.obs_quiet {Quiet} AS IF {condition} SELECT 1 AS t; ELSE SELECT 0 AS t;"];
        var names = Quiet.Split(", ").Select(p => p.Split(' ')[0]).ToList();
        var ends = Arguments(Ends).ToList();
        string[] runs = [
            Ends,
            string.Join(", ", ends.Select(_ => "NULL")),
            string.Join(", ", ends.Select((a, k) => names[k] == madeNull ? "NULL" : a)),
        ];

        foreach (var setting in new[] { "ON", "OFF" })
        {
            foreach (var arguments in runs)
            {
                var called = await Run(setup, $"SET ARITHABORT {setting}; SET ANSI_WARNINGS {setting}; {Declared(arguments)} EXEC dbo.obs_quiet {Variables()};");
                Assert.True(called.Error is null, $"{condition}, {setting}, {arguments}: error {called.Error}");
            }
        }
    }

    [Theory]
    [InlineData("nvarchar(max)", "REPLICATE(CAST(N'%' AS nvarchar(max)), 4000)", null)]
    [InlineData("nvarchar(max)", "REPLICATE(CAST(N'%' AS nvarchar(max)), 4001)", 8152)]
    [InlineData("varchar(max)", "REPLICATE(CAST('%' AS varchar(max)), 4001)", 8152)]
    [InlineData("varchar(8000)", "REPLICATE('%', 8000)", null)]
    [InlineData("char(8000)", "REPLICATE('%', 8000)", null)]
    [InlineData("nvarchar(4000)", "REPLICATE(N'%', 4000)", null)]
    public async Task A_like_pattern_of_a_max_type_past_8000_bytes_raises_and_one_of_another_type_never_does(string type, string pattern, int? error)
    {
        // LIKE converts its pattern to the subject's type: one of a max type past 8,000 bytes as an nvarchar, so past 4,000
        // characters against an nvarchar subject, raises 8152; one of a type that isn't max never does, even 8,000 characters
        // against an nvarchar(max) subject, under any setting of ARITHABORT and ANSI_WARNINGS.
        string[] setup = [$"CREATE PROCEDURE dbo.obs_like @s nvarchar(max), @p {type} AS IF @s LIKE @p SELECT 1 AS t; ELSE SELECT 0 AS t;"];

        foreach (var setting in new[] { "ON", "OFF" })
            Assert.Equal(error, await Fails(setup, $"SET ARITHABORT {setting}; SET ANSI_WARNINGS {setting}; DECLARE @s nvarchar(max) = REPLICATE(CAST(N'x' AS nvarchar(max)), 9000), @p {type} = {pattern}; EXEC dbo.obs_like @s, @p;"));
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

    [Theory]
    [InlineData(4000, null)]
    [InlineData(4001, 8152)]
    public async Task A_like_pattern_literal_past_4000_nchar_is_max_and_raises(int length, int? error)
    {
        // The server types an nvarchar literal of more than 4,000 characters as nvarchar(max), so as a LIKE pattern it raises 8152
        // as a variable of that type does; one of 4,000 never does.
        string[] setup = [$"CREATE PROCEDURE dbo.obs_like_literal @s nvarchar(10) AS IF @s LIKE N'{new string('%', length)}' SELECT 1 AS t; ELSE SELECT 0 AS t;"];

        Assert.Equal(error, await Fails(setup, "EXEC dbo.obs_like_literal N'a';"));
    }

    [Fact]
    public async Task A_like_pattern_of_coalesce_takes_its_widest_argument_s_type_and_may_raise()
    {
        // COALESCE of nvarchar(10) and nvarchar(max) is nvarchar(max): with the first NULL and the second past 4,000 characters, the
        // pattern raises 8152. ISNULL takes its first argument's type, so with nvarchar(10) first it never does.
        string[] setup = [
            "CREATE PROCEDURE dbo.obs_like_coalesce @s nvarchar(10), @short nvarchar(10), @long nvarchar(max) AS IF @s LIKE COALESCE(@short, @long) SELECT 1 AS t; ELSE SELECT 0 AS t;",
            "CREATE PROCEDURE dbo.obs_like_isnull @s nvarchar(10), @short nvarchar(10), @long nvarchar(max) AS IF @s LIKE ISNULL(@short, @long) SELECT 1 AS t; ELSE SELECT 0 AS t;",
        ];
        const string Long = "DECLARE @long nvarchar(max) = REPLICATE(CAST(N'%' AS nvarchar(max)), 5000);";

        Assert.Equal(8152, await Fails(setup, $"{Long} EXEC dbo.obs_like_coalesce N'a', NULL, @long;"));
        Assert.Null(await Fails(setup, $"{Long} EXEC dbo.obs_like_isnull N'a', NULL, @long;"));
    }
}
