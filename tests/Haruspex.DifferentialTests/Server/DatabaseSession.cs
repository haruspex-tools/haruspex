using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests.Server;

/// <summary>
/// A connection to a test database: the shared snapshot, or for a write session a room it holds until it is disposed
/// (<see cref="RoomPool"/>). Only <see cref="SqlServerFixture"/> hands them out (<see cref="SqlServerFixture.ReadAsync"/>,
/// <see cref="SqlServerFixture.WriteAsync"/>), and it gives no connection string away, so a test cannot reach a database
/// except through a session. <c>DifferentialConnectionTests</c>, in the unit project, fails if one opens a connection of its own.
/// </summary>
public abstract partial class DatabaseSession : IAsyncDisposable
{
    private readonly SqlConnection connection;
    private readonly IDisposable? pass;
    private bool impersonates;

    private protected DatabaseSession(SqlConnection connection, SqlTransaction? transaction, IDisposable? pass)
    {
        this.connection = connection;
        Transaction = transaction;
        this.pass = pass;
    }

    private protected SqlTransaction? Transaction { get; }

    /// <summary>
    /// A command on this session's connection, inside its transaction if it has one. Once one says <c>EXECUTE AS</c>, the
    /// connection is not used again after this session: an error that ends the batch skips its <c>REVERT</c>, and SQL Server
    /// kills a session that the pool resets while it still impersonates, in the next test to take it ("the session is in the
    /// kill state", error 596, observed on 12 Dec 2026). The text is read, rather than the server asked who the session runs
    /// as, because an impersonated <c>dbo</c> or <c>sa</c> has the login's own name and SID.
    /// </summary>
    public SqlCommand Command(string sql)
    {
        impersonates |= ExecuteAs().IsMatch(sql);
#pragma warning disable CA2100 // The tests' own SQL, and the repository's: running it is the point.
        return new(sql, connection, Transaction);
#pragma warning restore CA2100
    }

    /// <summary>A bulk copy on this session's connection, inside its transaction if it has one, as an application loads rows.</summary>
    public SqlBulkCopy BulkCopy(SqlBulkCopyOptions options) => new(connection, options, Transaction);

    public async ValueTask DisposeAsync()
    {
        try
        {
            await EndAsync().ConfigureAwait(false);
        }
        finally
        {
            try
            {
                if (impersonates)
                    Discard();
                await connection.DisposeAsync().ConfigureAwait(false);
            }
            finally
            {
                // Last, so no other session is given the room while this one's locks may still be held.
                pass?.Dispose();
            }
        }

        GC.SuppressFinalize(this);
    }

    private protected virtual Task EndAsync() => Task.CompletedTask;

    /// <summary>Keeps this session's connection out of the pool, so no later session is handed it.</summary>
    private protected void Discard() => SqlConnection.ClearPool(connection);

    [GeneratedRegex(@"\bEXEC(?:UTE)?\s+AS\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExecuteAs();
}
