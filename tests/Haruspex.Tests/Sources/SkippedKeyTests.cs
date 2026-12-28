using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources;

namespace Haruspex.Tests.Sources;

/// <summary>
/// A key that a folder's script adds after its table is one of the table's only where the script surely leaves it. What the server has afterwards is observed in
/// <c>SkippedKeyObservationTests</c>.
/// </summary>
public class SkippedKeyTests
{
    private static readonly string[] Added =
    [
        "ALTER TABLE dbo.g ADD CONSTRAINT k PRIMARY KEY (id);",
        "ALTER TABLE dbo.g ADD CONSTRAINT k UNIQUE (id);",
        "CREATE UNIQUE INDEX k ON dbo.g (id);",
    ];

    /// <summary>Whether the table has the key, which must be the same of each kind, with <c>+</c> in the script for the statement that adds it.</summary>
    private static bool HasKey(string script, string module = "")
    {
        var found = Added.Select(add =>
        {
            using var folder = new TempDirectory();
            folder.File("g.sql", "CREATE TABLE dbo.g (id int NOT NULL);\nGO\nCREATE TABLE dbo.tray (id int NOT NULL);\n");
            folder.File("m.sql", script.Replace("+", add, StringComparison.Ordinal));
            if (module.Length > 0)
                folder.File("z.sql", module);
            return SqlScriptFolder.Read(folder.Path).Model.FindTable(new ObjectName("dbo", "g"))!.UniqueKeys.Count == 1;
        }).Distinct().ToList();
        return Assert.Single(found);
    }

    [Theory]
    [InlineData("RETURN; +")]
    [InlineData("IF 1 = 1 RETURN; +")]
    [InlineData("BEGIN IF 1 = 1 BEGIN RETURN END END; +")]
    [InlineData("IF 1 = 1 THROW 50000, 'x', 1; +")]
    [InlineData("IF 1 = 1 GOTO done; + done:")]
    [InlineData("BEGIN TRAN; + ROLLBACK;")]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nROLLBACK;")]
    [InlineData("BEGIN TRAN; + IF 1 = 1 ROLLBACK; COMMIT;")]
    [InlineData("BEGIN TRAN; + EXEC ('ROLLBACK');")]
    [InlineData("BEGIN TRAN; +")]
    [InlineData("BEGIN TRAN; BEGIN TRAN; + COMMIT;")]
    [InlineData("BEGIN TRAN; + IF 1 = 1 RETURN; COMMIT;")]
    [InlineData("SET IMPLICIT_TRANSACTIONS ON; +")]
    [InlineData("SET NOEXEC ON; +")]
    [InlineData("SET NOEXEC ON;\nGO\n+")]
    [InlineData("SET NOEXEC, NOCOUNT ON;\nGO\n+")]
    [InlineData("SET NOEXEC ON;\nGO\nIF 1 = 1 SET NOEXEC OFF;\nGO\n+")]
    [InlineData("BEGIN TRAN; + SET NOEXEC ON; COMMIT;")]
    [InlineData("BEGIN SET NOEXEC ON; END\nGO\n+")]
    [InlineData("BEGIN TRY SET FMTONLY ON; END TRY BEGIN CATCH END CATCH\nGO\n+")]
    [InlineData("WHILE 1 = 1 BEGIN SET NOEXEC ON; BREAK; END\nGO\n+")]
    [InlineData("IF 1 = 1 SET NOEXEC ON; ELSE SET NOEXEC ON;\nGO\n+")]
    [InlineData("SET NOEXEC ON;\nGO\nSET NOEXEC OFF; SET PARSEONLY ON;\nGO\nSET PARSEONLY OFF;\nGO\n+")]
    [InlineData("IF 1 = 1 RETURN; SET NOEXEC ON;\nGO\nBEGIN TRAN;\nGO\nSET NOEXEC OFF;\nGO\n+")]
    [InlineData("SET NOEXEC ON; SET PARSEONLY ON;\nGO\nSET PARSEONLY OFF;\nGO\nBEGIN TRAN;\nGO\nSET NOEXEC OFF;\nGO\n+")]
    [InlineData("SET FMTONLY ON; +")]
    [InlineData("SET SHOWPLAN_ALL ON;\nGO\n+")]
    [InlineData("SET SHOWPLAN_TEXT ON;\nGO\n+")]
    [InlineData("SET SHOWPLAN_XML ON;\nGO\n+")]
    [InlineData("SET PARSEONLY ON;\nGO\n+")]
    [InlineData("+ SET PARSEONLY ON;")]
    [InlineData("+ IF 1 = 0 SET PARSEONLY ON;")]
    [InlineData("IF 1 = 0 SET PARSEONLY ON;\nGO\n+")]
    [InlineData("IF 1 = 0 SET PARSEONLY OFF; SET PARSEONLY ON; +")]
    [InlineData("RETURN; SET PARSEONLY ON;\nGO\n+")]
    [InlineData("BEGIN TRAN; +\nGO\nSET PARSEONLY ON; COMMIT;")]
    public void A_key_the_script_may_not_leave_is_no_key(string script) => Assert.False(HasKey(script));

