using System.Text.RegularExpressions;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.DifferentialTests;

// What SQL Server refuses as it parses a module, whatever the module names: a WITH that defines a CTE for a SELECT of values alone
// (422), and a FOR BROWSE anywhere but on a SELECT that returns its rows (176, 198, 171, 16907, 114). ConstantSelect and
// BrowseClause, and HAR2109 for them (RefusedObjectTests.Parsed). Each at the lowest and highest level and the one before it.
public partial class BindingObservationTests
{
    private static readonly int[] LowAndHighLevels = [100, 160, 170];

    /// <summary>Every level SQL Server 2025 has, for a few forms of each error.</summary>
    private static readonly int[] EveryLevel = [100, 110, 120, 130, 140, 150, 160, 170];

    /// <summary>Each select list after <c>WITH c AS (SELECT 1 AS x)</c>, and what a procedure and trigger give.</summary>
    private static readonly (string Select, string Outcome)[] SelectsAfterAnUnreadCte =
    [
        ("SELECT 5 AS z", "! 422"),
        ("SELECT ALL 5 AS z", "! 422"),
        ("SELECT 5 AS z, 6 AS y", "! 422"),
        ("(SELECT 5 AS z)", "! 422"),
        ("SELECT x", "! 422"),
        ("SELECT *", "! 422"),
        ("SELECT CASE WHEN 1 IN (1, 2) OR 'a' LIKE 'b' AND NOT 1 BETWEEN 0 AND 2 THEN 5 END AS z", "! 422"),
        ("SELECT CASE 1 WHEN 1 THEN 2 END AS z", "! 422"),
        ("SELECT -1 * (2 + 3) AS z", "! 422"),
        ("SELECT CASE WHEN NULL IS NULL THEN 'a' COLLATE Latin1_General_BIN END AS z", "! 422"),
        ("SELECT GROUPING(1) AS z", "! 422"),
        ("SELECT GROUPING_ID(1) AS z", "! 422"),

        // A clause, or a value that needs a query, read or not.
        ("SELECT x AS z FROM c", ""),
        ("SELECT 5 AS z FROM dbo.item", ""),
        ("SELECT 5 AS z WHERE 1 = 1", ""),
        ("SELECT 5 AS z HAVING 1 = 1", ""),
        ("SELECT 5 AS z ORDER BY z", ""),
        ("SELECT TOP (1) 5 AS z", ""),
        ("SELECT DISTINCT 5 AS z", ""),
        ("SELECT 5 AS z OPTION (RECOMPILE)", ""),
        ("SELECT 5 AS z UNION ALL SELECT 6", ""),
        ("SELECT 5 AS z, (SELECT 1) AS y", ""),
        ("SELECT CASE WHEN EXISTS (SELECT 1) THEN 5 END AS z", ""),
        ("SELECT CASE WHEN 1 IN (SELECT 1) THEN 5 END AS z", ""),
        ("SELECT COUNT(*) AS z", ""),
        ("SELECT 5 AS z, ROW_NUMBER() OVER (ORDER BY (SELECT 1)) AS n", ""),
        ("SELECT 5 AS z, NEXT VALUE FOR dbo.seq AS n", ""),
        ("SELECT 5 AS z, dbo.twice(1) AS y", ""),
        ("SELECT CAST('<a/>' AS xml).value('(/a)[1]', 'nvarchar(9)') AS z", ""),
    ];

