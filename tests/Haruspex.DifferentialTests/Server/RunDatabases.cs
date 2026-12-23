namespace Haruspex.DifferentialTests.Server;

/// <summary>
/// The databases a run of the query maker has made and not yet dropped, so that a run stopped part-way drops them. A database is
/// named here before its <c>CREATE</c> is sent, and once the run is stopping none is made: naming one and taking the list to drop
/// are each one step, so no <c>CREATE</c> slips in between (<see cref="SqlServerFixture"/> learnt this for the test databases).
/// </summary>
internal sealed class RunDatabases(Func<string, Task> create, Func<string, Task> drop)
{
    private readonly Lock gate = new();
    private readonly List<(string Name, Task Creation)> made = [];
    private Task? stop;

    public async Task CreateAsync(string name)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (gate)
        {
            if (stop is not null)
                throw new InvalidOperationException("The run is stopping, so no database is made.");
            made.Add((name, done.Task));
        }

        try
        {
            await create(name).ConfigureAwait(false);
        }
        finally
        {
            // Failed or not: a CREATE that timed out may still have made its database.
            done.TrySetResult();
        }
    }

    /// <summary>Drops one database, which its batch is done with. One whose drop fails is tried again when the run stops.</summary>
    public async Task DropAsync(string name)
    {
        await drop(name).ConfigureAwait(false);
        lock (gate)
            made.RemoveAll(m => m.Name == name);
    }

    /// <summary>Makes no more databases, and drops those left once each <c>CREATE</c> under way has ended. Every caller waits for the one drop.</summary>
    /// <exception cref="Exception">The first drop that failed, once every other has been tried.</exception>
    public Task StopAsync()
    {
        lock (gate)
            return stop ??= DropLeftAsync([.. made]);
    }

    /// <summary>Drops what is left while the process stops, waiting for it, with nobody to report a failure to but standard error.</summary>
    public void StopOnExit()
    {
        try
        {
            if (!StopAsync().Wait(TimeSpan.FromMinutes(1)))
                Console.Error.WriteLine("haruspex: dropping the query maker's databases took over a minute; some may be left on the server.");
        }
        catch (AggregateException e)
        {
            Console.Error.WriteLine($"haruspex: the query maker's databases could not all be dropped while stopping: {e.InnerException?.Message}");
        }
    }

    private async Task DropLeftAsync(List<(string Name, Task Creation)> left)
    {
        Exception? first = null;
        await Task.WhenAny(Task.WhenAll(left.Select(m => m.Creation)), Task.Delay(TimeSpan.FromSeconds(30))).ConfigureAwait(false);
        foreach (var (name, _) in left)
        {
            try
            {
                await drop(name).ConfigureAwait(false);
            }
#pragma warning disable CA1031 // Whatever stopped one drop, the others are still tried; the first is thrown after them.
            catch (Exception e)
#pragma warning restore CA1031
            {
                first ??= e;
            }
        }

        if (first is not null)
            throw first;
    }
}
