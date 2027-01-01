using System.Globalization;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What SQL Server refuses a procedure for because of what a whole clause says, such as a <c>TOP</c> of a string or an <c>ORDER BY</c> of a constant, and which of
/// a query's errors it gives first, are what haruspex warns of (docs/decisions/0234). Each list has what is refused beside the nearest that is taken.
/// </summary>
public class RefusedClauseObservationTests(SqlServerFixture server)
{
    private const string Schema = "CREATE TABLE dbo.g (id int NOT NULL PRIMARY KEY, a int NULL, n nvarchar(20) NULL, d date NULL, x xml NULL); CREATE TABLE dbo.h (k int NULL, v int NULL); CREATE SEQUENCE dbo.s AS int;";

    private const string Jar = "CREATE TABLE dbo.jar (id int NOT NULL PRIMARY KEY, label varchar(5) NULL, kind varchar(5) NOT NULL, sort AS ISNULL(label, 'none'), sort2 AS ISNULL(label, 'none'), same AS (kind));\nGO\nCREATE VIEW dbo.jars AS SELECT j.label, j.kind, ISNULL(j.label, 'none') AS sort FROM dbo.jar AS j;";
    private const string Jars = "dbo.jar AS j";
    private const string Label = "ISNULL(j.label, 'none')";

    /// <summary>Columns that are another item of their query under their own name.</summary>
    private static readonly (string Column, string Item, string From)[] OtherNames =
    [
        ("j.sort", Label, Jars),
        ("j.same", "j.kind", Jars),
        ("a.k", Label, $"{Jars} CROSS APPLY (SELECT {Label} AS k) AS a"),
        ("a.k", Label, $"{Jars} CROSS APPLY (VALUES ({Label})) AS a(k)"),
        ("a.k", Label, $"{Jars} CROSS APPLY (SELECT TOP (1) {Label} AS k FROM dbo.jar AS i) AS a"),
        ("a.k", "j.kind", $"{Jars} CROSS APPLY (SELECT j.kind AS k) AS a"),
        ("a.k", "j.kind", $"{Jars} CROSS APPLY (VALUES (j.kind)) AS a(k)"),
        ("a.o", "j.kind", $"{Jars} CROSS APPLY (SELECT b.*, {Label} AS k FROM (SELECT j.id AS i, j.kind AS o) AS b) AS a"),
    ];

    /// <summary>Columns that are none, though what gives them is written the same.</summary>
    private static readonly (string Column, string Item, string From)[] NoOtherNames =
    [
        (Label, "j.sort", Jars), ("j.sort", "j.label", Jars), ("j.sort2", "j.sort", Jars), ("j.kind", "j.same", Jars), ("j.kind", "a.k", $"{Jars} CROSS APPLY (SELECT j.kind AS k) AS a"),
        ("a.k", "j.label", $"{Jars} CROSS APPLY (SELECT {Label} AS k) AS a"), ("a.k", "j.label", $"{Jars} CROSS APPLY (VALUES ({Label})) AS a(k)"),
        ("j.sort", Label, "dbo.jars AS j"), ("j.sort", Label, "(SELECT i.label, ISNULL(i.label, 'none') AS sort FROM dbo.jar AS i) AS j"),
    ];

    /// <summary>Every place a number of rows is given; {0} is the number. The writes have no column in it: that is 207.</summary>
    private static readonly string[] Counted =
    [
        "SELECT TOP ({0}) g.id FROM dbo.g AS g ORDER BY g.id", "SELECT TOP ({0}) WITH TIES g.id FROM dbo.g AS g ORDER BY g.id", "SELECT g.id FROM dbo.g AS g ORDER BY g.id OFFSET {0} ROWS", "SELECT g.id FROM dbo.g AS g ORDER BY g.id OFFSET 0 ROWS FETCH NEXT {0} ROWS ONLY",
        "SELECT g.id FROM dbo.g AS g UNION SELECT h.k FROM dbo.h AS h ORDER BY id OFFSET {0} ROWS", "SELECT 5 AS z WHERE EXISTS (SELECT TOP ({0}) g.id FROM dbo.g AS g)", "SELECT q.id FROM (SELECT TOP ({0}) g.id FROM dbo.g AS g) AS q",
        "INSERT TOP ({0}) dbo.h (k) SELECT g.id FROM dbo.g AS g", "UPDATE TOP ({0}) dbo.h SET k = 1", "DELETE TOP ({0}) dbo.h", "MERGE TOP ({0}) dbo.h AS t USING dbo.g AS g ON t.k = g.id WHEN MATCHED THEN DELETE;",
    ];

    /// <summary>Numbers of rows; the last are taken.</summary>
    private static readonly string[] Counts =
    [
        "'5'", "2.5", "5.0", "1e0", "$5", "0x05", "NULL", "GETDATE()", "N'a'", "CAST('5' AS varchar(10))", "CAST(5 AS bit)", "2.0", "CAST(5 AS decimal(5,1))", "CAST(5 AS float)", "@s", "@d", "@m", "@b", "(SELECT 2.5)",
        "5", "CAST(2.5 AS int)", "5000000000", "2.", "5000000000.", "(SELECT 2.)", "(SELECT (2.))", "(SELECT +2.)", "(SELECT 5000000000)", "CEILING(2.5)", "@i", "@big", "@i + 1", "(SELECT 2)", "(SELECT MAX(h.k) FROM dbo.h AS h)", "CAST(5 AS tinyint)", "CAST(5 AS smallint)", "ABS(@i)", "ISNULL(@i, 5)",
    ];

    private const string Variables = "DECLARE @s varchar(10), @d decimal(5,0), @m money, @b bit, @i int, @big bigint; ";

    private static readonly string[] CountedOtherwise =
    [
        // A PERCENT is converted to a float.
        "SELECT TOP (GETDATE()) PERCENT g.id FROM dbo.g AS g", "SELECT TOP (CAST('2020-01-01' AS date)) PERCENT g.id FROM dbo.g AS g", "SELECT TOP (CAST(NULL AS xml)) PERCENT g.id FROM dbo.g AS g",
        "SELECT TOP ('5') PERCENT g.id FROM dbo.g AS g", "SELECT TOP (2.5) PERCENT g.id FROM dbo.g AS g", "SELECT TOP (CAST(5 AS bit)) PERCENT g.id FROM dbo.g AS g",

        // A column of its own query, and one of the query around it.
        "SELECT TOP (g.id) g.id FROM dbo.g AS g", "SELECT TOP (g.a + 1) g.id FROM dbo.g AS g", "SELECT TOP (g.a) PERCENT g.id FROM dbo.g AS g", "SELECT g.id FROM dbo.g AS g ORDER BY g.id OFFSET g.a ROWS", "SELECT g.id FROM dbo.g AS g ORDER BY g.id OFFSET 0 ROWS FETCH NEXT g.a ROWS ONLY",
        "SELECT TOP (SELECT MAX(h.k) FROM dbo.h AS h WHERE h.v = g.id) g.id FROM dbo.g AS g", "SELECT (SELECT TOP (h.v) h.k FROM dbo.h AS h) AS z FROM dbo.g AS g",
        "SELECT TOP (SELECT MAX(g.id) FROM dbo.g AS g) g.id FROM dbo.g AS g", "SELECT (SELECT TOP (g.a) h.k FROM dbo.h AS h) AS z FROM dbo.g AS g", "SELECT (SELECT TOP (a) i.a FROM dbo.g AS i) AS z FROM dbo.g AS g",
        "SELECT q.k FROM dbo.g AS g CROSS APPLY (SELECT TOP (g.a) h.k FROM dbo.h AS h) AS q", "SELECT q.k FROM dbo.g AS g CROSS APPLY (SELECT h.k FROM dbo.h AS h ORDER BY h.k OFFSET g.a ROWS) AS q",
    ];

    /// <summary>What is sorted by, for a query of one column named <c>id</c> that stands alone or in a set operation.</summary>
    private static readonly string[] SortedBy =
    [
        "'a'", "N'a'", "'id '' '", "1.5", "$1", "0x01", "NULL", "(NULL)", "-NULL", "+1.5", "-1.5", "2147483648", "('a')", "'a' COLLATE Latin1_General_100_BIN2", "2", "0", "-1", "(0)", "+2", "-2147483648", "@i", "(@i)", "+@i",
        "1", "(1)", "+1", "id", "'id'", "'ID'", "'id '", "N'id'", "id DESC",
    ];

