namespace Haruspex.DifferentialTests;

// What SQL Server does with a module that has an error of its own after it names a view or function that isn't there: one the server
// refused, one over a missing table, itself, or one created later. It defers the statement and creates the module, so
// HAR2109 says nothing of it (RefusedObjectTests.Reads).
public partial class BindingObservationTests
{
    /// <summary>A module that names <c>dbo.f</c> before its own error (8155), as a scalar function, a source or a view.</summary>
    private const string CallsFirst = "SELECT 5 AS z FROM dbo.item WHERE dbo.f() = 1 AND EXISTS (SELECT 1 FROM (SELECT 1) AS d)";
    private const string AppliesFirst = "SELECT 5 AS z FROM dbo.f() AS m CROSS JOIN (SELECT 1) AS d";
    private const string ReadsFirst = "SELECT 5 AS z FROM dbo.f CROSS JOIN (SELECT 1) AS d";

    [Theory]
    [InlineData(160, "CREATE FUNCTION dbo.f() RETURNS int AS BEGIN DECLARE @r TABLE (k int NULL); UPDATE @r SET k = 1, k = 2; RETURN 1; END;", "! 264", CallsFirst, "run ! 4121")]
    [InlineData(170, "CREATE FUNCTION dbo.f() RETURNS int AS BEGIN DECLARE @r TABLE (k int NULL); UPDATE @r SET k = 1, k = 2; RETURN 1; END;", "! 264", CallsFirst, "run ! 4121")]
    [InlineData(170, "CREATE FUNCTION dbo.f() RETURNS @r TABLE (k int NULL) AS BEGIN UPDATE @r SET k = 1, k = 2; RETURN; END;", "! 264", AppliesFirst, "run ! 208")]
    [InlineData(160, "CREATE VIEW dbo.f AS SELECT 5 AS k WHERE REGEXP_LIKE(N'a', N'a');", "! 195", ReadsFirst, "run ! 208")]
    [InlineData(120, "CREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN SELECT s.value AS k FROM STRING_SPLIT(N'a', N',') AS s;", "! 208", AppliesFirst, "run ! 208")]
    [InlineData(170, "CREATE VIEW dbo.f AS SELECT 5 AS k FROM dbo.nowhere;", "! 208", ReadsFirst, "run ! 208")]
    [InlineData(170, "CREATE FUNCTION dbo.f() RETURNS int WITH SCHEMABINDING AS BEGIN RETURN (SELECT COUNT(*) FROM dbo.nowhere); END;", "! 208", CallsFirst, "run ! 4121")]
    // Over a function the server creates, the module's own error stands, though the function is over a missing table.
    [InlineData(170, "CREATE FUNCTION dbo.f() RETURNS int AS BEGIN RETURN (SELECT COUNT(*) FROM dbo.nowhere); END;", null, CallsFirst, "! 8155")]
    [InlineData(170, "CREATE FUNCTION dbo.f() RETURNS int AS BEGIN RETURN 1; END;", null, CallsFirst, "! 8155")]
    public async Task A_module_that_reads_one_the_server_does_not_create_is_created_and_fails_when_it_runs(int level, string definition, string? refused, string query, string outcome)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(AtLevel(level), token);
        await scratch.ExecuteAsync("CREATE TABLE dbo.item (id int NOT NULL PRIMARY KEY);", token);
        await using var session = await scratch.SessionAsync(token);

        Assert.Equal(refused, await Executed(session, definition, token));
        Assert.Equal(outcome, await Executed(session, $"CREATE PROCEDURE dbo.p AS {query};", token) ?? $"run {await Executed(session, "EXEC dbo.p;", token)}");
    }

    [Fact]
    public async Task A_function_that_calls_itself_or_one_created_after_it_is_created_whatever_its_error()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync("CREATE TABLE dbo.item (id int NOT NULL PRIMARY KEY);", token);
        await using var session = await scratch.SessionAsync(token);
        static string Calls(string name, string callee) =>
            $"CREATE FUNCTION dbo.{name}() RETURNS int AS BEGIN RETURN (SELECT 5 FROM dbo.item WHERE dbo.{callee}() = 1 AND EXISTS (SELECT 1 FROM (SELECT 1) AS d)); END;";

        Assert.Null(await Executed(session, Calls("f", "f"), token));

        // Of two that call each other, the one with the error is created when it comes first, and refused when it comes second.
        Assert.Null(await Executed(session, Calls("a", "b"), token));
        Assert.Null(await Executed(session, "CREATE FUNCTION dbo.b() RETURNS int AS BEGIN RETURN dbo.a(); END;", token));
        Assert.Null(await Executed(session, "DROP FUNCTION dbo.a;", token));
        Assert.Equal("! 8155", await Executed(session, Calls("a", "b"), token));
    }
}
