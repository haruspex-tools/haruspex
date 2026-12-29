using System.Globalization;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// SQL Server puts an inline function's argument where its parameter is read and computes it for each use, with no CLR function in it (decision 0150). Every value here is random, and NULL or outside what is tested about half the time, so of 2,000 rows many
/// come back wrong where it is computed again. Rows are kept in a temporary table before they are looked at, so that the look
/// doesn't change the plan. Observed on SQL Server 2025 RTM-CU10.
/// </summary>
public class ComputedForEachUseObservationTests(SqlServerFixture server)
{
    private const string Coin = "NULLIF(ABS(CHECKSUM(NEWID())) % 2, 0)";
    private const string Die = "ABS(CHECKSUM(NEWID())) % 5";
    private const string Word = "IIF(ABS(CHECKSUM(NEWID())) % 2 = 0, 'open', 'shut')";

    /// <summary>Runs for a value computed once a statement: the chance that none of them shows a NULL that can come is below one in ten million.</summary>
    private const int Many = 60;

    private static readonly string[] Schema =
    [
        "CREATE TABLE dbo.item (id int NOT NULL PRIMARY KEY); INSERT dbo.item SELECT value FROM GENERATE_SERIES(1, 2000);",
        "CREATE FUNCTION dbo.unmarked(@a int) RETURNS int AS EXTERNAL NAME Shelf.Shelf.Unmarked;",
        $"CREATE VIEW dbo.coin AS SELECT {Coin} AS v;",
        "CREATE FUNCTION dbo.coin_of(@a int) RETURNS int AS BEGIN RETURN (SELECT c.v FROM dbo.coin AS c); END;",
        "CREATE FUNCTION dbo.coin_kept(@a int) RETURNS int WITH INLINE = OFF AS BEGIN RETURN (SELECT c.v FROM dbo.coin AS c); END;",
        "CREATE FUNCTION dbo.odd(@a int) RETURNS int AS BEGIN RETURN NULLIF(@a % 2, 0); END;",
    ];

    private async Task<ClrDatabase> Database(params string[] more)
    {
        var clr = await server.ClrAsync();
        try
        {
            foreach (var batch in Schema.Concat(more))
                await clr.ExecuteAsync(batch);
            return clr;
        }
        catch
        {
            // Or no other test is given the database again.
            await clr.DisposeAsync();
            throw;
        }
    }

    /// <summary>Whether a row of the query's one column is ever <paramref name="broken"/>, a condition on <c>s.v</c>.</summary>
    private static async Task<bool> Ever(ClrDatabase clr, string query, string broken, int runs)
    {
        var outcome = (await clr.CallAsync($"""
            CREATE TABLE #seen (v nvarchar(400) NULL);
            DECLARE @run int = 0;
            WHILE @run < {runs.ToString(CultureInfo.InvariantCulture)} AND NOT EXISTS (SELECT 1 FROM #seen AS s WHERE {broken})
            BEGIN
                INSERT #seen EXEC (N'{query.Replace("'", "''", StringComparison.Ordinal)}');
                SET @run += 1;
            END;
            SELECT CASE WHEN EXISTS (SELECT 1 FROM #seen AS s WHERE {broken}) THEN 'broken' WHEN EXISTS (SELECT 1 FROM #seen) THEN 'held' ELSE 'no rows' END AS seen;
            DROP TABLE #seen;
            """)).ToString();
        Assert.NotEqual("seen: no rows", outcome);
        return outcome == "seen: broken";
    }

    private static async Task Broken(ClrDatabase clr, string query, string broken = "s.v IS NULL", int runs = 20) =>
        Assert.True(await Ever(clr, query, broken, runs), $"Not one {broken} from {query}");

    private static async Task Held(ClrDatabase clr, string query, string broken = "s.v IS NULL", int runs = 20) =>
        Assert.False(await Ever(clr, query, broken, runs), $"{broken} from {query}");

    // ---- an inline function's argument --------------------------------------------------------------------------------

    /// <summary>Functions of a parameter each of which was claimed never to give NULL.</summary>
    private static readonly string[] Tested =
    [
        "SELECT @v AS v WHERE @v IS NOT NULL",
        "SELECT CASE WHEN @v IS NOT NULL THEN @v ELSE 1 END AS v",
        "SELECT IIF(@v IS NULL, 1, @v) AS v",
        "SELECT COALESCE(@v, 1) AS v",
        "SELECT MAX(@v) AS v FROM dbo.item AS k WHERE k.id = 1 AND @v IS NOT NULL GROUP BY k.id",
        "SELECT t.v FROM dbo.passed_to(@v) AS t",
    ];