    private static readonly string[] SortedAlone =
    [
        "SELECT g.id, g.n FROM dbo.g AS g ORDER BY 3", "SELECT * FROM dbo.g AS g ORDER BY 6", "SELECT *, 1 AS b FROM dbo.g AS g ORDER BY 7", "SELECT @i = g.id FROM dbo.g AS g ORDER BY 2", "SELECT g.id AS b FROM dbo.g AS g ORDER BY 'a'", "SELECT g.n AS b FROM dbo.g AS g ORDER BY 1, 'c'",
        "SELECT g.id, g.n FROM dbo.g AS g ORDER BY 2", "SELECT * FROM dbo.g AS g ORDER BY 5", "SELECT *, 1 AS b FROM dbo.g AS g ORDER BY 6", "SELECT @i = g.id FROM dbo.g AS g ORDER BY 1", "SELECT g.id AS a FROM dbo.g AS g ORDER BY 'a'", "SELECT * FROM dbo.g AS g ORDER BY 'n'",
        "SELECT g.id FROM dbo.g AS g ORDER BY (SELECT 1)", "SELECT g.id FROM dbo.g AS g ORDER BY GETDATE()", "SELECT g.id FROM dbo.g AS g ORDER BY UPPER('a')", "SELECT g.id FROM dbo.g AS g ORDER BY -@i", "SELECT g.id FROM dbo.g AS g ORDER BY @i + 1", "SELECT g.id FROM dbo.g AS g ORDER BY CASE @i WHEN 1 THEN g.id END",
        "SELECT q.id FROM (SELECT TOP (1) g.id FROM dbo.g AS g ORDER BY 'a') AS q", "SELECT q.id FROM (SELECT TOP (1) g.id FROM dbo.g AS g ORDER BY 2) AS q", "DECLARE c CURSOR FOR SELECT g.id FROM dbo.g AS g ORDER BY 'a'", "SELECT g.id FROM dbo.g AS g ORDER BY 'a' FOR JSON PATH",

        // A column without a name is one of an empty name, and spaces alone are one too.
        "SELECT g.id FROM dbo.g AS g ORDER BY ' '", "SELECT g.id FROM dbo.g AS g ORDER BY ''", "SELECT 1 FROM dbo.g AS g ORDER BY 'a'", "SELECT 1 FROM dbo.g AS g ORDER BY ' '", "SELECT 1 FROM dbo.g AS g ORDER BY ''", "SELECT DISTINCT 1 FROM dbo.g AS g ORDER BY N''", "SELECT DISTINCT 1 FROM dbo.g AS g ORDER BY N'  '", "SELECT 1 FROM dbo.g AS g UNION ALL SELECT 2 ORDER BY ' '",
    ];

    /// <summary>What a window sorts by; {0} is each of <see cref="SortedInside"/>.</summary>
    private static readonly string[] Windows =
    [
        "SELECT ROW_NUMBER() OVER (ORDER BY {0}) AS z FROM dbo.g AS g", "SELECT SUM(g.a) OVER (PARTITION BY g.n ORDER BY {0}) AS z FROM dbo.g AS g", "SELECT SUM(g.a) OVER (ORDER BY g.id, {0}) AS z FROM dbo.g AS g", "SELECT NEXT VALUE FOR dbo.s OVER (ORDER BY {0}) AS z FROM dbo.g AS g",
        "SELECT STRING_AGG(g.n, ',') WITHIN GROUP (ORDER BY {0}) AS z FROM dbo.g AS g", "SELECT SUM(g.a) OVER w AS z FROM dbo.g AS g WINDOW w AS (ORDER BY {0})",
    ];

    private static readonly string[] SortedInside = ["1", "2", "(1)", "0", "-1", "1.5", "'a'", "NULL", "(SELECT 1)", "(SELECT NULL)", "@i", "GETDATE()", "g.id"];

    private static readonly string[] Made =
    [
        "SELECT g.id, 1 INTO #t FROM dbo.g AS g", "SELECT g.id + 1 INTO dbo.made FROM dbo.g AS g", "SELECT g.id AS a, MAX(g.a) INTO #t FROM dbo.g AS g GROUP BY g.id", "SELECT 1 INTO #t UNION SELECT 2 AS a",
        "SELECT g.id, 1 AS b INTO #t FROM dbo.g AS g", "SELECT 1 AS a INTO #t UNION SELECT 2", "SELECT * INTO #t FROM dbo.g AS g", "SELECT q.b INTO #t FROM (SELECT 1) AS q (b)",
        "DECLARE @t TABLE (a int, a int)", "DECLARE @t TABLE (a int, b int, [a ] int)", "DECLARE @t TABLE (a int, a AS 1)", "DECLARE @t TABLE (a int, a int); SELECT m.b FROM dbo.missing AS m",
        "DECLARE @t TABLE (a int, b int)", "CREATE TABLE #t (a int, a int)", "SELECT g.id, 1 INTO #t FROM dbo.missing AS g",
    ];

    /// <summary>What a query is grouped by, and what it reads beside the groups.</summary>
    private static readonly string[] Grouped =
    [
        // An item without a column of its own query, and one with a subquery or an aggregate.
        "SELECT 5 AS z FROM dbo.g AS g GROUP BY 1", "SELECT 5 AS z FROM dbo.g AS g GROUP BY 'a'", "SELECT 5 AS z FROM dbo.g AS g GROUP BY NULL", "SELECT 5 AS z FROM dbo.g AS g GROUP BY @i", "SELECT 5 AS z FROM dbo.g AS g GROUP BY GETDATE()", "SELECT 5 AS z FROM dbo.g AS g GROUP BY g.id, @i + 1",
        "SELECT 5 AS z FROM dbo.g AS g GROUP BY ROLLUP (g.id, 1)", "SELECT 5 AS z FROM dbo.g AS g GROUP BY CUBE (g.id, @i)", "SELECT 5 AS z FROM dbo.g AS g GROUP BY GROUPING SETS ((g.id), (1))", "SELECT 5 AS z FROM dbo.g AS g WHERE EXISTS (SELECT 1 AS o FROM dbo.h AS h GROUP BY g.a)",
        "SELECT 5 AS z FROM dbo.g AS g GROUP BY (SELECT 1)", "SELECT 5 AS z FROM dbo.g AS g GROUP BY g.id, (SELECT MAX(h.k) FROM dbo.h AS h WHERE h.v = g.a)", "SELECT 5 AS z FROM dbo.g AS g GROUP BY SUM(g.a)", "SELECT 5 AS z FROM dbo.g AS g GROUP BY COUNT(*)",
        "SELECT 5 AS z FROM dbo.g AS g GROUP BY g.id * 0", "SELECT 5 AS z FROM dbo.g AS g GROUP BY ()", "SELECT 5 AS z FROM dbo.g AS g GROUP BY (g.id)", "SELECT 5 AS z FROM dbo.g AS g GROUP BY GROUPING SETS ((g.id), ())", "SELECT 5 AS z FROM (VALUES (1), (2)) AS q (c) GROUP BY q.c", "SELECT 5 AS z FROM dbo.g AS g WHERE EXISTS (SELECT 1 AS o FROM dbo.h AS h GROUP BY h.k + g.a)",

        // A column that is in no group.
        "SELECT g.id FROM dbo.g AS g GROUP BY g.a", "SELECT g.a, g.id + 1 AS z FROM dbo.g AS g GROUP BY g.a", "SELECT g.a, COUNT(*) AS z FROM dbo.g AS g", "SELECT COUNT(*) AS z, g.a FROM dbo.g AS g", "SELECT * FROM dbo.g AS g GROUP BY g.id", "SELECT g.a FROM dbo.g AS g HAVING COUNT(*) > 1", "SELECT 5 AS z FROM dbo.g AS g GROUP BY g.a HAVING g.id = 1",
        "SELECT g.a FROM dbo.g AS g GROUP BY g.a ORDER BY g.id", "SELECT g.a FROM dbo.g AS g ORDER BY COUNT(*)", "SELECT g.a, (SELECT MAX(h.k) FROM dbo.h AS h WHERE h.v = g.id) AS z FROM dbo.g AS g GROUP BY g.a", "SELECT ISNULL(g.a, 0) AS z, COUNT(*) AS y FROM dbo.g AS g", "SELECT CASE WHEN g.a = 1 THEN 1 END AS z, MAX(g.id) AS y FROM dbo.g AS g",
        "SELECT q.c, COUNT(*) AS z FROM (SELECT 1 AS c) AS q", "SELECT @i = g.a FROM dbo.g AS g GROUP BY g.id", "INSERT dbo.h (k) SELECT g.a FROM dbo.g AS g GROUP BY g.id", "SELECT 5 AS z WHERE EXISTS (SELECT g.a FROM dbo.g AS g GROUP BY g.id)", "SELECT h.k FROM dbo.g AS g JOIN dbo.h AS h ON h.k = g.id GROUP BY g.id",
        "SELECT g.a, COUNT(*) + SUM(g.x) AS z FROM dbo.g AS g", "SELECT g.a, SUM(g.x) AS z FROM dbo.g AS g",
        "SELECT g.a, COUNT(*) AS z FROM dbo.g AS g GROUP BY g.a", "SELECT g.a + 1 AS z FROM dbo.g AS g GROUP BY g.a", "SELECT g.a + 1 AS z FROM dbo.g AS g GROUP BY g.a + 1", "SELECT 5 AS z, COUNT(*) AS y, @i AS v FROM dbo.g AS g", "SELECT g.a AS z FROM dbo.g AS g GROUP BY g.a ORDER BY z", "SELECT g.a FROM dbo.g AS g GROUP BY g.a ORDER BY MAX(g.id)",
        "SELECT 5 AS z WHERE EXISTS (SELECT * FROM dbo.g AS g GROUP BY g.id)", "SELECT (SELECT COUNT(*) FROM dbo.h AS h WHERE h.k = g.id) AS z, g.a FROM dbo.g AS g", "SELECT (SELECT h.k + SUM(g.a) FROM dbo.h AS h) AS z FROM dbo.g AS g", "SELECT g.a, (SELECT MAX(h.k) FROM dbo.h AS h WHERE h.v = g.a) AS z FROM dbo.g AS g GROUP BY g.a", "SELECT MAX(g.a + g.id) AS z FROM dbo.g AS g",
        "SELECT GROUPING(g.a) AS z FROM dbo.g AS g GROUP BY ROLLUP (g.a)", "SELECT g.a, SUM(g.id) OVER () AS z FROM dbo.g AS g",

        // What a window function reads, beside what it and its window are refused for themselves.
        "SELECT COUNT(*) AS y, NTILE(0) OVER (ORDER BY g.id) AS z FROM dbo.g AS g", "SELECT NTILE(0) OVER (ORDER BY g.id) AS z, COUNT(*) AS y FROM dbo.g AS g", "SELECT NTILE(0) OVER (ORDER BY g.id) AS z FROM dbo.g AS g GROUP BY g.a", "SELECT NTILE(0) OVER (ORDER BY g.a) AS z FROM dbo.g AS g GROUP BY g.a",
        "SELECT SUM(g.x) OVER (ORDER BY g.a) AS z FROM dbo.g AS g GROUP BY g.a", "SELECT SUM(ABS(g.d)) OVER (ORDER BY g.id) AS z FROM dbo.g AS g GROUP BY g.a", "SELECT SUM(1) OVER (ORDER BY ABS(g.d)) AS z FROM dbo.g AS g GROUP BY g.a", "SELECT SUM(COUNT(*)) OVER (ORDER BY 1, g.id) AS z FROM dbo.g AS g", "SELECT SUM(COUNT(*)) OVER (ORDER BY g.x) AS z FROM dbo.g AS g",
        "SELECT NTILE(g.id) OVER (ORDER BY g.a) AS z FROM dbo.g AS g GROUP BY g.a", "SELECT g.id + NTILE(0) OVER (ORDER BY g.a) AS z FROM dbo.g AS g GROUP BY g.a", "SELECT g.a FROM dbo.g AS g GROUP BY g.a ORDER BY SUM(g.x) OVER (ORDER BY g.id)", "SELECT SUM(COUNT(*)) OVER (ORDER BY g.a) AS z FROM dbo.g AS g GROUP BY g.a",

        // Aggregates that are refused first for themselves say nothing here, but for what the rest of the query is.
        "SELECT g.a, COUNT(*) AS z FROM dbo.missing AS g",
    ];

