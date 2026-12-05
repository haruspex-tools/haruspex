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
    /// Starts a server of its own, reporting each attempt as <see cref="ContainerStart"/> does. Without Docker the test is
    /// skipped, or failed under <c>HARUSPEX_REQUIRE_SQLSERVER=1</c>.
    /// </summary>
    public static async Task<RestartedServer> StartAsync(Action<string> report)
    {
        ContainerStart.RequireDocker("this observation, which restarts a server of its own, can't be made");
        var password = $"Hx!{Guid.NewGuid():N}aA1";
        return new RestartedServer(await ContainerStart.StartAsync(
            _ => new MsSqlBuilder(SqlServerFixture.Image).WithPassword(password).Build(),
            ContainerStart.Patience,
            report).ConfigureAwait(false));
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

    /// <summary>Stops the server and starts it again, keeping what it holds.</summary>
    public async Task RestartAsync(CancellationToken cancel)
    {
        await container.StopAsync(cancel).ConfigureAwait(false);
        await container.StartAsync(cancel).ConfigureAwait(false);
    }

    public ValueTask DisposeAsync() => container.DisposeAsync();
}
