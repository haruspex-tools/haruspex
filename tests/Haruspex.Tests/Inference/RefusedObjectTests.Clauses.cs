namespace Haruspex.Tests.Inference;

// A module with a clause that is refused for what it says as a whole (observed: RefusedClauseObservationTests; docs/decisions/0234).
public partial class RefusedObjectTests
{
    [Theory]
    [InlineData("SELECT TOP (2.5) w.id FROM dbo.w AS w", "TOP (2.5) is given numeric, which SQL Server refuses (error 1060), so the procedure cannot be created; give it an `int` or a `bigint`.")]
    [InlineData("SELECT TOP (NULL) w.id FROM dbo.w AS w", "TOP (NULL) is given NULL, which SQL Server refuses (error 1060), so the procedure cannot be created; give it an `int` or a `bigint`.")]
    [InlineData("SELECT w.id FROM dbo.w AS w ORDER BY w.id OFFSET '5' ROWS", "OFFSET '5' ROWS is given varchar, which SQL Server refuses (error 10743), so the procedure cannot be created; give it an `int` or a `bigint`.")]
    [InlineData("SELECT w.id FROM dbo.w AS w ORDER BY w.id OFFSET '5' ROWS FETCH NEXT 1.5 ROWS ONLY", "FETCH NEXT 1.5 ROWS is given numeric, which SQL Server refuses (error 1060), so the procedure cannot be created; give it an `int` or a `bigint`.")]
    [InlineData("DELETE TOP (2.5) dbo.w; SELECT 5 AS z", "TOP (2.5) is given numeric, which SQL Server refuses (error 1060), so the procedure cannot be created; give it an `int` or a `bigint`.")]
    [InlineData("SELECT TOP (w.id) w.f FROM dbo.w AS w", "TOP (w.id) reads w.id, a column of its own query, which SQL Server refuses (error 4115), so the procedure cannot be created; give it one number for the whole query, such as a variable set before it.")]
    [InlineData("SELECT w.id, w.f FROM dbo.w AS w ORDER BY 3", "ORDER BY 3 names column 3 of the select list, which has 2, which SQL Server refuses (error 108), so the procedure cannot be created; order by a column's name, or by its position in the select list.")]
    [InlineData("SELECT w.id FROM dbo.w AS w ORDER BY 'a'", "ORDER BY 'a' sorts by a constant, which SQL Server refuses (error 408), so the procedure cannot be created; order by a column, or by (SELECT NULL) where any order will do.")]
    [InlineData("SELECT w.id FROM dbo.w AS w UNION SELECT 1 ORDER BY 'a'", "ORDER BY 'a' sorts by a constant, which SQL Server refuses (error 408), so the procedure cannot be created; order by a column of the first query.")]
    [InlineData("DECLARE @v int; SELECT w.id FROM dbo.w AS w ORDER BY @v", "ORDER BY @v sorts by a variable, which SQL Server refuses (error 1008), so the procedure cannot be created; order by a column, or by a CASE over the variable that gives one.")]
    [InlineData("SELECT ROW_NUMBER() OVER (ORDER BY 1) AS z FROM dbo.w AS w", "ROW_NUMBER() OVER (ORDER BY 1) sorts by the constant 1, which SQL Server refuses (error 5308), so the procedure cannot be created; order by a column, or by (SELECT NULL) where any order will do.")]
    [InlineData("SELECT ROW_NUMBER() OVER (ORDER BY 'a') AS z FROM dbo.w AS w", "ROW_NUMBER() OVER (ORDER BY 'a') sorts by the constant 'a', which SQL Server refuses (error 5309), so the procedure cannot be created; order by a column, or by (SELECT NULL) where any order will do.")]
    [InlineData("SELECT PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY NULL) OVER () AS z FROM dbo.w AS w", "PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY NULL) OVER () sorts by the constant NULL, which SQL Server refuses (error 5309), so the procedure cannot be created; order by a column.")]
    [InlineData("SELECT w.id, 1 INTO #t FROM dbo.w AS w; SELECT 5 AS z", "SELECT … INTO #t has no name for column 2, which SQL Server refuses (error 1038), so the procedure cannot be created; name it with AS.")]
    [InlineData("DECLARE @t TABLE (a int, b int, a int); SELECT 5 AS z", "the table variable @t names the column a twice, which SQL Server refuses (error 2705), so the procedure cannot be created; give one of the two another name.")]
    // It is refused over a table that isn't there too.
    [InlineData("DECLARE @t TABLE (a int, a int); SELECT n.id FROM dbo.nowhere AS n", "the table variable @t names the column a twice, which SQL Server refuses (error 2705), so the procedure cannot be created; give one of the two another name.")]
    public void A_clause_the_server_refuses_as_a_whole_refuses_its_module(string body, string message)
    {
        var (outcome, reader) = InKind("procedure", "", body, "Latin1_General_100_CI_AS", 170, Typed);

        Assert.Equal($"{reader}: {message}", Assert.Single(Refusals(outcome)).Message);
        Assert.Null(outcome.Expected().Objects[0].Results);
    }