    /// <summary>What the server works away before it looks at which columns are read, <c>g.a</c> with it, each beside the nearest that keeps the column. Each stands in a query grouped by <c>g.n</c>.</summary>
    private static readonly string[] Away =
    [
        "CASE WHEN 1 = 0 THEN g.a END", "CASE WHEN 1 = 1 THEN 1 ELSE g.a END", "CASE WHEN @i = 1 AND 1 = 0 THEN g.a END", "CASE WHEN @i = 1 OR 1 = 1 THEN 1 ELSE g.a END", "CASE WHEN NOT 1 = 1 THEN g.a END", "CASE WHEN g.n = NULL THEN g.a END", "CASE WHEN LEN('a') = 2 THEN g.a END",
        "CASE WHEN DATEDIFF(day, '2020-01-01', '2021-01-01') = 1 THEN g.a END", "CASE WHEN GETDATE() = NULL THEN g.a END", "CASE WHEN CAST(NULL AS int) = @i THEN g.a END", "CASE WHEN NULLIF(1, 1) = @i THEN g.a END", "CASE WHEN 1 IN (2, 3) THEN g.a END", "CASE WHEN 1 BETWEEN 2 AND @i THEN g.a END",
        "CASE WHEN g.a = NULL THEN 1 END", "CASE WHEN g.a IS NULL OR 1 = 1 THEN 1 END", "CASE WHEN g.a IN (NULL) THEN 1 END", "CASE WHEN g.a BETWEEN NULL AND NULL THEN 1 END", "CASE WHEN @i = 1 THEN 1 WHEN 1 = 0 THEN g.a END", "CASE 1 WHEN 2 THEN g.a ELSE 5 END", "CASE g.a WHEN NULL THEN 1 END", "CASE g.n WHEN NULL THEN g.a ELSE 1 END",
        "IIF(1 = 1, 1, g.a)", "COALESCE(1, g.a)", "COALESCE(@i, 1, g.a)", "NULLIF(NULL + 1, g.a)", "ABS(CASE WHEN 1 = 0 THEN g.a END)", "1 + CASE WHEN 1 = 0 THEN g.a END", "CAST(CASE WHEN 1 = 0 THEN g.a END AS bigint)", "ROW_NUMBER() OVER (PARTITION BY CASE WHEN 1 = 0 THEN g.a END ORDER BY g.n)",
        "(SELECT MAX(h.k) FROM dbo.h AS h WHERE h.v = g.a AND 1 = 0)", "(SELECT MAX(h.k) FROM dbo.h AS h WHERE h.v = 1 AND g.a = NULL)", "(SELECT COUNT(*) FROM dbo.h AS h JOIN dbo.h AS i ON 1 = 0 AND i.v = g.a)", "(SELECT COUNT(*) FROM dbo.h AS h GROUP BY h.k HAVING 1 = 0 AND MAX(h.v) = g.a)",
        "CASE WHEN GROUPING(g.n) = 1 THEN g.a END", "CASE WHEN GROUPING_ID(g.n) + 0 = 0 THEN 1 ELSE g.a END", "COALESCE(GROUPING(g.n), g.a)", "NULLIF(GROUPING(g.n), g.a)", "CASE GROUPING(g.n) WHEN 1 THEN g.a END", "(SELECT MAX(h.k) FROM dbo.h AS h WHERE GROUPING(g.n) = 1 AND h.v = g.a)",
        "CASE WHEN ISJSON(NULL, VALUE) = 1 THEN g.a END", "CASE ISJSON(NULL, VALUE) WHEN 1 THEN g.a ELSE 1 END", "NULLIF(ISJSON(NULL, VALUE), g.a)", "CASE WHEN g.a = ISJSON(NULL, OBJECT) THEN 1 END", "CASE WHEN g.a BETWEEN ISJSON(NULL, ARRAY) AND NULL THEN 1 END",
        "CASE WHEN ISJSON(NULL) = 1 THEN g.a END", "CASE WHEN ISJSON(g.n, VALUE) = 1 THEN g.a END",
        "GROUPING(g.n) + g.a", "CASE WHEN COUNT(*) = 1 THEN g.a END", "COALESCE(MAX(g.id), g.a)", "NULLIF(COUNT(*), g.a)",
        "CASE WHEN @i = 1 THEN g.a END", "CASE WHEN @i = 1 THEN 1 ELSE g.a END", "CASE WHEN @i = 1 AND g.n = N'a' THEN g.a END", "CASE WHEN @i = 1 OR @i IS NULL THEN 1 ELSE g.a END", "CASE WHEN NOT @i = 1 THEN g.a END", "CASE WHEN g.n <> g.n THEN g.a END", "CASE WHEN LEN(g.n) = 2 THEN g.a END",
        "CASE WHEN DATEDIFF(day, '2020-01-01', @i) = 1 THEN g.a END", "CASE WHEN GETDATE() = @i THEN g.a END", "CASE WHEN CAST(1 AS int) = @i THEN g.a END", "CASE WHEN NULLIF(@i, 1) = @i THEN g.a END", "CASE WHEN @i IN (2, 3) THEN g.a END", "CASE WHEN 1 IN (SELECT 2) THEN g.a END", "CASE WHEN @i BETWEEN 2 AND 1 THEN g.a END",
        "CASE WHEN g.a = 1 THEN 1 END", "CASE WHEN g.a IS NULL THEN 1 END", "CASE WHEN g.id IS NULL THEN 1 END", "CASE WHEN g.a IN (1, 2) THEN 1 END", "CASE WHEN g.a BETWEEN 1 AND 2 THEN 1 END", "CASE WHEN g.a IS DISTINCT FROM 1 THEN 1 END", "CASE WHEN g.a = 1 THEN 1 WHEN 1 = 1 THEN 1 END", "CASE @i WHEN 2 THEN g.a ELSE 5 END", "CASE g.a WHEN 1 THEN 1 END", "CASE 1 WHEN g.a THEN 1 END",
        "CASE WHEN EXISTS (SELECT 1 WHERE 1 = 0) THEN g.a END", "CASE WHEN g.n LIKE '%' THEN g.a END", "IIF(@i = 1, 1, g.a)", "COALESCE(g.a, 1)", "COALESCE(@i, g.a)", "COALESCE((SELECT NULL), g.a)", "NULLIF(1, g.a)", "ISNULL(1, g.a)", "CHOOSE(1, 1, g.a)", "g.a * 0", "g.a + NULL", "ABS(NULL * g.a)", "CASE WHEN @i + NULL = 1 THEN g.a END",
        "(SELECT MAX(h.k) FROM dbo.h AS h WHERE h.v = g.a)", "(SELECT MAX(h.k) FROM dbo.h AS h WHERE h.v = 1 AND g.a = 1)", "(SELECT COUNT(*) FROM dbo.h AS h JOIN dbo.h AS i ON i.v = g.a)", "(SELECT g.a WHERE 1 = 0)", "(SELECT TOP (0) g.a FROM dbo.h AS h)",
    ];

