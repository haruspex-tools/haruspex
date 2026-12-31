using System.Data.Common;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests.Server;

/// <summary>
/// A database of one test's own, whose writes are committed, dropped when it is disposed: for an observation that needs two
/// sessions to see each other's committed rows, which the shared database's sessions, each alone and rolled back, never do
/// (<see cref="SqlServerFixture.ScratchAsync"/>). Its connections are not pooled, so none is left open to stop the drop.
/// </summary>
public sealed class ScratchDatabase : IAsyncDisposable
{
    private readonly string connectionString;
    private readonly Func<Task> drop;

    internal ScratchDatabase(string connectionString, Func<Task> drop)
    {
        this.connectionString = connectionString;
        this.drop = drop;
    }

    /// <summary>The database's name.</summary>
    internal string Name => new SqlConnectionStringBuilder(connectionString).InitialCatalog;

    /// <summary>The database as the mssql driver's config, in JSON, for the driver in Node; it holds the password, so it goes in the environment only.</summary>
    internal string DriverConfig => SqlServerFixture.MssqlConfig(connectionString);

    /// <summary>A new session in the database, opened.</summary>
    public async Task<SqlConnection> OpenAsync(CancellationToken token)
    {
        var connection = new SqlConnection(connectionString);
        try
        {
            await connection.OpenAsync(token).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Deploys a fixture's scripts into the database (<see cref="Deployer.DeployAsync"/>).</summary>
    internal Task DeployAsync(string directory, IReadOnlyDictionary<string, int>? refused = null) => Deployer.DeployAsync(connectionString, directory, refused);

    /// <summary>A new session in the database, for running a procedure there (<see cref="ProcedureRunner"/>).</summary>
    public async Task<ScratchSession> SessionAsync(CancellationToken token) => new(await OpenAsync(token).ConfigureAwait(false));

    /// <summary>
    /// Runs <paramref name="batch"/> in a session of its own, committed. On SQL Server 2022, one that sets level 170 skips the test, or the case of a theory, that
    /// is about that level; a test that goes through several asks for those the server has (<see cref="SqlServerFixture.Levels"/>).
    /// </summary>
    public async Task ExecuteAsync(string batch, CancellationToken token)
    {
        await using var connection = await OpenAsync(token).ConfigureAwait(false);
#pragma warning disable CA2100 // Observation tests' own batches.
        await using var command = new SqlCommand(batch, connection);
#pragma warning restore CA2100
        try
        {
            await command.ExecuteNonQueryAsync(token).ConfigureAwait(false);
        }
        catch (SqlException e) when (e.Number == ServerFeature.Level170.Error && batch.Contains("COMPATIBILITY_LEVEL = 170", StringComparison.Ordinal))
        {
            SkippedTests.Listed(ServerFeature.Level170);
            Assert.Skip($"SQL Server {ServerVersion.V2022} lacks {ServerFeature.Level170}.");
        }
    }

    /// <summary>A new session in the database, opened as a login that the test made.</summary>
    internal async Task<SqlConnection> OpenAsAsync(string login, string password, CancellationToken token)
    {
        var connection = new SqlConnection(new SqlConnectionStringBuilder(connectionString) { UserID = login, Password = password }.ConnectionString);
        try
        {
            await connection.OpenAsync(token).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Ends the one <c>EXECUTE AS LOGIN</c> that a batch of <paramref name="connection"/> began, whether or not its own <c>REVERT</c> ran. An error that ends the batch skips
    /// that, and the server refuses to drop a login that a session still impersonates (15434). Closing the connection isn't enough, since the server may end the session only after
    /// the client has gone on (observed on 28 Dec 2026: 4 drops of 60 were refused, and none after a <c>REVERT</c>). With none begun, <c>REVERT</c> does nothing.
    /// </summary>
    public static async Task RevertAsync(DbConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (connection.State != System.Data.ConnectionState.Open)
            return;
        await using var revert = connection.CreateCommand();
        revert.CommandText = "REVERT;";
        await revert.ExecuteNonQueryAsync(CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// Drops a login that the test made and connected as, once the server has ended its sessions: it may do so only after their client has closed them, and refuses the drop until
    /// then (15434). The caller has closed them. It ends none itself, and a drop refused after 30 seconds is an error.
    /// </summary>
    /// <param name="login">The login, of letters, digits and underscores.</param>
    public async Task DropLoginAsync(string login)
    {
        await using var connection = await OpenAsync(CancellationToken.None).ConfigureAwait(false);
        await using var sessions = new SqlCommand("SELECT COUNT(*) FROM sys.dm_exec_sessions WHERE login_name = @login OR original_login_name = @login;", connection);
        sessions.Parameters.Add(new SqlParameter("@login", System.Data.SqlDbType.NVarChar, 128) { Value = login });
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (await sessions.ExecuteScalarAsync().ConfigureAwait(false) is > 0 && clock.Elapsed < TimeSpan.FromSeconds(30))
            await Task.Delay(TimeSpan.FromMilliseconds(50)).ConfigureAwait(false);

#pragma warning disable CA2100 // A name the test made.
        await using var drop = new SqlCommand($"IF USER_ID(N'{login}') IS NOT NULL DROP USER {login}; IF SUSER_ID(N'{login}') IS NOT NULL DROP LOGIN {login};", connection);
#pragma warning restore CA2100
        await drop.ExecuteNonQueryAsync().ConfigureAwait(false);
    }

    /// <summary>The session a connection runs in, to watch it from another (<see cref="InItsWaitforAsync"/>).</summary>
    public static async Task<short> SessionOfAsync(SqlConnection connection, CancellationToken token)
    {
        await using var spid = new SqlCommand("SELECT @@SPID;", connection);
        return (short)await spid.ExecuteScalarAsync(token).ConfigureAwait(false);
    }

    /// <summary>
    /// Waits until <paramref name="session"/> is in a <c>WAITFOR DELAY</c>, watched from <paramref name="watcher"/>, so that the
    /// statements its batch or procedure runs before it have run and taken whatever locks they keep. An observation that races two
    /// sessions waits for this rather than a fixed time, which a slow runner outlasts (CI's ubuntu runner did, at b2c711f). Reading
    /// another session's request needs VIEW SERVER STATE, which the test login has.
    /// </summary>
    /// <param name="watcher">Another session, not busy.</param>
    /// <param name="session">The session watched (<see cref="SessionOfAsync"/>).</param>
    /// <param name="call">The watched session's call: if it ends first, it never waited, and that is an error.</param>
    /// <param name="token">Cancels the wait.</param>
    /// <exception cref="InvalidOperationException">The call ended before it was seen waiting.</exception>
    /// <exception cref="TimeoutException">It wasn't seen waiting within 30 seconds.</exception>
    public static async Task InItsWaitforAsync(SqlConnection watcher, short session, Task call, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(call);
        await using var request = new SqlCommand("SELECT wait_type FROM sys.dm_exec_requests WHERE session_id = @session;", watcher);
        request.Parameters.Add(new SqlParameter("@session", System.Data.SqlDbType.SmallInt) { Value = session });
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(30))
        {
            if (call.IsCompleted)
                throw new InvalidOperationException($"Session {session}'s call ended before it was seen in its WAITFOR: a guard that found no row returns before it.");
            if (await request.ExecuteScalarAsync(token).ConfigureAwait(false) is "WAITFOR")
                return;
            await Task.Delay(TimeSpan.FromMilliseconds(10), token).ConfigureAwait(false);
        }

        throw new TimeoutException($"Session {session} wasn't seen in a WAITFOR within 30 seconds.");
    }

    /// <summary>
    /// Waits until <paramref name="session"/> is blocked by <paramref name="blocker"/>, watched from <paramref name="watcher"/>,
    /// so that its statement has begun and waits on a lock the blocker holds. Like <see cref="InItsWaitforAsync"/>, it watches the
    /// server rather than a clock.
    /// </summary>
    /// <param name="watcher">Another session, not busy.</param>
    /// <param name="session">The session watched (<see cref="SessionOfAsync"/>).</param>
    /// <param name="blocker">The session whose lock it should wait on.</param>
    /// <param name="call">The watched session's call: if it ends first, it never waited, and that is an error.</param>
    /// <param name="token">Cancels the wait.</param>
    /// <exception cref="InvalidOperationException">The call ended before it was seen blocked.</exception>
    /// <exception cref="TimeoutException">It wasn't seen blocked within 30 seconds.</exception>
    public static async Task BlockedByAsync(SqlConnection watcher, short session, short blocker, Task call, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(call);
        await using var request = new SqlCommand("SELECT blocking_session_id FROM sys.dm_exec_requests WHERE session_id = @session;", watcher);
        request.Parameters.Add(new SqlParameter("@session", System.Data.SqlDbType.SmallInt) { Value = session });
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(30))
        {
            if (call.IsCompleted)
                throw new InvalidOperationException($"Session {session}'s call ended before it was seen blocked by session {blocker}.");
            if (await request.ExecuteScalarAsync(token).ConfigureAwait(false) is short blocking && blocking == blocker)
                return;
            await Task.Delay(TimeSpan.FromMilliseconds(10), token).ConfigureAwait(false);
        }

        throw new TimeoutException($"Session {session} wasn't seen blocked by session {blocker} within 30 seconds.");
    }

    public async ValueTask DisposeAsync() => await drop().ConfigureAwait(false);
}
