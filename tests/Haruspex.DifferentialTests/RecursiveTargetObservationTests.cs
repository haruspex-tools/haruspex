using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>What SQL Server says of a <c>MERGE</c> into a recursive CTE (4417) is what haruspex warns of (docs/decisions/0296).</summary>
public class RecursiveTargetObservationTests(SqlServerFixture server)
{
    private const string Date = "CAST('2020-01-01' AS date)";

    private const string Itself = "WITH q AS (SELECT id, v, w FROM dbo.k UNION ALL SELECT q.id, q.v, q.w + 1 FROM q WHERE q.w < 3)";

    private const string Then = "WHEN MATCHED THEN UPDATE SET v = 1;";

    private const string Schema = """
        CREATE TABLE dbo.k (id int NOT NULL PRIMARY KEY, v int NULL, w int NULL);
        GO
        CREATE TABLE dbo.o (id int NOT NULL PRIMARY KEY, v int NULL);
        """;

    private static readonly string[] Merges =
    [
        $"{Itself} MERGE q USING dbo.o AS o ON o.id = q.id {Then}", $"{Itself} MERGE Q AS t USING dbo.o AS o ON o.id = t.id {Then}", $"{Itself} MERGE dbo.k AS q USING dbo.o AS o ON o.id = q.id {Then}",
        $"{Itself}, z AS (SELECT * FROM q) MERGE z USING dbo.o AS o ON o.id = z.id {Then}", $"{Itself}, z AS (SELECT DISTINCT * FROM q) MERGE z USING dbo.o AS o ON o.id = z.id {Then}",
        $"{Itself} MERGE dbo.k AS t USING q ON t.id = q.id {Then}", $"WITH k AS (SELECT id, v FROM dbo.k) MERGE k USING dbo.o AS o ON o.id = k.id {Then}",
        $"{Itself} MERGE q USING dbo.gone AS o ON o.id = q.id {Then}", $"{Itself} MERGE q USING dbo.o AS o ON o.id = 1 {Then} SELECT dbo.gone(1) AS z", $"{Itself} MERGE q USING (SELECT dbo.gone(1) AS id) AS o ON o.id = 1 {Then}",
        $"WITH q AS (SELECT id, v FROM dbo.gone UNION ALL SELECT id, v FROM q) MERGE q USING dbo.o AS o ON o.id = 1 {Then}", $"{Itself} MERGE q USING (SELECT 1 + {Date} AS id) AS o ON o.id = 1 {Then}",
        $"{Itself} MERGE q USING dbo.o AS o ON o.id = {Date} {Then}",
        $"{Itself} MERGE q USING dbo.o AS o ON o.id = 1 WHEN MATCHED THEN UPDATE SET o.v = 1;", $"{Itself} MERGE q USING dbo.o AS o ON o.id = 1 WHEN NOT MATCHED THEN INSERT (v, v) VALUES (1, 1);",
        $"{Itself} MERGE TOP ({Date}) q USING dbo.o AS o ON o.id = 1 {Then}",
        $"{Itself} MERGE q USING dbo.o AS o ON o.id = 1 {Then} SELECT 1 + {Date} AS z", $"SELECT 1 + {Date} AS z; {Itself} MERGE q USING dbo.o AS o ON o.id = 1 {Then}",
        $"WITH q AS (SELECT id, v FROM dbo.k WHERE v = {Date} UNION ALL SELECT id, v FROM q) MERGE q USING dbo.o AS o ON o.id = 1 {Then}", $"{Itself}, z AS (SELECT 1 + {Date} AS a) MERGE q USING dbo.o AS o ON o.id = 1 {Then}",
    ];

    [Theory]
    [InlineData(100)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_merge_into_a_recursive_cte_is_refused_after_what_it_reads_and_before_the_rest(int level) =>
        await RefusedModules.Compared(server, Schema, Merges, level, least: 6);

    [Theory]
    [InlineData($"SELECT id, v FROM dbo.k UNION ALL SELECT id, {Date} FROM q", "240")]
    [InlineData("SELECT id, v FROM q", "252")]
    [InlineData("SELECT id, v FROM dbo.k UNION SELECT id, v FROM q", "252")]
    public async Task A_fault_of_the_recursive_cte_itself_comes_first(string query, string error)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await using var session = await scratch.SessionAsync(token);
        foreach (var batch in Schema.Split("\nGO\n"))
            Assert.Null(await RefusedModules.FirstError(session, batch, token));

        Assert.Equal(error, await RefusedModules.FirstError(session, $"CREATE PROCEDURE dbo.p AS WITH q AS ({query}) MERGE q USING dbo.o AS o ON o.id = 1 {Then}", token));
    }

    // haruspex says that the MERGE names something that may not exist, of all three.
    [Theory]
    [InlineData($"{Itself} MERGE q USING (SELECT nope AS id FROM dbo.o) AS o ON o.id = 1 {Then}", "207")]
    [InlineData($"{Itself} MERGE q USING dbo.o AS o ON o.nope = 1 {Then}", "4417")]
    [InlineData($"{Itself} MERGE q USING dbo.o AS o ON o.id = 1 WHEN MATCHED THEN DELETE OUTPUT deleted.nope AS z;", "4417")]
    public async Task A_column_that_is_not_there_comes_first_only_in_what_the_merge_reads(string merge, string error)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await using var session = await scratch.SessionAsync(token);
        foreach (var batch in Schema.Split("\nGO\n"))
            Assert.Null(await RefusedModules.FirstError(session, batch, token));

        Assert.Equal(error, await RefusedModules.FirstError(session, $"CREATE PROCEDURE dbo.p AS {merge}", token));
    }
}