    private Task<ClrDatabase> Functions() => Database(
    [
        "CREATE FUNCTION dbo.passed_to(@w int) RETURNS TABLE AS RETURN SELECT @w AS v WHERE @w IS NOT NULL;",
        .. Tested.Select((body, i) => $"CREATE FUNCTION dbo.tested_{i}(@v int) RETURNS TABLE AS RETURN {body};"),
    ]);

    [Theory]
    [InlineData(Coin)]
    [InlineData("NULLIF(CAST(CRYPT_GEN_RANDOM(1) AS int) % 2, 0)")]
    [InlineData("IIF(RAND(CHECKSUM(NEWID())) < 0.5, NULL, 1)")]
    [InlineData("IIF(RAND() < 0.5, NULL, 1)")]
    [InlineData("(SELECT c.v FROM dbo.coin AS c)")]
    [InlineData("dbo.coin_of(i.id)")]
    [InlineData("dbo.coin_kept(i.id)")]
    [InlineData("dbo.unmarked(i.id)")]
    public async Task A_test_proves_nothing_of_an_inline_functions_parameter_given_an_argument_that_differs_each_time(string argument)
    {
        // RAND() gives one number for each place it is written in a query, and the argument is written once for each place the
        // parameter is: the test reads one number and the select list another.
        await using var clr = await Functions();

        for (var i = 0; i < Tested.Length; i++)
            await Broken(clr, $"SELECT t.v FROM dbo.item AS i CROSS APPLY dbo.tested_{i}({argument}) AS t", runs: Many);
    }

    [Theory]
    [InlineData("SELECT t.v FROM dbo.item AS i CROSS APPLY dbo.tested_{0}(NULLIF(i.id % 2, 0)) AS t")]
    [InlineData("SELECT t.v FROM dbo.item AS i CROSS APPLY dbo.tested_{0}(dbo.odd(i.id)) AS t")]
    [InlineData("SELECT t.v FROM dbo.item AS i CROSS APPLY dbo.tested_{0}(IIF(RAND(i.id * 7919) < 0.5, NULL, 1)) AS t")]
    [InlineData("SELECT t.v FROM (SELECT NULLIF(ABS(CHECKSUM(NEWID())) % 2, 0) AS c FROM dbo.item AS i) AS x CROSS APPLY dbo.tested_{0}(x.c) AS t")]
    [InlineData("DECLARE @c int = 1; SELECT t.v FROM dbo.item AS i CROSS APPLY dbo.tested_{0}(@c) AS t")]
    public async Task An_inline_functions_parameter_given_a_value_computed_before_held_after_its_test(string query)
    {
        await using var clr = await Functions();

        for (var i = 0; i < Tested.Length; i++)
            await Held(clr, string.Format(CultureInfo.InvariantCulture, query, i));
    }

    [Fact]
    public async Task A_column_that_holds_an_argument_that_differs_each_time_held_in_a_function_it_was_passed_to()
    {
        // The value is one for the whole statement here, so a run may give no row at all: many runs, or none of them says anything.
        await using var clr = await Functions();
        await clr.ExecuteAsync("CREATE FUNCTION dbo.by_column(@v int) RETURNS TABLE AS RETURN SELECT t.v FROM (SELECT @v AS c FROM dbo.item AS k WHERE k.id = 1) AS x CROSS APPLY dbo.passed_to(x.c) AS t;");
        await Held(clr, $"SELECT t.v FROM dbo.item AS i CROSS APPLY dbo.by_column({Coin}) AS t", runs: Many);
    }

    [Theory]
    [InlineData("@v IN (1, 2)", "s.v NOT IN (N'1', N'2')")]
    [InlineData("@v = 1", "s.v <> N'1'")]
    [InlineData("@v BETWEEN 1 AND 3", "s.v NOT IN (N'1', N'2', N'3')")]
    public async Task A_test_of_a_parameter_let_other_values_through_given_an_argument_that_differs_each_time(string test, string broken)
    {
        await using var clr = await Database(
            $"CREATE FUNCTION dbo.kept(@v int) RETURNS TABLE AS RETURN SELECT @v AS v WHERE {test};",
            "CREATE FUNCTION dbo.opened(@v varchar(4)) RETURNS TABLE AS RETURN SELECT @v AS v WHERE @v = 'open';",
            "CREATE FUNCTION dbo.written(@v int) RETURNS TABLE AS RETURN SELECT (SELECT @v AS a, 1 AS b FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS v WHERE @v IS NOT NULL;");

        await Broken(clr, $"SELECT t.v FROM dbo.item AS i CROSS APPLY dbo.kept({Die}) AS t", broken);
        await Broken(clr, $"SELECT t.v FROM dbo.item AS i CROSS APPLY dbo.opened({Word}) AS t", "s.v = N'shut'");
        await Broken(clr, $"SELECT t.v FROM dbo.item AS i CROSS APPLY dbo.written({Coin}) AS t", "s.v = N'{\"b\":1}'");
    }
}
