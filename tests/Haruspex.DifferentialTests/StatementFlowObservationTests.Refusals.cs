namespace Haruspex.DifferentialTests;

public partial class StatementFlowObservationTests
{
    // ---- what a NULL argument does to the call: the rules a refused parameter rests on (decision 0158) ----------------------

    [Theory]
    [InlineData("OFF")]
    [InlineData("ON")]
    public async Task A_throw_on_a_null_argument_fails_the_call_at_either_xact_abort_setting(string abort)
    {
        // THROW ends the procedure and the call whatever XACT_ABORT says: nothing after it runs.
        string[] setup = ["CREATE PROCEDURE dbo.obs_refuse @x int AS IF @x IS NULL THROW 50001, N'x is required', 1; SELECT @x AS x;"];

        Assert.Equal(" ! 50001", (await Run(setup, $"SET XACT_ABORT {abort}; EXEC dbo.obs_refuse NULL;")).ToString());
        Assert.Equal(" ~ 50001", (await Run(setup, $"SET XACT_ABORT {abort}; EXEC dbo.obs_refuse NULL;", errorsAsMessages: true)).ToString());
        Assert.Equal("x: 1", (await Run(setup, $"SET XACT_ABORT {abort}; EXEC dbo.obs_refuse 1;")).ToString());
    }

    [Fact]
    public async Task A_write_before_the_throw_stays_when_xact_abort_is_off()
    {
        // The call fails, but the row the procedure wrote before it is still there: a client that refused the NULL itself would
        // not have written it. So a guard counts only with no such statement before it.
        string[] setup = [
            "CREATE TABLE dbo.obs_refuse_log (n int NOT NULL);",
            "CREATE PROCEDURE dbo.obs_refuse_write @x int AS INSERT INTO dbo.obs_refuse_log VALUES (1); IF @x IS NULL THROW 50001, N'x is required', 1; SELECT @x AS x;",
        ];

        // THROW ends the caller's batch too, so the caller catches it to count the rows after it.
        Assert.Equal(
            "caught: 50001 | written: 1",
            (await Run(setup, "SET XACT_ABORT OFF; BEGIN TRY EXEC dbo.obs_refuse_write NULL; END TRY BEGIN CATCH SELECT ERROR_NUMBER() AS caught; END CATCH SELECT COUNT(*) AS written FROM dbo.obs_refuse_log;")).ToString());
    }

    [Fact]
    public async Task Raiserror_on_a_null_argument_carries_on_into_the_statements_after_it()
    {
        // RAISERROR of severity 16 hands the client an error, but the procedure goes on: the write after it is made, and the
        // result after it is sent. So it refuses the NULL only where nothing with an effect follows it on the path.
        string[] setup = [
            "CREATE TABLE dbo.obs_refuse_log (n int NOT NULL);",
            "CREATE PROCEDURE dbo.obs_refuse_raise @x int AS IF @x IS NULL RAISERROR(N'x is required', 16, 1); INSERT INTO dbo.obs_refuse_log VALUES (2); SELECT @x AS x;",
        ];

        Assert.Equal(" ! 50000", (await Run(setup, "EXEC dbo.obs_refuse_raise NULL;")).ToString());
        Assert.Equal(
            "x: null | written: 1 ~ 50000",
            (await Run(setup, "EXEC dbo.obs_refuse_raise NULL; SELECT COUNT(*) AS written FROM dbo.obs_refuse_log;", errorsAsMessages: true)).ToString());
    }

    [Fact]
    public async Task A_catch_that_rethrows_fails_the_call_and_one_that_writes_first_leaves_the_write()
    {
        // A guard inside TRY fails the call when its CATCH ends in an error too. A CATCH that logs before it rethrows has written
        // a row a client's refusal would not have; one that swallows the error lets the NULL past
        // (A_throw_caught_in_the_same_procedure_lets_the_null_past).
        string[] setup = [
            "CREATE TABLE dbo.obs_refuse_log (n int NOT NULL);",
            """
            CREATE PROCEDURE dbo.obs_refuse_catch @x int, @log bit AS
            BEGIN TRY
                IF @x IS NULL THROW 50001, N'x is required', 1;
            END TRY
            BEGIN CATCH
                IF @log = 1 INSERT INTO dbo.obs_refuse_log VALUES (3);
                THROW;
            END CATCH
            SELECT @x AS x;
            """,
        ];

        Assert.Equal(" ! 50001", (await Run(setup, "EXEC dbo.obs_refuse_catch NULL, 0;")).ToString());
        Assert.Equal(
            "caught: 50001 | written: 1",
            (await Run(setup, "BEGIN TRY EXEC dbo.obs_refuse_catch NULL, 1; END TRY BEGIN CATCH SELECT ERROR_NUMBER() AS caught; END CATCH SELECT COUNT(*) AS written FROM dbo.obs_refuse_log;")).ToString());
    }

    [Fact]
    public async Task A_parameter_left_out_takes_its_null_default_and_the_guard_fails_the_call()
    {
        // The server accepts a call that leaves it out, so it keeps its default; the call then fails as one that sent NULL.
        string[] setup = ["CREATE PROCEDURE dbo.obs_refuse_default @x int = NULL AS IF @x IS NULL THROW 50001, N'x is required', 1; SELECT @x AS x;"];

        Assert.Equal(" ! 50001", (await Run(setup, "EXEC dbo.obs_refuse_default;")).ToString());
        Assert.Equal("x: 4", (await Run(setup, "EXEC dbo.obs_refuse_default @x = 4;")).ToString());
    }

