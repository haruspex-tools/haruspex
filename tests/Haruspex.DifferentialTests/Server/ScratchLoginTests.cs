using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests.Server;

/// <summary>
/// A login that a test makes is dropped by the test, however its queries end, so none is left on a shared server (<see cref="ScratchDatabase.RevertAsync"/>,
/// <see cref="ScratchDatabase.DropLoginAsync"/>).
/// </summary>
public class ScratchLoginTests(SqlServerFixture server)
{
    [Fact]
    public async Task A_batch_that_fails_before_its_revert_holds_the_login_until_the_session_reverts()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        var (login, _) = await LoginAsync(scratch, token);
        try
        {
            await using var connection = await scratch.OpenAsync(token);
            await using var failing = connection.CreateCommand();
#pragma warning disable CA2100 // A name the test made.
            failing.CommandText = $"EXECUTE AS LOGIN = N'{login}'; SELECT CONVERT(int, 'x'); REVERT;";
#pragma warning restore CA2100
            Assert.Equal(245, (await Assert.ThrowsAsync<SqlException>(() => failing.ExecuteNonQueryAsync(token))).Number);
            Assert.Equal(15434, (await Assert.ThrowsAsync<SqlException>(() => scratch.ExecuteAsync($"DROP LOGIN {login};", token))).Number);

            await ScratchDatabase.RevertAsync(connection);

            // Its session is still open, so nothing here waits for the server to end it.
            await scratch.ExecuteAsync($"DROP LOGIN {login};", token);
        }
        finally
        {
            await scratch.DropLoginAsync(login);
        }
    }

    [Fact]
    public async Task A_revert_with_nothing_impersonated_or_a_closed_connection_does_nothing()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await using var connection = await scratch.OpenAsync(token);
        await ScratchDatabase.RevertAsync(connection);
        await connection.CloseAsync();
        await ScratchDatabase.RevertAsync(connection);
    }

    [Fact]
    public async Task A_login_with_a_session_is_dropped_once_the_session_has_ended()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        var (login, password) = await LoginAsync(scratch, token);
        Task? dropping = null;
        try
        {
            await using var held = await scratch.OpenAsAsync(login, password, token);
            Assert.Equal(15434, (await Assert.ThrowsAsync<SqlException>(() => scratch.ExecuteAsync($"DROP LOGIN {login};", token))).Number);
            dropping = scratch.DropLoginAsync(login);
            await Task.Delay(TimeSpan.FromMilliseconds(200), token);
            Assert.False(dropping.IsCompleted);
        }
        finally
        {
            // The login's session is closed by now, however the assertions went.
            await (dropping ?? scratch.DropLoginAsync(login));
        }

        await using var connection = await scratch.OpenAsync(token);
        await using var left = connection.CreateCommand();
#pragma warning disable CA2100 // A name the test made.
        left.CommandText = $"SELECT COUNT(SUSER_ID(N'{login}'));";
#pragma warning restore CA2100
        Assert.Equal(0, await left.ExecuteScalarAsync(token));
    }

    private static async Task<(string Login, string Password)> LoginAsync(ScratchDatabase scratch, CancellationToken token)
    {
        var login = $"obs_scratch_{Guid.NewGuid():N}";
        var password = $"Aa1-{Guid.NewGuid():N}";
        await scratch.ExecuteAsync($"CREATE LOGIN {login} WITH PASSWORD = N'{password}', CHECK_POLICY = OFF; CREATE USER {login} FOR LOGIN {login};", token);
        return (login, password);
    }
}