    /// <summary>Each body, and what every kind that holds statements gives.</summary>
    private static readonly (string Body, string Outcome)[] BodiesWithAnUnreadCte =
    [
        ("DECLARE @n int; WITH c AS (SELECT 1 AS x) SELECT @n = 5", "! 422"),
        ("DECLARE @n int; WITH c AS (SELECT 1 AS x) SELECT @n = dbo.twice(1)", "! 422"),
        ("DECLARE @n int, @x xml; WITH c AS (SELECT 1 AS x) SELECT @n = @x.value('(/a)[1]', 'int')", "! 422"),
        ("DECLARE @n int; IF 1 = 0 WITH c AS (SELECT 1 AS x) SELECT @n = 5", "! 422"),
        ("DECLARE @n int; WITH c AS (SELECT x FROM dbo.nowhere) SELECT @n = 5", "! 422"),
        ("DECLARE @n int; WITH c AS (SELECT 1) SELECT @n = 5", "! 422"),
        ("DECLARE @n int; WITH c AS (SELECT 1 AS x), c AS (SELECT 1 AS x) SELECT @n = 5", "! 422"),
        ("DECLARE @n int; SELECT @n = 5 FROM (SELECT 1) AS d; WITH c AS (SELECT 1 AS x) SELECT @n = 5", "! 422"),
        ("DECLARE @n int; WITH c AS (SELECT 1 AS x) SELECT @n = (SELECT 1)", ""),
        ("DECLARE @n int; WITH c AS (SELECT 1 AS x) SELECT @n = COUNT(*)", ""),
        ("DECLARE @t TABLE (n int); WITH c AS (SELECT 1 AS x) INSERT INTO @t (n) SELECT 5", ""),
        ("DECLARE k CURSOR LOCAL FOR WITH c AS (SELECT 1 AS x) SELECT 5 AS z", ""),
        ("DECLARE k CURSOR LOCAL FOR SELECT id FROM dbo.item FOR BROWSE", "! 16907"),
        ("DECLARE k CURSOR LOCAL FOR SELECT 1 AS a UNION ALL SELECT 2 FOR BROWSE", "! 16907"),
        ("DECLARE @n int; SELECT @n = id FROM dbo.item FOR BROWSE", "! 114"),
        ("DECLARE @n int; SET @n = (SELECT 1 FOR BROWSE)", "! 176"),
        ("IF EXISTS (SELECT 1 FOR BROWSE) DECLARE @n int", "! 176"),
        ("DECLARE @t TABLE (n int); UPDATE @t SET n = (SELECT 1 FOR BROWSE)", "! 176"),
    ];

    /// <summary>Each query, and what it gives in every kind of module.</summary>
    private static readonly (string With, string Query, string Outcome)[] BrowseForms =
    [
        ("", "SELECT 5 AS z FROM (SELECT id AS a FROM dbo.item FOR BROWSE) AS d", "! 176"),
        ("", "SELECT 5 AS z FROM (SELECT 1 AS a UNION ALL SELECT 2 FOR BROWSE) AS d", "! 176"),
        ("", "SELECT 5 AS z FROM (SELECT a FROM dbo.nowhere FOR BROWSE) AS d", "! 176"),
        ("", "SELECT 5 AS z FROM (SELECT 1) AS e CROSS JOIN (SELECT 1 AS a FOR BROWSE) AS d", "! 176"),
        ("", "SELECT 5 AS z WHERE EXISTS (SELECT 1 FOR BROWSE)", "! 176"),
        ("", "SELECT (SELECT 1 FOR BROWSE) AS z", "! 176"),
        ("WITH c AS (SELECT id AS a FROM dbo.item FOR BROWSE)", "SELECT 5 AS z FROM c", "! 176"),
    ];

    /// <summary>Each statement a function can't hold, and what a procedure and a trigger give.</summary>
    private static readonly (string Body, string Outcome)[] BrowseStatements =
    [
        ("SELECT id AS z FROM dbo.item FOR BROWSE", ""),
        ("WITH c AS (SELECT 1 AS x) SELECT x AS z FROM c FOR BROWSE", ""),
        ("WITH c AS (SELECT 1 AS x) SELECT 5 AS z FOR BROWSE", ""),
        ("SELECT id FROM dbo.item UNION ALL SELECT id FROM dbo.item FOR BROWSE", "! 198"),
        ("SELECT id INTO #q FROM dbo.item FOR BROWSE", "! 171"),
        ("SELECT id INTO #q FROM dbo.item UNION ALL SELECT 1 FOR BROWSE", "! 198"),
        ("(SELECT id AS z FROM dbo.item) FOR BROWSE", ""),
        ("((SELECT id FROM dbo.item UNION ALL SELECT id FROM dbo.item)) FOR BROWSE", "! 198"),
        ("DECLARE k CURSOR LOCAL FOR (SELECT 1 AS a) FOR BROWSE", "! 16907"),
        ("DECLARE @n int; (SELECT @n = 1) FOR BROWSE", "! 114"),
        ("SELECT 1 AS z UNION ALL (SELECT 2 FOR BROWSE)", "! 156"),
        ("(SELECT 1 AS z FOR BROWSE)", "! 156"),
        ("DECLARE k CURSOR LOCAL FOR (SELECT 1 AS a FOR BROWSE)", "! 156"),
    ];

    public static TheoryData<string> StatementKinds { get; } = ["multi", "scalar", "procedure", "trigger"];

