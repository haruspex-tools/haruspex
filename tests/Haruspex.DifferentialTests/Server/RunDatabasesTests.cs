namespace Haruspex.DifferentialTests.Server;

/// <summary>What a stopped run of the query maker does with its databases, with a server played by the test.</summary>
public class RunDatabasesTests
{
    [Fact]
    public async Task A_run_stopped_while_a_database_is_being_made_waits_for_it_and_drops_it()
    {
        var made = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dropped = new List<string>();
        var databases = new RunDatabases(_ => made.Task, name =>
        {
            dropped.Add(name);
            return Task.CompletedTask;
        });

        var creating = databases.CreateAsync("hx_one");
        var stopping = databases.StopAsync();
        Assert.False(stopping.IsCompleted);
        Assert.Empty(dropped);
        made.SetResult();
        await creating;
        await stopping;

        Assert.Equal(["hx_one"], dropped);
    }

    [Fact]
    public async Task A_run_that_is_stopping_makes_no_more_databases()
    {
        var made = new List<string>();
        var databases = new RunDatabases(name =>
        {
            made.Add(name);
            return Task.CompletedTask;
        }, _ => Task.CompletedTask);

        await databases.StopAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => databases.CreateAsync("hx_late"));
        Assert.Empty(made);
    }

    [Fact]
    public async Task A_database_whose_drop_fails_does_not_keep_the_others_and_is_tried_again_when_the_run_stops()
    {
        var tries = new List<string>();
        var databases = new RunDatabases(_ => Task.CompletedTask, name =>
        {
            tries.Add(name);
            return name == "hx_bad" ? Task.FromException(new InvalidOperationException("in use")) : Task.CompletedTask;
        });
        foreach (var name in new[] { "hx_done", "hx_bad", "hx_last" })
            await databases.CreateAsync(name);

        await databases.DropAsync("hx_done");
        await Assert.ThrowsAsync<InvalidOperationException>(() => databases.DropAsync("hx_bad"));
        await Assert.ThrowsAsync<InvalidOperationException>(databases.StopAsync);

        // One dropped by its batch isn't dropped again; one whose drop failed is.
        Assert.Equal(["hx_done", "hx_bad", "hx_bad", "hx_last"], tries);
    }

    [Fact]
    public async Task A_database_whose_creation_failed_is_still_dropped_since_the_server_may_have_made_it()
    {
        var dropped = new List<string>();
        var databases = new RunDatabases(_ => Task.FromException(new TimeoutException()), name =>
        {
            dropped.Add(name);
            return Task.CompletedTask;
        });

        await Assert.ThrowsAsync<TimeoutException>(() => databases.CreateAsync("hx_slow"));
        await databases.StopAsync();

        Assert.Equal(["hx_slow"], dropped);
    }
}
