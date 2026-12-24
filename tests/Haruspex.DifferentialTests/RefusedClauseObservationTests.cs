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
        "'5'", "2.5", "5.0", "1e0", "$5", "0x05", "NULL", "GETDATE()", "N'a'", "CAST('5' AS varchar(10))", "CAST(5 AS bit)", "CAST(5 AS decimal(5,1))", "CAST(5 AS float)", "@s", "@d", "@m", "@b", "(SELECT 2.5)",
        "5", "CAST(2.5 AS int)", "5000000000", "CEILING(2.5)", "@i", "@big", "@i + 1", "(SELECT 2)", "(SELECT MAX(h.k) FROM dbo.h AS h)", "CAST(5 AS tinyint)", "CAST(5 AS smallint)", "ABS(@i)", "ISNULL(@i, 5)",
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

    /// <summary>A fault in each place of one query, in the server's order: each pair of them is one module.</summary>
    private static readonly (string Name, Func<Query, Query> Put)[] Faults =
    [
        ("WHERE 206", q => q with { Where = " WHERE g.d = 1" }), ("select list 8116", q => q with { List = q.List + ", ABS(g.x) AS y" }), ("window 5308", q => q with { List = q.List + ", ROW_NUMBER() OVER (ORDER BY 1) AS w" }), ("window 305", q => q with { List = q.List + ", ROW_NUMBER() OVER (ORDER BY g.x) AS wx" }),
        ("ORDER BY 408", q => q with { Order = q.Order + ", 'none'" }), ("ORDER BY 108", q => q with { Order = q.Order + ", 99" }), ("ORDER BY 1008", q => q with { Order = q.Order + ", @i" }), ("ORDER BY 305", q => q with { Order = q.Order + ", g.x" }), ("TOP 1060", q => q with { Top = "TOP (2.5) " }), ("TOP 4115", q => q with { Top = "TOP (g.a) " }),
        ("OFFSET 10743", q => q with { Offset = " OFFSET 2.5 ROWS" + q.Fetch }), ("FETCH 1060", q => q with { Offset = (q.Offset.Length > 0 ? " OFFSET 2.5 ROWS" : " OFFSET 0 ROWS") + " FETCH NEXT 2.5 ROWS ONLY", Fetch = " FETCH NEXT 2.5 ROWS ONLY" }), ("INTO 1038", q => q with { Into = " INTO #t", List = q.List + ", 1" }),
    ];

    private sealed record Query(string Top = "", string List = "g.id", string Into = "", string Where = "", string Order = "g.id", string Offset = "", string Fetch = "")
    {
        public string Text => $"DECLARE @i int; SELECT {Top}{List}{Into} FROM dbo.g AS g{Where} ORDER BY {Order}{Offset}";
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
