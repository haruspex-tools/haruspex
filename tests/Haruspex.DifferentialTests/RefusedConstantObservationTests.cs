using System.Globalization;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What SQL Server works out to be a constant before it looks at what a query or a window is sorted by, and which of its two errors a window gets, are what haruspex warns
/// of (docs/decisions/0271). Each list has what is refused beside the nearest that is taken.
/// </summary>
public class RefusedConstantObservationTests(SqlServerFixture server)
{
    private const string Schema =
        "CREATE TABLE dbo.g (id int NOT NULL PRIMARY KEY, a int NULL, bi bigint NULL, si smallint NULL, ti tinyint NULL, n nvarchar(20) NULL, dc decimal(9,2) NULL, d date NULL, x xml NULL);";

    /// <summary>Whole numbers of each type, NULL among them, and at the ends of what each type holds.</summary>
    private static readonly string[] Numbers =
    [
        "0", "1", "3", "-2", "2147483647", "(5)", "CAST(1 AS tinyint)", "CAST(200 AS tinyint)", "CAST(2 AS smallint)", "CAST(32767 AS smallint)", "CAST(-32768 AS smallint)", "CAST(7 AS int)", "CAST(-1 AS int)",
        "CAST(4 AS bigint)", "NULLIF(5, 1)", "NULLIF(300, 1)", "NULLIF(70000, 4)", "NULLIF(-5, 1)", "NULLIF(1 + 1, 5)",
    ];

    private static readonly string[] Operators = ["+", "-", "*", "/", "%", "&", "|", "^"];

    /// <summary>Constants made in other ways; {0} is a variable's name, since a file has one of its own.</summary>
    private static readonly string[] Others =
    [
        "-(-2147483648)", "-2147483648 + 1", "~-2147483648", "~1", "~-2", "~CAST(1 AS tinyint)", "-CAST(1 AS tinyint)", "-CAST(-32768 AS smallint)", "-(1 + 1)", "-(1 - 2)", "+(1 + 1)", "2147483647 + 1 - 1", "((2) * (3)) - 6",
        "CAST(1 + 1 AS int)", "CAST(1 + 1 AS bigint)", "CAST(300 AS tinyint)", "CAST(-1 AS tinyint)", "CAST(NULL AS int)", "CAST(NULL AS bigint)", "CONVERT(int, 5)", "CONVERT(smallint, 5)", "TRY_CAST(5 AS int)", "CAST(CAST(5 AS bigint) AS int)",
        "NULLIF(5, 5)", "NULLIF(70000, 70000)", "NULLIF(NULLIF(70000, 4), 5)", "NULLIF(70000, NULL)", "NULLIF((300), 1)", "NULLIF(CAST(5 AS int), 1)", "NULLIF(5, 1) + 1", "NULLIF(1 + 1, 2)", "NULLIF(70000, CAST(NULL AS int))",
        "COALESCE(1, 2)", "COALESCE(NULL, 2)", "COALESCE(NULL, NULL, 0)", "COALESCE(CAST(NULL AS int), 3)", "COALESCE(NULLIF(5, 1), 3)", "COALESCE(NULLIF(2, 300), g.si)", "COALESCE(1, g.id)", "COALESCE(1, g.bi)", "COALESCE(1, g.si)", "COALESCE(1, @i)", "COALESCE(NULLIF(5, 5), 3)",
        "IIF(1 = 1, 3, 4)", "IIF(1 = 0, 3, 0)", "IIF(1 = 1, 3, g.id)", "IIF(1 <> 1, g.id, 3)", "IIF(1 = 1, 3, g.bi)", "IIF(1 = 1, NULL, 2)", "IIF(1 = 0, @i, 2)", "IIF((2 > 1), 3, g.ti)", "IIF(1 + 1 = 2, 3, g.id)", "IIF(1 = 1, NULLIF(5, 1), g.ti)", "IIF(1 = 1, 1 + 1, g.id)",
        "CASE WHEN 1 = 1 THEN 3 END", "CASE WHEN 1 = 0 THEN 3 END", "CASE WHEN 1 = 0 THEN g.id WHEN 2 >= 2 THEN 2 END", "CASE WHEN 1 < 0 THEN g.id ELSE 4 END", "CASE WHEN 1 = 1 THEN 3 WHEN g.id = 1 THEN 4 END", "CASE 1 WHEN 1 THEN 3 END", "CASE 1 WHEN 2 THEN 3 END", "CASE 1 WHEN 2 THEN g.id ELSE 4 END", "CASE 1 + 1 WHEN 1 THEN 5 WHEN 2 THEN 0 END",
        "CASE WHEN g.id = 1 THEN 3 ELSE 3 END", "CASE WHEN g.id = 1 THEN 1 WHEN 1 = 1 THEN 2 END", "CASE g.id WHEN 1 THEN 3 ELSE 3 END", "COALESCE(NULL, g.id)", "COALESCE(CAST(NULL AS int), g.id)", "ISNULL(1, 2)", "ISNULL(NULL, 2)", "CHOOSE(1, 1, 2)", "RAND(1)",
        "g.id + (1 + 1)", "g.id * 0", "g.id - g.id", "@i + 1", "-@i", "@i * 0", "IIF(@i = 1, 1, 2)", "l.k", "s.k", "(SELECT 1 + 1)", "UPPER('a')",
    ];