    /// <summary>What a DISTINCT of columns, and what a set operation, may not be sorted by; {0} is each in turn.</summary>
    private static readonly string[] Worked =
    [
        "g.a", "g.id + 0", "g.id * 1", "-g.id", "~g.id", "ABS(g.id)", "UPPER(g.n)", "ISNULL(g.id, 0)", "ISNULL(NULL, g.id)", "CONCAT(g.n, '')", "LEFT(g.n, 5)", "GETDATE()", "NEWID()", "RAND()", "@i + 1", "-@i", "(SELECT 1)", "(SELECT MAX(h.k) FROM dbo.h AS h)", "g.id + NULL",
        "CASE WHEN g.id = 1 THEN 1 ELSE 2 END", "CASE g.id WHEN 1 THEN 1 END", "CASE WHEN @i = 1 THEN g.id END", "CASE WHEN g.n LIKE 'a%' THEN 1 END", "SUM(g.id) OVER ()",
        "g.id", "g.n", "(g.id)", "+g.id", "id", "1", "CASE g.id WHEN NULL THEN 1 ELSE g.id END", "CASE WHEN g.id = NULL THEN 1 ELSE g.id END", "CASE WHEN 1 = 1 THEN g.id END", "COALESCE(NULL, g.id)", "NULLIF(g.id, NULL)",
    ];

    private static readonly string[] Distinct =
    [
        "SELECT DISTINCT g.id + 1 AS z FROM dbo.g AS g ORDER BY g.a", "SELECT DISTINCT g.id, h.v FROM dbo.g AS g JOIN dbo.h AS h ON h.k = g.id ORDER BY h.k", "SELECT DISTINCT * FROM (SELECT g.id FROM dbo.g AS g) AS q CROSS JOIN (SELECT 1 AS one) AS o ORDER BY q.id + 1", "SELECT DISTINCT @i = g.id FROM dbo.g AS g ORDER BY g.a",
        "SELECT q.id FROM (SELECT DISTINCT TOP (1) g.id FROM dbo.g AS g ORDER BY g.a) AS q", "SELECT DISTINCT g.x FROM dbo.g AS g ORDER BY g.a", "SELECT DISTINCT g.a, COUNT(*) AS z FROM dbo.g AS g GROUP BY g.a, g.id ORDER BY g.id", "SELECT DISTINCT TOP (2.5) g.id FROM dbo.g AS g ORDER BY g.a", "SELECT DISTINCT g.id, 1 INTO #t FROM dbo.g AS g ORDER BY g.a",
        "SELECT (SELECT DISTINCT TOP (1) h.k FROM dbo.h AS h ORDER BY g.a) AS z FROM dbo.g AS g", "SELECT (SELECT DISTINCT TOP (1) h.k FROM dbo.h AS h ORDER BY g.a + 1) AS z FROM dbo.g AS g",
        "SELECT DISTINCT g.id + 1 AS z FROM dbo.g AS g ORDER BY z", "SELECT DISTINCT g.id AS a FROM dbo.g AS g ORDER BY a", "SELECT DISTINCT g.id AS b FROM dbo.g AS g ORDER BY g.id", "SELECT DISTINCT * FROM dbo.h AS h ORDER BY h.v", "SELECT DISTINCT g.id + 1 AS z FROM dbo.g AS g ORDER BY g.id + 1", "SELECT DISTINCT g.id FROM dbo.g AS g ORDER BY 1", "SELECT DISTINCT @i = g.id FROM dbo.g AS g ORDER BY g.id",
    ];

    /// <summary>Set operations: how wide their queries are, and what comes before it.</summary>
    private static readonly string[] Combined =
    [
        "SELECT g.id FROM dbo.g AS g UNION SELECT h.k, h.v FROM dbo.h AS h", "SELECT * FROM dbo.g AS g EXCEPT SELECT h.k FROM dbo.h AS h", "SELECT 1 AS a UNION ALL SELECT 2 UNION ALL SELECT 3, 4", "SELECT q.a FROM (SELECT 1 AS a UNION SELECT 2, 3) AS q", "SELECT 5 AS z WHERE EXISTS (SELECT 1 AS a INTERSECT SELECT 2, 3)", "INSERT dbo.h (k) SELECT 1 UNION SELECT 2, 3",
        "WITH c AS (SELECT 1 AS a UNION ALL SELECT c.a, 1 FROM c) SELECT c.a FROM c", "SELECT 1 AS a INTERSECT SELECT 1, 2 FOR JSON PATH", "SELECT g.x FROM dbo.g AS g UNION SELECT g.x, 1 FROM dbo.g AS g", "SELECT g.id FROM dbo.g AS g UNION SELECT g.d, 1 FROM dbo.g AS g", "SELECT ABS(g.d) AS z FROM dbo.g AS g UNION SELECT 1, 2", "SELECT 1 AS a UNION SELECT 2, 3 ORDER BY 'none'",

        // A FOR clause makes the last query one column, but where it is the statement's.
        "SELECT (SELECT 1 AS a, 2 AS b INTERSECT SELECT 1 AS a, 2 AS b FOR JSON PATH) AS z", "SELECT 5 AS z WHERE EXISTS (SELECT 1 AS a, 2 AS b INTERSECT SELECT 1 AS a, 2 AS b FOR JSON PATH)",
        "SELECT (SELECT N'a' AS a INTERSECT SELECT 1 AS a, 2 AS b FOR JSON PATH) AS z", "SELECT 5 AS z WHERE EXISTS (SELECT 1 AS a INTERSECT SELECT 1 AS a, 2 AS b FOR XML PATH)", "SELECT q.a FROM (SELECT N'a' AS a INTERSECT SELECT 1 AS a, 2 AS b FOR JSON PATH) AS q (a)",
        "SELECT 1 AS a, 2 AS b UNION SELECT 3, 4", "SELECT * FROM dbo.h AS h UNION SELECT 1, 2", "SELECT 1 AS a, 2 AS b INTERSECT SELECT 1 AS a, 2 AS b FOR JSON PATH", "SELECT * FROM dbo.missing AS m UNION SELECT 1, 2",
        "SELECT q.id FROM (SELECT g.id FROM dbo.g AS g UNION SELECT h.k FROM dbo.h AS h ORDER BY id + 1 OFFSET 0 ROWS) AS q", "DECLARE c CURSOR FOR SELECT g.id FROM dbo.g AS g UNION SELECT h.k FROM dbo.h AS h ORDER BY id + 1", "INSERT dbo.h (k) SELECT g.id FROM dbo.g AS g UNION SELECT h.k FROM dbo.h AS h ORDER BY id + 1", "SELECT 5 AS z WHERE EXISTS (SELECT g.id FROM dbo.g AS g UNION SELECT h.k FROM dbo.h AS h ORDER BY id + 1 OFFSET 0 ROWS)",
    ];

    /// <summary>Queries of columns that can't be compared, and those they are combined with, so that each pair shows which of 205, 206 and 5335 is first.</summary>
    private static readonly string[] Inner = ["SELECT g.x FROM dbo.g AS g UNION SELECT g.x FROM dbo.g AS g", "SELECT g.x FROM dbo.g AS g EXCEPT SELECT g.x FROM dbo.g AS g", "SELECT g.x FROM dbo.g AS g INTERSECT SELECT g.x FROM dbo.g AS g", "SELECT g.x FROM dbo.g AS g UNION ALL SELECT g.x FROM dbo.g AS g", "SELECT g.x FROM dbo.g AS g EXCEPT SELECT g.a FROM dbo.g AS g"];

    private static readonly string[] Outer = ["SELECT ABS(g.d) FROM dbo.g AS g", "SELECT g.x, 1 FROM dbo.g AS g", "SELECT g.a FROM dbo.g AS g", "SELECT g.x FROM dbo.g AS g"];

    private static readonly string[] Operators = ["UNION", "UNION ALL", "EXCEPT"];

    /// <summary>What a call or a CASE is written with.</summary>
    private static readonly string[] Called =
    [
        "COALESCE(NULL, NULL)", "COALESCE(NULL, (NULL), -NULL)", "CASE WHEN g.a = 1 THEN NULL END", "CASE WHEN g.a = 1 THEN NULL ELSE NULL END", "CASE g.a WHEN 1 THEN NULL END", "IIF(g.a = 1, NULL, NULL)", "NULLIF(NULL, 1)", "NULLIF((NULL), g.a)", "COALESCE(CASE WHEN g.a = 1 THEN NULL END, 1)",
        "COALESCE(NULL, 1)", "COALESCE(NULL, CAST(NULL AS int))", "CASE WHEN g.a = 1 THEN NULL ELSE 1 END", "IIF(g.a = 1, NULL, 1)", "NULLIF(1, NULL)", "NULLIF(CAST(NULL AS int), 1)", "COALESCE(NULL, (SELECT NULL))", "ISNULL(NULL, NULL)", "CONCAT(NULL, NULL)",
        "NTILE('4') OVER (ORDER BY g.id)", "NTILE(2.5) OVER (ORDER BY g.id)", "NTILE(0) OVER (ORDER BY g.id)", "NTILE(-1) OVER (ORDER BY g.id)", "NTILE(NULL) OVER (ORDER BY g.id)", "NTILE(g.a) OVER (ORDER BY g.id)", "NTILE(g.a + 1) OVER (ORDER BY g.id)", "NTILE(ABS(g.d)) OVER (ORDER BY g.id)", "NTILE(CAST(1 AS bit)) OVER (ORDER BY g.id)", "NTILE(2e0) OVER (ORDER BY g.id)",
        "NTILE(CAST(2 AS float)) OVER (ORDER BY g.id)", "NTILE($2) OVER (ORDER BY g.id)", "NTILE(@s) OVER (ORDER BY g.id)", "NTILE(@d) OVER (ORDER BY g.id)", "NTILE(0) OVER (ORDER BY 1)", "NTILE(2) OVER (ORDER BY 1)", "NTILE(@i) OVER (ORDER BY g.id)", "NTILE(@big) OVER (ORDER BY g.id)", "NTILE((SELECT 2)) OVER (ORDER BY g.id)", "NTILE(2) OVER (ORDER BY g.id)", "NTILE(CEILING(2.5)) OVER (ORDER BY g.id)",
        "LEFT(g.n, -1)", "LEFT(g.n, (-1))", "RIGHT(g.n, -1)", "SUBSTRING(g.n, 1, -1)", "LEFT(NULL, -1)", "LEFT(g.x, -1)", "SUBSTRING(g.x, 1, -1)", "SUBSTRING(g.a, 1, -1)",
        "LEFT(g.n, 0)", "LEFT(g.n, @i)", "LEFT(g.n, -@i)", "LEFT(g.n, -1.5)", "SUBSTRING(g.n, -1, 1)", "REPLICATE(g.n, -1)", "STUFF(g.n, 1, 0, 'a')", "SPACE(-1)", "LEFT(g.n, -5000000000)",
        "LEFT(CAST(g.n AS nvarchar(max)), -1)", "RIGHT(CAST(g.n AS varchar(max)), -1)", "SUBSTRING(CAST(g.n AS nvarchar(max)), 1, -1)", "SUBSTRING(CAST(g.n AS varbinary(max)), 1, -1)", "SUBSTRING(CAST(g.n AS ntext), 1, -1)", "SUBSTRING(CAST(g.n AS varbinary(9)), 1, -1)",
    ];

