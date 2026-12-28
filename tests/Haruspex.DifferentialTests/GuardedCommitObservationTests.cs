using System.Text.RegularExpressions;
using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What a script leaves of the key it adds in a transaction, by how the transaction ends: under a guard, in a loop, in a <c>CATCH</c>, or in a string. What haruspex takes for a
/// <c>COMMIT</c> that surely runs rests on it (<c>TransactionGuards</c> in Haruspex.SqlServer.Sources; decision 0217). Observed on SQL Server 2025 RTM-CU10.
/// </summary>
public partial class GuardedCommitObservationTests(SqlServerFixture server)
{
    private const string Add = "ALTER TABLE dbo.g ADD CONSTRAINT k PRIMARY KEY (id);";
    private const string Swallows = "CREATE PROCEDURE dbo.load AS BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH END CATCH;";
    private const string Says = "CREATE PROCEDURE dbo.load AS RAISERROR ('said', 0, 1) WITH SETERROR;";

    /// <summary>
    /// Runs a script's batches in one session, as <c>sqlcmd</c> does, an error of one not stopping the next: whether the table has the key once the session has ended,
    /// and whether any error reached the session.
    /// </summary>
    private async Task<(bool HasKey, bool HasError)> RunAsync(string script, string before = "")
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync("CREATE TABLE dbo.g (id int NOT NULL);", token);
        await scratch.ExecuteAsync("CREATE TABLE dbo.tray (id int NOT NULL);", token);
        if (before.Length > 0)
            await scratch.ExecuteAsync(before, token);
        var hasError = false;
        await using (var session = await scratch.SessionAsync(token))
        {
            foreach (var batch in Separator().Split(script.Replace("+", Add, StringComparison.Ordinal)))
            {
                try
                {
                    await using var command = session.Command(batch);
                    await command.ExecuteNonQueryAsync(token);
                }
                catch (SqlException)
                {
                    hasError = true;
                }
            }
        }

