namespace Haruspex.DifferentialTests;

// What SQL Server does with a built-in rowset function the declared level doesn't have, wherever it stands: it takes it for an
// object that isn't there (208), which refuses a view or inline function at CREATE and defers the statement in any other kind, so
// that the call fails when it reaches it. The facts HAR2109 and the walk rest on for it (RefusedObjectTests.Rowsets).
public partial class RefusedObjectObservationTests
{
    /// <summary>Each place a rowset function stands in a query, at 120, which has none of STRING_SPLIT, OPENJSON and GENERATE_SERIES.</summary>
    private static readonly string[] RowsetQueries =
    [
        "SELECT value AS v FROM STRING_SPLIT('a,b', ',')",
        "SELECT 1 AS one WHERE EXISTS (SELECT * FROM STRING_SPLIT('a,b', ','))",
        "SELECT (SELECT COUNT(*) FROM OPENJSON('[1]')) AS n",
        "WITH s AS (SELECT value FROM GENERATE_SERIES(1, 3)) SELECT value AS v FROM s",
        "SELECT i.id FROM dbo.item AS i CROSS APPLY STRING_SPLIT(i.label, ',') AS s",
    ];

    [Fact]
    public async Task A_view_or_inline_function_over_a_rowset_the_level_lacks_is_refused_and_any_other_module_fails_when_it_reaches_it()
    {
        Assert.Equal([.. RowsetQueries.Select(q => $"{q}: ! 208")], await EachBodyCreated(120, "view", RowsetQueries));
        Assert.Equal([.. RowsetQueries.Select(q => $"{q}: ! 208")], await EachBodyCreated(120, "inline", RowsetQueries));
        foreach (var kind in new[] { "procedure", "trigger", "batch" })
            Assert.Equal([.. RowsetQueries.Select(q => $"{q}: {(kind == "batch" ? "" : "run ")}! 208")], await EachBodyCreated(120, kind, RowsetQueries));

        string[] guarded = ["DECLARE @n int = (SELECT COUNT(*) FROM STRING_SPLIT('a,b', ','))", "DECLARE @n int; IF EXISTS (SELECT * FROM OPENJSON('[1]')) SET @n = 1"];
        Assert.Equal([.. guarded.Select(b => $"{b}: run ! 208")], await EachBodyCreated(120, "multi", guarded));
        Assert.Equal([.. guarded.Select(b => $"{b}: run ! 208")], await EachBodyCreated(120, "scalar", guarded));

        // At the level that has them, all are taken.
        Assert.Equal([.. RowsetQueries.Select(q => $"{q}: ")], await EachBodyCreated(160, "view", RowsetQueries));
    }

    [Fact]
    public async Task A_rowset_the_level_lacks_is_found_as_the_project_s_function_of_its_name()
    {
        // Below its level, a one-part name is looked for in the default schema, so a function of the project's of that name is
        // read in its place; from its level, the built-in is.
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await Server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(AtLevel(120), token);
        await scratch.ExecuteAsync("CREATE FUNCTION dbo.STRING_SPLIT(@s nvarchar(10), @d nchar(1)) RETURNS TABLE AS RETURN SELECT N'own' AS value;", token);
        await using var session = await scratch.SessionAsync(token);
        Assert.Null(await Executed(session, "CREATE VIEW dbo.v AS SELECT value AS v FROM STRING_SPLIT(N'a,b', N',');", token));
        Assert.Null(await Executed(session, "CREATE PROCEDURE dbo.p AS SELECT value AS v FROM STRING_SPLIT(N'a,b', N',');", token));
        Assert.Null(await Executed(session, "EXEC dbo.p;", token));
    }

    [Theory]
    // The order in a view: the rowset's 208 where its FROM binds it, beside a derived table's 8155.
    [InlineData("SELECT s.value AS v FROM STRING_SPLIT('a', ',') AS s CROSS JOIN (SELECT 1) AS d", "! 208")]
    [InlineData("SELECT s.value AS v FROM (SELECT 1) AS d CROSS JOIN STRING_SPLIT('a', ',') AS s", "! 8155")]
    [InlineData("SELECT 1 AS one FROM (SELECT 1) AS d WHERE EXISTS (SELECT * FROM STRING_SPLIT('a', ','))", "! 8155")]
    [InlineData("SELECT (SELECT COUNT(*) FROM STRING_SPLIT('a', ',')) AS n FROM (SELECT 1 AS k) AS d WHERE EXISTS (SELECT * FROM (SELECT 1) AS e)", "! 8155")]
    [InlineData("SELECT 1 AS one FROM (SELECT 1 AS k) AS d WHERE EXISTS (SELECT * FROM STRING_SPLIT('a', ',')) AND EXISTS (SELECT * FROM (SELECT 1) AS e)", "! 208")]
    public async Task Where_a_rowset_and_a_derived_table_are_refused_the_server_reports_one_first(string query, string outcome) =>
        Assert.Equal([$"{query}: {outcome}"], await EachBodyCreated(120, "view", [query]));
}
