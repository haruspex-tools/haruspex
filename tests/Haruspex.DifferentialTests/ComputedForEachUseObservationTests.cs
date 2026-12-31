using System.Globalization;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Two places where SQL Server puts an expression where its value is read and computes it for each use, with no CLR function in it:
/// an inline function's argument, and a column of a <c>VALUES</c> list of several rows or of a <c>UNION ALL</c> whose queries read no
/// table (decision 0150). Every value here is random, and NULL or outside what is tested about half the time, so of 2,000 rows many
/// come back wrong where it is computed again. Rows are kept in a temporary table before they are looked at, so that the look
/// doesn't change the plan. Observed on SQL Server 2025 RTM-CU10.
/// </summary>
public class ComputedForEachUseObservationTests(SqlServerFixture server)
{
    private const string Coin = "NULLIF(ABS(CHECKSUM(NEWID())) % 2, 0)";
    private const string Die = "ABS(CHECKSUM(NEWID())) % 5";
    private const string Word = "IIF(ABS(CHECKSUM(NEWID())) % 2 = 0, 'open', 'shut')";

    /// <summary>Runs for a value computed once a statement that a filter keeps half the time: the chance that none of them keeps a row is below one in a million.</summary>
    private const int Many = 60;

    /// <summary>
    /// The most runs to wait for a value that can come. A list's value is drawn once a run for the filter and again for each row sent, so a run shows it only if the
    /// filter's draw passes: about 100 runs of 500 for a die that must be 1, the rarest here. The chance that none of so many does is far below one in a million.
    /// </summary>
    private const int Patience = 200;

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

    /// <summary>Whether a row of the query's one column is ever <paramref name="broken"/>, a condition on <c>s.v</c>, in as many runs or until one is.</summary>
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

    private static async Task Broken(ClrDatabase clr, string query, string broken = "s.v IS NULL") =>
        Assert.True(await Ever(clr, query, broken, Patience), $"Not one {broken} from {query}");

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
            await Broken(clr, $"SELECT t.v FROM dbo.item AS i CROSS APPLY dbo.tested_{i}({argument}) AS t");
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

    // ---- a list that reads no table -----------------------------------------------------------------------------------

    /// <summary>Where a list may stand; {0} is one of its values, read as <c>x.v</c>.</summary>
    private static readonly string[] Places =
    [
        "dbo.item AS i CROSS APPLY (VALUES ({0}), (1)) AS x(v)",
        "dbo.item AS i OUTER APPLY (VALUES (1), ({0})) AS x(v)",
        "dbo.item AS i CROSS APPLY (SELECT {0} AS v UNION ALL SELECT 1) AS x",
        "dbo.item AS i CROSS JOIN (VALUES ({0}), (1)) AS x(v)",
        "dbo.item AS i JOIN (SELECT 1 AS k, {0} AS v UNION ALL SELECT 2, 1) AS x ON x.k < i.id",
        "dbo.item AS i CROSS APPLY (SELECT y.v FROM (VALUES ({0}), (1)) AS y(v)) AS x",
        "dbo.item AS i CROSS APPLY (SELECT y.v FROM (SELECT {0} AS v) AS y UNION ALL SELECT 1) AS x",
        "(VALUES ({0}), (1)) AS x(v)",
        "(SELECT {0} AS v UNION ALL SELECT 1) AS x",
    ];

    /// <summary>What tests the value; {0} is the FROM.</summary>
    private static readonly string[] Tests =
    [
        "SELECT x.v FROM {0} WHERE x.v IS NOT NULL",
        "SELECT CASE WHEN x.v IS NOT NULL THEN x.v ELSE 1 END AS v FROM {0}",
        "SELECT COALESCE(x.v, 1) AS v FROM {0}",
        "SELECT ISNULL(x.v, 1) AS v FROM {0} WHERE x.v IS NOT NULL",
    ];

    private static IEnumerable<string> Over(string value) =>
        from place in Places
        from test in Tests
        select string.Format(CultureInfo.InvariantCulture, test, string.Format(CultureInfo.InvariantCulture, place, value));

