using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

public partial class StatementFlowObservationTests
{
    // ---- what docs/reasons/read-twice.md advises for a row tested for first ------------------------------------------

    private const string Held = "WITH (HOLDLOCK)";

    [Theory]
    [InlineData("OFF")]
    [InlineData("ON")]
    public async Task A_guard_and_a_read_that_both_hold_the_row_find_it_and_one_alone_may_not(string readCommittedSnapshot)
    {
        // HOLDLOCK on the read alone comes too late: the delete has landed. On the guard alone it stops the delete, but the read may
        // still be of an older snapshot, a caller's. On both, neither loses the row, whichever way READ COMMITTED reads.
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync(
            $"ALTER DATABASE CURRENT SET ALLOW_SNAPSHOT_ISOLATION ON; ALTER DATABASE CURRENT SET READ_COMMITTED_SNAPSHOT {readCommittedSnapshot} WITH ROLLBACK IMMEDIATE;",
            TestContext.Current.CancellationToken);

        Assert.Equal("null, delete did not wait", await Raced(scratch, "BEGIN TRAN;", "", read: Held));
        Assert.Equal("null", await InsertedAfterTheSnapshot(scratch, Locks, caller: true));

        Assert.Equal("2026-11-16, delete waited", await Raced(scratch, "BEGIN TRAN;", Locks, read: Held));
        Assert.Equal("2026-11-16", await InsertedAfterTheSnapshot(scratch, Locks, read: Held, caller: true));
    }

    [Theory]
    [InlineData("RETURN;", "error 266, 1 open")]
    [InlineData("BEGIN COMMIT; RETURN; END", "no error, 0 open")]
    public async Task A_guard_that_returns_without_a_commit_leaves_the_transaction_open(string leave, string expected)
    {
        // The locks the guard took last as long as the transaction, so they outlive the call.
        await using var scratch = await server.ScratchAsync();
        var token = TestContext.Current.CancellationToken;
        await scratch.ExecuteAsync("CREATE TABLE dbo.obs_order (order_id int NOT NULL PRIMARY KEY, placed_on date NOT NULL);", token);
        await scratch.ExecuteAsync($"""
            CREATE PROCEDURE dbo.obs_card @id int AS
            SET NOCOUNT ON;
            BEGIN TRAN;
            IF NOT EXISTS (SELECT 1 FROM dbo.obs_order {Locks} WHERE order_id = @id) {leave}
            SELECT (SELECT placed_on FROM dbo.obs_order {Held} WHERE order_id = @id) AS placed_on;
            COMMIT;
            """, token);
        await using var session = await scratch.SessionAsync(token);

        var error = "no error";
        try
        {
            await First(session, "EXEC dbo.obs_card 1;");
        }
        catch (SqlException e)
        {
            error = $"error {e.Number}";
        }

        var open = (int)(await First(session, "SELECT @@TRANCOUNT;"))!;
        Assert.Equal(expected, $"{error}, {open.ToString(CultureInfo.InvariantCulture)} open");
    }

    [Fact]
    public async Task A_guarded_read_by_a_nonclustered_key_can_deadlock_with_a_delete_by_another_index()
    {
        // The guard reads the key's index alone, so it locks its key there and not the row. The delete finds the row by its other
        // index, locks it and waits for the key; the read then waits for the row. The delete's priority makes the read the one that fails.
        await using var scratch = await server.ScratchAsync();
        var token = TestContext.Current.CancellationToken;
        await scratch.ExecuteAsync("""
            CREATE TABLE dbo.obs_order (order_id int NOT NULL PRIMARY KEY NONCLUSTERED, code int NOT NULL UNIQUE, placed_on date NOT NULL);
            INSERT INTO dbo.obs_order VALUES (1, 10, '2026-11-16');
            """, token);
        await using var reader = await scratch.OpenAsync(token);
        await using var deleter = await scratch.OpenAsync(token);
        await using var watcher = await scratch.OpenAsync(token);
        var reading = await ScratchDatabase.SessionOfAsync(reader, token);
        var deleting = await ScratchDatabase.SessionOfAsync(deleter, token);

        await using var guard = new SqlCommand($"BEGIN TRAN; SELECT 1 FROM dbo.obs_order {Locks} WHERE order_id = 1;", reader);
        Assert.Equal(1, await guard.ExecuteScalarAsync(token));
        await using var delete = new SqlCommand("SET DEADLOCK_PRIORITY HIGH; DELETE FROM dbo.obs_order WHERE code = 10;", deleter);
        var deleted = delete.ExecuteNonQueryAsync(token);
        await ScratchDatabase.BlockedByAsync(watcher, deleting, reading, deleted, token);

        await using var read = new SqlCommand($"SELECT placed_on FROM dbo.obs_order {Held} WHERE order_id = 1;", reader);
        Assert.Equal(1205, (await Assert.ThrowsAsync<SqlException>(() => read.ExecuteScalarAsync(token))).Number);
        await deleted;
    }
}