    [Theory]
    [InlineData("ISNULL(@x, N'') = N''", " ! 50001")]
    [InlineData("COALESCE(@x, N'') = N''", " ! 50001")]
    [InlineData("@x IS NULL OR @x = N''", " ! 50001")]
    [InlineData("NOT (@x IS NOT NULL)", " ! 50001")]
    [InlineData("@x = N''", "x: null")]
    [InlineData("LEN(@x) < 1", "x: null")]
    [InlineData("@x IS NOT NULL", "x: null")]
    public async Task A_test_refuses_a_null_only_when_it_is_true_for_null(string test, string outcome)
    {
        // An IF takes its first arm only when its test is TRUE. A comparison with NULL is UNKNOWN, so the arm isn't taken and the
        // NULL goes on to the SELECT.
        string[] setup = [$"CREATE PROCEDURE dbo.obs_refuse_test @x nvarchar(10) AS IF {test} THROW 50001, N'x is required', 1; SELECT @x AS x;"];

        Assert.Equal(outcome, (await Run(setup, "EXEC dbo.obs_refuse_test NULL;")).ToString());
    }

    [Theory]
    [InlineData("bit", "ISNULL(@x, 0) = 0", "true")]
    [InlineData("tinyint", "ISNULL(@x, 0) = 0", "true")]
    [InlineData("decimal(5,2)", "ISNULL(@x, 0) = 0", "true")]
    [InlineData("int", "ISNULL(@x, '') = ''", "true")]
    [InlineData("char(3)", "ISNULL(@x, '') = ''", "true")]
    [InlineData("varchar(1)", "ISNULL(@x, N'') = N''", "true")]
    [InlineData("date", "ISNULL(@x, '') = ''", "true")]
    [InlineData("bit", "COALESCE(@x, 5) = 5", "true")]
    [InlineData("varchar(1)", "COALESCE(@x, 'abc') = 'abc'", "true")]
    [InlineData("int", "ISNULL(@x, 0) <> 0", "false")]
    [InlineData("bit", "ISNULL(@x, 5) = 5", "false")]
    [InlineData("varchar(1)", "ISNULL(@x, 'abc') = 'abc'", "false")]
    [InlineData("uniqueidentifier", "ISNULL(@x, '') = ''", "error 8169")]
    public async Task A_null_replaced_by_isnull_or_coalesce_and_compared_with_the_same_literal_may_still_not_be_true(string type, string test, string outcome)
    {
        // COALESCE's type is the precedence of its arguments', so the literal comes back as itself, or the conversion fails.
        // ISNULL's is its first argument's, so the replacement is converted to the parameter's type: 5 becomes a bit's 1 and
        // 'abc' a varchar(1)'s 'a', and the test is FALSE. Only an empty string or 0 is the same after that conversion, or fails it.
        string[] setup = [$"CREATE PROCEDURE dbo.obs_refuse_replaced @x {type} AS IF {test} SELECT 'true' AS taken; ELSE SELECT 'false' AS taken;"];

        var called = await Run(setup, "EXEC dbo.obs_refuse_replaced NULL;");
        Assert.Equal(outcome, called.Error is { } error ? $"error {error}" : called.ToString()["taken: ".Length..]);
    }

    [Fact]
    public async Task A_test_of_two_parameters_joined_by_or_refuses_either_null_and_one_joined_by_and_only_both()
    {
        string[] setup = [
            """
            CREATE PROCEDURE dbo.obs_refuse_two @x int, @y int, @how int AS
            IF @how = 1 AND (@x IS NULL OR @y IS NULL) THROW 50001, N'x and y are required', 1;
            IF @how = 2 AND (@x IS NULL AND @y IS NULL) THROW 50002, N'x or y is required', 1;
            SELECT @x AS x, @y AS y;
            """,
        ];

        Assert.Equal(" ! 50001", (await Run(setup, "EXEC dbo.obs_refuse_two NULL, 1, 1;")).ToString());
        Assert.Equal(" ! 50001", (await Run(setup, "EXEC dbo.obs_refuse_two 1, NULL, 1;")).ToString());
        Assert.Equal("x,y: null,1", (await Run(setup, "EXEC dbo.obs_refuse_two NULL, 1, 2;")).ToString());
        Assert.Equal(" ! 50002", (await Run(setup, "EXEC dbo.obs_refuse_two NULL, NULL, 2;")).ToString());
    }

    [Fact]
    public async Task Nested_ifs_fail_the_call_when_every_null_path_through_them_throws()
    {
        string[] setup = [
            """
            CREATE PROCEDURE dbo.obs_refuse_nested @x int, @y int AS
            IF @x IS NULL
            BEGIN
                IF @y > 0 THROW 50001, N'x is required', 1;
                ELSE THROW 50002, N'x is required', 1;
            END
            ELSE IF @x < 0 RETURN;
            SELECT @x AS x;
            """,
        ];

        Assert.Equal(" ! 50001", (await Run(setup, "EXEC dbo.obs_refuse_nested NULL, 1;")).ToString());
        Assert.Equal(" ! 50002", (await Run(setup, "EXEC dbo.obs_refuse_nested NULL, NULL;")).ToString());
        Assert.Equal("", (await Run(setup, "EXEC dbo.obs_refuse_nested -1, NULL;")).ToString());
    }

    [Fact]
    public async Task A_callers_own_try_catches_the_error_but_the_call_still_failed()
    {
        // What the caller does with the error is the caller's: the procedure's call failed, and nothing after its guard ran.
        string[] setup = ["CREATE PROCEDURE dbo.obs_refuse_caller @x int AS IF @x IS NULL THROW 50001, N'x is required', 1; SELECT @x AS x;"];

        Assert.Equal(
            "caught: 50001",
            (await Run(setup, "BEGIN TRY EXEC dbo.obs_refuse_caller NULL; SELECT 0 AS reached; END TRY BEGIN CATCH SELECT ERROR_NUMBER() AS caught; END CATCH")).ToString());
    }
}