    [Fact]
    public async Task A_with_that_defines_a_cte_for_a_select_of_values_alone_is_refused_at_create()
    {
        const string With = "WITH c AS (SELECT 1 AS x)";
        foreach (var level in LowAndHighLevels)
        {
            foreach (var kind in new[] { "procedure", "trigger" })
                Assert.Equal(SelectsAfterAnUnreadCte.Select(f => $"{f.Select}: {f.Outcome}"), await BodiesCreated(level, kind, SelectsAfterAnUnreadCte.Select(f => (f.Select, $"{With} {f.Select}"))));
            foreach (var kind in new[] { "view", "inline" })
                Assert.Equal([$"{With} SELECT 5 AS z: "], await EachCreated(level, kind, [(With, "SELECT 5 AS z")]));
        }
    }

    [Theory]
    [MemberData(nameof(StatementKinds))]
    public async Task An_unread_cte_or_for_browse_is_refused_in_every_kind_that_holds_the_statement(string kind)
    {
        var forms = kind is "procedure" or "trigger" ? [.. BodiesWithAnUnreadCte, .. BrowseStatements] : BodiesWithAnUnreadCte;
        foreach (var level in LowAndHighLevels)
            Assert.Equal(forms.Select(f => $"{f.Body}: {f.Outcome}"), await BodiesCreated(level, kind, forms.Select(f => (f.Body, f.Body))));
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task For_browse_is_refused_wherever_it_isn_t_on_a_select_that_returns_its_rows(string kind)
    {
        (string, string, string)[] own = kind is "view" or "inline"
            ? [("", "SELECT id AS z FROM dbo.item FOR BROWSE", "! 176"), ("", "SELECT 1 AS z UNION ALL SELECT 2 FOR BROWSE", "! 176"), ("", "(SELECT 1 AS z FOR BROWSE)", "! 176"), ("", "SELECT 1 AS z UNION ALL (SELECT 2 FOR BROWSE)", "! 176"), ("", "(SELECT 1 AS z) FOR BROWSE", "! 156")]
            : [];
        (string With, string Query, string Outcome)[] forms = [.. BrowseForms, .. own];
        foreach (var level in LowAndHighLevels)
            Assert.Equal(forms.Select(f => $"{f.With} {f.Query}: {f.Outcome}"), await EachCreated(level, kind, forms.Select(f => (f.With, f.Query))));
    }

    [Theory]
    // In the text's order with what else is refused as it is parsed, a SELECT of values alone only where its statement ends.
    [InlineData("SELECT z FROM (SELECT 1 AS z FOR BROWSE) AS d; WITH c AS (SELECT 1 AS x) SELECT 5 AS z", 176)]
    [InlineData("WITH c AS (SELECT 1 AS x) SELECT 5 AS z; SELECT z FROM (SELECT 1 AS z FOR BROWSE) AS d", 422)]
    [InlineData("SELECT 1 AS a UNION ALL SELECT d.a FROM (SELECT 2 AS a FOR BROWSE) AS d FOR BROWSE", 176)]
    [InlineData("DECLARE k CURSOR LOCAL FOR SELECT d.a FROM (SELECT 2 AS a FOR BROWSE) AS d FOR BROWSE", 176)]
    [InlineData("DECLARE @n int; SELECT @n = 1 FOR BROWSE; SELECT d.a FROM (SELECT 2 AS a FOR BROWSE) AS d", 114)]
    [InlineData("WITH c AS (SELECT a FROM (SELECT 1 AS a FOR BROWSE) AS d) SELECT 5 AS z", 176)]
    [InlineData("WITH c AS (SELECT 1 AS x) SELECT CASE WHEN REGEXP_LIKE(N'a', N'a') THEN 5 END AS z", 195)]
    [InlineData("SELECT h.doc FROM (SELECT 1 AS a UNION SELECT 2 FOR XML RAW) AS h (doc); WITH c AS (SELECT 1 AS x) SELECT 5 AS z", 1086)]
    [InlineData("WITH c AS (SELECT 1 AS x) SELECT 5 AS z; SELECT h.doc FROM (SELECT 1 AS a UNION SELECT 2 FOR XML RAW) AS h (doc)", 422)]
    [InlineData("WITH c AS (SELECT 1 AS x) SELECT 5 AS z; DECLARE @v int; MERGE dbo.item AS t USING (SELECT 1 AS k) AS s ON t.id = s.k WHEN MATCHED THEN UPDATE SET @v = qty = 1", 422)]
    [InlineData("PRINT (SELECT -'a')", 1046)]
    [InlineData("PRINT -'a' + (SELECT 1)", 403)]
    [InlineData("PRINT (SELECT 1 AS z FOR BROWSE)", 1046)]
    [InlineData("SELECT COALESCE(NULL, NULL) AS z; PRINT (SELECT 1)", 1046)]
    [InlineData("PRINT (SELECT 1); DELETE dbo.item OUTPUT (SELECT 1) AS z", 1046)]
    [InlineData("DELETE dbo.item OUTPUT (SELECT 1) AS z; PRINT (SELECT 1)", 10705)]
    [InlineData("DELETE dbo.item OUTPUT -'a' AS y, (SELECT 1) AS z", 403)]
    [InlineData("DELETE dbo.item OUTPUT (SELECT 1) AS z WHERE id = -'a'", 10705)]
    [InlineData("WITH c AS (SELECT 1 AS x) SELECT 5 AS z; PRINT (SELECT 1)", 422)]
    public async Task An_unread_cte_or_for_browse_is_reported_in_the_text_s_order(string body, int error) =>
        Assert.Equal([$"{body}: ! {error}"], await BodiesCreated(160, "procedure", [(body, body)]));

    /// <summary>
    /// Every scalar function and aggregate in the catalogue, called for a value alone after a <c>WITH</c> that defines a CTE: at 170,
    /// where every one exists, <see cref="ConstantSelect"/> says 422 exactly where the server does, but for a <c>PARSE</c> into a type
    /// it doesn't take, refused first for that (10761). At a lower level the server refuses each that is said for, for 422 or since
    /// the level lacks the function.
    /// </summary>
    [Fact]
    public async Task Each_function_needs_a_query_or_not_as_constant_select_says()
    {
        string[] calls = [.. CatalogueSweep.Functions.Concat(CatalogueSweep.Windows).Select(f => f.Replace("{0}", "1", StringComparison.Ordinal)).Distinct(), .. OtherCalls, "GROUPING(1)", "GROUPING_ID(1)", .. AggregateFunctions.All.Take(10).Select(f => $"{f.Name}(1)")];
        var said = calls.Where(Said).ToHashSet();

        foreach (var level in LowAndHighLevels)
        {
            var outcomes = await BodiesCreated(level, "procedure", calls.Select(c => (c, $"WITH c AS (SELECT 1 AS x) SELECT {c} AS z")), run: false);
            var refused = calls.Zip(outcomes).Where(o => o.Second == $"{o.First}: ! 422").Select(o => o.First).ToHashSet();
            Assert.True(refused.IsSubsetOf(said), "Refused for 422, and not said to be: " + string.Join("; ", refused.Except(said)));
            var others = calls.Zip(outcomes).Where(o => said.Contains(o.First) && !refused.Contains(o.First)).Select(o => o.Second).ToList();
            Assert.All(others, o => Assert.Matches(level == 170 ? "^PARSE.*! 10761$" : "^PARSE.*! 10761$|! (102|195|156|319|10762)$", o));
        }

        static bool Said(string call)
        {
            using var text = new StringReader($"WITH c AS (SELECT 1 AS x) SELECT {call} AS z;");
            var statements = new TSql170Parser(initialQuotedIdentifiers: true).ParseStatementList(text, out var errors);
            Assert.True(errors.Count == 0, call);
            return ConstantSelect.First(statements) is not null;
        }
    }

    /// <summary>Those the sweep calls no function of.</summary>
    private static readonly string[] OtherCalls =
        ["ISNULL(1, 2)", "NEXT VALUE FOR dbo.seq", "$PARTITION.pf(1)", "TEXTPTR('a')", "AI_GENERATE_EMBEDDINGS('a' USE MODEL m)", "CASE WHEN REGEXP_LIKE(N'a', N'a') THEN 1 END"];

    /// <summary>
    /// <c>IDENTITY</c> is refused with an error of its own there (177), and <c>UPDATE</c> is a trigger's condition: <see cref="ConstantSelect"/>
    /// says nothing of either.
    /// </summary>
    [Fact]
    public void Each_function_in_the_catalogue_is_called_for_a_value_alone()
    {
        var called = CatalogueSweep.Functions.Concat(OtherCalls).SelectMany(c => Word().Matches(c)).Select(m => m.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Equal(["identity", "update"], ScalarFunctions.All.Select(f => f.Name).Where(n => !called.Contains(n)).Order());
    }

    [GeneratedRegex(@"AT TIME ZONE|NEXT VALUE FOR|@@\w+|\$?\w+")]
    private static partial Regex Word();

    /// <summary>
    /// What creating each body as a <paramref name="kind"/> gives, <c>! n</c> when refused, nothing when created and run, and
    /// <c>run ! n</c> where it is run and fails.
    /// </summary>
    private async Task<List<string>> BodiesCreated(int level, string kind, IEnumerable<(string Shown, string Body)> bodies, bool run = true)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(AtLevel(level), token);
        await scratch.ExecuteAsync("CREATE TABLE dbo.item (id int NOT NULL PRIMARY KEY, qty int NOT NULL); CREATE TABLE dbo.audit (id int NOT NULL); CREATE SEQUENCE dbo.seq AS int;", token);
        await scratch.ExecuteAsync("CREATE FUNCTION dbo.twice (@x int) RETURNS int AS BEGIN RETURN @x * 2; END;", token);
        await using var session = await scratch.SessionAsync(token);
        var outcomes = new List<string>();
        var i = 0;
        foreach (var (shown, body) in bodies)
        {
            var name = $"dbo.m{++i}";
            var (create, call) = kind switch
            {
                "multi" => ($"CREATE FUNCTION {name}() RETURNS @r TABLE (z int) AS BEGIN {body}; RETURN; END;", $"SELECT * FROM {name}();"),
                "scalar" => ($"CREATE FUNCTION {name}() RETURNS int AS BEGIN {body}; RETURN 1; END;", $"SELECT {name}();"),
                "trigger" => ($"CREATE TRIGGER {name} ON dbo.audit AFTER INSERT AS {body};", "INSERT INTO dbo.audit VALUES (1);"),
                _ => ($"CREATE PROCEDURE {name} AS {body};", $"EXEC {name};"),
            };
            var outcome = await Executed(session, create, token);
            if (outcome is null && run)
                outcome = await Executed(session, call, token) is { } failed ? $"run {failed}" : null;
            if (kind == "trigger")
                _ = await Executed(session, $"DROP TRIGGER IF EXISTS {name};", token);
            outcomes.Add($"{shown}: {outcome}");
        }

        return outcomes;
    }

    [Fact]
    public async Task What_the_server_refuses_as_it_parses_is_refused_alike_at_every_level()
    {
        (string Body, string Outcome)[] bodies =
        [
            ("WITH c AS (SELECT 1 AS x) SELECT 5 AS z", "! 422"),
            ("DECLARE @n int; WITH c AS (SELECT 1 AS x) SELECT @n = 5", "! 422"),
            ("SELECT 5 AS z FROM (SELECT id FROM dbo.item FOR BROWSE) AS d", "! 176"),
            ("WITH c AS (SELECT id FROM dbo.item FOR BROWSE) SELECT id FROM c", "! 176"),
            ("SELECT id FROM dbo.item UNION ALL SELECT 2 FOR BROWSE", "! 198"),
            ("SELECT id INTO #q FROM dbo.item FOR BROWSE", "! 171"),
            ("DECLARE k CURSOR LOCAL FOR SELECT id FROM dbo.item FOR BROWSE", "! 16907"),
            ("DECLARE @n int; SELECT @n = id FROM dbo.item FOR BROWSE", "! 114"),
            ("SELECT id FROM dbo.nowhere WHERE id = -'a'", "! 403"),
            ("WITH c AS (SELECT 1 AS x) SELECT -0x01 AS z", "! 403"),
            ("PRINT (SELECT 1)", "! 1046"),
            ("PRINT CASE WHEN EXISTS (SELECT 1 FROM dbo.nowhere) THEN 1 END", "! 1046"),
            ("DECLARE @n int = (SELECT 1); PRINT @n", ""),
            ("DELETE dbo.nowhere OUTPUT (SELECT 1) AS z", "! 10705"),
            ("DECLARE @t TABLE (z int); DELETE dbo.item OUTPUT (SELECT 1) INTO @t", "! 10705"),
            ("MERGE dbo.item AS t USING (SELECT 1 AS k) AS s ON t.id = s.k WHEN MATCHED THEN DELETE OUTPUT 1 + (SELECT 1) AS z", "! 10705"),
            ("UPDATE dbo.item SET qty = (SELECT 1) OUTPUT inserted.id", ""),
        ];
        foreach (var level in EveryLevel)
            Assert.Equal(bodies.Select(b => $"{b.Body}: {b.Outcome}"), await BodiesCreated(level, "procedure", bodies.Select(b => (b.Body, b.Body)), run: false));
    }
}
