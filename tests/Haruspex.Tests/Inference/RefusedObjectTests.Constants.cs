namespace Haruspex.Tests.Inference;

// A module sorted by a constant the server works out (observed: RefusedConstantObservationTests; docs/decisions/0271).
public partial class RefusedObjectTests
{
    [Theory]
    [InlineData("SELECT w.id FROM dbo.w AS w ORDER BY 1 + 1", "ORDER BY 1 + 1 sorts by a constant, which SQL Server refuses (error 408), so the procedure cannot be created; order by a column, or by (SELECT NULL) where any order will do.")]
    [InlineData("SELECT w.id FROM dbo.w AS w UNION SELECT 1 ORDER BY 1 + 1", "ORDER BY 1 + 1 sorts by a constant, which SQL Server refuses (error 408), so the procedure cannot be created; order by a column of the first query.")]
    [InlineData("SELECT ROW_NUMBER() OVER (ORDER BY CAST(1 AS int)) AS z FROM dbo.w AS w", "ROW_NUMBER() OVER (ORDER BY CAST(1 AS int)) sorts by the constant CAST(1 AS int), which SQL Server refuses (error 5308), so the procedure cannot be created; order by a column, or by (SELECT NULL) where any order will do.")]
    [InlineData("SELECT ROW_NUMBER() OVER (ORDER BY 1 - 1) AS z FROM dbo.w AS w", "ROW_NUMBER() OVER (ORDER BY 1 - 1) sorts by the constant 1 - 1, which SQL Server refuses (error 5309), so the procedure cannot be created; order by a column, or by (SELECT NULL) where any order will do.")]
    [InlineData("SELECT ROW_NUMBER() OVER (ORDER BY COALESCE(1, w.id)) AS z FROM dbo.w AS w", "ROW_NUMBER() OVER (ORDER BY COALESCE(1, w.id)) sorts by the constant COALESCE(1, w.id), which SQL Server refuses (error 5308), so the procedure cannot be created; order by a column, or by (SELECT NULL) where any order will do.")]
    [InlineData("SELECT PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY NULLIF(70000, 4)) OVER () AS z FROM dbo.w AS w", "PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY NULLIF(70000, 4)) OVER () sorts by the constant NULLIF(70000, 4), which SQL Server refuses (error 5308), so the procedure cannot be created; order by a column.")]
    // NULLIF of a literal has the smallest type that holds it, and only an int has the other error.
    [InlineData("SELECT PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY NULLIF(300, 1)) OVER () AS z FROM dbo.w AS w", "PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY NULLIF(300, 1)) OVER () sorts by the constant NULLIF(300, 1), which SQL Server refuses (error 5309), so the procedure cannot be created; order by a column.")]
    public void A_module_sorted_by_a_constant_worked_out_is_warned_of(string body, string message)
    {
        var (outcome, reader) = InKind("procedure", "", body, "Latin1_General_100_CI_AS", 170, Typed);

        Assert.Equal($"{reader}: {message}", Assert.Single(Refusals(outcome)).Message);
        Assert.Null(outcome.Expected().Objects[0].Results);
    }

    [Theory]
    [InlineData("2147483647 + 1")]
    [InlineData("2147483647 + 1 - 1")]
    [InlineData("CAST(200 AS tinyint) + CAST(100 AS tinyint)")]
    [InlineData("CAST(300 AS tinyint)")]
    [InlineData("1 / 0")]
    [InlineData("1 % 0")]
    [InlineData("w.id * 0")]
    [InlineData("COALESCE(NULL, w.id)")]
    [InlineData("IIF(w.id = 1, 3, 3)")]
    [InlineData("ISNULL(1, 2)")]
    [InlineData("(SELECT 1 + 1)")]
    public void A_sort_by_what_the_server_may_not_work_out_is_not_warned_of(string by)
    {
        Assert.Empty(Refusals(InKind("procedure", "", $"SELECT w.id FROM dbo.w AS w ORDER BY {by}", "Latin1_General_100_CI_AS", 170, Typed).Outcome));
        Assert.Empty(Refusals(InKind("procedure", "", $"SELECT ROW_NUMBER() OVER (ORDER BY {by}) AS z FROM dbo.w AS w", "Latin1_General_100_CI_AS", 170, Typed).Outcome));
    }
}