    /// <summary>JSON written in the call, which the server reads when it creates the module; {0} is each start of it in turn, in a varchar and an nvarchar literal.</summary>
    private static readonly string[] Json =
    [
        "JSON_VALUE('{0}', '$.a')", "JSON_VALUE(N'{0}', '$.a')", "JSON_QUERY('{0}')", "JSON_QUERY(N'{0}')",
    ];

    /// <summary>What comes before the brace: JSON's own white space is taken, and a byte order mark and any other isn't.</summary>
    private static readonly string[] Starts = ["", " ", "\t", "\n", "\r", "\r\n", " \t\n", ((char)0xFEFF).ToString(), "\u00A0", "\v", "\f", "\u0085", "\u2028", "\u200B", "\u2003", "a", "é"];

    private static readonly string[] Rests = ["{\"a\":1}", "[1]", "a", ""];

    private static readonly string[] JsonCalls =
    [
        "JSON_VALUE('1', '$')", "JSON_VALUE('true', '$')", "JSON_VALUE('null', '$')", "JSON_VALUE('\"a\"', '$')", "JSON_VALUE('-1', '$')", "JSON_VALUE(('a'), ('$.a'))", "JSON_VALUE('a', 'lax $.a')", "JSON_VALUE('a', 'strict $.a')", "JSON_VALUE('a', ' $.a')", "JSON_VALUE('a', N'$[0]')", "JSON_QUERY('a', '$.a')",
        "ABS(JSON_VALUE('a', '$.a'))", "JSON_VALUE(JSON_QUERY('a', '$.a'), '$.b')", "CASE WHEN 1 = 0 THEN JSON_VALUE('a', '$.a') END", "(SELECT JSON_VALUE('a', '$.a'))", "JSON_VALUE('a', 1)", "JSON_VALUE('a', NULL)",
        "JSON_VALUE('{}', '$.a')", "JSON_VALUE('[1]', '$[0]')", "JSON_VALUE('{\"a\":1', '$.a')", "JSON_VALUE('a', @p)", "JSON_VALUE('a', g.n)", "JSON_QUERY('a', @p)", "JSON_QUERY('a', NULL)", "JSON_VALUE(@p, '$.a')", "JSON_VALUE(g.n, '$.a')", "JSON_VALUE(NULL, '$.a')", "JSON_VALUE(g.n, 'a')", "JSON_MODIFY('a', '$.a', 1)", "ISJSON('a')",
    ];

    /// <summary>What STRING_AGG's separator may be.</summary>
    private static readonly string[] Separators =
    [
        "5", "g.a", "GETDATE()", "@i", "0x2C", "g.n", "h.k", "@max", "(@max)", "@s + ','", "',' + g.n", "UPPER(@s)", "ISNULL(@s, ',')", "CHAR(@i)", "LEFT(@s, 1)",
        "','", "N','", "NULL", "@s", "(@s)", "CHAR(10)", "',' + ' '", "CAST(',' AS varchar(5))", "''",
    ];

    /// <summary>A fault in each place of one query, in the server's order: each pair of them is one module.</summary>
    private static readonly (string Name, Func<Query, Query> Put)[] Faults =
    [
        ("WHERE 206", q => q with { Where = " WHERE g.d = 1" }), ("select list 8116", q => q with { List = q.List + ", ABS(g.x) AS y" }), ("window 5308", q => q with { List = q.List + ", ROW_NUMBER() OVER (ORDER BY 1) AS w" }), ("window 305", q => q with { List = q.List + ", ROW_NUMBER() OVER (ORDER BY g.x) AS wx" }),
        ("select list 8120", q => q with { List = q.List + ", COUNT(*) AS c" }), ("select list 4127", q => q with { List = q.List + ", COALESCE(NULL, NULL) AS n" }), ("select list 13609", q => q with { List = q.List + ", JSON_VALUE('a', '$.a') AS j" }), ("select list 536", q => q with { List = q.List + ", LEFT(g.n, -1) AS l" }),
        ("window 4116", q => q with { List = q.List + ", NTILE(0) OVER (ORDER BY g.id) AS t" }), ("GROUP BY 164", q => q with { Group = q.Group.Length > 0 ? q.Group + ", 1" : " GROUP BY g.id, 1" }), ("GROUP BY 144", q => q with { Group = q.Group.Length > 0 ? q.Group + ", (SELECT 1)" : " GROUP BY g.id, (SELECT 1)" }),
        ("DISTINCT 145", q => q with { Distinct = "DISTINCT ", Order = q.Order + ", g.a" }), ("DISTINCT 421", q => q with { Distinct = "DISTINCT ", List = q.List + ", g.x" }), ("ORDER BY 8127", q => q with { Group = q.Group.Length > 0 ? q.Group : " GROUP BY g.id", Order = q.Order + ", g.n" }),
        ("ORDER BY 408", q => q with { Order = q.Order + ", 'none'" }), ("ORDER BY 108", q => q with { Order = q.Order + ", 99" }), ("ORDER BY 1008", q => q with { Order = q.Order + ", @i" }), ("ORDER BY 305", q => q with { Order = q.Order + ", g.x" }), ("TOP 1060", q => q with { Top = "TOP (2.5) " }), ("TOP 4115", q => q with { Top = "TOP (g.a) " }),
        ("OFFSET 10743", q => q with { Offset = " OFFSET 2.5 ROWS" + q.Fetch }), ("FETCH 1060", q => q with { Offset = (q.Offset.Length > 0 ? " OFFSET 2.5 ROWS" : " OFFSET 0 ROWS") + " FETCH NEXT 2.5 ROWS ONLY", Fetch = " FETCH NEXT 2.5 ROWS ONLY" }), ("INTO 1038", q => q with { Into = " INTO #t", List = q.List + ", 1" }),
    ];

    private sealed record Query(string Top = "", string List = "g.id", string Into = "", string Where = "", string Group = "", string Distinct = "", string Order = "g.id", string Offset = "", string Fetch = "")
    {
        public string Text => $"DECLARE @i int; SELECT {Distinct}{Top}{List}{Into} FROM dbo.g AS g{Where}{Group} ORDER BY {Order}{Offset}";
    }

