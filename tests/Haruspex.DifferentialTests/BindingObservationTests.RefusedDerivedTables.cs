using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

// What SQL Server refuses at CREATE for a derived table, CTE or VALUES list whose columns aren't each named once, in every kind of
// module and in a batch, with the error it gives and the order it checks them in; when it waits until the statement runs instead
// (deferred name resolution); and that what a compatibility level refuses at CREATE comes first, over a missing table too. The
// errors, the order and the remedies of HAR2109 for them (RefusedObjectTests.DerivedTables).
public partial class BindingObservationTests
{
    /// <summary>Each kind of module a query is put in, and how it is run once created; the batch is run as it is.</summary>
    public static TheoryData<string> Kinds { get; } = ["view", "inline", "multi", "scalar", "procedure", "trigger", "batch"];

    /// <summary>
    /// Each form, a <c>WITH</c> (or none) and a query of one column <c>z</c>, and what every kind gives at 160 and 170: <c>! n</c>
    /// when refused at CREATE, nothing when created and run.
    /// </summary>
    private static readonly (string With, string Query, string Outcome)[] DerivedForms =
    [
        ("", "SELECT 5 AS z FROM (SELECT 1) AS d", "! 8155"),
        ("", "SELECT 5 AS z FROM (SELECT qty + 1 FROM dbo.item) AS d", "! 8155"),
        ("", "SELECT * FROM (SELECT qty + 1 FROM dbo.item) AS d", "! 8155"),
        ("", "SELECT 5 AS z FROM (SELECT 1 AS a, 2 AS a) AS d", "! 8156"),
        ("", "SELECT 5 AS z FROM (SELECT 1 AS a, 2 AS A) AS d", "! 8156"),
        ("", "SELECT 5 AS z FROM (SELECT * FROM dbo.item AS a JOIN dbo.item AS b ON a.id = b.id) AS d", "! 8156"),
        ("", "SELECT 5 AS z FROM (SELECT 1 AS a, 2 AS b) AS d (x, x)", "! 8156"),
        ("", "SELECT 5 AS z FROM (SELECT 1 AS a, 2 AS b) AS d (x)", "! 8158"),
        ("", "SELECT 5 AS z FROM (SELECT 1 AS a) AS d (x, y)", "! 8159"),
        ("", "SELECT 5 AS z FROM (VALUES (1)) AS v", "! 8155"),
        ("", "SELECT 5 AS z FROM (VALUES (1, 2)) AS v (a)", "! 8158"),
        ("", "SELECT 5 AS z FROM (VALUES (1, 2), (3)) AS v (a, b)", "! 10709"),
        ("WITH c AS (SELECT 1)", "SELECT 5 AS z FROM c", "! 8155"),
        ("WITH c AS (SELECT 1 AS a, 2 AS a)", "SELECT 5 AS z FROM c", "! 8156"),
        ("WITH c (x, x) AS (SELECT 1, 2)", "SELECT 5 AS z FROM c", "! 8156"),
        ("WITH c (x) AS (SELECT 1 AS a, 2 AS b)", "SELECT 5 AS z FROM c", "! 8158"),
        ("WITH c (x, y) AS (SELECT 1 AS a)", "SELECT 5 AS z FROM c", "! 8159"),
        ("WITH c AS (SELECT 1 UNION ALL SELECT 1 FROM c)", "SELECT 5 AS z FROM c", "! 8155"),
        ("WITH c AS (SELECT qty + 1 FROM dbo.item)", "SELECT 5 AS z FROM dbo.item", "! 8155"),
        ("WITH c (a) AS (SELECT id, qty FROM dbo.item)", "SELECT 5 AS z FROM dbo.item", "! 8158"),
        ("", "SELECT 5 AS z WHERE EXISTS (SELECT * FROM (SELECT 1) AS d)", "! 8155"),
        ("", "SELECT 5 AS z FROM dbo.item AS i CROSS APPLY (SELECT 1) AS d", "! 8155"),
        ("", "SELECT (SELECT COUNT(*) FROM (SELECT 1) AS d) AS z", "! 8155"),
        ("", "SELECT 5 AS z FROM (SELECT a FROM (SELECT 1 AS a, 2) AS e) AS d", "! 8155"),

        // A missing name later in binding order than the derived table doesn't defer it.
        ("", "SELECT 5 AS z FROM (SELECT 1) AS d CROSS JOIN dbo.nowhere AS n", "! 8155"),
        ("", "SELECT 5 AS z FROM (SELECT 1) AS d WHERE EXISTS (SELECT 1 FROM dbo.nowhere)", "! 8155"),

        // What creates each: a column list of the right length, the second query of a UNION unnamed, a column in parentheses.
        ("", "SELECT 5 AS z FROM (SELECT 1) AS d (a)", ""),
        ("", "SELECT 5 AS z FROM (SELECT 1 AS a, 2 AS a) AS d (x, y)", ""),
        ("", "SELECT 5 AS z FROM (SELECT 1 AS a UNION SELECT 2) AS d", ""),
        ("", "SELECT 5 AS z FROM (SELECT (qty) FROM dbo.item) AS d", ""),
        ("", "SELECT 5 AS z FROM (SELECT $node_id FROM dbo.person) AS d", ""),
        ("WITH c (a) AS (SELECT 1)", "SELECT 5 AS z FROM c", ""),

        // FOR XML and FOR JSON give one column without a name, whatever the select list holds; a set operation before it is
        // refused (1086), which haruspex doesn't check.
        ("", "SELECT 5 AS z FROM (SELECT id AS a, qty AS b FROM dbo.item FOR JSON PATH) AS j", "! 8155"),
        ("", "SELECT 5 AS z FROM (SELECT id, qty FROM dbo.item FOR XML RAW) AS h", "! 8155"),
        ("", "SELECT 5 AS z FROM (SELECT id, qty FROM dbo.item FOR JSON PATH) AS j (a, b)", "! 8159"),
        ("WITH c AS (SELECT id, qty FROM dbo.item FOR XML PATH)", "SELECT 5 AS z FROM c", "! 8155"),
        ("", "SELECT 5 AS z FROM (SELECT id AS a, qty AS b FROM dbo.item FOR JSON PATH) AS j (doc)", ""),
        ("", "SELECT 5 AS z FROM (SELECT id, qty FROM dbo.item FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS j (doc)", ""),
        ("", "SELECT 5 AS z FROM dbo.item AS i CROSS APPLY (SELECT i.id AS b, i.qty AS p FOR XML PATH(''), ROOT('div')) AS h (doc)", ""),
        ("", "SELECT 5 AS z FROM (SELECT id, qty FROM dbo.item FOR XML PATH, TYPE) AS h (doc)", ""),
        ("", "SELECT 5 AS z FROM (SELECT * FROM dbo.item FOR XML AUTO) AS h (doc)", ""),
        ("", "SELECT 5 AS z FROM (SELECT id AS a, qty AS a FROM dbo.item FOR XML PATH) AS h (doc)", ""),
        ("", "SELECT 5 AS z FROM (SELECT j.doc FROM (SELECT id, qty FROM dbo.item FOR JSON PATH) AS j (doc)) AS d", ""),
        ("WITH c (doc) AS (SELECT id, qty FROM dbo.item FOR JSON PATH)", "SELECT 5 AS z FROM c", ""),
        ("", "SELECT 5 AS z FROM (SELECT id FROM dbo.item UNION ALL SELECT qty FROM dbo.item FOR XML PATH) AS h (doc)", "! 1086"),
        ("WITH c (doc) AS (SELECT id FROM dbo.item UNION SELECT qty FROM dbo.item FOR JSON PATH)", "SELECT 5 AS z FROM c", "! 1086"),
        ("", "SELECT 5 AS z FROM (SELECT id FROM dbo.nowhere UNION ALL SELECT qty FROM dbo.item FOR XML PATH) AS h (doc)", "! 1086"),

        // FOR JSON gives each column a key: a column without a name is refused (13605) before a name twice, which PATH refuses
        // (13601), dotted names nesting under another's key included, and AUTO takes; keys are compared exactly.
        ("", "SELECT 5 AS z FROM (SELECT id AS a, qty AS a FROM dbo.item FOR JSON PATH) AS j (doc)", "! 13601"),
        ("", "SELECT 5 AS z FROM (SELECT id AS a, qty AS a FROM dbo.item FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS j", "! 13601"),
        ("WITH c (doc) AS (SELECT id AS a, qty AS a FROM dbo.item FOR JSON PATH)", "SELECT 5 AS z FROM c", "! 13601"),
        ("", "SELECT 5 AS z FROM (SELECT id + 1, qty AS a, id AS a FROM dbo.item FOR JSON PATH) AS j (doc)", "! 13605"),
        ("", "SELECT 5 AS z FROM (SELECT id AS a, qty AS a, id + 1 FROM dbo.item FOR JSON PATH) AS j (doc)", "! 13605"),
        ("", "SELECT 5 AS z FROM (SELECT id + 1, qty FROM dbo.item FOR JSON AUTO) AS j (doc)", "! 13605"),
        ("", "SELECT 5 AS z FROM (SELECT id AS a, qty AS [a.b] FROM dbo.item FOR JSON PATH) AS j (doc)", "! 13601"),
        ("", "SELECT 5 AS z FROM (SELECT id AS a, qty AS a FROM dbo.item FOR JSON AUTO) AS j (doc)", ""),
        ("", "SELECT 5 AS z FROM (SELECT id AS a, qty AS A FROM dbo.item FOR JSON PATH) AS j (doc)", ""),

        // Parentheses around the query change nothing.
        ("", "SELECT 5 AS z FROM ((SELECT id AS a FROM dbo.item FOR XML PATH)) AS j", "! 8155"),
        ("", "SELECT 5 AS z FROM ((SELECT id AS a FROM dbo.item FOR JSON PATH)) AS j (a, b)", "! 8159"),
        ("", "SELECT 5 AS z FROM ((SELECT id AS a, qty AS a FROM dbo.item FOR JSON PATH)) AS j", "! 13601"),
        ("", "SELECT 5 AS z FROM ((SELECT id + 1, qty FROM dbo.item FOR JSON PATH)) AS j (doc)", "! 13605"),
        ("", "SELECT j.doc AS z FROM ((SELECT id FROM dbo.item UNION ALL SELECT qty FROM dbo.item FOR XML PATH)) AS j (doc)", "! 1086"),
        ("", "SELECT 5 AS z FROM ((SELECT id AS a, qty AS b FROM dbo.item FOR XML PATH)) AS j (doc) WHERE j.doc IS NOT NULL", ""),
        ("WITH c (doc) AS ((SELECT id, qty FROM dbo.item FOR XML PATH, TYPE))", "SELECT 5 AS z FROM c WHERE c.doc IS NOT NULL", ""),

        // FOR BROWSE is refused as the text is parsed, over a missing table too, which haruspex doesn't check.
        ("", "SELECT 5 AS z FROM (SELECT id AS a FROM dbo.item FOR BROWSE) AS d", "! 176"),
        ("", "SELECT 5 AS z FROM (SELECT id, qty FROM dbo.item FOR BROWSE) AS d (a, b)", "! 176"),
        ("WITH c AS (SELECT id AS a FROM dbo.item FOR BROWSE)", "SELECT 5 AS z FROM c", "! 176"),
        ("", "SELECT 5 AS z FROM (SELECT a FROM dbo.nowhere FOR BROWSE) AS d", "! 176"),
    ];