    /// <summary>What a sign may be before, whose product with <see cref="Factors"/> may fit its type with the sign and not without.</summary>
    private static readonly string[] Signed = ["CAST(200 AS tinyint)", "CAST(1 AS tinyint)", "CAST(-32768 AS smallint)", "NULLIF(300, 1)", "5", "(-2147483647 - 1)", "2147483648", "65536", "(-5)", "~5"];

    private static readonly string[] Factors = ["* CAST(2 AS tinyint)", "* CAST(200 AS smallint)", "* 32768", "* -3", "/ CAST(2 AS tinyint)", "/ 3", "% 3", "% CAST(-1 AS smallint)", "* CAST(2 AS tinyint) * CAST(2 AS smallint)", "/ 2 % 2", "+ CAST(2 AS tinyint)"];

    /// <summary>What the server works out too, and haruspex doesn't say.</summary>
    private static readonly string[] Unsaid =
    [
        "LEN('a')", "ABS(-1)", "1 + NULL", "NULL + 1", "1.5 + 1", "'a' + 'b'", "CAST('7' AS int)", "CAST(1.7 AS int)", "CAST(1 AS bit)", "TRY_CAST(300 AS tinyint)", "TRY_CONVERT(int, 1)", "IIF(1 = 1 AND 2 = 2, 1, 2)", "IIF('a' = 'a', 1, 2)", "IIF(1 IS NULL, 1, 2)", "IIF(1 = NULL, 1, 2)",
        "COALESCE(1, 1.5)", "COALESCE(1, g.n)", "COALESCE(1, 1 / 0)", "COALESCE(1, g.id + 1)", "GREATEST(1, 2)",
    ];

    /// <summary>Where a query is sorted; {0} is what by. The last is sorted for a window.</summary>
    private static readonly string[] Sorted =
    [
        "SELECT g.id{1} ORDER BY {0}", "SELECT ROW_NUMBER() OVER (ORDER BY {0}) AS z{1}",
    ];

    /// <summary>The other places, for a few constants of each kind.</summary>
    private static readonly string[] Places =
    [
        "SELECT g.id{1} ORDER BY g.id, {0} DESC", "SELECT DISTINCT g.id{1} ORDER BY {0}", "SELECT TOP (1) g.id{1} ORDER BY {0}", "SELECT g.id{1} ORDER BY {0} OFFSET 0 ROWS", "SELECT 5 AS z WHERE EXISTS (SELECT TOP (1) g.id{1} ORDER BY {0})", "SELECT g.id{1} GROUP BY g.id ORDER BY {0}",
        "SELECT q.id FROM (SELECT TOP (1) g.id{1} ORDER BY {0}) AS q", "SELECT g.id INTO #t{1} ORDER BY {0}", "IF 1 = 0 SELECT g.id{1} ORDER BY {0}", "SELECT g.id{1} ORDER BY {0} FOR XML RAW",
        "SELECT SUM(g.a) OVER (ORDER BY {0} ROWS UNBOUNDED PRECEDING) AS z{1}", "SELECT LAG(g.a) OVER (PARTITION BY g.a ORDER BY g.id, {0}) AS z{1}", "SELECT ROW_NUMBER() OVER (PARTITION BY {0} ORDER BY g.id) AS z{1}", "SELECT NEXT VALUE FOR dbo.s OVER (ORDER BY {0}) AS z{1}",
    ];

