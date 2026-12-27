using System.Globalization;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What SQL Server does with a query whose scalar subquery reads an <c>UNPIVOT</c> of a row that is always there, and finds nothing: it loses the
/// query's own row, where a subquery of no row is NULL. What haruspex claims of such a query's rows, of a variable set from one and of a condition that
/// holds one rests on it (Haruspex.SqlServer.Inference, README "PIVOT and UNPIVOT"). It looks like a fault of the optimiser's, so a build where one of these
/// fails may have mended it. Each test creates what it needs in a write session, rolled back. Observed on SQL Server 2025 RTM-CU10.
/// </summary>
public class LostRowObservationTests(SqlServerFixture server)
{
    private const string Tables = """
        CREATE TABLE dbo.obs_none (n int NULL);
        CREATE TABLE dbo.obs_one (id int NOT NULL PRIMARY KEY, n int NULL);
        INSERT dbo.obs_one VALUES (1, NULL);
        CREATE TABLE dbo.obs_three (id int NOT NULL PRIMARY KEY);
        INSERT dbo.obs_three VALUES (1), (2), (3);
        """;

    /// <summary>An <c>UNPIVOT</c> of an aggregate's one row, whose one value is NULL.</summary>
    private const string Lost = "SELECT u.q FROM (SELECT MAX(o.n) AS n FROM dbo.obs_none AS o) AS s UNPIVOT (q FOR w IN (n)) AS u";

    private static readonly string[] Setup =
    [
        Tables,
        $"CREATE VIEW dbo.obs_view AS {Lost};",
        $"CREATE FUNCTION dbo.obs_inline () RETURNS TABLE AS RETURN ({Lost});",
        $"CREATE FUNCTION dbo.obs_scalar () RETURNS int AS BEGIN RETURN ISNULL(({Lost}), 0) END;",
        "CREATE SYNONYM dbo.obs_synonym FOR dbo.obs_view; CREATE SYNONYM dbo.obs_rows FOR dbo.obs_inline;",
        "CREATE VIEW dbo.obs_through AS SELECT s.q FROM dbo.obs_synonym AS s;",
    ];

    private async Task<string> Run(string call) => (await ObservedCall.Run(server, Setup, call)).ToString();

    [Fact]
    public async Task A_scalar_subquery_of_an_unpivot_of_one_row_loses_the_row_that_reads_it()
    {
        // Without the UNPIVOT, a subquery of no row is NULL.
        Assert.Equal("k,n: 1,null", await Run("SELECT 1 AS k, (SELECT s.n FROM (SELECT MAX(o.n) AS n FROM dbo.obs_none AS o) AS s WHERE s.n IS NOT NULL) AS n;"));

        // Whatever is made of it, and wherever the UNPIVOT is written.
        Assert.Equal("k,n: ", await Run($"SELECT 1 AS k, ({Lost}) AS n;"));
        Assert.Equal("k,n: ", await Run($"SELECT 1 AS k, ISNULL(({Lost}), 0) AS n;"));
        Assert.Equal("k,n: ", await Run($"SELECT 1 AS k, CASE WHEN ({Lost}) IS NULL THEN 1 ELSE 2 END AS n;"));
        Assert.Equal("k,n: ", await Run("SELECT 1 AS k, (SELECT v.q FROM dbo.obs_view AS v) AS n;"));
        Assert.Equal("k,n: ", await Run("SELECT 1 AS k, (SELECT v.q FROM dbo.obs_inline() AS v) AS n;"));
        Assert.Equal("k,n: ", await Run("SELECT 1 AS k, (SELECT v.q FROM dbo.obs_synonym AS v) AS n;"));
        Assert.Equal("k,n: ", await Run("SELECT 1 AS k, (SELECT v.q FROM dbo.obs_through AS v) AS n;"));
        Assert.Equal("k,n: ", await Run("SELECT 1 AS k, (SELECT v.q FROM dbo.obs_rows() AS v) AS n;"));
        Assert.Equal("k,n: ", await Run($"WITH d AS ({Lost}) SELECT 1 AS k, (SELECT d.q FROM d) AS n;"));

        // TOP (1) in the subquery changes nothing.
        Assert.Equal("n: ", await Run("SELECT (SELECT TOP (1) u.q FROM (SELECT MAX(o.n) AS n FROM dbo.obs_none AS o) AS s UNPIVOT (q FOR w IN (n)) AS u) AS n;"));
        Assert.Equal("n: ", await Run("SELECT (SELECT TOP (1) v.q FROM dbo.obs_view AS v) AS n;"));

        // Over a table it loses every row, and an aggregate query its one.
        Assert.Equal("id,n: ", await Run($"SELECT t.id, ({Lost}) AS n FROM dbo.obs_three AS t;"));
        Assert.Equal("c,n: ", await Run($"SELECT COUNT(*) AS c, ({Lost}) AS n FROM dbo.obs_three AS t;"));
        Assert.Equal("c: ", await Run($"SELECT COUNT(*) AS c FROM dbo.obs_three AS t ORDER BY ({Lost});"));

        // Another one-row input does it too: a constant, a VALUES list and an outer join's kept side.
        Assert.Equal("n: ", await Run("SELECT (SELECT u.q FROM (SELECT CAST(NULL AS int) AS n) AS s UNPIVOT (q FOR w IN (n)) AS u) AS n;"));
        Assert.Equal("n: ", await Run("SELECT (SELECT u.q FROM (VALUES (CAST(NULL AS int))) AS s (n) UNPIVOT (q FOR w IN (n)) AS u) AS n;"));
        Assert.Equal("n: ", await Run("SELECT (SELECT u.q FROM (SELECT o.n FROM (SELECT 1 AS i) AS k LEFT JOIN dbo.obs_one AS o ON o.id = k.i) AS s UNPIVOT (q FOR w IN (n)) AS u) AS n;"));
    }

