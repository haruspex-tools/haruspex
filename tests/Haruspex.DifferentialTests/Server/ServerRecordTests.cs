using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests.Server;

/// <summary>What a test that loses its connection is told of it (<see cref="ServerRecordAttribute"/>).</summary>
public sealed class ServerRecordTests(SqlServerFixture server)
{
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
        Assert.Contains($"<Spid>{number}</Spid>", server.EndedConnections(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Assert.Equal() Failure: Values differ")]
    [InlineData("Execution Timeout Expired.  The timeout period elapsed prior to completion of the operation or the server is not responding.")]
    public void A_failure_with_the_connection_still_there_is_not_taken_for_a_lost_one(string message) =>
        Assert.False(ServerRecordAttribute.IsLost([message]));
}
