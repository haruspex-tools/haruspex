namespace Haruspex.DifferentialTests.Server;

/// <summary>
/// A database the tests of one class share, made once with what they all find in it and only read since: each test works in a
/// transaction that is rolled back. For what is slow to make, such as keys. It is a class fixture, and is dropped after the class.
/// </summary>
public sealed class SharedDatabase : IAsyncDisposable
{
    private readonly SemaphoreSlim making = new(1, 1);
    private ScratchDatabase? database;

    /// <summary>A write session in the database, which the first call makes.</summary>
    /// <param name="server">The server.</param>
    /// <param name="setup">What the database holds: batches, each run by itself and committed. The same at every call.</param>
    /// <param name="token">Cancels the wait for the session.</param>
    internal async Task<WriteSession> WriteAsync(SqlServerFixture server, string[] setup, CancellationToken token)
    {
        await making.WaitAsync(token);
        try
        {
            if (database is null)
            {
#pragma warning disable CA2000 // Kept for the class, or disposed below.
                var made = await server.ScratchAsync();
#pragma warning restore CA2000
                try
                {
                    foreach (var batch in setup)
                        await made.ExecuteAsync(batch, token);
                    database = made;
                }
                catch
                {
                    await made.DisposeAsync();
                    throw;
                }
            }
        }
        finally
        {
            making.Release();
        }

        return await server.WriteInAsync(database.Name, pass: null, token);
    }

    public async ValueTask DisposeAsync()
    {
        making.Dispose();
        if (database is not null)
            await database.DisposeAsync();
    }
}