    [Fact]
    public async Task A_filter_proves_nothing_of_a_column_of_a_list_that_reads_no_table_wherever_the_list_stands()
    {
        await using var clr = await Database(
            $"CREATE VIEW dbo.v_list AS SELECT x.v FROM (VALUES ({Coin}), (1)) AS x(v);",
            "CREATE FUNCTION dbo.t_list(@a int) RETURNS TABLE AS RETURN SELECT c.v FROM dbo.coin AS c UNION ALL SELECT @a;");

        foreach (var query in Over(Coin))
            await Broken(clr, query);
        foreach (var from in new[] { "dbo.item AS i CROSS JOIN dbo.v_list AS x", "dbo.item AS i CROSS APPLY dbo.t_list(i.id) AS x" })
        {
            foreach (var test in Tests)
                await Broken(clr, string.Format(CultureInfo.InvariantCulture, test, from));
        }

        await Broken(clr, $"WITH x AS (SELECT {Coin} AS v UNION ALL SELECT 1) SELECT x.v FROM dbo.item AS i CROSS JOIN x WHERE x.v IS NOT NULL");
        await Broken(clr, $"SELECT u.v FROM (SELECT i.id, x.a FROM dbo.item AS i CROSS APPLY (VALUES ({Coin}), (1)) AS x(a)) AS y UNPIVOT (v FOR c IN (a)) AS u");
    }

    [Fact]
    public async Task A_filter_proves_nothing_of_an_inline_functions_parameter_in_such_a_list_given_an_argument_that_differs_each_time()
    {
        await using var clr = await Database("CREATE FUNCTION dbo.t_of(@v int) RETURNS TABLE AS RETURN SELECT x.g AS v FROM (VALUES (@v), (1)) AS x(g) WHERE x.g IS NOT NULL;");

        await Broken(clr, $"SELECT t.v FROM dbo.item AS i CROSS APPLY dbo.t_of({Coin}) AS t");
        await Held(clr, "SELECT t.v FROM dbo.item AS i CROSS APPLY dbo.t_of(NULLIF(i.id % 2, 0)) AS t");
    }

    [Theory]
    [InlineData("NULLIF(CAST(CRYPT_GEN_RANDOM(1) AS int) % 2, 0)")]
    [InlineData("IIF(RAND(CHECKSUM(NEWID())) < 0.5, NULL, 1)")]
    [InlineData("dbo.coin_of(i.id)")]
    [InlineData("dbo.coin_kept(i.id)")]
    [InlineData("dbo.unmarked(i.id)")]
    public async Task Any_call_that_differs_each_time_is_computed_again_in_a_list_that_reads_no_table(string value)
    {
        await using var clr = await Database();

        await Broken(clr, $"SELECT x.v FROM dbo.item AS i CROSS APPLY (VALUES ({value}), (1)) AS x(v) WHERE x.v IS NOT NULL");
        await Broken(clr, $"SELECT COALESCE(x.v, 1) AS v FROM dbo.item AS i CROSS APPLY (SELECT {value} AS v UNION ALL SELECT 1) AS x");
    }

    // The functions the table calls the same throughout a statement, and a seeded RAND, whose argument decides it.
    [Theory]
    [InlineData("GETDATE()", "NULLIF(DATEPART(millisecond, {0}) / 3 % 2, 0)")]
    [InlineData("GETUTCDATE()", "NULLIF(DATEPART(millisecond, {0}) / 3 % 2, 0)")]
    [InlineData("SYSDATETIME()", "NULLIF(DATEPART(microsecond, {0}) % 2, 0)")]
    [InlineData("SYSUTCDATETIME()", "NULLIF(DATEPART(microsecond, {0}) % 2, 0)")]
    [InlineData("SYSDATETIMEOFFSET()", "NULLIF(DATEPART(microsecond, {0}) % 2, 0)")]
    [InlineData("CURRENT_TIMESTAMP", "NULLIF(DATEPART(millisecond, {0}) / 3 % 2, 0)")]
    [InlineData("CURRENT_DATE", "NULLIF(DAY({0}) % 2, 0)")]
    [InlineData("RAND()", "IIF({0} < 0.5, NULL, 1)")]
    [InlineData("RAND(i.id * 7919)", "IIF({0} < 0.5, NULL, 1)")]
    [InlineData("ROWCOUNT_BIG()", "NULLIF({0} % 2, 0)")]
    [InlineData("SUSER_SNAME()", "NULLIF(LEN({0}) % 2, 0)")]
    public async Task A_function_that_gives_one_value_throughout_a_statement_held_in_a_list_that_reads_no_table(string call, string value)
    {
        await server.NeedsAnyInAsync($"SELECT {call}");
        await using var clr = await Database();
        var tested = string.Format(CultureInfo.InvariantCulture, value, call);

        foreach (var query in Over(tested).Where(q => !call.Contains("i.id", StringComparison.Ordinal) || q.Contains("APPLY", StringComparison.Ordinal)))
            await Held(clr, query, runs: 20);

        // And it is one value over a statement long enough for a clock to move: 400,000 rows, kept and then counted. On a busy server that can take longer than the client's own limit.
        if (!call.Contains("i.id", StringComparison.Ordinal))
        {
            var kept = (await clr.CallAsync($"""
                SELECT x.v INTO #kept FROM dbo.item AS i CROSS JOIN (SELECT TOP (100) k.id FROM dbo.item AS k) AS j CROSS APPLY (VALUES ({call}), ({call})) AS x(v) WHERE x.v IS NOT NULL;
                SELECT COUNT(DISTINCT k.v) AS given FROM #kept AS k;
                DROP TABLE #kept;
                """, seconds: 300)).ToString();

            // RAND() is one number for each place it is written, here two; every other gives one.
            Assert.Equal(call == "RAND()" ? "given: 2" : "given: 1", kept);
        }
    }