    [Theory]
    [InlineData(100)]
    [InlineData(110)]
    [InlineData(120)]
    [InlineData(130)]
    [InlineData(140)]
    [InlineData(150)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_number_of_rows_is_refused_as_haruspex_says(int level)
    {
        // An OFFSET is on every level, WITH TIES needs its ORDER BY, and a MERGE its semicolon.
        var statements = Counted.SelectMany(p => Counts.Select(c => Variables + string.Format(CultureInfo.InvariantCulture, p, c))).Concat(CountedOtherwise);
        await RefusedModules.Compared(server, Schema, [.. statements], level, 100);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(110)]
    [InlineData(120)]
    [InlineData(130)]
    [InlineData(140)]
    [InlineData(150)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task What_is_sorted_by_and_what_is_made_is_refused_as_haruspex_says(int level)
    {
        string[] sorted = ["DECLARE @i int; SELECT g.id FROM dbo.g AS g ORDER BY {0}", "DECLARE @i int; SELECT g.id FROM dbo.g AS g UNION ALL SELECT h.k FROM dbo.h AS h ORDER BY {0}", "DECLARE @i int; SELECT 5 AS z WHERE EXISTS (SELECT TOP (1) g.id FROM dbo.g AS g ORDER BY {0})"];

        // What the level itself refuses is another check's: a WINDOW clause (102), and a WITHIN GROUP (102, 10762).
        var windows = Windows.Where(w => (level >= 160 || !w.Contains(" WINDOW ", StringComparison.Ordinal)) && (level >= 110 || !w.Contains("WITHIN GROUP", StringComparison.Ordinal)));
        List<string> statements =
        [
            .. sorted.SelectMany(p => SortedBy.Select(s => string.Format(CultureInfo.InvariantCulture, p, s))), .. SortedAlone.Select(s => "DECLARE @i int; " + s),
            .. windows.SelectMany(p => SortedInside.Select(s => "DECLARE @i int; " + string.Format(CultureInfo.InvariantCulture, p, s))), .. Made,
        ];
        // A subquery in an aggregate's own ORDER BY (130) isn't looked for.
        await RefusedModules.Compared(server, Schema, statements, level, 40, "130");
    }

    [Theory]
    [InlineData(100)]
    [InlineData(110)]
    [InlineData(120)]
    [InlineData(130)]
    [InlineData(140)]
    [InlineData(150)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task What_a_query_reads_together_is_refused_as_haruspex_says(int level)
    {
        string[] sorted = ["DECLARE @i int; SELECT DISTINCT g.id, g.n FROM dbo.g AS g ORDER BY {0}", "DECLARE @i int; SELECT 5 AS z WHERE EXISTS (SELECT DISTINCT TOP (1) g.id, g.n FROM dbo.g AS g ORDER BY {0})"];
        List<string> statements =
        [
            .. Grouped.Concat(Distinct).Concat(Combined).Select(s => "DECLARE @i int; " + s), .. sorted.SelectMany(p => Worked.Select(w => string.Format(CultureInfo.InvariantCulture, p, w))),
            .. Worked.Where(w => w is not ("g.a" or "id")).Select(w => $"DECLARE @i int; SELECT id, n FROM dbo.g UNION SELECT id, n FROM dbo.g ORDER BY {w.Replace("g.", "", StringComparison.Ordinal)}"),
            .. from inner in Inner from how in Operators from outer in Outer select $"{inner} {how} {outer}",
            .. from inner in Inner from how in Operators from outer in Outer select $"{outer} {how} ({inner})",
            .. from inner in Inner from outer in Outer select $"{outer} INTERSECT ({inner})",
        ];

        // A set operation is sorted by a name of its first query, and any other is no column there (207).
        await RefusedModules.Compared(server, Schema, statements, level, 60, "207");
    }

    [Theory]
    [InlineData(100)]
    [InlineData(110)]
    [InlineData(120)]
    [InlineData(130)]
    [InlineData(140)]
    [InlineData(150)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_column_that_may_be_another_item_under_its_own_name_is_not_said_to_be_refused(int level)
    {
        await RefusedModules.Compared(server, Jar, [.. OtherNames.SelectMany(n => Readings(n.Column, n.Item, n.From))], level, OtherNames.Length * 5);
        await RefusedModules.Compared(server, Jar, [.. NoOtherNames.SelectMany(n => Readings(n.Column, n.Item, n.From))], level, 0);

        // Beside an expression nothing is said of such a column, whatever the expression is.
        var unsaid = await RefusedModules.Compared(server, Jar, [.. Readings("j.sort", "ISNULL(j.label, 'other')", Jars), .. Readings("j.sort", "UPPER(j.kind)", Jars), .. Readings("q.other", "q.id + 1", "(SELECT 1 AS id, 2 AS other) AS q")], level, 0, "8120", "8121", "8127", "145");
        Assert.DoesNotContain(null, unsaid);

        static IEnumerable<string> Readings(string column, string item, string from) =>
        [
            $"SELECT {column} AS z FROM {from} GROUP BY {item}", $"SELECT {column} AS z FROM {from} GROUP BY ROLLUP ({item})", $"SELECT 5 AS z FROM {from} GROUP BY {item} HAVING {column} > ''",
            $"SELECT 5 AS z FROM {from} GROUP BY {item} ORDER BY {column}", $"SELECT DISTINCT {item} AS z FROM {from} ORDER BY {column}",
        ];
    }

    [Theory]
    [InlineData(100)]
    [InlineData(110)]
    [InlineData(120)]
    [InlineData(130)]
    [InlineData(140)]
    [InlineData(150)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task What_the_server_works_away_is_not_said_to_be_read(int level)
    {
        string[] places =
        [
            "SELECT {0} AS z FROM dbo.g AS g GROUP BY g.n", "SELECT 5 AS z FROM dbo.g AS g GROUP BY g.n HAVING {0} IS NULL AND @i = 1", "SELECT @i = 1 FROM dbo.g AS g GROUP BY g.n ORDER BY g.n, @i + {0}",
        ];
        var statements = places.SelectMany((p, i) => Away.Where(a => i == 0 || !a.Contains(" OVER ", StringComparison.Ordinal)).Select(a => "DECLARE @i int; " + string.Format(CultureInfo.InvariantCulture, p, a)));

        await RefusedModules.Compared(server, Schema, [.. statements], level, 90);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(110)]
    [InlineData(120)]
    [InlineData(130)]
    [InlineData(140)]
    [InlineData(150)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task What_a_call_is_written_with_is_refused_as_haruspex_says(int level)
    {
        const string Declared = "DECLARE @s varchar(10), @d decimal(5,0), @i int, @big bigint, @max nvarchar(max); ";

        await RefusedModules.Compared(
            server,
            Schema,
            [.. Called.Select(c => $"{Declared}SELECT {c} AS z FROM dbo.g AS g"), .. Separators.Select(s => $"{Declared}SELECT (SELECT STRING_AGG(g.n, {s}) FROM dbo.g AS g) AS z FROM dbo.h AS h")],
            level,
            30);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(110)]
    [InlineData(120)]
    [InlineData(130)]
    [InlineData(140)]
    [InlineData(150)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task Text_that_is_not_json_is_refused_as_haruspex_says(int level)
    {
        List<string> statements =
        [
            .. from call in Json from start in Starts where start.All(char.IsAscii) || call.Contains("N'", StringComparison.Ordinal) from rest in Rests select $"SELECT {string.Format(CultureInfo.InvariantCulture, call, start + rest)} AS z FROM dbo.g AS g",
            .. JsonCalls.Select(c => $"DECLARE @p nvarchar(9); SELECT {c} AS z FROM dbo.g AS g"),
            "SELECT g.id FROM dbo.g AS g WHERE JSON_VALUE('a', '$.a') = 'x'", "SELECT g.id FROM dbo.g AS g ORDER BY JSON_VALUE('a', '$.a')", "SELECT COUNT(*) AS z FROM dbo.g AS g GROUP BY JSON_VALUE('a', '$.a')", "DECLARE @p nvarchar(9) = JSON_VALUE('a', '$.a'); SELECT 1 AS z", "IF 1 = 0 SELECT JSON_VALUE('a', '$.a') AS z",
            "SELECT JSON_VALUE('a', '$.a') AS z FROM dbo.missing AS g", "SELECT JSON_VALUE('a', '$.a') AS z, SUM(g.d) AS y FROM dbo.g AS g", "SELECT SUM(g.d) AS y, JSON_VALUE('a', '$.a') AS z FROM dbo.g AS g",
        ];

        // A path that isn't one is refused for itself (13607). A varchar literal that starts outside ASCII is changed to the database's code page first, and haruspex says nothing of it.
        await RefusedModules.Compared(server, Schema, statements, level, 40, "13607");
    }

    [Theory]
    [InlineData(100)]
    [InlineData(170)]
    public async Task Of_two_clauses_that_are_refused_the_one_the_server_refuses_first_is_named(int level)
    {
        // A TOP and an OFFSET may not stand in one query (10741), and a query has one TOP.
        var pairs = from first in Faults
                    from second in Faults
                    where first.Name != second.Name && !(Rows(first.Name) && Rows(second.Name) && (first.Name.StartsWith("TOP", StringComparison.Ordinal) || second.Name.StartsWith("TOP", StringComparison.Ordinal)))
                    select second.Put(first.Put(new Query())).Text;
        await RefusedModules.Compared(server, Schema, [.. pairs.Distinct()], level, 0);

        static bool Rows(string name) => name.StartsWith("TOP", StringComparison.Ordinal) || name.StartsWith("OFFSET", StringComparison.Ordinal) || name.StartsWith("FETCH", StringComparison.Ordinal);
    }

    /// <summary>
    /// Without a <c>GROUP BY</c> the first aggregate has the error for a column before it in its own item (8120, 8127), after what the aggregate is refused for itself and before what stands after it. A
    /// column after it has its error at the item's end.
    /// </summary>
    [Theory]
    [InlineData(100)]
    [InlineData(170)]
    public async Task What_stands_before_the_first_aggregate_is_refused_at_it(int level)
    {
        string[] items =
        [
            "g.a + MAX(g.a) + ABS(@d)", "MAX(g.a) + g.a + ABS(@d)", "CONCAT(g.a, SUM(g.d), ABS(@d))", "CONCAT(g.a, MAX(ABS(g.d)), ABS(@d))", "CONCAT(ABS(@d), g.a, MAX(g.a))", "CASE WHEN g.a = 1 THEN MAX(g.a) ELSE ABS(@d) END", "CASE WHEN MAX(g.a) = 1 THEN g.a ELSE ABS(@d) END",
            "CONCAT(g.a, (SELECT MAX(g.a)), ABS(@d))", "CONCAT(g.a, (SELECT MAX(h.k) FROM dbo.h AS h), ABS(@d))", "CONCAT((SELECT COUNT(*) FROM dbo.h AS h WHERE h.k = g.a), MAX(g.a), ABS(@d))", "CONCAT(g.a, MAX(g.a) OVER (), MAX(g.a), ABS(@d))", "CONCAT(g.a, MAX(g.a) OVER (), ABS(@d))",
            "CONCAT(ROW_NUMBER() OVER (ORDER BY g.a), MAX(g.a), ABS(@d))", "CONCAT(g.a, COUNT(*), ABS(@d))", "g.a + MAX(g.a)",
            "CONCAT(g.a, MAX(g.a), @d + @d)", "CONCAT(@d + @d, g.a, MAX(g.a))", "CONCAT(MAX(g.a), g.a, @d + @d)", "CONCAT(g.a, MAX(g.a), CAST(@d AS int))", "CONCAT(CAST(@d AS int), g.a, MAX(g.a))", "CONCAT(MAX(g.a), g.a, CAST(@d AS int))",
        ];
        string[] places = ["SELECT {0} AS z FROM dbo.g AS g", "SELECT {0} AS z, ABS(@d) AS y FROM dbo.g AS g", "SELECT 5 AS z FROM dbo.g AS g ORDER BY {0}", "SELECT {0} AS z FROM dbo.g AS g GROUP BY g.id"];

        await RefusedModules.Compared(server, Schema, [.. places.SelectMany(p => items.Select(i => "DECLARE @d date; " + string.Format(CultureInfo.InvariantCulture, p, i)))], level, 0);
    }

    /// <summary>What a query sets its variables to is converted once its select list is gone through, so a column outside every aggregate is refused first (8120), and a conversion written before it once that column is taken out.</summary>
    [Theory]
    [InlineData(100)]
    [InlineData(170)]
    public async Task A_conversion_to_a_variable_beside_an_ungrouped_column_is_not_said_to_come_first(int level)
    {
        string[] lists = ["@i = g.d, @j = g.a, @n = MAX(g.a)", "@j = g.a, @i = g.d, @n = MAX(g.a)", "@i = MAX(g.d), @j = g.a", "@i = CAST('20200101' AS date), @j = g.a + MAX(g.a)"];
        List<string> statements =
        [
            .. lists.Select(l => $"DECLARE @i int, @j int, @n int; SELECT {l} FROM dbo.g AS g;"), "DECLARE @i int, @j int; SELECT @i = g.d, @j = g.a FROM dbo.g AS g GROUP BY g.d;",
            "DECLARE @i int, @n int; SELECT @i = CAST('20200101' AS date), @n = MAX(g.a) FROM dbo.g AS g;",
        ];
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        await scratch.ExecuteAsync(Schema, token);
        await using var session = await scratch.SessionAsync(token);
        var errors = new List<string?>();
        foreach (var statement in statements)
            errors.Add(await RefusedModules.FirstError(session, $"CREATE OR ALTER PROCEDURE dbo.many AS {statement}", token));
        Assert.Equal(["8120", "8120", "8120", "8120", "8120", "206"], errors);

        // The last has no such column. The server gives what is named of the others once their column is taken out.
        var said = statements.Select(s => Assert.Single(RefusedModules.Messages(Schema, [$"CREATE PROCEDURE dbo.p AS {s}"], level))).ToList();
        foreach (var message in said[..^1])
            Assert.Contains(message.Contains("(error 8120)", StringComparison.Ordinal) ? "(error 8120)" : "(error 206)", message, StringComparison.Ordinal);
        Assert.Equal("206", await RefusedModules.FirstError(session, "CREATE OR ALTER PROCEDURE dbo.many AS DECLARE @i int, @j int, @n int; SELECT @i = g.d, @n = 1 FROM dbo.g AS g;", token));
        Assert.Contains("(error 206)", said[^1], StringComparison.Ordinal);
    }

    /// <summary>Once a query is known to be grouped, a column that a subquery in it reads is refused at the end of its own item in the innermost query with it, before what that query looks at next.</summary>
    [Theory]
    [InlineData(100)]
    [InlineData(170)]
    public async Task A_column_in_a_subquery_of_a_grouped_query_is_refused_at_the_end_of_its_item_there(int level)
    {
        string[] subqueries =
        [
            "(SELECT g.a)", "(SELECT MAX(h.k) FROM dbo.h AS h WHERE h.k = g.a)", "(SELECT (SELECT g.a) + ABS(@d))", "(SELECT g.a + ABS(@d))", "(SELECT MAX(g.a))", "(SELECT q.a FROM (SELECT g.a AS a) AS q)", "(SELECT ROW_NUMBER() OVER (ORDER BY g.a) FROM dbo.h AS h)",
            "(SELECT CASE WHEN 1 = 0 THEN g.a END)", "(SELECT h.k FROM dbo.h AS h WHERE h.k = 1 UNION SELECT g.a)", "(SELECT 1)",
            "(SELECT ABS(@d) FROM dbo.h AS h WHERE h.k = g.a)", "(SELECT ABS(@d) FROM dbo.h AS h HAVING MAX(h.k) = g.a)", "(SELECT ABS(@d) FROM dbo.h AS h JOIN dbo.h AS r ON r.k = g.a)", "(SELECT g.a FROM dbo.h AS h WHERE h.k = ABS(@d))",
            "(SELECT 1 FROM dbo.h AS h WHERE h.k = g.a AND @d + @d = 1)", "(SELECT 1 FROM dbo.h AS h JOIN dbo.h AS r ON r.k = g.a JOIN dbo.h AS s ON @d + @d = 1)", "(SELECT 1 FROM dbo.h AS h JOIN dbo.h AS r ON @d + @d = 1 WHERE h.k = g.a)",
            "(SELECT TOP (1) g.a FROM dbo.h AS h ORDER BY @d + @d)", "(SELECT TOP (1) @d + @d FROM dbo.h AS h ORDER BY g.a)", "(SELECT TOP (1) h.k FROM dbo.h AS h ORDER BY g.a, @d + @d)", "(SELECT TOP (1) h.k FROM dbo.h AS h ORDER BY @d + @d, g.a)", "(SELECT COUNT(*) FROM (SELECT g.a AS a, @d + @d AS b) AS q)", "(SELECT COUNT(*) FROM (SELECT @d + @d AS a, g.a AS b) AS q)",
            "(SELECT COUNT(*) FROM (VALUES (g.a, @d + @d)) AS q (a, b))", "(SELECT @d + @d FROM dbo.h AS h WHERE h.k = g.a UNION SELECT 1)", "(SELECT (SELECT ABS(@d) FROM dbo.h AS h WHERE h.k = g.a) + (@d + @d))",
        ];
        string[] items = ["CONCAT({0}, ABS(@d))", "CONCAT(ABS(@d), {0})", "CONCAT(g.a, {0}, ABS(@d))", "CASE WHEN EXISTS {0} THEN ABS(@d) END", "CONCAT(MAX(g.a), {0}, ABS(@d))", "SUM(g.a) OVER (ORDER BY {0}) + ABS(@d)"];
        string[] places = ["SELECT {0} AS z FROM dbo.g AS g GROUP BY g.id", "SELECT 5 AS z FROM dbo.g AS g GROUP BY g.id HAVING {0} IS NULL", "SELECT 5 AS z FROM dbo.g AS g GROUP BY g.id ORDER BY {0}", "SELECT MAX(g.a) AS y, {0} AS z FROM dbo.g AS g", "SELECT {0} AS z FROM dbo.g AS g"];

        // Which of a window's errors comes first isn't told where a subquery in it has another (What_stands_after_an_error_that_goes_unsaid_is_not_surely_refused_first).
        var statements = from place in places
                         from item in items
                         where !(item.Contains(" OVER ", StringComparison.Ordinal) && place.Contains("HAVING", StringComparison.Ordinal))
                         from subquery in subqueries
                         where !(item.Contains(" OVER ", StringComparison.Ordinal) && subquery.Contains("@d", StringComparison.Ordinal))
                         select "DECLARE @d date; " + place.Replace("{0}", item.Replace("{0}", subquery, StringComparison.Ordinal), StringComparison.Ordinal);

        await RefusedModules.Compared(server, Schema, [.. statements], level, 0);
    }

    /// <summary>
    /// An aggregate is refused for a subquery in it as the subquery starts, and for an aggregate in it as that one ends (130). That goes unsaid, so what follows is named, with the error the server gives once the other fault is taken out.
    /// </summary>
    [Theory]
    [InlineData(100)]
    [InlineData(170)]
    public async Task What_stands_after_a_subquery_or_an_aggregate_in_an_aggregate_is_not_surely_refused_first(int level)
    {
        (string Item, string First, string? Alone)[] items =
        [
            ("MAX((SELECT ABS(@d)))", "130", "(SELECT ABS(@d))"), ("COUNT((SELECT ABS(@d)))", "130", "(SELECT ABS(@d))"), ("MAX(MAX(g.id) + ABS(@d))", "130", "MAX(g.id + ABS(@d))"), ("MAX(ISNULL((SELECT 1), ABS(@d)))", "130", "MAX(ISNULL(1, ABS(@d)))"), ("ISNULL(MAX((SELECT 1)), ABS(@d))", "130", "ISNULL(MAX(1), ABS(@d))"),
            ("MAX(ABS(@d) + MAX(g.id))", "206", null), ("SUM(MAX(ABS(@d)))", "206", null), ("MAX(ISNULL(ABS(@d), (SELECT 1)))", "206", null), ("MAX((SELECT ABS(@d))) OVER ()", "206", null), ("MAX(MAX(ABS(@d))) OVER ()", "206", null), ("MAX(ABS(@d))", "206", null),
        ];
        await using var scratch = await server.ScratchAsync();
        await using var session = await XmlMethodCallObservationTests.Created(scratch, level);

        await AssertNamed(session, [.. items.Select(i => (Of(i.Item), i.First, i.Alone is { } alone ? Of(alone) : null))], level);

        static string Of(string item) => $"DECLARE @d date; SELECT {item} AS z FROM dbo.g AS g;";
    }

    /// <summary>
    /// The errors that haruspex doesn't say keep their place, so what follows one is named for its own fault: a window function in a <c>WHERE</c> or a <c>HAVING</c> (4108, 8121), an aggregate in a
    /// <c>WHERE</c> (147), one over the columns of two queries (8124), and a column that the server works away only once it knows that the query is grouped (8120).
    /// </summary>
    [Theory]
    [InlineData(100)]
    [InlineData(170)]
    public async Task What_stands_after_an_error_that_goes_unsaid_is_not_surely_refused_first(int level)
    {
        (string Query, string First, string? Alone)[] queries =
        [
            ("SELECT g.id FROM dbo.g AS g WHERE CONCAT(ROW_NUMBER() OVER (ORDER BY g.id), ABS(@d)) = 'a';", "4108", "SELECT g.id FROM dbo.g AS g WHERE CONCAT(g.id, ABS(@d)) = 'a';"), ("SELECT g.id FROM dbo.g AS g WHERE CONCAT(ABS(@d), ROW_NUMBER() OVER (ORDER BY g.id)) = 'a';", "206", null),
            ("SELECT g.id FROM dbo.g AS g GROUP BY g.id HAVING CONCAT(SUM(g.id) OVER (), ABS(@d)) = 'a';", "4108", "SELECT g.id FROM dbo.g AS g GROUP BY g.id HAVING CONCAT(SUM(g.id), ABS(@d)) = 'a';"), ("SELECT g.id FROM dbo.g AS g GROUP BY g.id HAVING CONCAT(COUNT(g.d) OVER (), ABS(@d)) = 'a';", "8121", "SELECT g.id FROM dbo.g AS g GROUP BY g.id HAVING CONCAT(COUNT(g.d), ABS(@d)) = 'a';"),
            ("SELECT g.id FROM dbo.g AS g WHERE CONCAT((SELECT MAX(g.id) FROM dbo.h AS h), ABS(@d)) = 'a';", "147", "SELECT g.id FROM dbo.g AS g WHERE CONCAT((SELECT MAX(h.id) FROM dbo.h AS h), ABS(@d)) = 'a';"), ("SELECT g.id FROM dbo.g AS g WHERE CONCAT(ABS(@d), (SELECT MAX(g.id) FROM dbo.h AS h)) = 'a';", "206", null),
            ("SELECT CONCAT((SELECT MAX(h.id + g.id) FROM dbo.h AS h), ABS(@d)) AS z FROM dbo.g AS g;", "8124", "SELECT CONCAT((SELECT MAX(h.id) FROM dbo.h AS h), ABS(@d)) AS z FROM dbo.g AS g;"), ("SELECT CONCAT(ABS(@d), (SELECT MAX(h.id + g.id) FROM dbo.h AS h)) AS z FROM dbo.g AS g;", "206", null),
            ("SELECT CONCAT(CASE WHEN 1 = 0 THEN g.id END, MAX(g.id), ABS(@d)) AS z FROM dbo.g AS g;", "8120", "SELECT CONCAT(CASE WHEN 1 = 0 THEN 1 END, MAX(g.id), ABS(@d)) AS z FROM dbo.g AS g;"), ("SELECT CONCAT(MAX(g.id), CASE WHEN 1 = 0 THEN g.id END, ABS(@d)) AS z FROM dbo.g AS g;", "206", null),
            ("SELECT SUM(g.id) OVER (ORDER BY (SELECT (SELECT g.d) + ABS(@d))) AS z FROM dbo.g AS g GROUP BY g.id;", "8120", "SELECT SUM(g.id) OVER (ORDER BY (SELECT (SELECT g.id) + ABS(@d))) AS z FROM dbo.g AS g GROUP BY g.id;"),
            ("SELECT SUM(g.id) OVER (ORDER BY (SELECT ABS(@d) FROM dbo.h AS h WHERE h.id = g.id)) AS z FROM dbo.g AS g GROUP BY g.d;", "8120", "SELECT SUM(g.id) OVER (ORDER BY (SELECT ABS(@d) FROM dbo.h AS h WHERE h.id = g.id)) AS z FROM dbo.g AS g GROUP BY g.id;"),
        ];
        await using var scratch = await server.ScratchAsync();
        await using var session = await XmlMethodCallObservationTests.Created(scratch, level);

        await AssertNamed(session, [.. queries.Select(q => ($"DECLARE @d date; {q.Query}", q.First, q.Alone is { } alone ? $"DECLARE @d date; {alone}" : null))], level);
    }

    /// <summary>
    /// Asserts the server's first error for each statement, and that haruspex names it, or, where the statement has two faults, the one the server gives once the other is taken out.
    /// </summary>
    private static async Task AssertNamed(DatabaseSession session, IReadOnlyList<(string Statement, string First, string? Alone)> statements, int level)
    {
        Assert.Equal(statements.Select(s => s.First), await XmlMethodCallObservationTests.First(session, [.. statements.Select(s => s.Statement)]));
        var named = await XmlMethodCallObservationTests.First(session, [.. statements.Select(s => s.Alone ?? s.Statement)]);
        Assert.Equal(named, XmlMethodCallObservationTests.Said([.. statements.Select(s => s.Statement)], level));
        Assert.All(statements.Zip(named), s => Assert.Equal(s.First.Alone is null, s.First.First == s.Second));
    }

    /// <summary>A call that is refused for itself (302, 9844) is refused for that in a <c>GROUP BY</c> too, where an item without a column is otherwise refused with 164.</summary>
    [Fact]
    public async Task A_grouped_call_that_is_refused_for_itself_is_not_said_to_have_no_column()
    {
        (string Item, string Error, string? Said)[] items =
        [
            ("NEWSEQUENTIALID()", "302", null), ("CAST(NEWSEQUENTIALID() AS varchar(40))", "302", null), ("NEWID()", "164", "164"),
            ("UNISTR('a')", "9844", null), ("UNISTR(('a'))", "9844", null), ("UPPER(UNISTR('a'))", "9844", null), ("UNISTR(CHAR(65))", "9844", null),
            ("UNISTR(N'a')", "164", "164"), ("UNISTR(N'a', '$')", "164", "164"), ("UNISTR(NULL)", "164", "164"),
        ];
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(Schema, token);
        await using var session = await scratch.SessionAsync(token);

        foreach (var (item, error, said) in items.Where(i => server.HasAllIn(i.Item)))
        {
            var definition = $"CREATE PROCEDURE dbo.m AS SELECT 1 AS z FROM dbo.g AS g GROUP BY {item};";

            Assert.Equal((item, error), (item, await RefusedModules.FirstError(session, definition, token)));
            Assert.Equal((item, said), (item, RefusedModules.Warned(Schema, [definition], 170).GetValueOrDefault("dbo.m")));
        }
    }

    [Theory]
    [InlineData("CREATE FUNCTION dbo.m() RETURNS @r TABLE (a int, a int) AS BEGIN RETURN END;", "2705")]
    [InlineData("CREATE FUNCTION dbo.m() RETURNS @r TABLE (a int, [a ] int) AS BEGIN INSERT @r SELECT m.a, 1 FROM dbo.missing AS m; RETURN END;", "2705")]
    [InlineData("CREATE FUNCTION dbo.m(@d date = 5) RETURNS @r TABLE (a int, a int) AS BEGIN RETURN END;", "206")]
    [InlineData("CREATE FUNCTION dbo.m() RETURNS @r TABLE (a int, a int) AS BEGIN DECLARE @d date = 5; RETURN END;", "2705")]
    [InlineData("CREATE FUNCTION dbo.m() RETURNS @r TABLE (a int, b int) AS BEGIN RETURN END;", null)]
    [InlineData("CREATE FUNCTION dbo.m() RETURNS TABLE AS RETURN (SELECT TOP (2.5) g.id FROM dbo.g AS g ORDER BY g.id);", "1060")]
    [InlineData("CREATE FUNCTION dbo.m() RETURNS int AS BEGIN RETURN (SELECT TOP (1) g.id FROM dbo.g AS g ORDER BY 'a') END;", "408")]
    [InlineData("CREATE VIEW dbo.m AS SELECT TOP (2.5) g.id FROM dbo.g AS g ORDER BY g.id;", "1060")]
    [InlineData("CREATE VIEW dbo.m AS SELECT TOP (1) g.id FROM dbo.g AS g ORDER BY 2;", "108")]
    [InlineData("CREATE VIEW dbo.m AS SELECT TOP (1) g.id FROM dbo.g AS g ORDER BY 1;", null)]
    public async Task Each_kind_of_module_is_refused_for_its_clauses(string definition, string? error)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(Schema, token);
        await using var session = await scratch.SessionAsync(token);

        Assert.Equal(error, await RefusedModules.FirstError(session, definition, token));
        Assert.Equal(error, RefusedModules.Warned(Schema, [definition], 170).GetValueOrDefault("dbo.m"));
    }
}
