using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What each number of a numbered procedure is to the server: number 1 is the procedure, and every other is one of its own, made,
/// changed and called by itself. Why this matters: docs/decisions/0213-only-number-1-of-a-numbered-procedure-is-read.md.
/// </summary>
public class NumberedProcedureObservationTests(SqlServerFixture server)
{
    private const string One = "CREATE PROCEDURE dbo.obs_kites AS SELECT 1 AS one;";
    private const string Two = "CREATE PROCEDURE dbo.obs_kites;2 @colour nvarchar(20) = N'red' AS SELECT @colour AS two;";

    private async Task<string> Run(string[] setup, string call) => (await ObservedCall.Run(server, setup, call)).ToString();

    /// <summary>The error <paramref name="statement"/> raises first, run by itself after <paramref name="setup"/>.</summary>
    private async Task<int> Error(string[] setup, string statement) =>
        (await ObservedCall.Run(server, setup, $"EXEC (N'{statement.Replace("'", "''", StringComparison.Ordinal)}');", errorsAsMessages: true)).Messages[0];

    [Theory]
    [InlineData("CREATE PROCEDURE dbo.obs_kites AS SELECT 1 AS one;")]
    [InlineData("CREATE PROCEDURE dbo.obs_kites;1 AS SELECT 1 AS one;")]
    [InlineData("CREATE PROCEDURE dbo.obs_kites ; 01 AS SELECT 1 AS one;")]
    [InlineData("CREATE OR ALTER PROCEDURE dbo.obs_kites;1 AS SELECT 1 AS one;")]
    public async Task No_number_and_number_1_are_one_procedure_however_it_is_made_and_called(string create)
    {
        Assert.Equal("one: 1 | one: 1 | one: 1", await Run([create], "EXEC dbo.obs_kites; EXEC dbo.obs_kites;1; EXEC dbo.obs_kites;01;"));
        Assert.Equal(2714, await Error([create], "CREATE PROCEDURE dbo.obs_kites;1 AS SELECT 1 AS again;"));
    }

    [Fact]
    public async Task A_call_by_the_name_runs_number_1_whatever_other_numbers_there_are_and_a_call_by_a_number_runs_that_one() =>
        Assert.Equal(
            "one: 1 | two: red | two: blue | three: 3",
            await Run([One, Two, "CREATE PROCEDURE dbo.obs_kites;3 AS SELECT 3 AS three;"], "EXEC dbo.obs_kites; EXEC dbo.obs_kites;2; EXEC obs_kites;2 @colour = N'blue'; EXEC dbo.obs_kites;3;"));

    [Fact]
    public async Task A_procedure_that_calls_number_2_gives_number_2_s_rows_directly_into_a_table_and_by_its_return_value()
    {
        string[] setup =
        [
            "CREATE PROCEDURE dbo.obs_kites AS SELECT 1 AS one; RETURN 10;",
            "CREATE PROCEDURE dbo.obs_kites;2 AS SELECT 2 AS two; RETURN 20;",
            "CREATE PROCEDURE dbo.obs_calls AS EXEC dbo.obs_kites;2;",
            "CREATE PROCEDURE dbo.obs_fills AS CREATE TABLE #t (n int); INSERT INTO #t EXEC dbo.obs_kites;2; SELECT n FROM #t;",
        ];

        Assert.Equal("two: 2 | n: 2 | two: 2 | r: 20", await Run(setup, "EXEC dbo.obs_calls; EXEC dbo.obs_fills; DECLARE @r int; EXEC @r = dbo.obs_kites;2; SELECT @r AS r;"));
    }

    [Theory]
    [InlineData("ALTER PROCEDURE dbo.obs_kites;2 AS SELECT 22 AS changed;", "one: 1 | changed: 22")]
    [InlineData("CREATE OR ALTER PROCEDURE dbo.obs_kites;2 AS SELECT 22 AS changed;", "one: 1 | changed: 22")]
    [InlineData("ALTER PROCEDURE dbo.obs_kites AS SELECT 11 AS changed;", "changed: 11 | two: red")]
    [InlineData("ALTER PROCEDURE dbo.obs_kites;1 AS SELECT 11 AS changed;", "changed: 11 | two: red")]
    [InlineData("CREATE OR ALTER PROCEDURE dbo.obs_kites AS SELECT 11 AS changed;", "changed: 11 | two: red")]
    public async Task Each_number_is_changed_alone(string change, string after) =>
        Assert.Equal(after, await Run([One, Two, change], "EXEC dbo.obs_kites; EXEC dbo.obs_kites;2;"));

    [Theory]
    [InlineData("CREATE PROCEDURE dbo.obs_lone;2 AS SELECT 2 AS two;", 2730)]
    [InlineData("CREATE OR ALTER PROCEDURE dbo.obs_lone;2 AS SELECT 2 AS two;", 2730)]
    [InlineData("ALTER PROCEDURE dbo.obs_lone;2 AS SELECT 2 AS two;", 2730)]
    [InlineData("ALTER PROCEDURE dbo.obs_kites;2 AS SELECT 2 AS two;", 208)]
    [InlineData("CREATE PROCEDURE dbo.obs_kites;0 AS SELECT 0 AS zero;", 1005)]
    [InlineData("CREATE PROCEDURE dbo.obs_kites;32768 AS SELECT 0 AS big;", 1005)]
    [InlineData("DROP PROCEDURE dbo.obs_kites;2", 102)]
    public async Task Number_2_needs_number_1_and_no_number_is_0_or_past_32767(string statement, int error) =>
        Assert.Equal(error, await Error([One], statement));

    [Fact]
    public async Task Dropping_the_procedure_drops_every_number_and_a_call_of_a_number_that_isn_t_there_fails_and_the_caller_goes_on()
    {
        var outcome = await ObservedCall.Run(server, [One, Two], "DROP PROCEDURE dbo.obs_kites; EXEC dbo.obs_kites;2; SELECT 1 AS went_on;", errorsAsMessages: true);

        Assert.Equal(2812, outcome.Messages[0]);
        Assert.Contains("went_on: 1", outcome.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_name_in_brackets_that_holds_a_semicolon_and_a_number_is_a_procedure_of_its_own() =>
        Assert.Equal("named: 5", await Run([One, "CREATE PROCEDURE dbo.[obs_kites;2] AS SELECT 5 AS named;"], "EXEC dbo.[obs_kites;2];"));

    [Fact]
    public async Task Sp_executesql_by_any_number_runs_the_text_and_another_of_the_server_s_procedures_has_no_number_2()
    {
        Assert.Equal("n: 1", await Run([], "EXEC sp_executesql;2 N'SELECT 1 AS n;';"));
        Assert.Equal(2812, (await ObservedCall.Run(server, [], "EXEC sp_help;2;", errorsAsMessages: true)).Messages[0]);
    }
}
