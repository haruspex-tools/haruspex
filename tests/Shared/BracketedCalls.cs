namespace Haruspex.TestSupport;

/// <summary>
/// Bodies that call a function by a name in brackets or quotes, and the error SQL Server gives as it parses each (observed at 110 and 170, and at 100 but for <c>TRY_CONVERT</c>, which
/// isn't a keyword there). One list for the test of what haruspex says and for the one that asks a server.
/// </summary>
public static class BracketedCalls
{
    private const string Merge = "MERGE dbo.t AS t USING dbo.t AS s ON t.a = s.a ";

    /// <summary>Each body, and its error; null where the server creates the procedure.</summary>
    public static IReadOnlyList<(string Body, int? Error)> All { get; } =
    [
        ("SELECT [LEN]('a') AS a", 102),
        ("SELECT \"LEN\"('a') AS a", 102),
        ("SELECT [no_such](1) AS a", 102),
        ("SELECT [GETDATE]() AS a", 102),
        ("SELECT [LEFT]('a', 1) AS a", 102),
        ("SELECT [LEN]('a') AS a FROM dbo.gone", 102),
        ("SELECT [LEN]('a') AS a FROM dbo.t CROSS JOIN (SELECT 1) AS d", 102),
        ("DECLARE @x dbo.gone; SELECT [LEN]('a') AS a", 102),
        ("SELECT d.a FROM (SELECT 1 AS a, 2 AS a) AS d; SELECT [LEN]('a') AS a", 102),
        ("SELECT -'a' AS a; SELECT [LEN]('a') AS b", 403),
        ("SELECT [LEN]('a') AS a; SELECT -'a' AS b", 102),
        ("SELECT [LEN](-'a') AS a", 102),
        ("SELECT [LEN]('a') AS a WHERE [ABS](NULL) = 1", 102),
        ("SELECT 1 + [LEN]('a') AS a", 102),
        ("SELECT CASE [LEN]('a') WHEN 1 THEN 1 END AS a", 102),
        ("SELECT CASE WHEN 1 = 1 THEN [LEN]('a') END AS a", 102),
        ("IF 1 = 0 SELECT [LEN]('a') AS a", 102),
        ("DECLARE @x int = [LEN]('a'); SELECT 1 AS a", 102),
        ("SELECT a FROM dbo.t ORDER BY [LEN]('a')", 102),
        ("SELECT [ABS](-NULL) AS a", 102),
        ("SELECT [ABS](1, NULL) AS a", 102),
        ("SELECT [ABS]((1) + (NULL)) AS a", 102),
        ("SELECT 1 AS a WHERE 1 = [LEN]('a')", 102),
        ("SELECT 1 AS a WHERE 1 = 1 + [LEN]('a')", 102),
        ("SELECT 1 AS a WHERE 1 IN ([LEN]('a'))", 102),
        ("SELECT 1 AS a WHERE 1 BETWEEN 1 AND [LEN]('a')", 102),
        ("SELECT 1 AS a WHERE ABS([LEN]('a')) + 1 = 1", 102),
        ("SELECT 1 AS a WHERE ([LEN]('a')) = 1", 102),
        ("SELECT 1 AS a WHERE ([LEN]('a') = 1)", 102),
        ("SELECT 1 AS a WHERE (1 + [LEN]('a') = 1)", 102),
        ("SELECT 1 AS a WHERE NOT ([LEN]('a') = 1)", 102),
        ("SELECT IIF([LEN]('a') = 1, 1, 2) AS a", 102),
        ("DECLARE @r TABLE (a int CHECK (([LEN]('a') = 1))); SELECT 1 AS a", 102),
        ("SELECT 1 AS a WHERE [LEN]('a') = 1", 4145),
        ("SELECT 1 AS a WHERE 1 + [LEN]('a') = 1", 4145),
        ("SELECT 1 AS a WHERE -[LEN]('a') = 1", 4145),
        ("SELECT 1 AS a WHERE (1) + [LEN]('a') = 1", 4145),
        ("SELECT 1 AS a WHERE [ISNULL](NULL, 1) = 1", 4145),
        ("SELECT 1 AS a WHERE [LEN]('a') = [ABS](NULL)", 4145),
        ("SELECT 1 AS a WHERE [LEN]('a') IN (1)", 4145),
        ("SELECT 1 AS a WHERE [LEN]('a') IS NOT NULL", 4145),
        ("SELECT 1 AS a WHERE [LEN]('a') BETWEEN 1 AND 2", 4145),
        ("SELECT 1 AS a WHERE [LEN]('a') LIKE 'a'", 4145),
        ("SELECT 1 AS a WHERE [LEN]('a') > ALL (SELECT 1)", 4145),
        ("SELECT 1 AS a WHERE (NOT [LEN]('a') = 1)", 4145),
        ("SELECT 1 AS a WHERE (1 = 1 AND [LEN]('a') = 1)", 4145),
        ("SELECT IIF(1 = 1 AND [LEN]('a') = 1, 1, 2) AS a", 4145),
        ("SELECT CASE WHEN [LEN]('a') = 1 THEN 1 END AS a", 4145),
        ("IF [LEN]('a') = 1 SELECT 1 AS a", 4145),
        ("DECLARE @r TABLE (a int CHECK ([LEN]('a') = 1)); SELECT 1 AS a", 4145),
        ("DECLARE @r TABLE (a int, CHECK (1 + [LEN]('a') = 1)); SELECT 1 AS a", 4145),
        ("SELECT [ISNULL](NULL, 1) AS a", 156),
        ("SELECT [ABS](((NULL))) AS a", 156),
        ("SELECT [ABS](/* none */ NULL) AS a", 156),
        ("SELECT [ABS](CASE WHEN 1 = 1 THEN 1 END) AS a", 156),
        ("SELECT [ABS](LEFT('a', 1)) AS a", 156),
        ("SELECT [ABS](USER) AS a", 156),
        ("SELECT [SUM](DISTINCT a) AS a FROM dbo.t", 156),
        ("SELECT 1 AS a WHERE 1 = [ISNULL](NULL, 1)", 156),
        ("SELECT a FROM dbo.t WHERE a BETWEEN 1 AND [ABS](NULL)", 156),
        ("SELECT a FROM dbo.t WHERE 'a' LIKE 'a' ESCAPE [CHAR](NULL)", 156),
        ("DECLARE @x int = [ABS](NULL); SELECT 1 AS a", 156),
        ("SELECT t.a FROM dbo.t AS t JOIN dbo.t AS u JOIN dbo.t AS v ON v.a = u.a ON u.a = [ABS](NULL)", 156),

        // No statement may end before the parenthesis there, so it is what the server stops at.
        ("SELECT a FROM dbo.t WHERE a IN (1, [ABS](NULL))", 102),
        ("SELECT a FROM dbo.t WHERE (a = 1) AND ([ABS](NULL) = 1)", 102),
        ("SELECT IIF(a = 1, [ABS](NULL), 2) AS a FROM dbo.t", 102),
        ("INSERT dbo.t (a) VALUES ([ABS](NULL))", 102),
        ("SELECT TOP ([ABS](NULL)) a FROM dbo.t", 102),
        ("SELECT s.value FROM STRING_SPLIT([LOWER](NULL), ',') AS s", 102),
        ("SELECT SUM(a) OVER (ORDER BY [ABS](NULL)) AS a FROM dbo.t", 102),
        ("SELECT CASE a WHEN [ABS](NULL) THEN 1 END AS a FROM dbo.t", 102),
        ("SELECT a FROM dbo.t WHERE a BETWEEN [ABS](NULL) AND 2", 102),
        ("SELECT a FROM dbo.t ORDER BY a OFFSET [ABS](NULL) ROWS", 102),
        ("SELECT a FROM dbo.t ORDER BY a OFFSET 1 ROWS FETCH NEXT [ABS](NULL) ROWS ONLY", 102),
        ("SELECT q.a FROM (SELECT a FROM dbo.t WHERE a = [ABS]((SELECT 1))) AS q", 102),
        ("SELECT t.a FROM dbo.t AS t JOIN dbo.t AS u JOIN dbo.t AS v ON v.a = [ABS](NULL) ON u.a = t.a", 102),
        ("DECLARE @r TABLE (a int, b AS [ABS](NULL)); SELECT 1 AS a", 102),
        ("SELECT a FROM dbo.t WHERE a = [ABS]((SELECT 1) + 1)", 102),
        ("SELECT a FROM dbo.t WHERE a = [ABS]((SELECT 1), 2)", 102),
        ("SELECT 1 AS a WHERE [LEN]('a') IS DISTINCT FROM 1", 4145),
        ("SELECT 1 AS a WHERE [ABS](NULL) IS NOT DISTINCT FROM 1", 4145),
        ("SELECT 1 AS a WHERE ([LEN]('a') IS DISTINCT FROM 1)", 102),
        ("SELECT a FROM dbo.t WHERE [ABS]((SELECT 1)) = 1", 4145),

        // The end of a MERGE is one without its semicolon.
        (Merge + "WHEN MATCHED THEN UPDATE SET a = [LEN]('a');", 10713),
        (Merge + "WHEN MATCHED THEN UPDATE SET a = 1 + [ABS](NULL);", 10713),
        (Merge + "WHEN MATCHED THEN UPDATE SET a = [ABS]((SELECT 1));", 10713),
        (Merge + "WHEN MATCHED THEN UPDATE SET a = [LEN]('a') WHEN NOT MATCHED THEN INSERT (a) VALUES (1);", 10713),
        (Merge + "WHEN MATCHED THEN DELETE OUTPUT [LEN]('a') AS a;", 10713),
        (Merge + "WHEN MATCHED THEN UPDATE SET a = ([LEN]('a'));", 102),
        (Merge + "WHEN MATCHED THEN UPDATE SET a = CASE WHEN 1 = 1 THEN [ABS](NULL) END;", 102),
        (Merge + "WHEN MATCHED THEN UPDATE SET a = CASE WHEN [ABS](NULL) = 1 THEN 1 END;", 4145),
        (Merge + "WHEN MATCHED AND t.a = [ABS](NULL) THEN DELETE;", 102),
        (Merge + "WHEN NOT MATCHED THEN INSERT (a) VALUES ([ABS](NULL));", 102),
        ("MERGE dbo.t AS t USING dbo.t AS s ON t.a = [ABS](NULL) WHEN MATCHED THEN DELETE;", 102),
        ("PRINT [LEN]('a')", 128),
        ("PRINT 1 + ABS([LEN]('a'))", 128),
        ("PRINT [ISNULL](NULL, 1)", 128),
        ("PRINT CASE WHEN [LEN]('a') = 1 THEN 1 END", 128),
        ("DECLARE @r TABLE (a int DEFAULT ([LEN]('a'))); SELECT 1 AS a", 128),
        ("SELECT dbo.[f]('a') AS a", null),
        ("SELECT LEN('a') AS a", null),
    ];

