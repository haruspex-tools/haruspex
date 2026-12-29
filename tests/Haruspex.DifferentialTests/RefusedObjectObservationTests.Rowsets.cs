using System.Globalization;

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

    private const string BesideRowsets = "CREATE TABLE dbo.g (id int NOT NULL PRIMARY KEY, n nvarchar(max) NULL, d date NULL, x xml NULL);";

    /// <summary>A call of each rowset function that not every level has, over <c>dbo.g AS g</c>, and the lowest level that finds it.</summary>
    private static readonly (int From, string Call)[] LevelledRowsets =
    [
        (130, "STRING_SPLIT(g.n, ',')"), (130, "OPENJSON(g.n)"), (160, "GENERATE_SERIES(1, 5)"), (170, "REGEXP_MATCHES('a', 'a')"), (170, "REGEXP_SPLIT_TO_TABLE('a', 'a')"),
    ];

    /// <summary>The same with a flag or with columns given.</summary>
    private static readonly string[] OtherRowsets = ["STRING_SPLIT(g.n, ',', 1)", "STRING_SPLIT(g.n, ',', CAST(1 AS bit))", "OPENJSON(g.n) WITH (value int '$.v', ordinal int '$.o')"];

    /// <summary>Statements refused for something beside the call that every level refuses.</summary>
    private static readonly string[] BesideACall =
    [
        "SELECT ABS(g.x) AS z FROM dbo.g AS g CROSS APPLY {0} AS q;", "SELECT g.id FROM dbo.g AS g CROSS APPLY {0} AS q ORDER BY 1 + 1;", "SELECT g.id, COUNT(*) AS z FROM dbo.g AS g CROSS APPLY {0} AS q;",
        "SELECT d.id FROM (SELECT g.id, 1 FROM dbo.g AS g CROSS APPLY {0} AS q) AS d;", "UPDATE g SET x = g.d FROM dbo.g AS g CROSS APPLY {0} AS q;", "INSERT INTO dbo.g (id, x) SELECT g.id, g.d FROM dbo.g AS g CROSS APPLY {0} AS q;",
    ];

    /// <summary>The same beside a table that isn't there, which puts the statement off whatever the call is.</summary>
    private static readonly string[] BesideAMissingTable =
    [
        "SELECT ABS(g.x) AS z FROM dbo.g AS g CROSS APPLY {0} AS q CROSS JOIN dbo.nowhere AS o;", "SELECT ABS(g.x) AS z FROM dbo.nowhere AS o CROSS JOIN dbo.g AS g CROSS APPLY {0} AS q;",
        "SELECT g.id, COUNT(*) AS z FROM dbo.g AS g CROSS APPLY {0} AS q WHERE EXISTS (SELECT * FROM dbo.nowhere);",
    ];

    /// <summary>A document over nothing but the call, which <c>AUTO</c> refuses as it has no table to name its elements by.</summary>
    private static readonly string[] AutoOverACall = ["SELECT (SELECT * FROM {0} AS q FOR XML AUTO) AS z;", "SELECT (SELECT * FROM {0} AS q FOR JSON AUTO) AS z;"];

    /// <summary>Statements that name something else of the call's, of the table's or of the project's that may not be there.</summary>
    private static readonly string[] BesideAnotherName =
    [
        "SELECT ABS(g.x) AS z, q.not_there FROM dbo.g AS g CROSS APPLY {0} AS q;", "SELECT ABS(g.x) AS z, g.not_there FROM dbo.g AS g CROSS APPLY {0} AS q;", "SELECT ABS(g.x) AS z, q.value FROM dbo.g AS g CROSS APPLY {0} AS q;",
        "SELECT ABS(g.x) AS z, q.ordinal FROM dbo.g AS g CROSS APPLY {0} AS q;", "SELECT ABS(g.x) AS z, ordinal FROM dbo.g AS g CROSS APPLY {0} AS q;", "SELECT ABS(g.x) AS z, dbo.no_function(g.id) AS y FROM dbo.g AS g CROSS APPLY {0} AS q;",
        "SELECT ABS(g.x) AS z, CAST(g.id AS dbo.no_type) AS y FROM dbo.g AS g CROSS APPLY {0} AS q;", "SELECT g.id FROM dbo.nowhere AS g CROSS APPLY {0} AS q; SELECT ABS(x) AS z FROM dbo.g;", "SELECT ABS(x) AS z FROM dbo.g; SELECT g.id FROM dbo.g AS g CROSS APPLY {0} AS q;",
        "SELECT g.id FROM dbo.g AS g CROSS APPLY {0} AS q;",
    ];

    [Theory]
    [InlineData(100)]
    [InlineData(110)]
    [InlineData(120)]
    [InlineData(130)]
    [InlineData(140)]
    [InlineData(150)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task What_refuses_a_statement_that_reads_a_rowset_function_the_level_has_is_said(int level)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await Server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(AtLevel(level), token);
        await scratch.ExecuteAsync(BesideRowsets, token);
        await using var session = await scratch.SessionAsync(token);

        // Read alone, the call is of an object that isn't there below its level, and works from there.
        foreach (var (from, call) in LevelledRowsets)
            Assert.Equal((call, level < from ? "208" : null), (call, await RefusedModules.FirstError(session, $"SELECT q.* FROM dbo.g AS g CROSS APPLY {call} AS q;", token)));

        static string[] In(IEnumerable<string> statements, IEnumerable<string> calls) => [.. calls.SelectMany(c => statements.Select(s => s.Replace("{0}", c, StringComparison.Ordinal)))];
        async Task<IReadOnlyList<(string Statement, string? Error, string? Said)>> Both(string[] statements)
        {
            var errors = new List<string?>();
            foreach (var statement in statements)
                errors.Add(await RefusedModules.FirstError(session, $"CREATE OR ALTER PROCEDURE dbo.many AS {statement}", token));
            var said = RefusedModules.Warned(BesideRowsets, statements.Select((s, i) => string.Create(CultureInfo.InvariantCulture, $"CREATE PROCEDURE dbo.p{i} AS {s}")), level);
            return [.. statements.Select((s, i) => (s, errors[i], said.GetValueOrDefault(string.Create(CultureInfo.InvariantCulture, $"dbo.p{i}"))))];
        }

        // So what else is wrong with the statement refuses the procedure from that level, and puts it off below.
        var beside = await Both(In(BesideACall, LevelledRowsets.Select(r => r.Call)));
        Assert.Equal([], beside.Where(b => b.Error != b.Said));
        Assert.Equal([.. LevelledRowsets.SelectMany(r => BesideACall.Select(_ => level >= r.From))], beside.Select(b => b.Error is not null));

        var auto = await Both(In(AutoOverACall, LevelledRowsets.Select(r => r.Call.Replace("g.n", "'[1]'", StringComparison.Ordinal))));
        Assert.Equal([], auto.Where(a => a.Error != a.Said));
        Assert.Equal([.. LevelledRowsets.SelectMany(r => new[] { level >= r.From ? "6800" : null, level >= r.From ? "13600" : null })], auto.Select(a => a.Error));

        var missing = await Both(In(BesideAMissingTable, LevelledRowsets.Select(r => r.Call)));
        Assert.Equal([], missing.Where(m => m.Error is not null || m.Said is not null));

        // Of the rest something may go unsaid, and nothing said is untrue. Below 130 the WITH of an OPENJSON is a fault of the text, one of two errors.
        var others = await Both([.. In(BesideAnotherName, [.. LevelledRowsets.Select(r => r.Call), .. OtherRowsets]), .. In(BesideACall, OtherRowsets), .. In(BesideAMissingTable, OtherRowsets)]);
        Assert.Equal([], others.Where(o => o.Said is not null && !o.Said.Split(" or ").Contains(o.Error)));
    }
}
