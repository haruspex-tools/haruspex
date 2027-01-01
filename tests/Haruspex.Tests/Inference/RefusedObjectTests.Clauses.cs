namespace Haruspex.Tests.Inference;

// A module with a clause that is refused for what it says as a whole (observed: RefusedClauseObservationTests; docs/decisions/0234).
public partial class RefusedObjectTests
{
    [Theory]
    [InlineData("SELECT TOP (2.5) w.id FROM dbo.w AS w", "TOP (2.5) is given numeric, which SQL Server refuses (error 1060), so the procedure cannot be created; give it an `int` or a `bigint`.")]
    [InlineData("SELECT TOP ((SELECT 2.)) w.id FROM dbo.w AS w", "TOP ((SELECT 2.)) is given numeric, which SQL Server refuses (error 1060), so the procedure cannot be created; give it an `int` or a `bigint`.")]
    [InlineData("SELECT TOP (NULL) w.id FROM dbo.w AS w", "TOP (NULL) is given NULL, which SQL Server refuses (error 1060), so the procedure cannot be created; give it an `int` or a `bigint`.")]
    [InlineData("SELECT w.id FROM dbo.w AS w ORDER BY w.id OFFSET '5' ROWS", "OFFSET '…' ROWS is given varchar, which SQL Server refuses (error 10743), so the procedure cannot be created; give it an `int` or a `bigint`.")]
    [InlineData("SELECT w.id FROM dbo.w AS w ORDER BY w.id OFFSET '5' ROWS FETCH NEXT 1.5 ROWS ONLY", "FETCH NEXT 1.5 ROWS is given numeric, which SQL Server refuses (error 1060), so the procedure cannot be created; give it an `int` or a `bigint`.")]
    [InlineData("DELETE TOP (2.5) dbo.w; SELECT 5 AS z", "TOP (2.5) is given numeric, which SQL Server refuses (error 1060), so the procedure cannot be created; give it an `int` or a `bigint`.")]
    [InlineData("SELECT TOP (w.id) w.f FROM dbo.w AS w", "TOP (w.id) reads w.id, a column of its own query, which SQL Server refuses (error 4115), so the procedure cannot be created; give it one number for the whole query, such as a variable set before it.")]
    [InlineData("SELECT w.id, w.f FROM dbo.w AS w ORDER BY 3", "ORDER BY 3 names column 3 of the select list, which has 2, which SQL Server refuses (error 108), so the procedure cannot be created; order by a column's name, or by its position in the select list.")]
    [InlineData("SELECT w.id FROM dbo.w AS w ORDER BY 0", "ORDER BY 0 names column 0 of the select list, which has 1, which SQL Server refuses (error 108), so the procedure cannot be created; order by a column's name, or by its position in the select list.")]
    [InlineData("SELECT w.id FROM dbo.w AS w ORDER BY 'a'", "ORDER BY '…' sorts by a constant, which SQL Server refuses (error 408), so the procedure cannot be created; order by a column, or by (SELECT NULL) where any order will do.")]
    [InlineData("SELECT 1 FROM dbo.w AS w ORDER BY ''", "ORDER BY '…' sorts by a constant, which SQL Server refuses (error 408), so the procedure cannot be created; order by a column, or by (SELECT NULL) where any order will do.")]
    [InlineData("SELECT w.id FROM dbo.w AS w UNION SELECT 1 ORDER BY 'a'", "ORDER BY '…' sorts by a constant, which SQL Server refuses (error 408), so the procedure cannot be created; order by a column of the first query.")]
    [InlineData("DECLARE @v int; SELECT w.id FROM dbo.w AS w ORDER BY @v", "ORDER BY @v sorts by a variable, which SQL Server refuses (error 1008), so the procedure cannot be created; order by a column, or by a CASE over the variable that gives one.")]
    [InlineData("SELECT ROW_NUMBER() OVER (ORDER BY 1) AS z FROM dbo.w AS w", "ROW_NUMBER() OVER (ORDER BY 1) sorts by the constant 1, which SQL Server refuses (error 5308), so the procedure cannot be created; order by a column, or by (SELECT NULL) where any order will do.")]
    [InlineData("SELECT ROW_NUMBER() OVER (ORDER BY 'a') AS z FROM dbo.w AS w", "ROW_NUMBER() OVER (ORDER BY '…') sorts by the constant '…', which SQL Server refuses (error 5309), so the procedure cannot be created; order by a column, or by (SELECT NULL) where any order will do.")]
    [InlineData("SELECT PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY NULL) OVER () AS z FROM dbo.w AS w", "PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY NULL) OVER () sorts by the constant NULL, which SQL Server refuses (error 5309), so the procedure cannot be created; order by a column.")]
    [InlineData("SELECT w.id, 1 INTO #t FROM dbo.w AS w; SELECT 5 AS z", "SELECT … INTO #t has no name for column 2, which SQL Server refuses (error 1038), so the procedure cannot be created; name it with AS.")]
    [InlineData("DECLARE @t TABLE (a int, b int, a int); SELECT 5 AS z", "the table variable @t names the column a twice, which SQL Server refuses (error 2705), so the procedure cannot be created; give one of the two another name.")]
    [InlineData("SELECT 5 AS z FROM dbo.w AS w GROUP BY 1", "GROUP BY 1 has no column of its own query, which SQL Server refuses (error 164), so the procedure cannot be created; name the column to group by, since a number is no position there.")]
    [InlineData("SELECT 5 AS z FROM dbo.w AS w GROUP BY w.id, GETDATE()", "GROUP BY GETDATE() has no column of its own query, which SQL Server refuses (error 164), so the procedure cannot be created; group by a column of the query, or leave the item out.")]
    [InlineData("SELECT 5 AS z FROM dbo.w AS w GROUP BY (SELECT 1)", "GROUP BY (SELECT 1) has a subquery, which SQL Server refuses (error 144), so the procedure cannot be created; work it out in a derived table or an APPLY, and group by that one's column.")]
    [InlineData("SELECT 5 AS z FROM dbo.w AS w GROUP BY COUNT(*)", "GROUP BY COUNT(*) has an aggregate, which SQL Server refuses (error 144), so the procedure cannot be created; work it out in a derived table or an APPLY, and group by that one's column.")]
    [InlineData("SELECT w.id FROM dbo.w AS w GROUP BY w.f", "its select list reads w.id, which is neither in the GROUP BY nor inside an aggregate, which SQL Server refuses (error 8120), so the procedure cannot be created; add it to the GROUP BY, or put it in an aggregate such as MAX.")]
    [InlineData("SELECT w.id, GROUPING(w.f + 0) AS y FROM dbo.w AS w GROUP BY w.f + 0", "its select list reads w.id, which is neither in the GROUP BY nor inside an aggregate, which SQL Server refuses (error 8120), so the procedure cannot be created; add it to the GROUP BY, or put it in an aggregate such as MAX.")]
    [InlineData("SELECT w.id, COUNT(*) AS n FROM dbo.w AS w", "its select list reads w.id beside an aggregate, without a GROUP BY, which SQL Server refuses (error 8120), so the procedure cannot be created; group by it, or put it in an aggregate such as MAX.")]
    [InlineData("SELECT 5 AS z FROM dbo.w AS w GROUP BY w.f HAVING w.id = 1", "its HAVING reads w.id, which is neither in the GROUP BY nor inside an aggregate, which SQL Server refuses (error 8121), so the procedure cannot be created; add it to the GROUP BY, or put it in an aggregate such as MAX.")]
    [InlineData("SELECT w.f FROM dbo.w AS w GROUP BY w.f ORDER BY w.id", "its ORDER BY reads w.id, which is neither in the GROUP BY nor inside an aggregate, which SQL Server refuses (error 8127), so the procedure cannot be created; add it to the GROUP BY, or put it in an aggregate such as MAX.")]
    [InlineData("SELECT DISTINCT w.id FROM dbo.w AS w ORDER BY w.f", "its SELECT DISTINCT is sorted by w.f, which it doesn't select, which SQL Server refuses (error 145), so the procedure cannot be created; select it too, or sort by a column it selects.")]
    [InlineData("SELECT w.id FROM dbo.w AS w UNION SELECT 1 ORDER BY id + 1", "its UNION is sorted by the expression id + 1, which SQL Server refuses (error 104), so the procedure cannot be created; sort by a column of its first query, or put the set operation in a derived table.")]
    [InlineData("SELECT w.id FROM dbo.w AS w UNION SELECT 1, 2", "its UNION combines queries of 1 and 2 columns, which SQL Server refuses (error 205), so the procedure cannot be created; give each query the same number of columns.")]
    // A FOR clause makes the last query one column wide.
    [InlineData("SELECT (SELECT 1 AS a, 2 AS b INTERSECT SELECT 1 AS a, 2 AS b FOR JSON PATH) AS z", "its INTERSECT combines queries of 2 and 1 columns, which SQL Server refuses (error 205), so the procedure cannot be created; give each query the same number of columns.")]
    [InlineData("SELECT COALESCE(NULL, NULL) AS z", "COALESCE(NULL, NULL) has the NULL literal for every value, which SQL Server refuses (error 4127), so the procedure cannot be created; give one a type, such as CAST(NULL AS int).")]
    [InlineData("SELECT IIF(w.id = 1, NULL, NULL) AS z FROM dbo.w AS w", "IIF(w.id = 1, NULL, NULL) has the NULL literal for every result, which SQL Server refuses (error 8133), so the procedure cannot be created; give one a type, such as CAST(NULL AS int).")]
    [InlineData("SELECT NULLIF(NULL, w.id) AS z FROM dbo.w AS w", "NULLIF(NULL, w.id) has the NULL literal for the first value, which SQL Server refuses (error 4151), so the procedure cannot be created; give one a type, such as CAST(NULL AS int).")]
    [InlineData("SELECT NTILE(w.id) OVER (ORDER BY w.f) AS z FROM dbo.w AS w", "NTILE(w.id) reads w.id, a column of its own query, which SQL Server refuses (error 4195), so the procedure cannot be created; give it one number for the whole query, such as a variable set before it.")]
    [InlineData("SELECT NTILE(0) OVER (ORDER BY w.f) AS z FROM dbo.w AS w", "NTILE(0) has a number of groups below 1, which SQL Server refuses (error 4116), so the procedure cannot be created; give it an `int` or a `bigint` from 1.")]
    [InlineData("SELECT NTILE(2.5) OVER (ORDER BY w.f) AS z FROM dbo.w AS w", "NTILE(2.5) is given numeric, which SQL Server refuses (error 4116), so the procedure cannot be created; give it an `int` or a `bigint` from 1.")]
    [InlineData("SELECT STRING_AGG(w.vm, 5) AS z FROM dbo.w AS w", "STRING_AGG's separator 5 is int, which SQL Server refuses (error 8116), so the procedure cannot be created; give it a string.")]
    [InlineData("SELECT STRING_AGG(w.vm, w.vm) AS z FROM dbo.w AS w", "STRING_AGG's separator w.vm is a column, which SQL Server refuses (error 8733), so the procedure cannot be created; give it a literal, or a variable that isn't of a `max` type.")]
    [InlineData("DECLARE @s varchar(max); SELECT STRING_AGG(w.vm, @s) AS z FROM dbo.w AS w", "STRING_AGG's separator @s is a variable of varchar(max), which SQL Server refuses (error 8734), so the procedure cannot be created; give it a literal, or a variable that isn't of a `max` type.")]
    [InlineData("DECLARE @s varchar(9); SELECT STRING_AGG(w.vm, UPPER(@s)) AS z FROM dbo.w AS w", "STRING_AGG's separator UPPER(@s) is worked out when the query runs, which SQL Server refuses (error 8733), so the procedure cannot be created; give it a literal, or a variable that isn't of a `max` type.")]
    [InlineData("SELECT SUBSTRING(w.b, 1, -1) AS z FROM dbo.w AS w", "SUBSTRING(w.b, 1, -1) has a negative length, which SQL Server refuses (error 536), so the procedure cannot be created; give it a length of 0 or more.")]
    [InlineData("SELECT JSON_VALUE('a', '$.a') AS z", "JSON_VALUE('…', '…') reads text that starts with a, which isn't JSON of an object or an array, which SQL Server refuses (error 13609), so the procedure cannot be created; give it text that starts with `{` or `[`.")]
    [InlineData("SELECT JSON_QUERY('  ') AS z", "JSON_QUERY('…') reads empty text, which isn't JSON of an object or an array, which SQL Server refuses (error 13609), so the procedure cannot be created; give it text that starts with `{` or `[`.")]
    [InlineData("SELECT JSON_VALUE(N'\u00A0{}', '$.a') AS z", "JSON_VALUE(N'…', '…') reads text that starts with U+00A0, which isn't JSON of an object or an array, which SQL Server refuses (error 13609), so the procedure cannot be created; give it text that starts with `{` or `[`.")]
    // A line break in the literal isn't printed, since it would break the warning's own line.
    [InlineData("SELECT JSON_QUERY('\nab') AS z", "JSON_QUERY of a literal reads text that starts with a, which isn't JSON of an object or an array, which SQL Server refuses (error 13609), so the procedure cannot be created; give it text that starts with `{` or `[`.")]
    // What CHOOSE gives isn't known here: a date has no type in common with an int (206), and an int does. SQL Server gives that before 5335.
    [InlineData("SELECT w.x, CHOOSE(1, w.id) FROM dbo.w AS w EXCEPT SELECT w.x, w.id FROM dbo.w AS w", "EXCEPT compares values of xml in column 1, which SQL Server refuses (error 5335, unless it finds another error first), so the procedure cannot be created; convert them to `nvarchar(max)`.")]
    [InlineData("PRINT (SELECT MAX(w.id) FROM dbo.w AS w); SELECT 5 AS z", "its PRINT has a subquery, which SQL Server refuses (error 1046), so the procedure cannot be created; set a variable to it, and print the variable.")]
    [InlineData("DELETE dbo.w OUTPUT (SELECT 1) AS z", "its OUTPUT has a subquery, which SQL Server refuses (error 10705), so the procedure cannot be created; give the rows to a table variable with OUTPUT … INTO, and read that beside the subquery.")]
    [InlineData("DECLARE @t TABLE (z int); DELETE dbo.w OUTPUT (SELECT 1) INTO @t; SELECT 5 AS z", "its OUTPUT has a subquery, which SQL Server refuses (error 10705), so the procedure cannot be created; give the rows to the table without it, and read that beside the subquery.")]
    // It is refused over a table that isn't there too.
    [InlineData("DECLARE @t TABLE (a int, a int); SELECT n.id FROM dbo.nowhere AS n", "the table variable @t names the column a twice, which SQL Server refuses (error 2705), so the procedure cannot be created; give one of the two another name.")]
    // What it keeps of an expression with constants in it.
    [InlineData("SELECT w.id + MAX(w.id) + ABS(w.x) AS z FROM dbo.w AS w", "its select list reads w.id beside an aggregate, without a GROUP BY, which SQL Server refuses (error 8120), so the procedure cannot be created; group by it, or put it in an aggregate such as MAX.")]
    [InlineData("SELECT (SELECT ABS(v.x) FROM dbo.w AS v WHERE v.id = w.id) AS z FROM dbo.w AS w GROUP BY w.vm", "its select list reads w.id, which is neither in the GROUP BY nor inside an aggregate, which SQL Server refuses (error 8120), so the procedure cannot be created; add it to the GROUP BY, or put it in an aggregate such as MAX.")]
    [InlineData("SELECT COUNT(*) AS c, IIF(w.id = 1, 1, 2) AS z FROM dbo.w AS w", "its select list reads w.id beside an aggregate, without a GROUP BY, which SQL Server refuses (error 8120), so the procedure cannot be created; group by it, or put it in an aggregate such as MAX.")]
    [InlineData("SELECT COUNT(*) AS c, CASE WHEN ISJSON(w.vm, VALUE) = 1 THEN 1 END AS z FROM dbo.w AS w", "its select list reads w.vm beside an aggregate, without a GROUP BY, which SQL Server refuses (error 8120), so the procedure cannot be created; group by it, or put it in an aggregate such as MAX.")]
    [InlineData("SELECT COUNT(*) AS c, w.id * 0 + NULL AS z FROM dbo.w AS w", "its select list reads w.id beside an aggregate, without a GROUP BY, which SQL Server refuses (error 8120), so the procedure cannot be created; group by it, or put it in an aggregate such as MAX.")]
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
    // Over a max value it fails only at a row that isn't NULL.
    [InlineData("SELECT LEFT(w.vm, -1) AS z FROM dbo.w AS w")]
    [InlineData("SELECT RIGHT(CAST(w.b AS nvarchar(max)), -1) AS z FROM dbo.w AS w")]
    [InlineData("SELECT SUBSTRING(CAST(w.b AS varbinary(max)), 1, -1) AS z FROM dbo.w AS w")]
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
    [InlineData("SELECT 5 AS z FROM dbo.w AS w GROUP BY ()")]
    [InlineData("SELECT TOP (2.) w.id FROM dbo.w AS w")]
    [InlineData("SELECT NTILE(2.) OVER (ORDER BY w.f) AS z FROM dbo.w AS w")]
    [InlineData("SELECT 1 FROM dbo.w AS w ORDER BY ' '")]
    [InlineData("SELECT DISTINCT 1 FROM dbo.w AS w ORDER BY N'  '")]
    [InlineData("SELECT w.id + 1 AS z FROM dbo.w AS w GROUP BY w.id")]
    [InlineData("SELECT DISTINCT w.id + 1 AS z FROM dbo.w AS w ORDER BY w.id + 1")]
    // The server works w.id away before it looks at the groups.
    [InlineData("SELECT COUNT(*) AS c, CASE WHEN 1 = 0 THEN w.id END AS z FROM dbo.w AS w")]
    [InlineData("SELECT COUNT(*) AS c, CASE WHEN w.id = NULL THEN 1 END AS z FROM dbo.w AS w")]
    [InlineData("SELECT COUNT(*) AS c, CASE w.id WHEN NULL THEN 1 END AS z FROM dbo.w AS w")]
    [InlineData("SELECT COUNT(*) AS c, COALESCE(1, w.id) AS z FROM dbo.w AS w")]
    [InlineData("SELECT COUNT(*) AS c, IIF(DATEDIFF(day, '2020-01-01', '2021-01-01') = 1, w.id, 2) AS z FROM dbo.w AS w")]
    [InlineData("SELECT COUNT(*) AS c, NULLIF(NULL + 1, w.id) AS z FROM dbo.w AS w")]
    [InlineData("SELECT COUNT(*) AS c, CASE WHEN 1 = 1 THEN 1 ELSE w.id END AS z FROM dbo.w AS w")]
    [InlineData("DECLARE @v int; SELECT COUNT(*) AS c, CASE WHEN 1 BETWEEN 2 AND @v THEN w.id END AS z FROM dbo.w AS w")]
    [InlineData("SELECT w.f FROM dbo.w AS w GROUP BY w.f HAVING 1 = 0 AND w.id = 1")]
    [InlineData("SELECT COUNT(*) AS c, CASE WHEN ISJSON(NULL, VALUE) = 1 THEN w.id END AS z FROM dbo.w AS w")]
    [InlineData("SELECT COUNT(*) AS c, CASE WHEN w.id = ISJSON(NULL, VALUE) THEN 1 END AS z FROM dbo.w AS w")]
    // It works a GROUPING out where every grouping set has the column.
    [InlineData("SELECT CASE WHEN GROUPING(w.f) = 1 THEN w.id END AS z FROM dbo.w AS w GROUP BY w.f")]
    [InlineData("SELECT COALESCE(GROUPING_ID(w.f), w.id) AS z FROM dbo.w AS w GROUP BY GROUPING SETS (w.f)")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w GROUP BY w.f HAVING GROUPING(w.f) = 1 AND w.id = 1")]
    [InlineData("SELECT COUNT(*) AS c, (SELECT MAX(i.id) FROM dbo.w AS i WHERE i.id = w.id AND 1 = 0) AS z FROM dbo.w AS w")]
    // These are refused for something that isn't looked for: a set operation that assigns to a variable (10734), a COLLATE of a number (447), a GROUPING of what isn't grouped (8161), and a window function in a HAVING or a WHERE (4108).
    [InlineData("SELECT w.id FROM dbo.w AS w GROUP BY 1 COLLATE Latin1_General_BIN2")]
    [InlineData("SELECT w.id, GROUPING(w.f) AS y FROM dbo.w AS w GROUP BY w.f + 0")]
    [InlineData("SELECT w.id, GROUPING(1) AS y FROM dbo.w AS w GROUP BY w.f")]
    [InlineData("SELECT w.id FROM dbo.w AS w GROUP BY w.f HAVING SUM(w.f) OVER () = 1")]
    [InlineData("SELECT w.id FROM dbo.w AS w WHERE SUM(w.f) OVER () = 1 GROUP BY w.f")]
    [InlineData("DECLARE @v int; SELECT @v = w.id FROM dbo.w AS w UNION ALL SELECT @v = w.id FROM dbo.w AS w ORDER BY ''; SELECT 5 AS z")]
    [InlineData("SELECT 5 AS z FROM dbo.w AS w GROUP BY 1 COLLATE Latin1_General_BIN2")]
    [InlineData("SELECT w.id FROM dbo.w AS w ORDER BY GROUPING(w.f)")]
    // An ISJSON without an argument (174).
    [InlineData("SELECT CASE WHEN ISJSON() = 1 THEN w.id END AS z FROM dbo.w AS w GROUP BY w.f")]
    [InlineData("SELECT COALESCE(ISJSON(), w.id) AS z, COUNT(*) AS n FROM dbo.w AS w")]
    [InlineData("SELECT w.f FROM dbo.w AS w GROUP BY w.f HAVING ISJSON() = 1")]
    [InlineData("SELECT w.id + 1 AS z FROM dbo.w AS w GROUP BY w.id + 1")]
    [InlineData("SELECT w.id AS a FROM dbo.w AS w GROUP BY w.id ORDER BY a")]
    [InlineData("SELECT (SELECT i.f + SUM(w.id) FROM dbo.w AS i) AS z FROM dbo.w AS w")]
    [InlineData("SELECT 5 AS z WHERE EXISTS (SELECT * FROM dbo.w AS w GROUP BY w.id)")]
    [InlineData("SELECT DISTINCT w.id FROM dbo.w AS w ORDER BY +w.id")]
    [InlineData("SELECT DISTINCT w.id FROM dbo.w AS w ORDER BY CASE w.id WHEN NULL THEN 1 ELSE w.id END")]
    [InlineData("SELECT DISTINCT w.id + 1 AS z FROM dbo.w AS w ORDER BY w.id")]
    [InlineData("SELECT q.id FROM (SELECT w.id FROM dbo.w AS w UNION SELECT 1 ORDER BY id + 1 OFFSET 0 ROWS) AS q")]
    [InlineData("SELECT COALESCE(NULL, CAST(NULL AS int)) AS z")]
    [InlineData("SELECT (SELECT N'a' AS a INTERSECT SELECT 1 AS a, 2 AS b FOR JSON PATH) AS z")]
    [InlineData("SELECT NULLIF(1, NULL) AS z")]
    [InlineData("DECLARE @v bigint; SELECT NTILE(@v) OVER (ORDER BY w.f) AS z FROM dbo.w AS w")]
    [InlineData("DECLARE @s varchar(9); SELECT STRING_AGG(w.vm, @s) AS z FROM dbo.w AS w")]
    [InlineData("SELECT LEFT(w.vm, 0) AS z FROM dbo.w AS w")]
    [InlineData("SELECT JSON_VALUE(N'\t\r\n {}', '$.a') AS z")]
    // An em space is a space once it is in the database's code page.
    [InlineData("SELECT JSON_VALUE('\u2003{}', '$.a') AS z")]
    [InlineData("SELECT JSON_VALUE('{\"a\":1', '$.a') AS z")]
    [InlineData("SELECT JSON_VALUE('a', '$.$(key)') AS z, JSON_VALUE('$(doc)', '$.a') AS y")]
    [InlineData("DECLARE @p nvarchar(9); SELECT JSON_VALUE('a', @p) AS z")]
    [InlineData("SELECT JSON_MODIFY('a', '$.a', 1) AS z")]
    // Each of these fails when it runs, and is created.
    [InlineData("SELECT CAST('a' AS int) AS z")]
    [InlineData("SELECT ABS('a') AS z")]
    [InlineData("SELECT CAST('' AS uniqueidentifier) AS z")]
    [InlineData("SELECT LOG('') AS z")]
    // How many columns the star has isn't known, nor what they are named.
    [InlineData("SELECT * FROM dbo.nowhere AS n ORDER BY 9")]
    [InlineData("SELECT * FROM dbo.nowhere AS n ORDER BY 'a'")]
    [InlineData("SELECT * FROM dbo.nowhere AS n UNION SELECT 1, 2")]
    // A call that may be of an aggregate the project doesn't have takes its columns as one would.
    [InlineData("SELECT dbo.total(w.id) AS z FROM dbo.w AS w GROUP BY w.f")]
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

    /// <summary>A call the server refuses for itself is refused for that, which goes unsaid, and not for a <c>GROUP BY</c> item without a column.</summary>
    [Theory]
    [InlineData("NEWSEQUENTIALID()", false)]
    [InlineData("UPPER(UNISTR('a'))", false)]
    [InlineData("UNISTR(N'a')", true)]
    [InlineData("UNISTR(NULL)", true)]
    public void A_grouped_call_that_is_refused_for_itself_is_not_said_to_have_no_column(string item, bool warned)
    {
        var refusals = Refusals(InKind("procedure", "", $"SELECT 5 AS z FROM dbo.w AS w GROUP BY {item}", "Latin1_General_100_CI_AS", 170, Typed).Outcome);

        Assert.Equal(warned, refusals.Any(d => d.Message.Contains("(error 164)", StringComparison.Ordinal)));
        Assert.Equal(warned ? 1 : 0, refusals.Count);
    }
}