    /// <summary>
    /// Bodies with a subquery for such a call's one argument, where a statement may end before it: the server takes the name for a column's and the subquery for another statement, so whether it
    /// refuses the module depends on that column and on what follows. haruspex says nothing of any, and what the procedure gives is unknown.
    /// </summary>
    public static IReadOnlyList<(string Body, int? Error)> Unsure { get; } =
    [
        ("SELECT a FROM dbo.t WHERE a = [a]((SELECT 1))", null),
        ("SELECT a FROM dbo.t WHERE a = [a](((SELECT 1))); SELECT 1 AS b", null),
        ("SELECT a FROM dbo.t ORDER BY [a]((SELECT 1))", null),
        ("SELECT a FROM dbo.t WHERE 1 IS DISTINCT FROM [a]((SELECT 1))", null),
        ("SELECT a FROM dbo.t WHERE a = [a]((SELECT 1 UNION SELECT 2))", null),
        ("UPDATE dbo.t SET a = [a]((SELECT 1))", null),
        ("SELECT a FROM dbo.t WHERE a = [b]((SELECT 1))", 207),
        ("SELECT [ABS]((SELECT 1)) AS a", 156),
        ("SELECT a FROM dbo.t WHERE a = [a]((SELECT 1)) AND a = 1", 156),
    ];

