using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

// What the two SET statements a query file's function sends before the file's text do, through sp_executesql as the function
// sends it (docs/decisions/0221-a-query-file-s-function-sets-ansi-nulls-and-quoted-identifier.md). A SET QUOTED_IDENTIFIER takes
// effect as its batch is parsed, even in a branch that never runs, so the session's own options are set in a batch of their own.
public partial class SessionObservationTests
{
    private const string Options = "SET ANSI_NULLS ON; SET QUOTED_IDENTIFIER ON; ";

    [Fact]
    public async Task The_options_a_query_file_is_sent_with_decide_its_parse_last_only_for_the_call_and_move_no_line()
    {
        var cancel = TestContext.Current.CancellationToken;
        await using var session = await server.WriteAsync(cancel);
        await Execute("SET ANSI_NULLS OFF; SET QUOTED_IDENTIFIER OFF;");
        await Execute("CREATE TABLE #obs_q (x varchar(5) NULL); INSERT #obs_q (x) VALUES (NULL);");

        // "x" is the text 'x' with QUOTED_IDENTIFIER off and the column with it on; x = NULL holds with ANSI_NULLS off alone.
        const string Text = "SELECT CONCAT((SELECT \"x\" FROM #obs_q), ''|'', (SELECT COUNT(*) FROM #obs_q WHERE x = @p)) AS r;";
        Assert.Equal("x|1", await Scalar($"EXEC sys.sp_executesql N'{Text}', N'@p varchar(5)', @p = NULL;"));
        Assert.Equal("|0", await Scalar($"EXEC sys.sp_executesql N'{Options}{Text}', N'@p varchar(5)', @p = NULL;"));

        // Neither outlasts the call.
        Assert.Equal("0,0", await Scalar("SELECT CONCAT(CAST(SESSIONPROPERTY('ANSI_NULLS') AS int), ',', CAST(SESSIONPROPERTY('QUOTED_IDENTIFIER') AS int)) AS r;"));

        // On the first line they move no line an error names, uncaught or caught; on a line of their own, every line moves by one.
        Assert.Equal((8134, 2), await Failure($"EXEC sys.sp_executesql N'{Options}SELECT 1 AS one;\nSELECT 1 / 0 AS boom;';"));
        Assert.Equal((8134, 2), await Failure("EXEC sys.sp_executesql N'SELECT 1 AS one;\nSELECT 1 / 0 AS boom;';"));
        Assert.Equal((8134, 3), await Failure($"EXEC sys.sp_executesql N'{Options}\nSELECT 1 AS one;\nSELECT 1 / 0 AS boom;';"));
        Assert.Equal("2", await Scalar($"EXEC sys.sp_executesql N'{Options}BEGIN TRY\nSELECT 1 / 0 AS boom;\nEND TRY BEGIN CATCH SELECT ERROR_LINE() AS line; END CATCH;';"));

        // @@ROWCOUNT before the file's first statement is the caller's last count without them, and 0 with them.
        Assert.Equal("2", await Scalar("DECLARE @a int; SELECT @a = v.a FROM (VALUES (1), (2)) AS v(a); EXEC sys.sp_executesql N'SELECT @@ROWCOUNT AS n;';"));
        Assert.Equal("0", await Scalar($"DECLARE @a int; SELECT @a = v.a FROM (VALUES (1), (2)) AS v(a); EXEC sys.sp_executesql N'{Options}SELECT @@ROWCOUNT AS n;';"));

        async Task Execute(string batch)
        {
            await using var command = session.Command(batch);
            await command.ExecuteNonQueryAsync(cancel);
        }

        // The first value of the last result set with a row: a failed statement's columns may come first, in a set of no rows.
        async Task<string?> Scalar(string batch)
        {
            await using var command = session.Command(batch);
            await using var reader = await command.ExecuteReaderAsync(cancel);
            string? value = null;
            do
            {
                if (await reader.ReadAsync(cancel))
                    value = Convert.ToString(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture);
            }
            while (await reader.NextResultAsync(cancel));
            return value;
        }

        async Task<(int Number, int Line)> Failure(string batch)
        {
            var error = await Assert.ThrowsAsync<SqlException>(() => Scalar(batch));
            return (error.Number, error.LineNumber);
        }
    }

    [Theory]
    [InlineData("CREATE VIEW dbo.obs_v AS SELECT 1 AS one")]
    [InlineData("CREATE OR ALTER VIEW dbo.obs_v AS SELECT 1 AS one")]
    [InlineData("CREATE PROCEDURE dbo.obs_p AS SELECT 1 AS one")]
    [InlineData("CREATE FUNCTION dbo.obs_f() RETURNS TABLE AS RETURN SELECT 1 AS one")]
    [InlineData("CREATE TRIGGER dbo.obs_t ON dbo.obs_t_on AFTER INSERT AS SELECT 1 AS one")]
    [InlineData("CREATE SCHEMA obs_s")]
    [InlineData("CREATE DEFAULT dbo.obs_d AS 0")]
    [InlineData("CREATE RULE dbo.obs_r AS @x > 0")]
    // QueryFileReader refuses a file that begins with one (HAR1027): it runs alone, but never after the two SET statements.
    public async Task A_statement_that_must_start_a_batch_is_refused_after_the_options(string statement)
    {
        string[] setup = ["CREATE TABLE dbo.obs_t_on (id int NOT NULL);"];
        Assert.Null((await Run(setup, $"EXEC sys.sp_executesql N'{statement}';")).Error);
        Assert.Equal(111, (await Run(setup, $"EXEC sys.sp_executesql N'{Options}{statement}';")).Error);
    }

    [Theory]
    [InlineData("CREATE TABLE #obs_t (id int NOT NULL)")]
    [InlineData("CREATE TYPE dbo.obs_code FROM char(4)")]
    [InlineData("CREATE SYNONYM dbo.obs_y FOR dbo.obs_t_on")]
    public async Task A_definition_that_may_come_anywhere_in_a_batch_runs_after_the_options(string statement) =>
        Assert.Null((await Run(["CREATE TABLE dbo.obs_t_on (id int NOT NULL);"], $"EXEC sys.sp_executesql N'{Options}{statement}';")).Error);
}