    /// <summary>What a function sorts its values by, from the level that has it.</summary>
    private static readonly (int From, string Text)[] Within =
    [
        (110, "SELECT STRING_AGG(g.n, ',') WITHIN GROUP (ORDER BY {0}) AS z{1}"), (110, "SELECT PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY {0}) OVER () AS z{1}"), (110, "SELECT PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY {0}) OVER (PARTITION BY g.a) AS z{1}"),
        (110, "SELECT APPROX_PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY {0}) AS z{1}"), (110, "SELECT APPROX_PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY {0}) AS z{1}"), (100, "SELECT JSON_ARRAYAGG(g.a ORDER BY {0}) AS z{1}"),
        (160, "SELECT ROW_NUMBER() OVER w AS z{1} WINDOW w AS (ORDER BY {0})"),
    ];

    private const string Overflowing = "2147483647 + 1";

    private static readonly string[] Few = ["1 + 1", "1 - 1", "NULLIF(70000, 4)", "NULLIF(300, 1)", "CAST(NULL AS int)", "COALESCE(1, g.id)", "IIF(1 = 1, 3, g.bi)", "CASE WHEN 1 = 0 THEN 3 ELSE 0 END", Overflowing, "g.id * 0", "@i + 1"];

    /// <summary>A fault in each clause of a query, beside which a sort by a constant stands before or after.</summary>
    private static readonly string[] Beside =
    [
        "SELECT g.id, ABS(g.x) AS y FROM dbo.g AS g{0}", "SELECT g.id FROM dbo.g AS g WHERE g.d = 1{0}", "SELECT g.id FROM dbo.g AS g GROUP BY g.id, 1{0}", "SELECT g.id, COUNT(*) AS c FROM dbo.g AS g{0}", "SELECT g.a FROM dbo.g AS g GROUP BY g.a{0}, g.id",
        "SELECT DISTINCT g.id FROM dbo.g AS g{0}, g.a", "SELECT g.id FROM dbo.g AS g{0}, 99", "SELECT g.id FROM dbo.g AS g{0}, @i", "SELECT g.id FROM dbo.g AS g{0}, g.x", "SELECT TOP (2.5) g.id FROM dbo.g AS g{0}", "SELECT TOP (g.a) g.id FROM dbo.g AS g{0}", "SELECT g.id FROM dbo.g AS g{0} OFFSET 2.5 ROWS",
        "SELECT g.id, 1 INTO #t FROM dbo.g AS g{0}", "SELECT g.id, COALESCE(NULL, NULL) AS n FROM dbo.g AS g{0}", "SELECT DISTINCT g.id, g.x FROM dbo.g AS g{0}", "SELECT g.id FROM dbo.g AS g{0}, g.d + g.d",
    ];

    /// <summary>A fault in a call or its window, beside a sort by a constant.</summary>
    private static readonly string[] Windowed =
    [
        "SELECT SUM(g.x) OVER (ORDER BY {0}) AS z FROM dbo.g AS g", "SELECT NTILE(0) OVER (ORDER BY {0}) AS z FROM dbo.g AS g", "SELECT ROW_NUMBER() OVER (PARTITION BY g.x ORDER BY {0}) AS z FROM dbo.g AS g", "SELECT ROW_NUMBER() OVER (ORDER BY {0}, g.x) AS z FROM dbo.g AS g",
        "SELECT ROW_NUMBER() OVER (ORDER BY g.x, {0}) AS z FROM dbo.g AS g", "SELECT ROW_NUMBER() OVER (ORDER BY {0}) AS z, COUNT(*) AS c FROM dbo.g AS g GROUP BY g.x", "SELECT ROW_NUMBER() OVER (ORDER BY {0}) AS z, ABS(g.x) AS y FROM dbo.g AS g", "SELECT ABS(g.x) AS y, ROW_NUMBER() OVER (ORDER BY {0}) AS z FROM dbo.g AS g",
        "SELECT ROW_NUMBER() OVER (ORDER BY {0}) AS z FROM dbo.g AS g WHERE g.d = 1", "SELECT ROW_NUMBER() OVER (ORDER BY {0}) AS z FROM dbo.g AS g ORDER BY 'none'", "SELECT PERCENTILE_CONT('a') WITHIN GROUP (ORDER BY {0}) OVER () AS z FROM dbo.g AS g",
    ];

