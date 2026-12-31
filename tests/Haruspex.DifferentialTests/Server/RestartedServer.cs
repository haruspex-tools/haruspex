using System.Diagnostics;
using Microsoft.Data.SqlClient;
using Testcontainers.MsSql;

namespace Haruspex.DifferentialTests.Server;

/// <summary>
/// A SQL Server of one test's own, from the pinned image, for what only a restart shows: a startup procedure, and a server whose
/// local name was dropped (<c>FunctionObservationTests.SessionAndServer.cs</c>). The shared server is never restarted, since other
/// tests use it. Its password is made for the run and never printed, and the server is removed when this is disposed.
/// </summary>
internal sealed class RestartedServer(MsSqlContainer container) : IAsyncDisposable
{
    /// <summary>
    /// 1 once the server has done the login work of its first start. It answers a client before that work begins: when recovery
    /// ends, its own sessions make logins for two of Windows' accounts, change who is in <c>sysadmin</c>, grant one account
    /// permissions and give <c>sa</c> its language, all in the background. A batch that makes a login or adds to a role
    /// meanwhile takes the same locks in another order, and can be ended as the deadlock's victim (1205), since those sessions
    /// have the higher priority. Each script is read by the last thing it does: the second account in <c>sysadmin</c>, the
    /// first one's last permission, and the language.
    /// </summary>
    private const string FirstStartIsDone = """
        SELECT IIF(
            EXISTS (SELECT 1 FROM sys.server_role_members AS m WHERE m.role_principal_id = SUSER_ID(N'sysadmin') AND m.member_principal_id = SUSER_ID(N'NT AUTHORITY\NETWORK SERVICE'))
            AND EXISTS (SELECT 1 FROM sys.server_permissions AS p WHERE p.grantee_principal_id = SUSER_ID(N'NT AUTHORITY\SYSTEM') AND p.permission_name = N'ALTER ANY EVENT SESSION')
            AND EXISTS (SELECT 1 FROM sys.server_principals AS s WHERE s.principal_id = 1 AND s.default_language_name IS NOT NULL), 1, 0) AS done;
        """;

    /// <summary>
    /// How long the server may take to do that work. It took from a tenth of a second to a few seconds after recovery: the server's
    /// own sessions can deadlock with each other meanwhile, which takes up to five seconds to be noticed.
    /// </summary>
    private static readonly TimeSpan FirstStartPatience = TimeSpan.FromMinutes(1);

    /// <summary>
    /// Starts a server of its own and waits until it has done its first start's work (<see cref="FirstStartIsDone"/>), reporting
    /// each attempt as <see cref="ContainerStart"/> does. Without Docker the test is skipped, or failed under
    /// <c>HARUSPEX_REQUIRE_SQLSERVER=1</c>.
    /// </summary>
    public static async Task<RestartedServer> StartAsync(Action<string> report, CancellationToken cancel)
    {
        ContainerStart.RequireDocker("this observation, which restarts a server of its own, can't be made");
        var password = $"Hx!{Guid.NewGuid():N}aA1";
        var server = new RestartedServer(await ContainerStart.StartAsync(
            _ => new MsSqlBuilder(ServerVersion.Chosen.Image).WithPassword(password).Build(),
            ContainerStart.Patience,
            report).ConfigureAwait(false));
        try
        {
            await server.WaitForFirstStartAsync(cancel).ConfigureAwait(false);
            return server;
        }
        catch
        {
            await server.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Asks until the work is done. The question changes nothing, and one that the server's work ends (1205) is an answer of
    /// "not yet". An image whose first start leaves one of the marks out fails here, by name. One that leaves them all and does
    /// more login work after them would pass, so a new image's first start needs looking at again.
    /// </summary>
    private async Task WaitForFirstStartAsync(CancellationToken cancel)
    {
        var waited = Stopwatch.StartNew();
        string answer;
        while ((answer = await ReadAsync(FirstStartIsDone, cancel).ConfigureAwait(false)) != "done: 1")
        {
            if (waited.Elapsed > FirstStartPatience)
                throw new TimeoutException($"SQL Server had not done the login work of its first start {FirstStartPatience.TotalSeconds:0} seconds after it answered (last answer: {answer}). See RestartedServer.FirstStartIsDone.");
            await Task.Delay(TimeSpan.FromMilliseconds(50), cancel).ConfigureAwait(false);
        }
    }

    /// <summary>Runs <paramref name="batch"/> in <c>master</c>, reading every result set as a client does (<see cref="ObservedCall.Read"/>).</summary>
    public async Task<string> ReadAsync(string batch, CancellationToken cancel)
    {
        await using var connection = new SqlConnection(new SqlConnectionStringBuilder(container.GetConnectionString()) { Pooling = false }.ConnectionString);
        await connection.OpenAsync(cancel).ConfigureAwait(false);
#pragma warning disable CA2100 // Observation tests' own batches.
        await using var command = new SqlCommand(batch, connection);
#pragma warning restore CA2100
        return (await ObservedCall.Read(command, errorsAsMessages: false, cancel).ConfigureAwait(false)).ToString();
    }

    /// <summary>
    /// Stops the server and starts it again, keeping what it holds. A later start makes no login and changes no role, but grants
    /// the one account its permissions again. This doesn't wait for that, since no test touches a login after a restart.
    /// </summary>
    public async Task RestartAsync(CancellationToken cancel)
    {
        await container.StopAsync(cancel).ConfigureAwait(false);
        await container.StartAsync(cancel).ConfigureAwait(false);
    }

    public ValueTask DisposeAsync() => container.DisposeAsync();
}
