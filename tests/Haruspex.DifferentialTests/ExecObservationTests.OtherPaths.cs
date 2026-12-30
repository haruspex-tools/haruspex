namespace Haruspex.DifferentialTests;

// A callee held to a WITH RESULT SETS, or run by INSERT … EXEC, may take a path no direct call takes, and send a set no direct call sends. So results declared
// for it, which say what a direct call returns, say nothing of such a call (decision 0287).
public partial class ExecObservationTests
{
    private const string Coarse = "SELECT i.coarse AS v FROM dbo.obs_item AS i; ";
    private const string Rounded = "EXEC (N'SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; SET NUMERIC_ROUNDABORT ON; SELECT i.fine AS v FROM dbo.obs_item AS i UNION ALL SELECT i.coarse FROM dbo.obs_item AS i'); ";
    private const string TwoCoarse = "(v decimal(38,5) NOT NULL), (w decimal(38,5) NOT NULL)";

    private static string[] Items(params string[] procedures) =>
        ["CREATE TABLE dbo.obs_item (fine decimal(20,10) NOT NULL, coarse decimal(38,5) NOT NULL); INSERT dbo.obs_item VALUES (0.0000000001, 1);", .. procedures];

    [Theory]
    [InlineData("SELECT 1 AS a, 2 AS b; ", "a,b: 1,2 | v: 1.00000", "w: null;1.00000")]
    [InlineData("SELECT CAST('<a/>' AS xml) AS a; ", "a: <a /> | v: 1.00000", "w: null;1.00000")]
    [InlineData("SELECT CAST(NULL AS decimal(9,0)) AS a; ", "a: null | v: 1.00000", "v:  | w: null;1.00000")]
    public async Task A_refused_set_sends_the_callee_down_a_path_no_direct_call_takes(string first, string directly, string held)
    {
        // The refused set, or value, sends dbo.obs_body into its CATCH, whose rounded query lets a NULL through the second set's NOT NULL (decision 0268).
        var setup = Items(
            $"CREATE PROCEDURE dbo.obs_body AS BEGIN TRY {first}{Coarse}END TRY BEGIN CATCH {Rounded}END CATCH;",
            "CREATE PROCEDURE dbo.obs_middle AS EXEC dbo.obs_body;");

        Assert.Equal(directly, (await Run(setup, "EXEC dbo.obs_body;")).ToString());
        Assert.Equal(held, (await Run(setup, $"EXEC dbo.obs_body WITH RESULT SETS ({TwoCoarse});")).ToString());
        Assert.Equal(held, (await Run(setup, $"EXEC dbo.obs_middle WITH RESULT SETS ({TwoCoarse});")).ToString());
    }

    [Theory]
    [InlineData("SET STATISTICS XML ON")]
    [InlineData("SET STATISTICS PROFILE ON")]
    public async Task A_statement_refused_only_under_a_declaration_sends_the_catch_s_set_first(string statement)
    {
        // 11543, before any set is sent. Called directly, the statement runs, and the CATCH doesn't.
        string[] setup = [
            $"CREATE PROCEDURE dbo.obs_body AS BEGIN TRY {statement}; {statement.Replace(" ON", " OFF", StringComparison.Ordinal)}; SELECT 'sent' AS c; END TRY BEGIN CATCH SELECT CONCAT('caught ', ERROR_NUMBER()) AS c; END CATCH;",
        ];

        Assert.EndsWith("c: sent", (await Run(setup, "EXEC dbo.obs_body;")).ToString(), StringComparison.Ordinal);
        Assert.Equal("c: caught 11543", (await Run(setup, "EXEC dbo.obs_body WITH RESULT SETS ((c varchar(20) NULL));")).ToString());
    }

    [Theory]
    [InlineData("EXEC dbo.obs_body")]
    [InlineData("EXEC dbo.obs_middle")]
    public async Task An_error_only_insert_exec_raises_sends_the_catch_s_set_first(string call)
    {
        // An INSERT … EXEC in a procedure that an INSERT … EXEC runs is refused (8164), before the procedure sends anything.
        string[] setup = [
            "CREATE PROCEDURE dbo.obs_one AS SELECT 'a' AS v;",
            "CREATE PROCEDURE dbo.obs_body AS CREATE TABLE #obs_x (v varchar(10)); BEGIN TRY INSERT #obs_x EXEC dbo.obs_one; SELECT 'direct' AS v; END TRY BEGIN CATCH SELECT CAST(NULL AS varchar(10)) AS v; END CATCH;",
            "CREATE PROCEDURE dbo.obs_middle AS EXEC dbo.obs_body;",
        ];

        Assert.Equal("v: direct", (await Run(setup, call + ";")).ToString());
        Assert.Equal("v: null", (await Run(setup, $"DECLARE @t TABLE (v varchar(10) NULL); INSERT @t {call}; SELECT t.v FROM @t AS t;")).ToString());
    }

    [Theory]
    [InlineData("EXEC dbo.obs_recursive 1;")]
    [InlineData("EXEC dbo.obs_mutual 1;")]
    public async Task A_recursive_call_under_a_declaration_sends_the_callee_down_a_path_no_direct_call_takes(string call)
    {
        var setup = Items(
            $"CREATE PROCEDURE dbo.obs_body AS BEGIN TRY SET STATISTICS XML ON; SET STATISTICS XML OFF; {Coarse}END TRY BEGIN CATCH {Rounded}END CATCH;",
            "CREATE PROCEDURE dbo.obs_recursive @n int AS IF @n = 0 EXEC dbo.obs_body; ELSE EXEC dbo.obs_recursive 0 WITH RESULT SETS ((v decimal(38,5) NOT NULL));",
            "CREATE PROCEDURE dbo.obs_mutual @n int AS IF @n = 0 EXEC dbo.obs_body; ELSE EXEC dbo.obs_other;",
            "CREATE PROCEDURE dbo.obs_other AS EXEC dbo.obs_mutual 0 WITH RESULT SETS ((v decimal(38,5) NOT NULL));");

        Assert.EndsWith("v: 1.00000", (await Run(setup, call.Replace("1;", "0;", StringComparison.Ordinal))).ToString(), StringComparison.Ordinal);
        Assert.Equal("v: null;1.00000", (await Run(setup, call)).ToString());
    }

    [Fact]
    public async Task A_set_sent_before_the_call_fails_is_kept_by_a_caller_that_takes_the_error()
    {
        // Declared results have to cover a call that fails after it sent sets, since a caller may take the error and go on.
        string[] setup = [
            "CREATE PROCEDURE dbo.obs_body @fail bit AS IF @fail = 1 BEGIN SELECT CAST(NULL AS varchar(10)) AS v; THROW 50001, 'failed', 1; END; SELECT 'sent' AS v;",
            "CREATE PROCEDURE dbo.obs_tolerant @fail bit AS BEGIN TRY EXEC dbo.obs_body @fail; END TRY BEGIN CATCH PRINT 'taken'; END CATCH;",
        ];

        Assert.Equal("v: null", (await Run(setup, "EXEC dbo.obs_tolerant 1;")).ToString());
    }
}
