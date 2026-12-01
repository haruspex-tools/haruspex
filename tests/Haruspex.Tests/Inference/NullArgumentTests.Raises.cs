namespace Haruspex.Tests.Inference;

public partial class NullArgumentTests
{
    private const string Typed = "@x int, @y int, @b bigint, @t tinyint, @k nvarchar(10), @v varchar(10), @d date, @e date, @m decimal(5,2), @pm nvarchar(max), @p nvarchar(4000)";

    [Theory]
    [InlineData("@y = 1")]
    [InlineData("@k = N'gift'")]
    [InlineData("@v = N'gift'")]
    [InlineData("@k = 'gift'")]
    [InlineData("@y < @b")]
    [InlineData("@t = 300")]
    [InlineData("@t = -1")]
    [InlineData("@y = NULL")]
    [InlineData("@y IN (1, 2, NULL)")]
    [InlineData("@y BETWEEN 1 AND @b")]
    [InlineData("@k LIKE N'g%'")]
    [InlineData("@pm LIKE @p")]
    [InlineData("@k LIKE ISNULL(@p, @pm)")]
    [InlineData("@d = @e")]
    [InlineData("NOT (@y > 0 AND @k <> N'gift')")]
    [InlineData("COALESCE(@k, @v, N'') = N''")]
    [InlineData("ISNULL(@t, 0) = 0")]
    [InlineData("ISNULL(@b, @y) = 0")]
    [InlineData("ISNULL(@v, @k) = N''")]
    public void A_condition_that_cant_raise_adds_no_failed_path(string test)
    {
        // Comparisons_that_convert_nothing_or_only_widen_never_raise: a NULL @x takes the THROW, and no other path goes on to the
        // INSERT, so @x is refused by the THROW alone.
        var parameter = Parameter($"IF @x IS NULL OR {test} THROW 50001, N'x', 1;\nINSERT INTO dbo.t (id) VALUES (1);", parameters: Typed);

        Assert.True(parameter.RefusesNull, string.Join("; ", parameter.AcceptedBecause.Select(r => r.Detail)));
        Assert.Equal(["THROW 50001"], parameter.RefusedBy.Select(r => r.Error));
    }

    [Theory]
    [InlineData("@k = 1")]
    [InlineData("@v = @d")]
    [InlineData("@m = @y")]
    [InlineData("@y = 3000000000")]
    [InlineData("ISNULL(@t, 300) = 0")]
    [InlineData("ISNULL(@t, @y) = 0")]
    [InlineData("ISNULL(@y, '') = ''")]
    [InlineData("COALESCE(@t, '300') = '300'")]
    [InlineData("@y + 1 > 0")]
    [InlineData("CAST(@y AS tinyint) = 1")]
    [InlineData("ABS(@y) > 0")]
    [InlineData("EXISTS (SELECT 1 FROM dbo.t AS t)")]
    [InlineData("(SELECT t.id FROM dbo.t AS t) = @y")]
    [InlineData("@k LIKE N'a' ESCAPE N'b'")]
    [InlineData("@k LIKE @pm")]
    [InlineData("@k LIKE COALESCE(@p, @pm)")]
    [InlineData("@k LIKE COALESCE(@k, @p)")]
    [InlineData("COALESCE(@t, '300') = @y")]
    [InlineData("COALESCE(@t, '300') IS NULL")]
    [InlineData("@k COLLATE Latin1_General_CI_AS = N'gift'")]
    public void A_condition_that_may_raise_lets_the_procedure_go_on_past_it(string test)
    {
        // Conditions_that_convert_by_precedence_overflow_or_read_a_subquery_raise, and anything not observed: the error skips the
        // THROW and the INSERT is made, so the NULL is accepted, saying which error let it go on.
        var parameter = Parameter($"IF @x IS NULL OR {test} THROW 50001, N'x', 1;\nINSERT INTO dbo.t (id) VALUES (1);", parameters: Typed);

        Assert.False(parameter.RefusesNull);
        Assert.Contains("an error the IF's condition may raise at p.sql:2:1 lets the procedure go on to the INSERT", Assert.Single(parameter.AcceptedBecause).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_condition_that_may_raise_goes_on_through_the_else_arm()
    {
        // A_condition_that_raises_an_error_takes_the_else_arm_and_the_procedure_goes_on: the proof says the first arm is taken for
        // a NULL, but the error takes the ELSE arm, whose write is made.
        var parameter = Parameter("IF COALESCE(@t, '300') = '300' THROW 50001, N'x', 1;\nELSE INSERT INTO dbo.t (id) VALUES (1);", name: "@t", parameters: Typed);

        Assert.False(parameter.RefusesNull);
        Assert.Contains("lets the procedure go on to the INSERT at p.sql:3:6", Assert.Single(parameter.AcceptedBecause).Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, 4000, true)]
    [InlineData(true, 4001, false)]
    [InlineData(false, 2000, true)]
    [InlineData(false, 2001, false)]
    public void A_like_pattern_literal_can_t_raise_only_while_the_server_types_it_short_of_max(bool national, int length, bool quiet)
    {
        // A_like_pattern_literal_past_4000_nchar_is_max_and_raises: a longer literal is typed max, and past 8,000 bytes as the
        // subject's type it is cut short with an error. A varchar literal is counted only to 2,000 characters, four bytes at most each.
        var pattern = (national ? "N'" : "'") + new string('%', length) + "'";
        var parameter = Parameter($"IF @x IS NULL OR @k LIKE {pattern} THROW 50001, N'x', 1;\nINSERT INTO dbo.t (id) VALUES (1);", parameters: Typed);

        Assert.Equal(quiet, parameter.RefusesNull);
    }
}