    [Theory]
    [InlineData("SELECT x.v FROM dbo.item AS i CROSS APPLY (VALUES ({0})) AS x(v) WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM dbo.item AS i CROSS APPLY (SELECT {0} AS v) AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM dbo.item AS i CROSS APPLY (SELECT {0} AS v UNION SELECT 1) AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM dbo.item AS i CROSS APPLY (SELECT {0} AS v EXCEPT SELECT 5) AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM (SELECT {0} AS v FROM dbo.item AS i UNION ALL SELECT i.id FROM dbo.item AS i) AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM (SELECT {0} AS c FROM dbo.item AS i) AS y CROSS APPLY (VALUES (y.c), (1)) AS x(v) WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM dbo.item AS i CROSS APPLY (SELECT {0} AS c) AS y CROSS APPLY (VALUES (y.c), (1)) AS x(v) WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM dbo.item AS i CROSS APPLY (VALUES ((SELECT c.v FROM dbo.coin AS c)), (1)) AS x(v) WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM dbo.item AS i CROSS APPLY (VALUES ((SELECT {0})), (1)) AS x(v) WHERE x.v IS NOT NULL")]
    [InlineData("SELECT COALESCE(x.v, 1) AS v FROM dbo.item AS i CROSS APPLY (SELECT (SELECT {0}) AS v UNION ALL SELECT 1) AS x")]
    [InlineData("SELECT ISNULL(x.v, 1) AS v FROM dbo.item AS i CROSS APPLY (VALUES ((SELECT {0})), (1)) AS x(v) WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM dbo.item AS i CROSS JOIN (VALUES ((SELECT {0})), (1)) AS x(v) WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM dbo.item AS i CROSS APPLY (VALUES (NULLIF(i.id % 2, 0)), (1)) AS x(v) WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v INTO #k FROM (VALUES ({0}), ({0}), ({0}), (1)) AS x(v); SELECT k.v FROM #k AS k WHERE k.v IS NOT NULL; DROP TABLE #k")]
    public async Task A_filter_held_of_a_list_of_one_row_a_union_a_table_a_column_a_subquery_and_stored_rows(string query)
    {
        await using var clr = await Database();

        await Held(clr, string.Format(CultureInfo.InvariantCulture, query, Coin));
    }

    // ---- more than whether it is NULL ---------------------------------------------------------------------------------

    [Theory]
    [InlineData("{0} IN (1, 2)", "s.v NOT IN (N'1', N'2')")]
    [InlineData("{0} = 1", "s.v <> N'1'")]
    [InlineData("{0} BETWEEN 1 AND 3", "s.v NOT IN (N'1', N'2', N'3')")]
    [InlineData("{0} > 0", "s.v = N'0'")]
    public async Task A_filter_to_a_set_or_a_range_let_other_values_through_of_a_list_that_reads_no_table(string test, string broken)
    {
        await using var clr = await Database();
        var where = string.Format(CultureInfo.InvariantCulture, test, "x.v");

        await Broken(clr, $"SELECT x.v FROM dbo.item AS i CROSS APPLY (VALUES ({Die}), (1)) AS x(v) WHERE {where}", broken);
        await Broken(clr, $"SELECT x.v FROM dbo.item AS i CROSS APPLY (SELECT {Die} AS v UNION ALL SELECT 1) AS x WHERE {where}", broken);
    }

    [Fact]
    public async Task A_filter_to_a_word_let_the_other_word_through_of_a_list_that_reads_no_table()
    {
        await using var clr = await Database();

        await Broken(clr, $"SELECT x.v FROM dbo.item AS i CROSS APPLY (VALUES ({Word}), ('open')) AS x(v) WHERE x.v = 'open'", "s.v = N'shut'");
    }

    [Fact]
    public async Task A_json_object_of_a_tested_value_of_a_list_that_reads_no_table_lacks_its_key()
    {
        await using var clr = await Database();

        await Broken(
            clr,
            $"SELECT (SELECT x.v AS a, 1 AS b FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS v FROM dbo.item AS i CROSS APPLY (VALUES ({Coin}), (1)) AS x(v) WHERE x.v IS NOT NULL",
            "s.v = N'{\"b\":1}'");
    }
}
