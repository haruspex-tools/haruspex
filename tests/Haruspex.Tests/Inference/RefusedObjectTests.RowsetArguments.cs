namespace Haruspex.Tests.Inference;

// A rowset function's arguments (observed: RefusedRowsetObservationTests; docs/decisions/0234).
public partial class RefusedObjectTests
{
    [Theory]
    [InlineData("STRING_SPLIT(w.vm, ',', w.id)", "STRING_SPLIT(w.vm, '…', w.id) has an ordinal flag that isn't a constant, which SQL Server refuses (error 8748), so the procedure cannot be created; write `1` for the column `ordinal`, or `0`.")]
    [InlineData("STRING_SPLIT(w.vm, ',', 1 + 1)", "STRING_SPLIT(w.vm, '…', 1 + 1) has an ordinal flag that is neither 0 nor 1, which SQL Server refuses (error 4199), so the procedure cannot be created; write `1` for the column `ordinal`, or `0`.")]
    [InlineData("STRING_SPLIT(w.d, ',')", "STRING_SPLIT(w.d, '…') is given date as argument 1, which SQL Server refuses (error 8116), so the procedure cannot be created; convert it to a string.")]
    [InlineData("GENERATE_SERIES(1, 5, 0)", "GENERATE_SERIES(1, 5, 0) has a step of 0, which SQL Server refuses (error 4199), so the procedure cannot be created; give it a step above or below 0.")]
    [InlineData("GENERATE_SERIES(w.id, CAST(5 AS bigint))", "GENERATE_SERIES(w.id, CAST(5 AS bigint)) is given int as argument 1 and bigint as argument 2, which SQL Server refuses (error 5373), so the procedure cannot be created; convert its arguments to one type.")]
    [InlineData("OPENJSON(w.x)", "OPENJSON(w.x) is given xml as argument 1, which SQL Server refuses (error 257), so the procedure cannot be created; convert it to `nvarchar(max)`.")]
    [InlineData("REGEXP_MATCHES('a', w.vm)", "REGEXP_MATCHES('…', w.vm) is given varchar(max) as argument 2, which SQL Server refuses (error 8116), so the procedure cannot be created; convert it to a string of a length, not `max`.")]
    public void A_rowset_function_given_what_it_does_not_take_is_warned_of(string call, string message)
    {
        var (outcome, reader) = InKind("procedure", "", $"SELECT w.id FROM dbo.w AS w CROSS APPLY {call} AS q", "Latin1_General_100_CI_AS", 170, Typed);

        Assert.Equal($"{reader}: {message}", Assert.Single(Refusals(outcome)).Message);
        Assert.Null(outcome.Expected().Objects[0].Results);
    }

    [Theory]
    [InlineData("STRING_SPLIT(w.vm, ',', NULL)", 170)]
    [InlineData("STRING_SPLIT(w.vm, ',', COALESCE(1, w.id))", 170)]
    [InlineData("STRING_SPLIT(w.vm, ',', ABS(2))", 170)]
    [InlineData("GENERATE_SERIES(1, w.id, 0)", 170)]
    [InlineData("GENERATE_SERIES(NULL, 5, 0)", 170)]
    [InlineData("GENERATE_SERIES(w.dc, CAST(1 AS decimal(19,4)))", 170)]
    [InlineData("GENERATE_SERIES(w.x, 5)", 150)]
    [InlineData("REGEXP_MATCHES(w.x, 'a')", 160)]
    public void A_rowset_function_the_server_may_take_is_not_warned_of(string call, int level) =>
        Assert.Empty(Refusals(InKind("procedure", "", $"SELECT w.id FROM dbo.w AS w CROSS APPLY {call} AS q", "Latin1_General_100_CI_AS", level, Typed).Outcome));

