using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

public partial class MssqlDriverObservationTests
{
    // ---- a call a NULL argument fails (decision 0158) ------------------------------------------------------------------------

    [Fact]
    public async Task A_call_that_raises_an_error_is_rejected_whatever_it_sent_before_or_after_the_error()
    {
        // A procedure called by execute, as a generated function calls it: an error of severity 16 rejects the request, with no
        // result sets handed over, whether rows or a message were sent before the error (THROW, or RAISERROR and RETURN) or rows
        // after it (RAISERROR, which carries on). So a result set or a message before a guard is no effect a client sees: it sees
        // the error alone.
        var calls = await MssqlDriver.RunAsync(
            server,
            null,
            [
                "CREATE PROCEDURE dbo.obs_driver_rows_then_throw @x int AS SELECT 1 AS early; IF @x IS NULL THROW 50001, N'x is required', 1; SELECT @x AS x;",
                "CREATE PROCEDURE dbo.obs_driver_raise_then_rows @x int AS IF @x IS NULL RAISERROR(N'x is required', 16, 1); SELECT @x AS x;",
                "CREATE PROCEDURE dbo.obs_driver_print_then_throw @x int AS PRINT N'checking'; IF @x IS NULL THROW 50001, N'x is required', 1; SELECT @x AS x;",
                "CREATE PROCEDURE dbo.obs_driver_rows_raise_return @x int AS SELECT 1 AS early; IF @x IS NULL BEGIN RAISERROR(N'x is required', 16, 1); RETURN; END SELECT @x AS x;",
            ],
            [
                new("throw", ParseJson: false, Procedure: "dbo.obs_driver_rows_then_throw", Parameters: new Dictionary<string, object?> { ["x"] = null }),
                new("raise", ParseJson: false, Procedure: "dbo.obs_driver_raise_then_rows", Parameters: new Dictionary<string, object?> { ["x"] = null }),
                new("value", ParseJson: false, Procedure: "dbo.obs_driver_raise_then_rows", Parameters: new Dictionary<string, object?> { ["x"] = 2 }),
                new("print", ParseJson: false, Procedure: "dbo.obs_driver_print_then_throw", Parameters: new Dictionary<string, object?> { ["x"] = null }),
                new("raise and return", ParseJson: false, Procedure: "dbo.obs_driver_rows_raise_return", Parameters: new Dictionary<string, object?> { ["x"] = null }),
            ],
            TestContext.Current.CancellationToken);

        Assert.Equal(50001, calls[0].Error?.Number);
        Assert.Empty(calls[0].Recordsets);
        Assert.Equal(50000, calls[1].Error?.Number);
        Assert.Empty(calls[1].Recordsets);
        Assert.Equal("""{"x":2}""", Compact(OnlyRow(calls[2]).Row));

        // A message before the error, and RAISERROR followed by RETURN after a result set, are rejected the same way.
        Assert.Equal(50001, calls[3].Error?.Number);
        Assert.Empty(calls[3].Recordsets);
        Assert.Equal(50000, calls[4].Error?.Number);
        Assert.Empty(calls[4].Recordsets);
    }
}