    [Theory]
    [InlineData(100)]
    [InlineData(130)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_sort_by_a_constant_the_server_works_out_is_refused_as_haruspex_says(int level)
    {
        var worked = Numbers.SelectMany(a => Operators.SelectMany(o => Numbers.Select(b => $"{a} {o} {b}"))).Where((_, i) => level == 170 || i % 7 == 0).Concat(Numbers).Concat(Others);
        await RefusedModules.Compared(server, Schema, [.. worked.SelectMany(w => Sorted.Select(p => Statement(p, w)))], level, 100);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(170)]
    public async Task A_sign_before_a_product_is_worked_out_after_it(int level)
    {
        string[] signs = ["-", "- -", "+"];
        var worked = signs.SelectMany(s => Signed.SelectMany(a => Factors.Select(b => $"{s}{a} {b}")));

        // A number too large for an int is no whole number's type, so nothing is said of a product with one.
        await RefusedModules.Compared(server, Schema, [.. worked.Where(w => !w.Contains("2147483648 ", StringComparison.Ordinal)).Select(w => Statement(Sorted[1], w))], level, 20);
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
    public async Task A_constant_is_worked_out_wherever_a_sort_stands(int level)
    {
        var places = Sorted.Concat(Places).Concat(Within.Where(w => w.From <= level).Select(w => w.Text));

        // What would overflow is no constant, and a DISTINCT doesn't select it (145): that isn't said.
        var statements = places.SelectMany(p => Few.Where(w => w != Overflowing || !p.Contains("DISTINCT", StringComparison.Ordinal)).Select(w => Statement(p, w)));
        await RefusedModules.Compared(server, Schema + "\nGO\nCREATE SEQUENCE dbo.s AS int;", [.. statements], level, 40);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task Beside_another_fault_the_one_the_server_refuses_first_is_named(int level)
    {
        string[] constants = ["1 + 1", "NULLIF(300, 1)"];
        List<string> statements =
        [
            .. Beside.SelectMany(b => constants.Select(c => "DECLARE @i int; " + b.Replace("{0}", " ORDER BY " + c, StringComparison.Ordinal))),
            .. Windowed.Where(w => level >= 110 || !w.Contains("PERCENTILE", StringComparison.Ordinal)).SelectMany(w => constants.Select(c => w.Replace("{0}", c, StringComparison.Ordinal))),
        ];
        await RefusedModules.Compared(server, Schema, statements, level, 0);
    }

    [Fact]
    public async Task Over_a_table_that_is_not_there_a_sort_by_a_constant_is_taken()
    {
        var errors = await RefusedModules.Compared(server, Schema, [.. Few.SelectMany(w => Sorted.Select(p => Statement(p, w).Replace("dbo.g AS g", "dbo.none AS g", StringComparison.Ordinal)))], await server.TopLevelAsync(), 1);
        Assert.All(errors, Assert.Null);
    }

    [Fact]
    public async Task What_else_the_server_works_out_is_refused_and_nothing_is_said_of_it()
    {
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync(Schema, TestContext.Current.CancellationToken);
        await using var session = await scratch.SessionAsync(TestContext.Current.CancellationToken);
        string[] statements = [.. Unsaid.SelectMany(w => Sorted.Select(p => Statement(p, w)))];
        Assert.All(await RefusedModules.EachStatement(session, [.. statements.Select(s => s.Replace("DECLARE @i int = 1; ", "", StringComparison.Ordinal))], TestContext.Current.CancellationToken), e => Assert.True(e is "408" or "5308" or "5309", e));
        Assert.Empty(RefusedModules.Warned(Schema, statements.Select((s, i) => string.Create(CultureInfo.InvariantCulture, $"CREATE PROCEDURE dbo.p{i} AS {s}")), 170));
    }

    private static string Statement(string place, string by) =>
        "DECLARE @i int = 1; " + string.Format(CultureInfo.InvariantCulture, place, by, " FROM dbo.g AS g CROSS JOIN (SELECT 3 AS k) AS l CROSS JOIN (SELECT 1 + 1 AS k) AS s");
}