    [Theory]
    [InlineData("SELECT TOP (5000000000) w.id FROM dbo.w AS w")]
    [InlineData("SELECT TOP (CEILING(2.5)) w.id FROM dbo.w AS w")]
    [InlineData("SELECT TOP (2.5) PERCENT w.id FROM dbo.w AS w")]
    [InlineData("SELECT TOP (SELECT MAX(i.id) FROM dbo.w AS i) w.id FROM dbo.w AS w")]
    [InlineData("SELECT (SELECT TOP (w.id) i.id FROM dbo.w AS i) AS z FROM dbo.w AS w")]
    [InlineData("SELECT w.id AS a FROM dbo.w AS w ORDER BY 'a'")]
    [InlineData("SELECT w.id FROM dbo.w AS w ORDER BY 1")]
    [InlineData("SELECT w.id FROM dbo.w AS w ORDER BY (SELECT NULL)")]
    [InlineData("SELECT ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS z FROM dbo.w AS w")]
    // Refused for the date (402), before the constant.
    [InlineData("SELECT PERCENTILE_CONT(CAST('2020-01-01' AS date)) WITHIN GROUP (ORDER BY NULL) OVER () AS z FROM dbo.w AS w")]
    [InlineData("SELECT PERCENTILE_DISC(CAST('2020-01-01' AS date)) WITHIN GROUP (ORDER BY 1) OVER () AS z FROM dbo.w AS w")]
    [InlineData("DECLARE @v int; SELECT ROW_NUMBER() OVER (ORDER BY @v) AS z FROM dbo.w AS w")]
    [InlineData("SELECT 1 AS a INTO #t UNION SELECT 2; SELECT 5 AS z")]
    [InlineData("DECLARE @t TABLE (a int, b int); SELECT 5 AS z")]
    // How many columns the star has isn't known, nor what they are named.
    [InlineData("SELECT * FROM dbo.nowhere AS n ORDER BY 9")]
    [InlineData("SELECT * FROM dbo.nowhere AS n ORDER BY 'a'")]
    // It fails when it runs, and is created.
    [InlineData("SELECT TOP (2.5) n.id FROM dbo.nowhere AS n")]
    public void A_clause_the_server_takes_refuses_nothing(string body)
    {
        var (outcome, _) = InKind("procedure", "", body, "Latin1_General_100_CI_AS", 170, Typed);

        Assert.Empty(Refusals(outcome));
    }

    [Theory]
    [InlineData(90, 0)]
    [InlineData(100, 1)]
    [InlineData(null, 1)]
    [InlineData(180, 0)]
    public void A_clause_is_refused_at_every_level_it_was_observed_at(int? level, int refused) =>
        Assert.Equal(refused, Refusals(InKind("procedure", "", "SELECT TOP (2.5) w.id FROM dbo.w AS w", "Latin1_General_100_CI_AS", level, Typed).Outcome).Count);
}