    /// <summary>Queries of a view or an inline function, which hold no other statement, and the error of each, at every level.</summary>
    public static IReadOnlyList<(string Query, int Error)> Queries { get; } =
    [
        ("SELECT [LEN]('a') AS a", 102),
        ("SELECT [ABS](NULL) AS a", 102),
        ("SELECT [ABS](TRY_CONVERT(int, 1)) AS a", 102),
        ("SELECT a FROM dbo.t WHERE a = [ABS](NULL)", 102),
        ("SELECT [ABS](NULL) AS a UNION SELECT 1", 102),
        ("WITH c AS (SELECT a FROM dbo.t) SELECT [ABS](NULL) AS a FROM c", 102),
        ("SELECT TOP (1) a FROM dbo.t ORDER BY [ABS](NULL)", 102),
        ("SELECT a FROM dbo.t WHERE a = [a]((SELECT 1))", 102),
        ("SELECT [ABS]((SELECT 1)) AS a", 102),
        ("SELECT a FROM dbo.t WHERE [LEN]('a') = 1", 4145),
        ("SELECT a FROM dbo.t WHERE [a]((SELECT 1)) = 1", 4145),
    ];

    /// <summary>The view and the inline functions, named <c>dbo.p</c>, of a query.</summary>
    /// <param name="query">The query.</param>
    public static IReadOnlyList<string> Holding(string query) =>
        [$"CREATE VIEW dbo.p AS {query}", $"CREATE FUNCTION dbo.p() RETURNS TABLE AS RETURN {query}", $"CREATE FUNCTION dbo.p() RETURNS TABLE AS RETURN ({query})"];

    /// <summary>Functions whose returned table has such a call, which stands before the body's, and the error of each.</summary>
    public static IReadOnlyList<(string Function, int Error)> Returned { get; } =
    [
        ("CREATE FUNCTION dbo.p() RETURNS @r TABLE (a int CHECK ([LEN]('a') = 1)) AS BEGIN INSERT @r SELECT [LEN]('a'); RETURN END", 4145),
        ("CREATE FUNCTION dbo.p() RETURNS @r TABLE (a int CHECK ([LEN]('a') = 1)) AS BEGIN RETURN END", 4145),
        ("CREATE FUNCTION dbo.p() RETURNS @r TABLE (a int DEFAULT ([LEN]('a'))) AS BEGIN INSERT @r SELECT -'a'; RETURN END", 128),
        ("CREATE FUNCTION dbo.p() RETURNS @r TABLE (a int, b AS [LEN]('a')) AS BEGIN INSERT @r (a) SELECT -'a'; RETURN END", 102),
        ("CREATE FUNCTION dbo.p() RETURNS @r TABLE (a int, b AS [ABS](NULL)) AS BEGIN RETURN END", 102),
    ];
}