    [Theory]
    [InlineData("GENERATE_SERIES(w.dc, CAST(1 AS numeric(9,2)))", true)]
    [InlineData("GENERATE_SERIES(CAST(1 AS decimal(38,0)), CAST(1 AS decimal(2,1)))", true)]
    [InlineData("GENERATE_SERIES(1.5, 2.5, 0.0)", true)]
    [InlineData("GENERATE_SERIES(1)", true)]
    [InlineData("STRING_SPLIT(w.vm, ',', ABS(2))", true)]
    [InlineData("GENERATE_SERIES(1, 5)", false)]
    [InlineData("GENERATE_SERIES(1, 5, 1)", false)]
    [InlineData("GENERATE_SERIES(1, 5, NULL)", false)]
    [InlineData("GENERATE_SERIES(1, w.id, 0)", false)]
    [InlineData("GENERATE_SERIES(NULL, 5, 0)", false)]
    [InlineData("GENERATE_SERIES(w.dc, CAST(1 AS decimal(19,4)))", false)]
    [InlineData("STRING_SPLIT(w.vm, ',', NULL)", false)]
    [InlineData("STRING_SPLIT(w.vm, ',', 1)", false)]
    [InlineData("REGEXP_MATCHES('a', 'a')", false)]
    [InlineData("OPENJSON(w.vm)", false)]
    public void A_fault_after_a_rowset_function_is_hedged_only_where_the_call_may_be_refused(string call, bool hedged)
    {
        var refusal = Assert.Single(Refusals(InKind("procedure", "", $"SELECT ABS(w.x) AS z FROM dbo.w AS w CROSS APPLY {call} AS q", "Latin1_General_100_CI_AS", 170, Typed).Outcome)).Message;

        Assert.Contains(hedged ? "(error 206, unless it finds another error first)" : "(error 206)", refusal, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("GENERATE_SERIES(1)", true)]
    [InlineData("GENERATE_SERIES(1.5, 2.5, 0.0)", false)]
    public void A_fault_before_a_rowset_function_is_hedged_only_beside_a_wrong_number_of_arguments(string call, bool hedged)
    {
        var refusal = Assert.Single(Refusals(InKind("procedure", "", $"SELECT ABS(w.x) AS z FROM dbo.w AS w; SELECT w.id FROM dbo.w AS w CROSS APPLY {call} AS q", "Latin1_General_100_CI_AS", 170, Typed).Outcome)).Message;

        Assert.Contains(hedged ? "(error 206, unless it finds another error first)" : "(error 206)", refusal, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("(SELECT COUNT(*) FROM STRING_SPLIT(w.vm, ',', ABS(2)) AS q), ABS(w.x)", true)]
    [InlineData("ABS(w.x), (SELECT COUNT(*) FROM GENERATE_SERIES(1) AS q)", true)]
    [InlineData("(SELECT COUNT(*) FROM OPENJSON(w.x) AS q), ABS(w.x)", false)]
    [InlineData("(SELECT ABS(w.x))", false)]
    [InlineData("ABS(w.x), w.d + w.d", false)]
    [InlineData("(SELECT COUNT(*) FROM STRING_SPLIT(w.vm, ',') AS q), ABS(w.x)", false)]
    public void What_a_window_holds_is_hedged_where_a_subquery_of_it_may_be_refused_too(string order, bool hedged)
    {
        var refusal = Assert.Single(Refusals(InKind("procedure", "", $"SELECT ROW_NUMBER() OVER (ORDER BY {order}) AS z FROM dbo.w AS w", "Latin1_General_100_CI_AS", 170, Typed).Outcome)).Message;

        Assert.Equal(hedged, refusal.Contains("unless it finds another error first", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("STRING_SPLIT(w.vm, ',', ABS(2))", true)]
    [InlineData("STRING_SPLIT(w.vm, ',', 1)", false)]
    public void A_fault_after_a_window_is_hedged_where_the_window_holds_a_call_that_may_be_refused(string call, bool hedged)
    {
        var refusal = Assert.Single(Refusals(InKind("procedure", "", $"SELECT ROW_NUMBER() OVER (ORDER BY (SELECT COUNT(*) FROM {call} AS q)) AS z, ABS(w.x) AS y FROM dbo.w AS w", "Latin1_General_100_CI_AS", 170, Typed).Outcome)).Message;

        Assert.Contains(hedged ? "(error 206, unless it finds another error first)" : "(error 206)", refusal, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("STRING_SPLIT(w.vm, ',', ABS(2))", "(error 243, unless it finds another error first)")]
    [InlineData("STRING_SPLIT(w.vm, ',', 1)", "(error 243)")]
    public void A_cast_to_a_refused_type_beside_a_rowset_function_that_may_be_refused_is_hedged(string call, string error)
    {
        var outcome = InKind("procedure", "", $"SELECT CAST(1 AS dbo.wide) AS z FROM dbo.w AS w CROSS APPLY {call} AS q", "Latin1_General_100_CI_AS", 170, Typed, ["CREATE TYPE dbo.wide FROM varchar(9000);"]).Outcome;

        Assert.Contains(outcome.Expected().Unknowns, u => u.Detail?.Contains(error, StringComparison.Ordinal) == true);
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(170, false)]
    public void A_view_s_fault_after_a_rowset_function_is_hedged_where_no_level_is_declared(int? level, bool hedged)
    {
        var refusal = Assert.Single(Refusals(InKind("view", "", "SELECT w.id AS z, 1 AS z FROM dbo.w AS w CROSS APPLY GENERATE_SERIES(1, 5) AS q", "Latin1_General_100_CI_AS", level, Typed).Outcome)).Message;

        Assert.Contains(hedged ? "(error 4506, unless it finds another error first)" : "(error 4506)", refusal, StringComparison.Ordinal);
    }

    [Fact]
    public void A_function_of_the_project_with_a_rowset_function_s_name_leaves_its_arguments_unsaid()
    {
        const string Own = "CREATE FUNCTION dbo.GENERATE_SERIES (@a xml, @b int) RETURNS TABLE AS RETURN SELECT @b AS value;";

        Assert.Empty(Refusals(InKind("procedure", "", "SELECT w.id FROM dbo.w AS w CROSS APPLY GENERATE_SERIES(w.x, 5) AS q", "Latin1_General_100_CI_AS", 170, Typed, [Own]).Outcome));
    }
}
