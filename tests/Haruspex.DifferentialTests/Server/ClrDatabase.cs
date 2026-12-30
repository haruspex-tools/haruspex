using Haruspex.DifferentialTests.Validation;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests.Server;

/// <summary>
/// A test's session in a database in which the CLR assembly is created as <c>Shelf</c>, the test's own until it is disposed
/// (<see cref="ClrRoom"/>). What the test does there is committed.
/// </summary>
internal sealed class ClrDatabase(ClrRoom room, ScratchSession session, Func<Task> leave) : IAsyncDisposable
{
    /// <summary>The database's name.</summary>
    public string Name => room.Name;

    /// <summary>The hash the server trusts the database's assembly by, as a T-SQL binary literal.</summary>
    public string Hash => room.Assembly.Hash;

    /// <summary>A database made for the caller alone and dropped, with its assembly's trust, when it is disposed.</summary>
    /// <param name="server">The server.</param>
    public static async Task<ClrDatabase> CreateAsync(SqlServerFixture server)
    {
        if (ClrAssembly.WhyNotCompiled is { } why)
            Assert.Skip(why);
#pragma warning disable CA2000 // The room and its session are the returned ClrDatabase's, or the room is disposed below.
        var room = await ClrRoom.MakeAsync(server, collation: null);
        try
        {
            return new ClrDatabase(room, await room.SessionAsync(TestContext.Current.CancellationToken), () => room.DisposeAsync().AsTask());
#pragma warning restore CA2000
        }
        catch
        {
            await room.DisposeAsync();
            throw;
        }
    }

    /// <summary>Runs a batch.</summary>
    public async Task ExecuteAsync(string batch)
    {
        await using var command = session.Command(batch);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Every result set a batch returns, as a client reads them.</summary>
    /// <param name="batch">The batch.</param>
    /// <param name="seconds">How long it may take; null for the client's own limit, 30 seconds.</param>
    public async Task<CallOutcome> CallAsync(string batch, int? seconds = null)
    {
        await using var command = session.Command(batch);
        if (seconds is { } limit)
            command.CommandTimeout = limit;
        return await ObservedCall.Read(command, errorsAsMessages: false, TestContext.Current.CancellationToken);
    }

    /// <summary>The number of the error a batch fails with; null when it succeeds.</summary>
    public async Task<int?> ErrorAsync(string batch)
    {
        try
        {
            await ExecuteAsync(batch);
            return null;
        }
        catch (SqlException e)
        {
            return e.Number;
        }
    }

    /// <summary>Runs a procedure of the database, with its result sets.</summary>
    public async Task<IReadOnlyList<ObservedResultSet>> RunAsync(string procedure)
    {
        await using var ownSession = await room.SessionAsync(TestContext.Current.CancellationToken);
        return await ProcedureRunner.RunAsync(ownSession, new ProcedureRun(procedure, "none", procedure, new Dictionary<string, RunArgument>()));
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await session.DisposeAsync();
        }
        finally
        {
            await leave();
        }
    }
}