    /// <summary>What the caller reads is known whatever the object gives, but not that there is a row: the object as it was created kept it. A <c>SET</c> runs a scalar function apart, which gives NULL.</summary>
    [Theory]
    [InlineData("SELECT v.q FROM dbo.obs_plain AS v", $"ALTER VIEW dbo.obs_plain AS {Lost};", "r: null")]
    [InlineData("SELECT v.q FROM dbo.obs_plain AS v", "EXEC sp_rename 'dbo.obs_plain', 'obs_was'; EXEC sp_rename 'dbo.obs_view', 'obs_plain';", "r: null")]
    [InlineData("SELECT v.q FROM dbo.obs_plain_inline() AS v", $"ALTER FUNCTION dbo.obs_plain_inline () RETURNS TABLE AS RETURN ({Lost});", "r: null")]
    [InlineData("dbo.obs_plain_scalar()", $"ALTER FUNCTION dbo.obs_plain_scalar () RETURNS int AS BEGIN RETURN ({Lost}) END;", "r: 1")]
    public async Task A_view_or_function_changed_to_an_unpivot_loses_the_row_that_reads_it(string read, string change, string left)
    {
        string[] before =
        [
            .. Setup,
            "CREATE VIEW dbo.obs_plain AS SELECT 1 AS q;",
            "CREATE FUNCTION dbo.obs_plain_inline () RETURNS TABLE AS RETURN (SELECT 1 AS q);",
            "CREATE FUNCTION dbo.obs_plain_scalar () RETURNS int AS BEGIN RETURN 1 END;",
        ];
        var query = $"SELECT CASE WHEN ({read}) IS NULL THEN 1 ELSE 2 END AS b";
        var set = $"DECLARE @r int; SET @r = CASE WHEN ({read}) IS NULL THEN 1 ELSE 2 END; SELECT @r AS r;";
        Assert.Equal("b: 2", (await ObservedCall.Run(server, before, $"{query};")).ToString());
        Assert.Equal("r: 2", (await ObservedCall.Run(server, before, set)).ToString());
        Assert.Equal("b: ", (await ObservedCall.Run(server, [.. before, change], $"{query};")).ToString());
        Assert.Equal("j: null", (await ObservedCall.Run(server, [.. before, change], $"SELECT ({query} FOR JSON PATH) AS j;")).ToString());
        Assert.Equal(left, (await ObservedCall.Run(server, [.. before, change], set)).ToString());
    }

    [Fact]
    public async Task An_aggregate_over_the_lost_row_keeps_the_row_that_reads_it()
    {
        Assert.Equal("n: null", await Run($"SELECT (SELECT MAX(d.q) FROM ({Lost}) AS d) AS n;"));
        Assert.Equal("c: 0", await Run($"SELECT COUNT(*) AS c FROM ({Lost}) AS d;"));
        Assert.Equal("c: 0", await Run($"SELECT COUNT(*) AS c FROM dbo.obs_three AS t WHERE ({Lost}) IS NULL;"));

        // Grouped, even by nothing, it has no group.
        Assert.Equal("n: ", await Run($"SELECT (SELECT MAX(d.q) FROM ({Lost}) AS d GROUP BY ()) AS n;"));
    }

    [Fact]
    public async Task A_subquery_that_reads_a_table_keeps_the_row_that_reads_it()
    {
        // The UNPIVOT's input, or the query around it, has a table's rows, which may be none.
        Assert.Equal("n: null", await Run("SELECT (SELECT u.q FROM dbo.obs_one AS o UNPIVOT (q FOR w IN (n)) AS u) AS n;"));
        Assert.Equal("n: null", await Run("SELECT (SELECT u.q FROM (SELECT o.n FROM dbo.obs_one AS o WHERE o.id = 1) AS s UNPIVOT (q FOR w IN (n)) AS u) AS n;"));
        Assert.Equal("n: null", await Run("SELECT (SELECT u.q FROM (SELECT o.n FROM dbo.obs_one AS o GROUP BY o.n) AS s UNPIVOT (q FOR w IN (n)) AS u) AS n;"));
        Assert.Equal("n: null", await Run("DECLARE @t TABLE (n int NULL); INSERT @t VALUES (NULL); SELECT (SELECT u.q FROM @t UNPIVOT (q FOR w IN (n)) AS u) AS n;"));
        Assert.Equal("n: null", await Run($"SELECT (SELECT TOP (1) ISNULL(({Lost}), 0) FROM dbo.obs_three AS t) AS n;"));
        Assert.Equal("n: null", await Run($"SELECT (SELECT TOP (1) d.q FROM dbo.obs_three AS t CROSS JOIN ({Lost}) AS d) AS n;"));
    }

