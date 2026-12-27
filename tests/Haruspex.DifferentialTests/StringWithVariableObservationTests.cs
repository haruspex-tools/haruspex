using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What a string of SQL runs where a SQLCMD variable is written in it where no name can go, once the variable has its value
/// (<c>docs/decisions/0217-what-the-project-s-code-does-counts-wherever-it-is-written.md</c>): each string with the value written in, as a deployment puts it, and all rolled back.
/// </summary>
public class StringWithVariableObservationTests(SqlServerFixture server)
{
    [Theory]
    [InlineData("EXEC ('ALTER TABLE dbo.obs_sv NOCHECK CONSTRAINT ALL; SET ROWCOUNT 5');", true)]
    [InlineData("EXEC ('ALTER TABLE dbo.obs_sv NOCHECK CONSTRAINT ALL; SET ANSI_WARNINGS ON');", true)]
    [InlineData("EXEC ('DELETE TOP (5) FROM dbo.obs_sv; ALTER TABLE dbo.obs_sv NOCHECK CONSTRAINT ALL');", true)]
    [InlineData("EXEC ('ALTER TABLE dbo.obs_sv NOCHECK CONSTRAINT ALL');", true)]
    [InlineData("EXEC ('SELECT 1 AS one');", false)]
    public async Task A_string_with_a_variable_where_no_name_can_go_runs(string deployed, bool turnsOff)
    {
        await server.RequireAsync();
        await using var session = await server.WriteAsync(TestContext.Current.CancellationToken);
        await Execute(session, "CREATE TABLE dbo.obs_sv (qty int NOT NULL CONSTRAINT ck_obs_sv CHECK (qty < 6));");

        await Execute(session, deployed);

        await using var asked = session.Command("SELECT is_disabled FROM sys.check_constraints WHERE name = 'ck_obs_sv'");
        Assert.Equal(turnsOff, await asked.ExecuteScalarAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task A_string_that_can_t_be_parsed_is_refused_whole()
    {
        await server.RequireAsync();
        await using var session = await server.WriteAsync(TestContext.Current.CancellationToken);
        await Execute(session, "CREATE TABLE dbo.obs_sv (qty int NOT NULL CONSTRAINT ck_obs_sv CHECK (qty < 6));");

        // Caught, so that the batch goes on to ask: the error is 156 or 102, by what the parser meets.
        await using var asked = session.Command(
            "BEGIN TRY EXEC ('ALTER TABLE dbo.obs_sv NOCHECK CONSTRAINT ALL; SET ON'); END TRY BEGIN CATCH END CATCH; SELECT is_disabled FROM sys.check_constraints WHERE name = 'ck_obs_sv'");
        Assert.Equal(false, await asked.ExecuteScalarAsync(TestContext.Current.CancellationToken));
    }

    private static async Task Execute(WriteSession session, string sql)
    {
        await using var command = session.Command(sql);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }
}