    /// <summary>
    /// A missing table read before the derived table: a view or inline function is refused for it (208), every other kind is created
    /// and fails when the statement runs (<c>run ! 208</c>); a batch fails either way.
    /// </summary>
    private static readonly (string With, string Query)[] DeferredForms =
    [
        ("", "SELECT 5 AS z FROM (SELECT 1 FROM dbo.nowhere) AS d"),
        ("WITH c AS (SELECT 1 FROM dbo.nowhere)", "SELECT 5 AS z FROM c"),
        ("", "SELECT 5 AS z FROM dbo.nowhere AS n CROSS JOIN (SELECT 1) AS d"),
        ("WITH m AS (SELECT a FROM dbo.nowhere), c AS (SELECT 1)", "SELECT 5 AS z FROM c CROSS JOIN m"),
    ];

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task Each_derived_table_cte_or_values_list_whose_columns_are_not_each_named_once_is_refused_at_create(string kind)
    {
        foreach (var level in new[] { 160, 170 })
        {
            var outcomes = await EachCreated(level, kind, DerivedForms.Select(f => (f.With, f.Query)));
            Assert.Equal(DerivedForms.Select(f => $"{f.With} {f.Query}: {f.Outcome}"), outcomes);
        }
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task A_derived_table_after_a_missing_table_is_refused_for_that_or_fails_when_it_runs(string kind)
    {
        var expected = kind switch
        {
            "view" or "inline" or "batch" => "! 208",
            _ => "run ! 208",
        };
        var outcomes = await EachCreated(170, kind, DeferredForms);
        Assert.Equal(DeferredForms.Select(f => $"{f.With} {f.Query}: {expected}"), outcomes);
    }

    [Theory]
    // The statements in order; in one, its CTEs, then FROM's sources left to right, a join's ON after its sides, then WHERE,
    // HAVING, the select list and ORDER BY; a UNION's first query first; a derived table's contents before its own columns; a
    // CTE named twice found at its second name, before that one's query is bound.
    [InlineData("", "SELECT 5 AS z FROM (SELECT 1 AS a, 1 AS a) AS d CROSS JOIN (SELECT 1) AS e", 8156)]
    [InlineData("", "SELECT 5 AS z FROM (SELECT 1) AS e CROSS JOIN (SELECT 1 AS a, 1 AS a) AS d", 8155)]
    [InlineData("", "SELECT 5 AS z FROM (SELECT 1 AS a, 1 AS a) AS d WHERE EXISTS (SELECT * FROM (SELECT 1) AS e)", 8156)]
    [InlineData("", "SELECT (SELECT COUNT(*) FROM (SELECT 1) AS e) AS z FROM (SELECT 1 AS a, 1 AS a) AS d", 8156)]
    [InlineData("", "SELECT (SELECT COUNT(*) FROM (SELECT 1) AS e) AS z WHERE EXISTS (SELECT * FROM (SELECT 1 AS a, 1 AS a) AS d)", 8156)]
    [InlineData("", "SELECT (SELECT COUNT(*) FROM (SELECT 1 AS a, 1 AS a) AS d) AS z FROM dbo.item GROUP BY qty HAVING EXISTS (SELECT * FROM (SELECT 1) AS e)", 8155)]
    [InlineData("", "SELECT 5 AS z FROM dbo.item JOIN (SELECT 1 AS a, 1 AS a) AS d ON EXISTS (SELECT * FROM (SELECT 1) AS e)", 8156)]
    [InlineData("", "SELECT 5 AS z FROM (SELECT 1 FROM (SELECT 1 AS a, 1 AS a) AS e) AS d", 8156)]
    [InlineData("", "SELECT 5 AS z FROM (SELECT 1 AS a, 1 AS a) AS d UNION ALL SELECT 6 FROM (SELECT 1) AS e", 8156)]
    [InlineData("", "SELECT 5 AS z FROM (SELECT 1, 2 AS a, 3 AS a) AS d", 8155)]
    [InlineData("", "SELECT 5 AS z FROM (SELECT 1 AS a, 2 AS a, 3) AS d", 8155)]
    [InlineData("", "SELECT 5 AS z FROM (SELECT 1 AS a, 2 AS b, 3 AS c) AS d (x, x)", 8158)]
    [InlineData("", "SELECT 5 AS z FROM (SELECT 1 AS a) AS d (x, x)", 8159)]
    [InlineData("WITH c AS (SELECT 1)", "SELECT 5 AS z FROM (SELECT 1 AS a, 1 AS a) AS d CROSS JOIN c", 8155)]
    [InlineData("WITH a AS (SELECT 1), a AS (SELECT 2 AS x)", "SELECT 5 AS z FROM a", 8155)]
    [InlineData("WITH a AS (SELECT 1 AS x), a AS (SELECT 2)", "SELECT 5 AS z FROM a", 239)]
    [InlineData("WITH c (a) AS (SELECT 1 AS x, 2 AS y FROM (SELECT 1) AS d)", "SELECT 5 AS z FROM c", 8155)]
    public async Task Where_several_derived_tables_are_refused_the_server_reports_one_first(string with, string query, int error)
    {
        Assert.Equal([$"{with} {query}: ! {error}"], await EachCreated(170, "view", [(with, query)]));
        Assert.Equal([$"{with} {query}: ! {error}"], await EachCreated(170, "procedure", [(with, query)]));
    }

    [Theory]
    [InlineData("SELECT 5 AS z FROM (SELECT 1 AS a, 1 AS a) AS d; SELECT 5 AS z FROM (SELECT 1) AS e;", "! 8156")]
    [InlineData("SELECT 1 AS one; RETURN; SELECT 5 AS z FROM (SELECT 1) AS d;", "! 8155")]
    [InlineData("SELECT a FROM dbo.nowhere; SELECT 5 AS z FROM (SELECT 1) AS d;", "! 8155")]
    [InlineData("IF 1 = 0 SELECT 5 AS z FROM (SELECT 1) AS d; SELECT 1 AS one;", "! 8155")]
    [InlineData("DECLARE @t TABLE (a int); SELECT 5 AS z FROM (SELECT * FROM @t AS x CROSS JOIN @t AS y) AS d;", "! 8156")]
    [InlineData("DECLARE @p int = 1; SELECT 5 AS z FROM (SELECT @p) AS d;", "! 8155")]
    [InlineData("MERGE dbo.audit AS t USING (SELECT 1) AS s ON 1 = 0 WHEN NOT MATCHED THEN INSERT (id) VALUES (1);", "! 8155")]
    [InlineData("CREATE TABLE #w (a int); SELECT 5 AS z FROM (SELECT 1 FROM #w) AS d;", "run ! 8155")]
    [InlineData("SELECT 5 AS z FROM (SELECT 1 FROM #w) AS d;", "run ! 208")]
    public async Task A_procedure_is_refused_for_a_derived_table_wherever_it_stands_unless_its_names_wait_until_it_runs(string body, string outcome) =>
        Assert.Equal([$" {body}: {outcome}"], await EachCreated(170, "procedure", [("", body)]));

    [Theory]
    // Each refused at CREATE whatever else the module holds, before a derived table's error, and over a missing table too.
    [InlineData(160, "", "SELECT 5 AS z FROM dbo.nowhere AS n WHERE REGEXP_LIKE(N'a', N'a')", 195)]
    [InlineData(160, "", "SELECT 5 AS z FROM (SELECT 1) AS d WHERE REGEXP_LIKE(N'a', N'a')", 195)]
    [InlineData(150, "", "SELECT 5 AS z FROM dbo.nowhere AS n WINDOW w AS (ORDER BY n.a)", 102)]
    [InlineData(100, "", "SELECT 5 AS z FROM dbo.nowhere AS n WHERE TRY_CONVERT(int, n.a) = 1", 195)]
    [InlineData(100, "", "SELECT 5 AS z FROM (SELECT 1) AS d WHERE TRY_CONVERT(int, N'1') = 1", 195)]
    [InlineData(100, "", "SELECT PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY n.a) OVER () AS z FROM dbo.nowhere AS n", 10762)]
    [InlineData(150, "", "SELECT LEN(TRIM(LEADING N'x' FROM n.a)) AS z FROM dbo.nowhere AS n", 102)]
    [InlineData(120, "", "SELECT j.v AS z FROM dbo.nowhere AS n CROSS APPLY OPENJSON(n.a) WITH (v int) AS j", 319)]
    public async Task What_a_level_refuses_is_refused_at_create_before_anything_else(int level, string with, string query, int error)
    {
        foreach (var kind in new[] { "view", "inline", "multi", "scalar", "procedure", "trigger", "batch" })
            Assert.Equal([$"{with} {query}: ! {error}"], await EachCreated(level, kind, [(with, query)]));
    }

    [Theory]
    [InlineData(160, "SELECT 1 AS one; RETURN; SELECT 5 AS z WHERE REGEXP_LIKE(N'a', N'a');", "! 195")]
    [InlineData(160, "SELECT 5 AS z FROM (SELECT 1) AS d; SELECT 5 AS z WHERE REGEXP_LIKE(N'a', N'a');", "! 195")]
    [InlineData(150, "SELECT 5 AS z FROM (SELECT 1) AS d; SELECT 5 AS z FROM dbo.item WINDOW w AS (ORDER BY id);", "! 102")]
    [InlineData(170, "SELECT 5 AS z FROM dbo.item WHERE REGEXP_LIKE(N'a', N'a');", "")]
    [InlineData(160, "SELECT 5 AS z FROM dbo.item WINDOW w AS (ORDER BY id);", "")]
    public async Task What_a_level_refuses_refuses_a_procedure_wherever_it_stands(int level, string body, string outcome) =>
        Assert.Equal([$" {body}: {outcome}"], await EachCreated(level, "procedure", [("", body)]));

    /// <summary>
    /// What creating each of <paramref name="forms"/> as a <paramref name="kind"/> gives, in one database at
    /// <paramref name="level"/>: <c>! n</c> when refused, <c>run ! n</c> when created and run with an error, nothing when created and run.
    /// </summary>
    private async Task<List<string>> EachCreated(int level, string kind, IEnumerable<(string With, string Query)> forms)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(AtLevel(level), token);
        await scratch.ExecuteAsync("CREATE TABLE dbo.item (id int NOT NULL PRIMARY KEY, label nvarchar(10) NULL, qty int NOT NULL); INSERT INTO dbo.item VALUES (7, N'seven', 9); CREATE TABLE dbo.audit (id int NOT NULL); CREATE TABLE dbo.person (id int NOT NULL) AS NODE;", token);
        await using var session = await scratch.SessionAsync(token);
        var outcomes = new List<string>();
        var i = 0;
        foreach (var (with, query) in forms)
        {
            var name = $"dbo.m{++i}";
            var (create, run) = kind switch
            {
                "view" => ($"CREATE VIEW {name} AS {with} {query};", $"SELECT * FROM {name};"),
                "inline" => ($"CREATE FUNCTION {name}() RETURNS TABLE AS RETURN {with} {query};", $"SELECT * FROM {name}();"),
                "multi" => ($"CREATE FUNCTION {name}() RETURNS @r TABLE (z int) AS BEGIN {with} INSERT INTO @r (z) {query}; RETURN; END;", $"SELECT * FROM {name}();"),
                "scalar" => ($"CREATE FUNCTION {name}() RETURNS int AS BEGIN DECLARE @r TABLE (z int); {with} INSERT INTO @r (z) {query}; RETURN 1; END;", $"SELECT {name}();"),
                "procedure" => ($"CREATE PROCEDURE {name} AS {with} {query};", $"EXEC {name};"),
                "trigger" => ($"CREATE TRIGGER {name} ON dbo.audit AFTER INSERT AS {with} {query};", "INSERT INTO dbo.audit VALUES (1);"),
                _ => (null, $"{with} {query};"),
            };
            var outcome = create is null ? null : await Executed(session, create, token);
            if (outcome is null)
            {
                var ran = await Executed(session, run, token);
                outcome = ran is null ? "" : create is null ? ran : $"run {ran}";
                if (kind == "trigger" && create is not null)
                    _ = await Executed(session, $"DROP TRIGGER {name};", token);
            }

            outcomes.Add($"{with} {query}: {outcome}");
        }

        return outcomes;
    }

    /// <summary>Runs <paramref name="batch"/>, reading every result: <c>! n</c> for the error it raises, null when it raises none.</summary>
    private static async Task<string?> Executed(DatabaseSession session, string batch, CancellationToken token)
    {
        await using var command = session.Command(batch);
        try
        {
            await using var reader = await command.ExecuteReaderAsync(token);
            while (await reader.NextResultAsync(token))
            {
            }

            return null;
        }
        catch (SqlException error)
        {
            return string.Create(CultureInfo.InvariantCulture, $"! {error.Number}");
        }
    }
}
