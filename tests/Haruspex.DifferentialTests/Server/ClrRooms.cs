using System.Collections.Concurrent;

namespace Haruspex.DifferentialTests.Server;

/// <summary>
/// The databases the CLR observations run in, a pool of rooms for each collation (<see cref="RoomPool"/>). A test has a room to
/// itself, commits what it does there, and leaves; its objects are dropped, and the room goes to the next test if its options and
/// catalogue are then as they were when it was made. If they aren't, it is dropped, and another is made when one is needed
/// (<see cref="ClrRoom.EmptyAsync"/>).
/// </summary>
/// <remarks>
/// Making a room is slow, since the server creates one assembly at a time, so it is done once a room rather than once a test, and
/// one at a time here too. Until 12 Dec 2026 each test made a database and waited, with a statement's 30 seconds, for a lock every
/// CLR test took in turn, as they shared one assembly's trust. On a busy server the wait was longer, and a test that gave up
/// withdrew the trust while the test holding the lock still used it. The rooms commit, rather than roll back as a
/// <see cref="WriteSession"/> does, because an error that ends the transaction would take what the test made with it.
/// </remarks>
internal sealed class ClrRooms(SqlServerFixture server, int limit, TimeSpan patience) : IDisposable
{
    private readonly ConcurrentDictionary<string, RoomPool> pools = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ClrRoom> rooms = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim making = new(1, 1);

    /// <summary>A room, the calling test's own until the result is disposed.</summary>
    /// <param name="collation">The database's collation; null for the server's.</param>
    public async Task<ClrDatabase> EnterAsync(string? collation)
    {
        if (ClrAssembly.WhyNotCompiled is { } why)
            Assert.Skip(why);
        var token = TestContext.Current.CancellationToken;
        var pool = pools.GetOrAdd(collation ?? "", _ => new RoomPool(limit, patience, t => MakeAsync(collation, t)));
        var place = await pool.EnterAsync(token);
        var room = rooms[place.Database];
        try
        {
#pragma warning disable CA2000 // The session is the returned ClrDatabase's.
            return new ClrDatabase(room, await room.SessionAsync(token), () => LeaveAsync(place, room));
#pragma warning restore CA2000
        }
        catch
        {
            await LeaveAsync(place, room);
            throw;
        }
    }

    public void Dispose()
    {
        foreach (var pool in pools.Values)
            pool.Dispose();
        making.Dispose();
    }

    private async Task<string> MakeAsync(string? collation, CancellationToken token)
    {
        await making.WaitAsync(token);
        try
        {
            var room = await ClrRoom.MakeAsync(server, collation);
            rooms[room.Name] = room;
            return room.Name;
        }
        finally
        {
            making.Release();
        }
    }

    private async Task LeaveAsync(RoomPool.Room place, ClrRoom room)
    {
        if (await room.EmptyAsync() is null)
        {
            place.Dispose();
            return;
        }

        rooms.TryRemove(room.Name, out _);
        place.GiveUp();
        await room.DisposeAsync();
    }
}
