using System.Data.Common;
using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What a batch leaves that a client runs more than once, as sqlcmd does with one before <c>GO 2</c>
/// (<c>docs/decisions/0259-go-with-a-count-runs-its-batch-that-often.md</c>). sqlcmd can't run here, so each test sends the batch as often. That a
/// count is what does so was observed on 26 Dec 2026 with the ODBC sqlcmd 18, the Go sqlcmd and SqlPackage 170.5.96.
/// </summary>
public class RepeatedBatchObservationTests(SqlServerFixture server)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>
    /// Sends each batch of <paramref name="script"/>, which <c>|</c> parts, in one session, one that starts with <c>2:</c> twice, and gives the errors they
    /// raise; then what <paramref name="query"/> returns to a session of its own.
    /// </summary>
    private async Task<(string Errors, string Left)> Run(string setup, string script, string query)
    {
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync(setup, Token);
        var errors = new List<int>();
        await using (var session = await scratch.OpenAsync(Token))
        {
            foreach (var batch in script.Split('|'))
            {
                var isTwice = batch.StartsWith("2:", StringComparison.Ordinal);
                for (var pass = 0; pass < (isTwice ? 2 : 1); pass++)
                    errors.AddRange((await Read(session, isTwice ? batch[2..] : batch)).Messages);
            }
        }

        await using var later = await scratch.OpenAsync(Token);
        return (string.Join(",", errors), string.Join("|", (await Read(later, query)).Sets));
    }

    private static async Task<CallOutcome> Read(DbConnection connection, string batch)
    {
#pragma warning disable CA2100 // Observation tests' own batches.
        await using var command = (SqlCommand)connection.CreateCommand();
        command.CommandText = batch;
#pragma warning restore CA2100
        return await ObservedCall.Read(command, errorsAsMessages: true, Token);
    }

    private const string N = "ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL;";
    private const string V = "ALTER TABLE dbo.crate WITH CHECK CHECK CONSTRAINT ALL;";

    // Each case is the script, whether the check is left untrusted, and the errors raised.
    [Theory]
    [InlineData($"{N}|2:{V}", "False", "")]
    [InlineData($"2:{N} {V}", "False", "")]
    [InlineData($"2:{V} {N}", "True", "")]
    [InlineData($"{N}|2:BEGIN TRAN; INSERT dbo.crate VALUES (1); COMMIT;|{V}", "False", "")]
    [InlineData($"{N}|BEGIN TRAN;|{V}|COMMIT;", "False", "")]
    [InlineData($"{N}|INSERT dbo.k SELECT 2 WHERE 1 = 0; SET IMPLICIT_TRANSACTIONS ON;|SET IMPLICIT_TRANSACTIONS OFF;|{V}", "False", "")]
    [InlineData($"{N}|BEGIN TRAN;|2:COMMIT; BEGIN TRAN;|{V}|COMMIT;", "False", "")]
    public async Task A_check_a_script_validates_is_left_so_by_a_batch_run_twice_that_undoes_nothing(string script, string untrusted, string errors) =>
        await Check(script, untrusted, errors);

    [Theory]
    [InlineData($"{N}|2:BEGIN TRAN;|{V}|COMMIT;", "True", "")]
    [InlineData($"{N}|BEGIN TRAN;|{V}|2:BEGIN TRAN;|COMMIT;|COMMIT;", "True", "")]
    [InlineData($"{N}|2:BEGIN TRAN; {V}|COMMIT;", "True", "")]
    [InlineData($"{N}|2:INSERT dbo.k SELECT 2 WHERE 1 = 0; SET IMPLICIT_TRANSACTIONS ON;|SET IMPLICIT_TRANSACTIONS OFF;|{V}", "True", "")]
    [InlineData($"2:{N} CREATE TABLE dbo.other (id int); {V}", "True", "2714")]
    [InlineData($"2:{N} INSERT dbo.k VALUES (1); {V}", "False", "2627")]
    [InlineData($"SET XACT_ABORT ON;|2:{N} INSERT dbo.k VALUES (1); {V}", "True", "2627")]
    public async Task A_batch_run_twice_leaves_the_transactions_it_begins_open(string script, string untrusted, string errors) =>
        await Check(script, untrusted, errors);

    private async Task Check(string script, string untrusted, string errors) =>
        Assert.Equal((errors, $"is_not_trusted: {untrusted}"), await Run(
            "CREATE TABLE dbo.crate (qty int NOT NULL CONSTRAINT ck_crate CHECK (qty BETWEEN 1 AND 5)); CREATE TABLE dbo.k (id int NOT NULL PRIMARY KEY);",
            script,
            "SELECT is_not_trusted FROM sys.check_constraints;"));

    [Theory]
    [InlineData("2:DROP TABLE IF EXISTS dbo.crate; CREATE TABLE dbo.crate (x int NOT NULL, y AS \"x\"); SET QUOTED_IDENTIFIER OFF;", "('x')")]
    [InlineData("DROP TABLE IF EXISTS dbo.crate; CREATE TABLE dbo.crate (x int NOT NULL, y AS \"x\"); SET QUOTED_IDENTIFIER OFF;", "([x])")]
    public async Task A_batch_run_twice_reads_a_quoted_name_as_the_first_pass_left_the_setting(string script, string definition) =>
        Assert.Equal(("", $"definition: {definition}"), await Run("SELECT 1;", script, "SELECT definition FROM sys.computed_columns;"));

    [Theory]
    [InlineData("2:DROP TABLE IF EXISTS dbo.crate; CREATE TABLE dbo.crate (x int NOT NULL); SET ANSI_NULLS OFF;", "False")]
    [InlineData("DROP TABLE IF EXISTS dbo.crate; CREATE TABLE dbo.crate (x int NOT NULL); SET ANSI_NULLS OFF;", "True")]
    public async Task A_table_made_again_by_a_batch_run_twice_has_the_setting_the_first_pass_left(string script, string on) =>
        Assert.Equal(("", $"uses_ansi_nulls: {on}"), await Run("SELECT 1;", script, "SELECT uses_ansi_nulls FROM sys.tables;"));

    [Fact]
    public async Task A_definition_a_batch_run_twice_makes_again_is_refused_and_the_first_stands() =>
        Assert.Equal(("2714", "name: load"), await Run("SELECT 1;", "2:CREATE PROCEDURE dbo.load AS SELECT 1 AS a;", "SELECT name FROM sys.procedures;"));
}