    [Fact]
    public async Task A_for_json_or_for_xml_subquery_of_a_lost_row_is_null()
    {
        Assert.Equal("k,j: 1,null", await Run($"SELECT 1 AS k, (SELECT ({Lost}) AS n, 1 AS i FOR JSON PATH) AS j;"));
        Assert.Equal("k,j: 1,null", await Run($"SELECT 1 AS k, (SELECT ({Lost}) AS n, 1 AS i FOR XML PATH('')) AS j;"));
    }

    [Fact]
    public async Task Exists_keeps_the_row_whatever_its_subquery_loses()
    {
        // It is TRUE over the UNPIVOT, though that gives no row.
        Assert.Equal("n: 1", await Run($"SELECT CASE WHEN EXISTS ({Lost}) THEN 1 ELSE 0 END AS n;"));
        Assert.Equal("n: 1", await Run($"SELECT CASE WHEN EXISTS (SELECT ({Lost})) THEN 1 ELSE 0 END AS n;"));
        Assert.Equal("n: 0", await Run($"SELECT CASE WHEN EXISTS (SELECT 1 WHERE ({Lost}) IS NULL) THEN 1 ELSE 0 END AS n;"));

        // IN over a query that loses its row does not.
        Assert.Equal("n: ", await Run($"SELECT CASE WHEN 1 IN (SELECT ISNULL(({Lost}), 1)) THEN 1 ELSE 0 END AS n;"));
    }

    [Fact]
    public async Task A_values_list_loses_the_row_alone() =>
        Assert.Equal("k,n: 2,7", await Run($"SELECT v.k, v.n FROM (VALUES (1, ({Lost})), (2, 7)) AS v (k, n);"));

    [Fact]
    public async Task A_set_whose_value_loses_its_row_leaves_the_variable_as_it_was()
    {
        Assert.Equal("r: 5", await Run($"DECLARE @r int = 5; SET @r = ISNULL(({Lost}), 0); SELECT @r AS r;"));
        Assert.Equal("r: 5", await Run($"DECLARE @r int = 5; SELECT @r = ISNULL(({Lost}), 0); SELECT @r AS r;"));
        Assert.Equal("r: null", await Run($"DECLARE @r int = ISNULL(({Lost}), 0); SELECT @r AS r;"));

        Assert.Equal("r: null", await Run("DECLARE @r int; SET @r = ISNULL((SELECT v.q FROM dbo.obs_synonym AS v), 0); SELECT @r AS r;"));

        // A function that SET calls runs apart, and gives NULL.
        Assert.Equal("r: null", await Run("DECLARE @r int = 5; SET @r = dbo.obs_scalar(); SELECT @r AS r;"));
    }

    [Fact]
    public async Task An_if_whose_condition_loses_its_row_takes_the_else_arm()
    {
        Assert.Equal("r: 2", await Run($"DECLARE @r int; IF ({Lost}) IS NULL SET @r = 1 ELSE SET @r = 2; SELECT @r AS r;"));
        Assert.Equal("r: 2", await Run($"DECLARE @r int; IF ({Lost}) IS NOT NULL SET @r = 1 ELSE SET @r = 2; SELECT @r AS r;"));

        // So it says nothing of a variable the condition reads.
        Assert.Equal("r,x: 2,null", await Run($"DECLARE @r int, @x int; IF @x + ({Lost}) IS NULL SET @r = 1 ELSE SET @r = 2; SELECT @r AS r, @x AS x;"));
    }

    /// <summary>The server inlines a scalar function's body from level 150, so its caller's row is lost there; run apart, it gives NULL.</summary>
    [Theory]
    [InlineData(130, "n: null")]
    [InlineData(160, "n: ")]
    [InlineData(170, "n: ")]
    public async Task A_scalar_function_that_loses_its_row_loses_its_callers_where_it_is_inlined(int level, string called)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        foreach (var batch in Setup)
            await scratch.ExecuteAsync(batch, token);
        await using var session = await scratch.SessionAsync(token);

        // The subquery loses the row at every level.
        await using (var direct = session.Command($"SELECT ({Lost}) AS n;"))
            Assert.Equal("n: ", (await ObservedCall.Read(direct, errorsAsMessages: false, token)).ToString());
        await using var call = session.Command("SELECT dbo.obs_scalar() AS n;");
        Assert.Equal(called, (await ObservedCall.Read(call, errorsAsMessages: false, token)).ToString());
    }
}
