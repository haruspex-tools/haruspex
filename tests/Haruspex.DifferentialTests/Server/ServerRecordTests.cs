using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests.Server;

/// <summary>What a test that loses its connection is told of it (<see cref="ServerRecordAttribute"/>).</summary>
public sealed class ServerRecordTests(SqlServerFixture server)
{
    // How long the server's record of an ended connection is waited for: the latest seen came 5.3 seconds after the error. A
    // pass waits only until the record comes; only a failure waits this long.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task A_connection_the_server_ends_is_known_for_lost_and_is_in_the_server_s_record()
    {
        // An error of severity 20 ends the session that raises it, and no other.
        await using var session = await server.WriteAsync(TestContext.Current.CancellationToken);
        int number;
        await using (var asking = session.Command("SELECT CAST(@@SPID AS int);"))
            number = (int)await asking.ExecuteScalarAsync(TestContext.Current.CancellationToken);

        await using var command = session.Command("RAISERROR(N'ended on purpose', 20, 1) WITH LOG;");
        var ended = await Assert.ThrowsAsync<SqlException>(() => command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken));

        Assert.True(ServerRecordAttribute.IsLost([ended.Message]), ended.Message);

        // The record can come after the error (SqlServerFixture.EndedConnectionAsync): it is waited for, for a bounded time. A
        // record of another connection is never taken for this one's, so a wrong record fails as a missing one does.
        var record = await server.EndedConnectionAsync(ended.ClientConnectionId, Patience, TestContext.Current.CancellationToken);
        Assert.True(record is not null, $"The server wrote no record of connection {ended.ClientConnectionId} in {Patience.TotalSeconds} seconds. {server.EndedConnections()}");
        Assert.Contains($"<Spid>{number}</Spid>", record, StringComparison.Ordinal);
        Assert.Contains("<RecordType>ConnectionClose</RecordType>", record, StringComparison.Ordinal);
        Assert.Contains("<SessionIsKilled>1</SessionIsKilled>", record, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Assert.Equal() Failure: Values differ")]
    [InlineData("Execution Timeout Expired.  The timeout period elapsed prior to completion of the operation or the server is not responding.")]
    public void A_failure_with_the_connection_still_there_is_not_taken_for_a_lost_one(string message) =>
        Assert.False(ServerRecordAttribute.IsLost([message]));
}
