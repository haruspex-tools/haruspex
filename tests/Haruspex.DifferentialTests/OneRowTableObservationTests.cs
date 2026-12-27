using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// How many rows a body's own temporary table or table variable has after the statements that may add one, observed and kept as tests: what
/// haruspex's claim of one row at most rests on (Haruspex.SqlServer.Inference's README.md, "How many rows a body's own table has"). What a scan
/// leaves in one is in <c>GuaranteeObservationTests.Scans.cs</c>. Each runs in a write session, alone in the test database and rolled back.
/// </summary>
public class OneRowTableObservationTests(SqlServerFixture server)
{
    private const string One = "SET NOCOUNT ON; CREATE TABLE #t (n int NULL); INSERT #t (n) VALUES (1);";
    private const string Rows = "SELECT COUNT(*) AS n FROM #t AS t;";

    private static readonly string[] Setup =
    [
        "CREATE TABLE dbo.quiet (id int NOT NULL);",
        "CREATE TABLE dbo.fires (id int NOT NULL);",
        "CREATE TRIGGER dbo.tr_fires ON dbo.fires AFTER INSERT AS BEGIN SET NOCOUNT ON; INSERT #t (n) VALUES (9); END;",
        "CREATE SYNONYM dbo.s_temp FOR tempdb..#t;",
        "CREATE PROCEDURE dbo.adds AS SET NOCOUNT ON; INSERT #t (n) VALUES (9);",
        "CREATE PROCEDURE dbo.outer_adds AS SET NOCOUNT ON; EXEC dbo.adds;",
        "CREATE PROCEDURE dbo.own AS SET NOCOUNT ON; CREATE TABLE #t (n int NULL); INSERT #t (n) VALUES (7), (8);",
    ];

    private async Task<string> Run(string call) => (await ObservedCall.Run(server, Setup, call)).ToString();

    /// <summary>Each adds a second row, so each is counted, or leaves the table unknown.</summary>
    [Theory]
    [InlineData("INSERT tempdb..#t (n) VALUES (2);")]
    [InlineData("INSERT tempdb.dbo.[#T] (n) VALUES (2);")]
    [InlineData("INSERT dbo.s_temp (n) VALUES (2);")]
    [InlineData("EXEC dbo.adds;")]
    [InlineData("EXEC dbo.outer_adds;")]
    [InlineData("INSERT dbo.fires (id) VALUES (1);")]
    [InlineData("EXEC sp_executesql N'INSERT #t (n) VALUES (2)';")]
    [InlineData("MERGE #t AS t USING (SELECT 5 AS n) AS s ON s.n = t.n WHEN NOT MATCHED THEN INSERT (n) VALUES (s.n);")]
    [InlineData("INSERT dbo.quiet (id) OUTPUT inserted.id INTO #t (n) VALUES (5);")]
    [InlineData("WITH c AS (SELECT t.n FROM #t AS t) INSERT c (n) VALUES (2);")]
    [InlineData("BEGIN TRY SELECT 1 / 0 AS z INTO #z; END TRY BEGIN CATCH INSERT #t (n) VALUES (2); END CATCH;")]
    [InlineData("DECLARE c CURSOR LOCAL FOR SELECT 2; DECLARE @i int; OPEN c; FETCH NEXT FROM c INTO @i; WHILE @@FETCH_STATUS = 0 BEGIN INSERT #t (n) VALUES (@i); FETCH NEXT FROM c INTO @i; END;")]
    public async Task What_inserts_again_leaves_two_rows(string writes) => Assert.Equal("n: 2", await Run($"{One} {writes} {Rows}"));

    /// <summary>A procedure that makes a table of the same name writes to its own, and an insert that fails adds nothing.</summary>
    [Theory]
    [InlineData("EXEC dbo.own;", "n: 1")]
    [InlineData("UPDATE #t SET n = 2;", "n: 1")]
    [InlineData("ALTER TABLE #t ADD m int NULL;", "n: 1")]
    [InlineData("BEGIN TRY INSERT #t (n) SELECT 1 / 0; END TRY BEGIN CATCH END CATCH;", "n: 1")]
    [InlineData("DELETE #t;", "n: 0")]
    public async Task What_inserts_nothing_leaves_one_row_or_none(string writes, string rows) => Assert.Equal(rows, await Run($"{One} {writes} {Rows}"));

    /// <summary>An insert that fails and is caught leaves the table empty, so exactly one row never follows from an insert.</summary>
    [Fact]
    public async Task An_insert_that_fails_inside_try_leaves_no_row() =>
        Assert.Equal("n: 0", await Run($"SET NOCOUNT ON; CREATE TABLE #t (n int NULL); BEGIN TRY INSERT #t (n) SELECT 1 / 0; END TRY BEGIN CATCH END CATCH; {Rows}"));

    /// <summary>The rows are the session's own, so a read of them at any level gives each once.</summary>
    [Theory]
    [InlineData("SELECT t.n FROM #t AS t WITH (NOLOCK);")]
    [InlineData("SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED; SELECT t.n FROM #t AS t;")]
    [InlineData("SET TRANSACTION ISOLATION LEVEL SERIALIZABLE; SELECT t.n FROM #t AS t;")]
    public async Task A_read_at_any_level_gives_the_one_row(string read) => Assert.Equal("n: 1", await Run($"{One} {read}"));
}