    [Theory]
    [InlineData("+")]
    [InlineData("+ RETURN;")]
    [InlineData("RETURN;\nGO\n+")]
    [InlineData("BEGIN TRAN; + COMMIT;")]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nCOMMIT;")]
    [InlineData("BEGIN TRAN; BEGIN TRAN; + COMMIT; COMMIT;")]
    [InlineData("+ BEGIN TRAN; ROLLBACK;")]
    [InlineData("BEGIN TRAN; ROLLBACK; +")]
    [InlineData("BEGIN TRAN; ROLLBACK; BEGIN TRAN; + COMMIT;")]
    [InlineData("SET NOEXEC ON;\nGO\nSET NOEXEC OFF;\nGO\n+")]
    [InlineData("+ SET NOEXEC ON;")]
    [InlineData("SET SHOWPLAN_XML ON;\nGO\nSET SHOWPLAN_XML OFF;\nGO\n+")]
    [InlineData("SET PARSEONLY ON;\nGO\nSET PARSEONLY OFF; +")]
    [InlineData("SET PARSEONLY ON;\nGO\n+ SET PARSEONLY OFF;")]
    [InlineData("SET PARSEONLY ON;\nGO\nIF 1 = 0 SET PARSEONLY OFF;\nGO\n+")]
    [InlineData("+ SET PARSEONLY ON; SET PARSEONLY OFF;")]
    [InlineData("+\nGO\nSET PARSEONLY ON;")]
    [InlineData("IF 1 = 0 SET NOEXEC ON;\nGO\n+")]
    [InlineData("SET PARSEONLY ON;\nGO\nRETURN; SET PARSEONLY OFF;\nGO\n+")]
    [InlineData("EXEC ('SET PARSEONLY ON');\nGO\n+")]
    [InlineData("IF 1 = 0 SET FMTONLY ON;\nGO\n+")]
    [InlineData("BEGIN TRY SELECT 1; END TRY BEGIN CATCH SET NOEXEC ON; END CATCH\nGO\n+")]
    [InlineData("USE master;\nGO\n+")]
    [InlineData("SET XACT_ABORT, NOCOUNT ON; +")]
    public void A_key_the_script_surely_leaves_is_the_tables(string script) => Assert.True(HasKey(script));