        await using var later = await scratch.SessionAsync(token);
        await using var count = later.Command("SELECT COUNT(*) FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.g') AND is_unique = 1;");
        return (await count.ExecuteScalarAsync(token) is 1, hasError);
    }

    /// <summary>The ways a script without an error commits what haruspex once took to be in doubt; the last three it still does.</summary>
    [Theory]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nIF @@ERROR = 0 COMMIT; ELSE ROLLBACK;")]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nIF @@ERROR <> 0 ROLLBACK; ELSE COMMIT;")]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nIF @@TRANCOUNT > 0 BEGIN PRINT 'done'; COMMIT; END ELSE PRINT 'failed';")]
    [InlineData("IF @@TRANCOUNT = 0 BEGIN TRAN;\nGO\n+\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nIF @@ERROR <> 0 AND @@TRANCOUNT > 0 ROLLBACK;\nGO\nCOMMIT;")]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY COMMIT; END TRY BEGIN CATCH ROLLBACK; THROW; END CATCH;")]
    [InlineData("SET IMPLICIT_TRANSACTIONS ON;\nGO\n+\nGO\nCOMMIT;")]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nSAVE TRAN x; ROLLBACK TRAN x; COMMIT;")]
    [InlineData("CREATE TABLE #failed (id int);\nGO\nBEGIN TRAN;\nGO\n+\nGO\nIF @@TRANCOUNT = 0 BEGIN INSERT INTO #failed VALUES (1); BEGIN TRAN; END\nGO\nIF EXISTS (SELECT 1 FROM #failed) ROLLBACK;\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    public async Task A_script_without_an_error_commits_its_key(string script) => Assert.Equal((true, false), await RunAsync(script));

    [Theory]
    [InlineData("BEGIN TRAN; BEGIN TRAN;\nGO\n+\nGO\nIF @@TRANCOUNT > 0 COMMIT;", false)]
    [InlineData("BEGIN TRAN; BEGIN TRAN;\nGO\n+\nGO\nIF @@TRANCOUNT > 0 COMMIT; IF @@TRANCOUNT > 0 COMMIT;", true)]
    [InlineData("BEGIN TRAN; BEGIN TRAN;\nGO\n+\nGO\nWHILE @@TRANCOUNT > 0 COMMIT;", true)]
    [InlineData("BEGIN TRAN; BEGIN TRAN;\nGO\n+\nGO\nROLLBACK; IF @@TRANCOUNT > 0 COMMIT;", false)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nIF @@TRANCOUNT > 1 COMMIT;", false)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nIF @@TRANCOUNT = 0 PRINT 'none'; ELSE COMMIT;", true)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nIF XACT_STATE() = 1 COMMIT;", true)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nIF XACT_STATE() = -1 ROLLBACK; IF XACT_STATE() <> 0 COMMIT;", true)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nDECLARE @ok bit = 0; IF @@TRANCOUNT > 0 AND @ok = 1 COMMIT;", false)]
    public async Task A_guarded_commit_ends_one_level_and_a_loop_of_them_every_level(string script, bool has) => Assert.Equal((has, false), await RunAsync(script));

    /// <summary>What sets <c>@@ERROR</c>, or leaves a transaction that can only be rolled back, though no error reaches the script's caller.</summary>
    [Theory]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nRAISERROR ('said', 10, 1) WITH NOWAIT; IF @@ERROR <> 0 ROLLBACK; ELSE COMMIT;", "", true)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nRAISERROR ('said', 0, 1) WITH SETERROR; IF @@ERROR <> 0 ROLLBACK; ELSE COMMIT;", "", false)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nRAISERROR ('said', 0, 1) WITH SETERROR; DECLARE @n int; IF @@ERROR <> 0 ROLLBACK; ELSE COMMIT;", "", false)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nEXEC ('RAISERROR (''said'', 0, 1) WITH SETERROR'); IF @@ERROR <> 0 ROLLBACK; ELSE COMMIT;", "", false)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nEXEC dbo.load; IF @@ERROR <> 0 ROLLBACK; ELSE COMMIT;", Says, false)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nEXEC dbo.load; IF @@ERROR <> 0 ROLLBACK; ELSE COMMIT;", Swallows, true)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nINSERT INTO dbo.tray VALUES (1); IF @@ERROR <> 0 ROLLBACK; ELSE COMMIT;", "CREATE TRIGGER dbo.fired ON dbo.tray AFTER INSERT AS RAISERROR ('said', 0, 1) WITH SETERROR;", false)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nIF @@ERROR <> 0 ROLLBACK; ELSE COMMIT;", "CREATE TRIGGER fired ON DATABASE FOR ALTER_TABLE AS RAISERROR ('said', 0, 1) WITH SETERROR;", false)]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH END CATCH; IF XACT_STATE() = 1 COMMIT; ELSE ROLLBACK;", "", false)]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN;\nGO\n+\nGO\nEXEC dbo.load; IF XACT_STATE() = 1 COMMIT; ELSE ROLLBACK;", Swallows, false)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; COMMIT; END TRY BEGIN CATCH ROLLBACK; END CATCH;", "", false)]
    public async Task What_no_error_reports_may_keep_a_guarded_commit_from_running(string script, string before, bool has) => Assert.Equal((has, false), await RunAsync(script, before));

    /// <summary>A <c>CATCH</c> that keeps an error to itself: what a guard in it, or one that runs after it, finds.</summary>
    [Theory]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH IF @@ERROR <> 0 ROLLBACK; END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;", false)]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH IF XACT_STATE() = -1 ROLLBACK; END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;", false)]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH IF XACT_STATE() <> 1 ROLLBACK; END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;", false)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH ROLLBACK; THROW; END CATCH; END TRY BEGIN CATCH PRINT 'kept'; END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;", false)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH ROLLBACK; RAISERROR ('again', 16, 1); END CATCH; END TRY BEGIN CATCH PRINT 'kept'; END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;", false)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY BEGIN TRY BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH ROLLBACK; THROW; END CATCH; END TRY BEGIN CATCH THROW; END CATCH; END TRY BEGIN CATCH PRINT 'kept'; END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;", false)]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN;\nGO\n+\nGO\nDECLARE @i int = 2; WHILE @i > 0 BEGIN IF XACT_STATE() = -1 ROLLBACK; IF @i = 2 BEGIN BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH END CATCH; END SET @i -= 1; END\nGO\nIF @@TRANCOUNT > 0 COMMIT;", false)]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN;\nGO\n+\nGO\nDECLARE @i int = 0; again: IF XACT_STATE() = -1 ROLLBACK; IF @i = 0 BEGIN SET @i = 1; BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH END CATCH; GOTO again; END\nGO\nIF @@TRANCOUNT > 0 COMMIT;", false)]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN;\nGO\n+\nGO\nDECLARE @i int = 3; a: IF XACT_STATE() = -1 ROLLBACK; b: SET @i -= 1; IF @i = 0 GOTO a; IF @i > 0 BEGIN BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH END CATCH; GOTO b; END\nGO\nIF @@TRANCOUNT > 0 COMMIT;", false)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH RETURN; END CATCH;\nGO\nIF @@ERROR <> 0 ROLLBACK;\nGO\nIF @@TRANCOUNT > 0 COMMIT;", false)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH DECLARE @n int; BEGIN GOTO done; END END CATCH; done: IF @@ERROR <> 0 ROLLBACK;\nGO\nIF @@TRANCOUNT > 0 COMMIT;", false)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nWHILE 1 = 1 BEGIN BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH BREAK; END CATCH; END IF @@ERROR <> 0 ROLLBACK;\nGO\nIF @@TRANCOUNT > 0 COMMIT;", false)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nEXEC ('BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH RETURN; END CATCH;'); IF @@ERROR <> 0 ROLLBACK;\nGO\nIF @@TRANCOUNT > 0 COMMIT;", false)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH END CATCH; IF @@ERROR <> 0 ROLLBACK; ELSE COMMIT;", true)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH PRINT 'kept'; RETURN; END CATCH;\nGO\nIF @@ERROR <> 0 ROLLBACK;\nGO\nIF @@TRANCOUNT > 0 COMMIT;", true)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH IF 1 = 0 PRINT 'none'; GOTO done; END CATCH; done: IF @@ERROR <> 0 ROLLBACK;\nGO\nIF @@TRANCOUNT > 0 COMMIT;", true)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY BEGIN TRY SELECT 1; END TRY BEGIN CATCH ROLLBACK; THROW; END CATCH; END TRY BEGIN CATCH THROW; END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;", true)]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN;\nGO\n+\nGO\nIF XACT_STATE() = -1 ROLLBACK; BEGIN TRY SELECT 1; END TRY BEGIN CATCH END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;", true)]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN;\nGO\n+\nGO\nDECLARE @i int = 2; WHILE @i > 0 BEGIN IF XACT_STATE() = -1 ROLLBACK; SET @i -= 1; END BEGIN TRY SELECT 1; END TRY BEGIN CATCH END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;", true)]
    public async Task A_guard_finds_the_error_a_catch_kept(string script, bool has) => Assert.Equal((has, false), await RunAsync(script));

    /// <summary>
    /// An exit from a <c>CATCH</c> leaves <c>@@ERROR</c> at the error's number, for whatever runs next, unless a statement of the <c>CATCH</c> or the value of the <c>RETURN</c> set it again.
    /// </summary>
    [Theory]
    [InlineData("EXEC dbo.load; ", "CREATE PROCEDURE dbo.load AS BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH RETURN; END CATCH;", false)]
    [InlineData("EXEC dbo.load; ", "CREATE PROCEDURE dbo.load AS BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH DECLARE @n int; GOTO done; END CATCH; done:", false)]
    [InlineData("INSERT INTO dbo.tray VALUES (1); ", "CREATE TRIGGER dbo.fired ON dbo.tray AFTER INSERT AS SET XACT_ABORT OFF; BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH RETURN; END CATCH;", false)]
    [InlineData("EXEC dbo.load; ", "CREATE PROCEDURE dbo.load AS BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH RETURN 1; END CATCH;", true)]
    [InlineData("EXEC dbo.load; ", "CREATE PROCEDURE dbo.load AS BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH DECLARE @n int = 1; RETURN; END CATCH;", true)]
    [InlineData("EXEC dbo.load; ", "CREATE PROCEDURE dbo.load AS BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH PRINT 'kept'; RETURN; END CATCH;", true)]
    [InlineData("EXEC dbo.load; ", "CREATE PROCEDURE dbo.load AS BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH END CATCH; RETURN;", true)]
    public async Task An_error_a_catch_leaves_at_once_is_still_the_last_one(string run, string before, bool has) =>
        Assert.Equal((has, false), await RunAsync($"BEGIN TRAN;\nGO\n+\nGO\n{run}IF @@ERROR <> 0 ROLLBACK;\nGO\nIF @@TRANCOUNT > 0 COMMIT;", before));

    /// <summary>A <c>CONTINUE</c> goes back to the loop's test, which sets <c>@@ERROR</c> to 0 again.</summary>
    [Fact]
    public async Task A_continue_out_of_a_catch_leaves_no_error() => Assert.Equal((true, false), await RunAsync(
        "BEGIN TRAN;\nGO\n+\nGO\nDECLARE @i int = 2; WHILE @i > 0 BEGIN IF @@ERROR <> 0 ROLLBACK; SET @i -= 1; BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH CONTINUE; END CATCH; END IF @@ERROR <> 0 ROLLBACK;\nGO\nIF @@TRANCOUNT > 0 COMMIT;"));

    /// <summary>What a <c>CATCH</c> may do before it is left with <c>@@ERROR</c> still set, and what sets it to 0 again.</summary>
    [Theory]
    [InlineData("", true)]
    [InlineData("DECLARE @n int;", true)]
    [InlineData("DECLARE @t TABLE (a int);", true)]
    [InlineData("here:", true)]
    [InlineData("EXEC (N'');", true)]
    [InlineData("DECLARE @c CURSOR;", true)]
    [InlineData("SET QUOTED_IDENTIFIER ON;", true)]
    [InlineData("SET PARSEONLY OFF;", true)]
    [InlineData("SET OFFSETS SELECT OFF;", true)]
    [InlineData("SET FIPS_FLAGGER OFF;", true)]
    [InlineData("LINENO 5;", true)]
    [InlineData("WAITFOR DELAY '00:00:00';", false)]
    [InlineData("PRINT 'kept';", false)]
    [InlineData("DECLARE @n int; SELECT @n = 1;", false)]
    [InlineData("BEGIN TRAN; COMMIT;", false)]
    [InlineData("BEGIN TRAN; ROLLBACK;", false)]
    [InlineData("DECLARE @n int = 1;", false)]
    [InlineData("DECLARE @n int; SET @n = 1;", false)]
    [InlineData("IF @@TRANCOUNT > 0 ROLLBACK;", false)]
    [InlineData("WHILE 1 = 0 PRINT 'none';", false)]
    [InlineData("BEGIN TRY DECLARE @n int; END TRY BEGIN CATCH THROW; END CATCH;", false)]
    [InlineData("SET NOCOUNT ON;", false)]
    [InlineData("INSERT INTO dbo.tray SELECT 1 WHERE 1 = 0;", false)]
    [InlineData("RAISERROR ('said', 10, 1);", false)]
    public async Task What_a_catch_does_before_it_is_left_may_set_the_error_again(string first, bool isKept) =>
        Assert.Equal((!isKept, false), await RunAsync($"BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH {first} RETURN; END CATCH;\nGO\nIF @@ERROR = 0 BEGIN TRAN;\nGO\nIF @@TRANCOUNT > 0 BEGIN + COMMIT; END"));

    /// <summary>A string that ends with another number of open transactions than it began with raises error 266, whatever it leaves.</summary>
    [Theory]
    [InlineData("EXEC ('BEGIN TRAN');\nGO\n+\nGO\nCOMMIT;", true)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nEXEC ('COMMIT');", true)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nRAISERROR ('wrong', 16, 1); IF @@ERROR <> 0 ROLLBACK; ELSE COMMIT;", false)]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nRAISERROR ('wrong', 16, 1); COMMIT;", true)]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN;\nGO\n+\nGO\nTHROW 50000, 'wrong', 1;\nGO\nCOMMIT;", false)]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;", false)]
    public async Task A_script_that_raises_an_error_may_lose_its_key(string script, bool has) => Assert.Equal((has, true), await RunAsync(script));

    [GeneratedRegex("\nGO\n")]
    private static partial Regex Separator();
}