    /// <summary>
    /// A <c>COMMIT</c> or a <c>ROLLBACK</c> under a guard whose answer follows from an open transaction, or from a script that raises no error. What the server has after each
    /// is observed in <c>GuardedCommitObservationTests</c>.
    /// </summary>
    [Theory]
    [InlineData("BEGIN TRAN; + IF @@ERROR = 0 COMMIT; ELSE ROLLBACK;")]
    [InlineData("BEGIN TRAN; + IF @@ERROR <> 0 ROLLBACK; ELSE COMMIT;")]
    [InlineData("BEGIN TRAN; + IF NOT (@@ERROR <> 0) COMMIT; ELSE ROLLBACK;")]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("BEGIN TRAN; + IF @@TRANCOUNT >= 1 COMMIT;")]
    [InlineData("BEGIN TRAN; + IF @@TRANCOUNT <> 0 COMMIT;")]
    [InlineData("BEGIN TRAN; + IF 0 < @@TRANCOUNT COMMIT;")]
    [InlineData("BEGIN TRAN; + IF @@TRANCOUNT = 0 PRINT 'none'; ELSE COMMIT;")]
    [InlineData("BEGIN TRAN; + IF 1 <= @@TRANCOUNT COMMIT;")]
    [InlineData("BEGIN TRAN; + IF 1 > @@TRANCOUNT PRINT 'none'; ELSE COMMIT;")]
    [InlineData("BEGIN TRAN; + IF 0 >= @@TRANCOUNT PRINT 'none'; ELSE COMMIT;")]
    [InlineData("BEGIN TRAN; + IF @@TRANCOUNT > 0 BEGIN PRINT 'done'; COMMIT; END ELSE PRINT 'failed';")]
    [InlineData("IF @@TRANCOUNT = 0 BEGIN TRAN;\nGO\n+\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("BEGIN TRAN; + IF @@ERROR <> 0 AND @@TRANCOUNT > 0 ROLLBACK;\nGO\nCOMMIT;")]
    [InlineData("BEGIN TRAN; + IF XACT_STATE() = 1 COMMIT;")]
    [InlineData("BEGIN TRAN; + IF XACT_STATE() <> 0 COMMIT;")]
    [InlineData("BEGIN TRAN; + IF XACT_STATE() = -1 ROLLBACK; IF XACT_STATE() = 1 COMMIT;")]
    [InlineData("BEGIN TRAN; BEGIN TRAN; + IF @@TRANCOUNT > 0 COMMIT; IF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("BEGIN TRAN; BEGIN TRAN; + WHILE @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("BEGIN TRAN; BEGIN TRAN; + WHILE @@TRANCOUNT > 0 BEGIN PRINT 'one'; COMMIT; END")]
    [InlineData("BEGIN TRAN; + BEGIN COMMIT; END")]
    [InlineData("BEGIN TRAN; +\nGO\nBEGIN TRY COMMIT; END TRY BEGIN CATCH ROLLBACK; THROW; END CATCH;")]
    [InlineData("BEGIN TRAN; +\nGO\nBEGIN TRY COMMIT; END TRY BEGIN CATCH ROLLBACK; RAISERROR ('failed', 16, 1); END CATCH;")]
    [InlineData("BEGIN TRY BEGIN TRAN; COMMIT; END TRY BEGIN CATCH ROLLBACK; THROW; END CATCH;\nGO\n+")]
    [InlineData("BEGIN TRAN; + RAISERROR ('done', 10, 1) WITH NOWAIT; IF @@ERROR <> 0 ROLLBACK; ELSE COMMIT;")]
    [InlineData("BEGIN TRAN; + IF 1 = 0 RAISERROR ('wrong', 16, 1); IF @@ERROR <> 0 ROLLBACK; ELSE COMMIT;")]
    [InlineData("BEGIN TRAN; + EXEC dbo.load; IF @@ERROR <> 0 ROLLBACK; ELSE COMMIT;")]
    [InlineData("BEGIN TRAN; ROLLBACK; + RAISERROR ('wrong', 16, 1);")]
    public void A_key_committed_under_a_guard_that_surely_holds_is_the_tables(string script) => Assert.True(HasKey(script));

    [Theory]
    [InlineData("BEGIN TRAN; BEGIN TRAN; + IF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("BEGIN TRAN; BEGIN TRAN; + ROLLBACK; IF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("BEGIN TRAN; + IF @@TRANCOUNT > 1 COMMIT;")]
    [InlineData("BEGIN TRAN; + IF @@TRANCOUNT = 1 COMMIT;")]
    [InlineData("BEGIN TRAN; + IF @@TRANCOUNT > 0 ROLLBACK;")]
    [InlineData("BEGIN TRAN; + IF @@ERROR = 0 ROLLBACK; ELSE COMMIT;")]
    [InlineData("BEGIN TRAN; + IF 1 = 1 COMMIT;")]
    [InlineData("BEGIN TRAN; + DECLARE @ok bit = 0; IF @ok = 1 COMMIT; ELSE ROLLBACK;")]
    [InlineData("BEGIN TRAN; + DECLARE @ok bit = 0; IF @@TRANCOUNT > 0 AND @ok = 1 COMMIT;")]
    [InlineData("BEGIN TRAN; + IF EXISTS (SELECT 1 FROM #failed) ROLLBACK;\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("BEGIN TRAN; + IF 1 = 1 RETURN; IF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("BEGIN TRAN; + RAISERROR ('wrong', 16, 1); IF @@ERROR <> 0 ROLLBACK; ELSE COMMIT;")]
    [InlineData("BEGIN TRAN; + RAISERROR ('wrong', 16, 1); COMMIT;")]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN; + THROW 50000, 'wrong', 1;\nGO\nCOMMIT;")]
    [InlineData("BEGIN TRAN; RAISERROR ('wrong', 16, 1); + COMMIT;")]
    [InlineData("BEGIN TRAN; RAISERROR ('wrong', 16, 1);\nGO\n+\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("THROW 50000, 'wrong', 1; +")]
    [InlineData("BEGIN TRAN; + RAISERROR ('said', 0, 1) WITH SETERROR; COMMIT;")]
    [InlineData("BEGIN TRAN; + BEGIN RAISERROR ('wrong', 16, 1); END\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("BEGIN TRAN; + RAISERROR ('said', 0, 1) WITH SETERROR; IF @@ERROR <> 0 ROLLBACK; ELSE COMMIT;")]
    [InlineData("BEGIN TRAN; + EXEC ('RAISERROR (''said'', 0, 1) WITH SETERROR'); IF @@ERROR <> 0 ROLLBACK; ELSE COMMIT;")]
    [InlineData("BEGIN TRAN; +\nGO\nBEGIN TRY SELECT 1; COMMIT; END TRY BEGIN CATCH ROLLBACK; END CATCH;")]
    [InlineData("BEGIN TRAN; +\nGO\nBEGIN TRY SELECT 1; COMMIT; END TRY BEGIN CATCH PRINT 'failed'; END CATCH;")]
    [InlineData("BEGIN TRAN; +\nGO\nBEGIN TRY COMMIT; END TRY BEGIN CATCH ROLLBACK; IF 1 = 1 RETURN; THROW; END CATCH;")]
    [InlineData("BEGIN TRAN; +\nGO\nBEGIN TRY COMMIT; END TRY BEGIN CATCH ROLLBACK; RAISERROR ('said', 10, 1); END CATCH;")]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN; +\nGO\nBEGIN TRY SELECT 1; END TRY BEGIN CATCH END CATCH; IF XACT_STATE() = 1 COMMIT; ELSE ROLLBACK;")]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN; +\nGO\nEXEC dbo.load; IF XACT_STATE() = 1 COMMIT; ELSE ROLLBACK;")]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN; +\nGO\nDECLARE @i int = 2; WHILE @i > 0 BEGIN IF XACT_STATE() = -1 ROLLBACK; EXEC dbo.load; SET @i -= 1; END\nGO\nCOMMIT;")]
    [InlineData("SET IMPLICIT_TRANSACTIONS ON;\nGO\n+\nGO\nCOMMIT;")]
    [InlineData("BEGIN TRAN; + SAVE TRAN x; ROLLBACK TRAN x; COMMIT;")]
    [InlineData("EXEC ('BEGIN TRAN');\nGO\n+\nGO\nCOMMIT;")]
    [InlineData("BEGIN TRAN; + EXEC ('COMMIT');")]
    [InlineData("WHILE @@TRANCOUNT < 2 BEGIN TRAN;\nGO\n+\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    public void A_key_whose_commit_no_guard_makes_sure_is_no_key(string script) => Assert.False(HasKey(script));

    /// <summary>
    /// A <c>CATCH</c> that keeps an error to itself: a guard in it, or that runs after it, is taken by what the error left, though no error reaches the script's caller
    /// (<c>GuardedCommitObservationTests</c>).
    /// </summary>
    [Theory]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH IF @@ERROR <> 0 ROLLBACK; END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH IF XACT_STATE() = -1 ROLLBACK; END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH IF XACT_STATE() <> 1 ROLLBACK; END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH ROLLBACK; THROW; END CATCH; END TRY BEGIN CATCH PRINT 'kept'; END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH ROLLBACK; RAISERROR ('again', 16, 1); END CATCH; END TRY BEGIN CATCH PRINT 'kept'; END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY BEGIN TRY BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH ROLLBACK; THROW; END CATCH; END TRY BEGIN CATCH THROW; END CATCH; END TRY BEGIN CATCH PRINT 'kept'; END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN;\nGO\n+\nGO\nDECLARE @i int = 2; WHILE @i > 0 BEGIN IF XACT_STATE() = -1 ROLLBACK; IF @i = 2 BEGIN BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH END CATCH; END SET @i -= 1; END\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN;\nGO\n+\nGO\nDECLARE @i int = 0; again: IF XACT_STATE() = -1 ROLLBACK; IF @i = 0 BEGIN SET @i = 1; BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH END CATCH; GOTO again; END\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN;\nGO\n+\nGO\nDECLARE @i int = 3; a: IF XACT_STATE() = -1 ROLLBACK; b: SET @i -= 1; IF @i = 0 GOTO a; IF @i > 0 BEGIN BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH END CATCH; GOTO b; END\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH RETURN; END CATCH;\nGO\nIF @@ERROR <> 0 ROLLBACK;\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH DECLARE @n int; BEGIN GOTO done; END END CATCH; done: IF @@ERROR <> 0 ROLLBACK;\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nWHILE 1 = 1 BEGIN BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH BREAK; END CATCH; END IF @@ERROR <> 0 ROLLBACK;\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nEXEC ('BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH RETURN; END CATCH;'); IF @@ERROR <> 0 ROLLBACK;\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    public void A_key_that_a_guard_on_a_kept_error_may_take_back_is_no_key(string script) => Assert.False(HasKey(script));

    [Theory]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH END CATCH; IF @@ERROR <> 0 ROLLBACK; ELSE COMMIT;")]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH PRINT 'kept'; RETURN; END CATCH;\nGO\nIF @@ERROR <> 0 ROLLBACK;\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH IF 1 = 0 PRINT 'none'; GOTO done; END CATCH; done: IF @@ERROR <> 0 ROLLBACK;\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY BEGIN TRY SELECT 1; END TRY BEGIN CATCH ROLLBACK; THROW; END CATCH; END TRY BEGIN CATCH THROW; END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN;\nGO\n+\nGO\nIF XACT_STATE() = -1 ROLLBACK; BEGIN TRY SELECT 1; END TRY BEGIN CATCH END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    [InlineData("SET XACT_ABORT ON; BEGIN TRAN;\nGO\n+\nGO\nDECLARE @i int = 2; WHILE @i > 0 BEGIN IF XACT_STATE() = -1 ROLLBACK; SET @i -= 1; END BEGIN TRY SELECT 1; END TRY BEGIN CATCH END CATCH;\nGO\nIF @@TRANCOUNT > 0 COMMIT;")]
    public void A_key_that_no_kept_error_takes_back_is_the_tables(string script) => Assert.True(HasKey(script));

    /// <summary>A module that leaves its <c>CATCH</c> at once leaves the error's number, unless something sets <c>@@ERROR</c> again first.</summary>
    [Theory]
    [InlineData("EXEC dbo.load; ", "CREATE PROCEDURE dbo.load AS BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH RETURN; END CATCH;", false)]
    [InlineData("EXEC dbo.load; ", "CREATE PROCEDURE dbo.load AS BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH DECLARE @n int; GOTO done; END CATCH; done:", false)]
    [InlineData("INSERT INTO dbo.tray VALUES (1); ", "CREATE TRIGGER dbo.fired ON dbo.tray AFTER INSERT AS SET XACT_ABORT OFF; BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH RETURN; END CATCH;", false)]
    [InlineData("EXEC dbo.load; ", "CREATE PROCEDURE dbo.load AS BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH RETURN 1; END CATCH;", true)]
    [InlineData("EXEC dbo.load; ", "CREATE PROCEDURE dbo.load AS BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH DECLARE @n int = 1; RETURN; END CATCH;", true)]
    [InlineData("EXEC dbo.load; ", "CREATE PROCEDURE dbo.load AS BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH PRINT 'kept'; RETURN; END CATCH;", true)]
    [InlineData("EXEC dbo.load; ", "CREATE PROCEDURE dbo.load AS BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH BEGIN TRAN; COMMIT; RETURN; END CATCH;", true)]
    [InlineData("EXEC dbo.load; ", "CREATE PROCEDURE dbo.load AS BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH END CATCH; RETURN;", true)]
    public void A_module_that_leaves_its_catch_at_once_leaves_the_error(string run, string module, bool hasKey)
    {
        Assert.Equal(hasKey, HasKey($"BEGIN TRAN;\nGO\n+\nGO\n{run}IF @@ERROR <> 0 ROLLBACK;\nGO\nIF @@TRANCOUNT > 0 COMMIT;", module));
        Assert.True(HasKey($"BEGIN TRAN;\nGO\n+\nGO\n{run}IF @@TRANCOUNT > 0 COMMIT;", module));
    }

    /// <summary>What a <c>CATCH</c> may do before it is left with <c>@@ERROR</c> still set, and what sets it to 0 again.</summary>
    [Theory]
    [InlineData("DECLARE @t TABLE (a int);", false)]
    [InlineData("here:", false)]
    [InlineData("EXEC (N'');", false)]
    [InlineData("EXEC dbo.load;", false)]
    [InlineData("BEGIN DECLARE @n int; END", false)]
    [InlineData("SET QUOTED_IDENTIFIER ON;", false)]
    [InlineData("SET PARSEONLY OFF;", false)]
    [InlineData("SET OFFSETS SELECT OFF;", false)]
    [InlineData("SET FIPS_FLAGGER OFF;", false)]
    [InlineData("LINENO 5;", false)]
    [InlineData("DECLARE @c CURSOR;", false)]
    [InlineData("SET NOCOUNT ON;", false)]
    [InlineData("BEGIN PRINT 'kept'; END", true)]
    [InlineData("IF 1 = 0 PRINT 'none';", true)]
    [InlineData("WHILE 1 = 0 PRINT 'none';", true)]
    [InlineData("WAITFOR DELAY '00:00:00';", true)]
    [InlineData("RAISERROR ('said', 10, 1);", true)]
    [InlineData("DECLARE @n int; SET @n = 1;", true)]
    [InlineData("DECLARE @n int; SELECT @n = 1;", true)]
    [InlineData("INSERT INTO dbo.tray SELECT 1 WHERE 1 = 0;", true)]
    [InlineData("IF @@TRANCOUNT = 0 PRINT 'none'; ELSE PRINT 'open';", true)]
    [InlineData("BEGIN TRY DECLARE @n int; END TRY BEGIN CATCH THROW; END CATCH;", true)]
    public void What_a_catch_does_before_it_is_left_may_set_the_error_again(string first, bool hasKey) => Assert.Equal(
        hasKey,
        HasKey($"BEGIN TRAN;\nGO\n+\nGO\nBEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH {first} RETURN; END CATCH;\nGO\nIF @@ERROR <> 0 ROLLBACK;\nGO\nCOMMIT;"));

    /// <summary>A module that doesn't parse may leave the error where its text has the words for it.</summary>
    [Theory]
    [InlineData("CREATE PROCEDURE dbo.load AS BEGIN TRY SELECT FROM; END TRY BEGIN CATCH RETURN; END CATCH;", false)]
    [InlineData("CREATE PROCEDURE dbo.load AS BEGIN TRY SELECT FROM; END TRY BEGIN CATCH GOTO done; END CATCH; done:", false)]
    [InlineData("CREATE PROCEDURE dbo.load AS WHILE 1 = 1 BEGIN BEGIN TRY SELECT FROM; END TRY BEGIN CATCH BREAK; END CATCH; END", false)]
    [InlineData("CREATE PROCEDURE dbo.load AS BEGIN TRY SELECT FROM; END TRY BEGIN CATCH END CATCH;", true)]
    [InlineData("CREATE PROCEDURE dbo.load AS SELECT FROM; RETURN;", true)]
    public void A_module_that_does_not_parse_leaves_the_error_by_its_words(string module, bool hasKey) =>
        Assert.Equal(hasKey, HasKey("BEGIN TRAN;\nGO\n+\nGO\nIF @@ERROR <> 0 ROLLBACK;\nGO\nCOMMIT;", module));

    /// <summary>What a module does to <c>@@ERROR</c> without an error counts wherever it is, since a trigger that nothing names may fire.</summary>
    [Theory]
    [InlineData("CREATE PROCEDURE dbo.load AS RAISERROR ('said', 0, 1) WITH SETERROR;")]
    [InlineData("CREATE TRIGGER dbo.fired ON dbo.tray AFTER INSERT AS RAISERROR ('said', 0, 1) WITH NOWAIT, SETERROR;")]
    public void A_module_that_sets_the_error_leaves_a_commit_that_rests_on_it_in_doubt(string module)
    {
        Assert.False(HasKey("BEGIN TRAN; + IF @@ERROR = 0 COMMIT;", module));
        Assert.False(HasKey("BEGIN TRAN; SELECT 1; IF @@ERROR = 0 COMMIT;\nGO\n+", module));
        Assert.False(HasKey("BEGIN TRAN; + IF @@ERROR <> 0 ROLLBACK;\nGO\nCOMMIT;", module));
        Assert.True(HasKey("BEGIN TRAN; + IF @@TRANCOUNT > 0 COMMIT;", module));
        Assert.True(HasKey("BEGIN TRAN; + COMMIT;", module));
    }

    /// <summary>A procedure or a trigger counts as it does for a check validated again (<c>UndoneValidationTests</c>).</summary>
    [Theory]
    [InlineData("EXEC dbo.load; +", "SET IMPLICIT_TRANSACTIONS ON; SELECT id FROM dbo.tray;", false)]
    [InlineData("BEGIN TRAN; + EXEC dbo.load; COMMIT;", "ROLLBACK; BEGIN TRAN;", false)]
    [InlineData("BEGIN TRAN; EXEC dbo.load; + COMMIT;", "SELECT id FROM dbo.tray;", true)]
    [InlineData("+ EXEC dbo.load;", "ROLLBACK;", true)]
    [InlineData("EXEC dbo.load; +", "BEGIN TRAN; SELECT id FROM dbo.tray; COMMIT;", true)]
    public void A_key_a_procedure_may_undo_is_no_key(string script, string body, bool has) => Assert.Equal(has, HasKey(script, $"CREATE PROCEDURE dbo.load AS {body}"));

    private const string Fires = "INSERT INTO dbo.tray VALUES (1);\nGO\n";
    private const string Trigger = "\nGO\nCREATE TRIGGER dbo.fired ON dbo.tray AFTER INSERT AS EXEC dbo.load;";
    private const string Procedure = "\nGO\nCREATE PROCEDURE dbo.load AS BEGIN TRAN; SELECT id FROM dbo.tray; COMMIT;";

    private const string OpensInstead = "\nGO\nCREATE TRIGGER dbo.fired ON dbo.seen INSTEAD OF INSERT AS BEGIN TRAN;";
    private const string Opens = "\nGO\nCREATE TRIGGER dbo.fired ON dbo.tray AFTER INSERT AS BEGIN TRAN;";

    /// <summary>A module that the script creates after the key, and after the <c>COMMIT</c> of its transaction, was not there to undo it.</summary>
    [Theory]
    [InlineData($"{Fires}+{Trigger}{Procedure}")]
    [InlineData($"BEGIN TRAN;\nGO\n+\nGO\n{Fires}COMMIT;{Trigger}{Procedure}")]
    [InlineData($"{Fires}+\nGO\nDROP TABLE #t;{Trigger}{Procedure}")]
    [InlineData($"DROP TABLE dbo.other;\nGO\n{Fires}+{Trigger}{Procedure}")]
    [InlineData($"{Fires}+{Opens}")]
    [InlineData($"IF @@ERROR <> 0 SET NOEXEC ON;\nGO\n{Fires}+{Opens}")]
    [InlineData($"USE here;\nGO\n{Fires}+{Opens}")]
    [InlineData($"WHILE @@TRANCOUNT > 5 BEGIN SET NOCOUNT ON; IF @@ERROR <> 0 SET NOEXEC ON; END\nGO\n{Fires}+{Opens}")]
    [InlineData($"IF @@ERROR <> 0 SET NOEXEC ON;\nGO 2\n{Fires}+{Opens}")]
    [InlineData($"{Fires}+\nGO\nIF @@ERROR <> 0 SET NOEXEC ON;\nGO\nSET NOEXEC OFF;{Opens}")]
    [InlineData($"DROP TRIGGER dbo.fired;\nGO\n{Fires}+{Trigger}{Procedure}")]
    [InlineData($"DECLARE @s nvarchar(99) = N'DROP TABLE old.other'; EXEC (@s);\nGO\n{Fires}+{Trigger}{Procedure}")]
    [InlineData($"DECLARE @s nvarchar(99) = CONCAT(N'DROP FUNCTION ', N'dbo.seen'); EXEC (@s);\nGO\n{Fires}+{Trigger}{Procedure}")]
    [InlineData($"DROP PROCEDURE dbo.other;\nGO\n{Fires}+{Trigger}{Procedure}")]
    [InlineData($"ALTER TABLE dbo.other DROP CONSTRAINT k;\nGO\n{Fires}+{Trigger}{Procedure}")]
    [InlineData($"EXEC sp_rename 'dbo.other', 'h';\nGO\n{Fires}+{Trigger}{Procedure}")]
    [InlineData($"ALTER SCHEMA old TRANSFER dbo.other;\nGO\n{Fires}+{Trigger}{Procedure}")]
    [InlineData($"EXEC sp_executesql N'DROP TABLE dbo.other';\nGO\n{Fires}+{Trigger}{Procedure}")]
    [InlineData($"DECLARE @s nvarchar(99) = N'DROP TABLE dbo.other;'; EXEC (@s);\nGO\n{Fires}+{Trigger}{Procedure}")]
    [InlineData($"EXEC ('DROP DATABASE spare');\nGO\n{Fires}+{Trigger}{Procedure}")]
    public void A_module_created_after_the_key_leaves_it(string script) => Assert.True(HasKey(script));

    [Theory]
    [InlineData($"SELECT 1;{Trigger}{Procedure}\nGO\n{Fires}+")]
    [InlineData($"BEGIN TRAN;\nGO\n+\nGO\n{Fires}SELECT 1;{Trigger}{Procedure}\nGO\nCOMMIT;")]
    [InlineData($"DROP TRIGGER dbo.fired;\nGO\n{Fires}+{Opens}")]
    [InlineData($"DROP PROCEDURE dbo.load; DROP TRIGGER dbo.fired;\nGO\n{Fires}+{Trigger}{Procedure}")]
    [InlineData($"EXEC ('DROP TRIGGER dbo.fired');\nGO\n{Fires}+{Opens}")]
    [InlineData($"{Fires}+\nGO\nCREATE OR ALTER TRIGGER dbo.fired ON dbo.tray AFTER INSERT AS BEGIN TRAN;")]
    [InlineData($"{Fires}+\nGO\nALTER TRIGGER dbo.fired ON dbo.tray AFTER INSERT AS BEGIN TRAN;")]
    [InlineData($"{Fires}+\nGO\nSET NOEXEC ON;\nGO\nCREATE TRIGGER dbo.fired ON dbo.tray AFTER INSERT AS BEGIN TRAN;")]
    [InlineData($"DROP TABLE IF EXISTS dbo.g;\nGO\n{Fires}+{Trigger}{Procedure}")]
    [InlineData($"{Fires}+\nGO\nIF OBJECT_ID('dbo.fired') IS NOT NULL SET NOEXEC ON;{Opens}\nGO\nSET NOEXEC OFF;")]
    [InlineData($"{Fires}+\nGO\nUSE elsewhere;{Opens}")]
    [InlineData($"{Fires}+\nGO\nIF 1 = 1 USE elsewhere;\nGO\nUSE here;{Opens}")]
    [InlineData($"{Fires}IF @@TRANCOUNT > 5 SET NOEXEC ON; +\nGO 2{Opens}\nGO\nSET NOEXEC OFF;")]
    [InlineData($"{Fires}a: IF @@TRANCOUNT > 5 SET NOEXEC ON; + IF @@TRANCOUNT > 0 GOTO a;{Opens}\nGO\nSET NOEXEC OFF;")]
    [InlineData($"INSERT INTO dbo.seen VALUES (1);\nGO\n+\nGO\nDROP VIEW dbo.seen;\nGO\nCREATE VIEW dbo.seen AS SELECT id FROM dbo.tray;{OpensInstead}")]
    [InlineData($"INSERT INTO dbo.seen VALUES (1);\nGO\n+\nGO\nDECLARE @s nvarchar(99) = CONCAT(N'DROP VIEW ', N'dbo.seen'); EXEC (@s);{OpensInstead}")]
    [InlineData($"DROP TABLE IF EXISTS G;\nGO\n{Fires}+{Trigger}{Procedure}")]
    [InlineData($"DROP TABLE [$(Schema)].g;\nGO\n{Fires}+{Trigger}{Procedure}")]
    [InlineData($"{Fires}+\nGO\nDROP TABLE dbo.tray;{Opens}")]
    [InlineData($"DECLARE @s nvarchar(99) = N'DROP TABLE dbo.g'; EXEC (@s);\nGO\n{Fires}+{Opens}")]
    [InlineData($"DECLARE @s nvarchar(99) = CONCAT(N'DROP TRIGGER ', N'dbo.fired'); EXEC (@s);\nGO\n{Fires}+{Opens}")]
    [InlineData($"ALTER TABLE dbo.g DROP CONSTRAINT IF EXISTS k;\nGO\n{Fires}+{Trigger}{Procedure}")]
    [InlineData($"DROP INDEX IF EXISTS k ON dbo.g;\nGO\n{Fires}+{Trigger}{Procedure}")]
    [InlineData($"CREATE INDEX i ON dbo.g (id) WITH (DROP_EXISTING = ON);\nGO\n{Fires}+{Trigger}{Procedure}")]
    [InlineData($"DROP SCHEMA old;\nGO\n{Fires}+{Trigger}{Procedure}")]
    [InlineData($"EXEC sp_rename 'dbo.g', 'h';\nGO\n{Fires}+{Trigger}{Procedure}")]
    [InlineData($"ALTER SCHEMA old TRANSFER dbo.g;\nGO\n{Fires}+{Trigger}{Procedure}")]
    [InlineData($"EXEC sp_executesql N'DROP TABLE dbo.g';\nGO\n{Fires}+{Trigger}{Procedure}")]
    [InlineData($"DECLARE @s nvarchar(99) = CONCAT(N'DROP TABLE ', N'dbo.other'); EXEC (@s);\nGO\n{Fires}+{Trigger}{Procedure}")]
    [InlineData($"DECLARE @s nvarchar(99) = N'DROP TABLE dbo.g;'; EXEC (@s);\nGO\n{Fires}+{Trigger}{Procedure}")]
    [InlineData($"EXEC sp_MSforeachtable 'DROP TABLE ?';\nGO\n{Fires}+{Trigger}{Procedure}")]
    [InlineData($"EXEC ('SELECT FROM WHERE');\nGO\n{Fires}+{Trigger}{Procedure}")]
    public void A_module_that_may_have_been_there_before_the_key_counts(string script) => Assert.False(HasKey(script));

    [Theory]
    [InlineData("CREATE TRIGGER dbo.fired ON dbo.tray AFTER INSERT AS BEGIN TRAN;", false)]
    [InlineData("CREATE PROCEDURE dbo.other AS SELECT id FROM dbo.tray;", true)]
    [InlineData("DROP TABLE IF EXISTS dbo.other;", true)]
    [InlineData("DROP TABLE IF EXISTS dbo.g;", false)]
    [InlineData("SELECT FROM WHERE;", true)]
    [InlineData("SELECT FROM WHERE; DROP FUNCTION dbo.seen;", true)]
    [InlineData("SELECT FROM WHERE; DROP VIEW dbo.seen;", false)]
    [InlineData("SELECT FROM WHERE; DROP TABLE dbo.other;", false)]
    [InlineData("SELECT FROM $(Words) WHERE;", false)]
    [InlineData("/* SELECT * FROM $(Words); */\n:r .\\more\\rows.sql\nGO\n-- DROP TABLE dbo.g\n", true)]
    [InlineData(":r .\\more\\rows.sql\nGO\nDROP TABLE dbo.g;\n", false)]
    [InlineData("/* SELECT * FROM $(Words); DROP TABLE dbo.g; */ SELECT FROM WHERE; -- DROP TABLE dbo.g", true)]
    [InlineData("CREATE PROCEDURE dbo.other AS DROP TABLE #work;", true)]
    [InlineData("CREATE PROCEDURE dbo.other AS DROP TABLE dbo.other_tray;", true)]
    [InlineData("CREATE PROCEDURE dbo.other AS DROP TABLE dbo.g;", false)]
    [InlineData("CREATE PROCEDURE dbo.other AS DROP TABLE g;", false)]
    public void What_another_script_does_may_come_before_the_key(string other, bool has) =>
        Assert.Equal(has, HasKey($"{Fires}+{Trigger}{Procedure}", other));

    /// <summary>A procedure of another script, which this one may run before its <c>CREATE</c>.</summary>
    [Theory]
    [InlineData("DROP TRIGGER dbo.fired;", false)]
    [InlineData("DROP TABLE dbo.tray;", false)]
    [InlineData("DROP TRIGGER dbo.other;", true)]
    public void A_module_that_another_scripts_procedure_drops_may_have_been_there(string body, bool has) =>
        Assert.Equal(has, HasKey($"{Fires}+\nGO\nEXEC dbo.clean;{Opens}", $"CREATE PROCEDURE dbo.clean AS {body}"));

    /// <summary>Read as one database, a procedure of WideWorldImporters drops a table of its own, which is none of AdventureWorks'.</summary>
    [Fact]
    public void A_project_that_drops_other_tables_keeps_its_keys()
    {
        var databases = Path.Combine(RepositoryPaths.Root, "tests", "corpus", "sql-server-samples", "samples", "databases");

        var alone = Keys(Path.Combine(databases, "adventure-works"));

        Assert.Equal(129, alone.Count);
        Assert.Empty(alone.Except(Keys(databases)));

        static List<(ObjectName, string?)> Keys(string folder) => [.. SqlScriptFolder.Read(folder).Model.Tables.SelectMany(t => t.UniqueKeys.Select(k => (t.Name, k.Name)))];
    }
}
