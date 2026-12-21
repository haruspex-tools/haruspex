using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

// What SQL Server refuses as it parses a module, whatever the module names: a WITH that defines a CTE for a SELECT of values alone
// (422), and a FOR BROWSE anywhere but on a SELECT that returns its rows.
// Why: docs/decisions/0234-what-else-sql-server-refuses-at-create-refuses-its-module.md.
public partial class RefusedObjectTests
{
    private const string UnreadWhy = "its WITH defines the CTE c for a SELECT of values alone, which SQL Server refuses (error 422)";
    private const string UnreadRemedy = "remove the WITH, or read the CTE in the SELECT's FROM";
    private const string BrowseWhy = "its FOR BROWSE isn't on a SELECT statement of its own, which SQL Server refuses (error 176)";

    /// <summary>Every kind whose body holds statements, and a query file.</summary>
    private static readonly string[] BodyKinds = ["multi", "scalar", "procedure", "trigger", "file"];

    /// <summary>Select lists that need no query, each after <c>WITH c AS (SELECT 1 AS x)</c>.</summary>
    public static TheoryData<string> ValuesAlone { get; } =
    [
        "5 AS z", "ALL 5 AS z", "5 AS z, 6 AS y", "x", "*", "GETDATE() AS z", "DATEDIFF(day, '20260101', '20260102') AS z", "@@ROWCOUNT AS z", "CURRENT_USER AS z", "CASE WHEN 1 IN (1, 2) THEN 5 END AS z", "IIF(1 = 1, 1, 2) AS z",
        "CASE 1 WHEN 1 THEN 2 END AS z", "COALESCE(NULL, 1) AS z", "LEFT(N'a', 1) AS z", "CAST('a' AS varchar(5)) AS z", "TRY_CONVERT(int, '1') AS z", "GROUPING(1) AS z", "JSON_OBJECT('a': 1) AS z",
        "CASE WHEN 'a' LIKE 'b' AND NOT 1 BETWEEN 0 AND 2 THEN 1 END AS z", "-1 * (2 + 3) AS z", "5 AS z WINDOW w AS (ORDER BY (SELECT 1))",
    ];

    /// <summary>What saves such a SELECT from 422, whether or not it reads the CTE.</summary>
    public static TheoryData<string> NotValuesAlone { get; } =
    [
        "SELECT 5 AS z WHERE 1 = 1", "SELECT 5 AS z FROM dbo.item", "SELECT x AS z FROM c", "SELECT TOP (1) 5 AS z", "SELECT DISTINCT 5 AS z", "SELECT 5 AS z ORDER BY z", "SELECT 5 AS z HAVING 1 = 1",
        "SELECT 5 AS z UNION ALL SELECT 6", "SELECT 5 AS z OPTION (RECOMPILE)", "SELECT 5 AS z, (SELECT 1) AS y", "SELECT COUNT(*) AS z", "SELECT MAX(5) AS z", "SELECT 5 AS z, ROW_NUMBER() OVER (ORDER BY (SELECT 1)) AS n",
        "SELECT 5 AS z, dbo.twice(1) AS y", "SELECT CASE WHEN EXISTS (SELECT 1) THEN 5 END AS z", "SELECT 5 AS z, NEXT VALUE FOR dbo.seq AS n", "(SELECT 5 AS z) ORDER BY 1", "SELECT 5 AS z, CAST('<a/>' AS xml).value('(/a)[1]', 'int') AS y",
    ];

    [Theory]
    [MemberData(nameof(ValuesAlone))]
    public void A_with_that_defines_a_cte_for_a_select_of_values_alone_refuses_its_procedure(string list) =>
        Assert.Equal([$"dbo.p1: {UnreadWhy}, so the procedure cannot be created; {UnreadRemedy}."], Refusals(BodyIn("procedure", $"WITH c AS (SELECT 1 AS x) SELECT {list}").Outcome).Select(d => d.Message));

    [Theory]
    [MemberData(nameof(NotValuesAlone))]
    public void A_with_whose_select_needs_a_query_is_not_said_to_be_refused(string select)
    {
        var (outcome, reader) = BodyIn("procedure", $"WITH c AS (SELECT 1 AS x) {select}", more: "CREATE SEQUENCE dbo.seq AS int;\nGO\nCREATE FUNCTION dbo.twice (@x int) RETURNS int AS BEGIN RETURN @x * 2; END;");

        Assert.Empty(Refusals(outcome));
        Assert.NotNull(Object(outcome.Expected(), reader).Results);
    }

    [Theory]
    [InlineData("DECLARE @n int; WITH c AS (SELECT 1 AS x) SELECT @n = 5")]
    [InlineData("DECLARE @n int; WITH c AS (SELECT 1 AS x) (SELECT @n = 5)")]
    // A user's function doesn't save a SELECT that sets a variable, one the project lacks included.
    [InlineData("DECLARE @n int; WITH c AS (SELECT 1 AS x) SELECT @n = dbo.nowhere(1)")]
    [InlineData("DECLARE @n int, @x xml; WITH c AS (SELECT 1 AS x) SELECT @n = @x.value('(/a)[1]', 'int')")]
    // The text alone decides it: reached or not, over a missing table, and before what binding refuses.
    [InlineData("DECLARE @n int; IF 1 = 0 WITH c AS (SELECT 1 AS x) SELECT @n = 5")]
    [InlineData("DECLARE @n int; WITH c AS (SELECT x FROM dbo.nowhere) SELECT @n = 5")]
    [InlineData("DECLARE @n int; WITH c AS (SELECT 1) SELECT @n = 5")]
    [InlineData("DECLARE @n int; WITH c AS (SELECT 1 AS x), c AS (SELECT 1 AS x) SELECT @n = 5")]
    [InlineData("DECLARE @n int; SELECT @n = 5 FROM (SELECT 1) AS d; WITH c AS (SELECT 1 AS x) SELECT @n = 5")]
    public void A_with_for_a_select_that_sets_a_variable_refuses_every_kind_with_statements(string body)
    {
        foreach (var kind in BodyKinds)
        {
            var (outcome, reader) = BodyIn(kind, body);
            var (name, noun) = Named(kind);
            var detail = $"{name}: {UnreadWhy}, so the {noun}; {UnreadRemedy}.";
            Assert.Equal(kind == "file" ? [] : [detail], Refusals(outcome).Select(d => d.Message));
            if (kind != "trigger")
                Assert.Contains(outcome.Expected().Unknowns, u => u.Object == reader && u.Detail == detail);
        }
    }

    [Theory]
    [InlineData("DECLARE @n int; WITH c AS (SELECT 1 AS x) SELECT @n = (SELECT 1)")]
    [InlineData("DECLARE @n int; WITH c AS (SELECT 1 AS x) SELECT @n = COUNT(*)")]
    [InlineData("DECLARE @t TABLE (n int); WITH c AS (SELECT 1 AS x) INSERT INTO @t (n) SELECT 5")]
    [InlineData("DECLARE k CURSOR LOCAL FOR WITH c AS (SELECT 1 AS x) SELECT 5 AS z")]
    public void An_unread_cte_the_server_takes_is_not_warned_of(string body)
    {
        foreach (var kind in BodyKinds)
            Assert.Empty(Refusals(BodyIn(kind, body).Outcome));
    }

    [Fact]
    public void A_view_or_inline_function_of_values_alone_may_define_a_cte()
    {
        foreach (var kind in new[] { "view", "inline" })
        {
            var (outcome, reader) = InKind(kind, "WITH c AS (SELECT 1 AS x)", "SELECT 5 AS z", null, null);
            Assert.Empty(Refusals(outcome));
            Assert.DoesNotContain(outcome.Expected().Unknowns, u => u.Object == reader);
        }
    }

    /// <summary>Each query with a FOR BROWSE inside it, which every kind is refused for.</summary>
    public static TheoryData<string, string, string> BrowseInside { get; } = Crossed(
    [
        ("", "SELECT d.a AS z FROM (SELECT id AS a FROM dbo.item FOR BROWSE) AS d"),
        ("", "SELECT 5 AS z FROM (SELECT id, qty FROM dbo.item FOR BROWSE) AS d (a, b)"),
        ("", "SELECT 5 AS z FROM (SELECT 1 AS a UNION ALL SELECT 2 FOR BROWSE) AS d"),
        ("", "SELECT 5 AS z WHERE EXISTS (SELECT 1 FOR BROWSE)"),
        ("", "SELECT (SELECT 1 FOR BROWSE) AS z"),
        ("", "SELECT 5 AS z FROM (SELECT a FROM dbo.nowhere FOR BROWSE) AS d"),
        ("", "SELECT 5 AS z FROM (SELECT 1) AS e CROSS JOIN (SELECT 1 AS a FOR BROWSE) AS d"),
        ("WITH c AS (SELECT id AS a FROM dbo.item FOR BROWSE)", "SELECT c.a AS z FROM c"),
    ]);

    [Theory]
    [MemberData(nameof(BrowseInside))]
    public void A_for_browse_inside_a_query_refuses_its_module(string kind, string with, string query)
    {
        var (outcome, reader) = InKind(kind, with, query, "Latin1_General_100_CI_AS", null);
        var (name, noun) = Named(kind);
        var detail = $"{name}: {BrowseWhy}, so the {noun}; remove FOR BROWSE.";

        Assert.Equal(kind == "file" ? [] : [detail], Refusals(outcome).Select(d => d.Message));
        if (kind != "trigger")
            Assert.Contains(outcome.Expected().Unknowns, u => u.Object == reader && u.Detail == detail);
    }

    [Theory]
    [InlineData("SELECT id AS z FROM dbo.item FOR BROWSE")]
    [InlineData("SELECT 1 AS z UNION ALL SELECT 2 FOR BROWSE")]
    [InlineData("(SELECT 1 AS z FOR BROWSE)")]
    [InlineData("SELECT 1 AS z UNION ALL (SELECT 2 FOR BROWSE)")]
    public void A_view_s_or_inline_function_s_own_for_browse_refuses_it(string query)
    {
        foreach (var kind in new[] { "view", "inline" })
        {
            var (name, noun) = Named(kind);
            Assert.Equal([$"{name}: {BrowseWhy}, so the {noun}; remove FOR BROWSE."], Refusals(InKind(kind, "", query, null, null).Outcome).Select(d => d.Message));
        }
    }

    [Theory]
    [InlineData("SELECT id FROM dbo.item UNION ALL SELECT id FROM dbo.item FOR BROWSE", "closes a set operation", 198)]
    [InlineData("((SELECT id FROM dbo.item UNION ALL SELECT id FROM dbo.item)) FOR BROWSE", "closes a set operation", 198)]
    [InlineData("SELECT id INTO #q FROM dbo.item UNION ALL SELECT 1 FOR BROWSE", "closes a set operation", 198)]
    [InlineData("DECLARE k CURSOR LOCAL FOR (SELECT 1 AS a) FOR BROWSE", "closes a cursor's query", 16907)]
    [InlineData("DECLARE @n int; (SELECT @n = 1) FOR BROWSE", "closes a SELECT that sets a variable", 114)]
    [InlineData("SELECT id INTO #q FROM dbo.item FOR BROWSE", "closes a SELECT INTO", 171)]
    [InlineData("DECLARE k CURSOR LOCAL FOR SELECT id FROM dbo.item FOR BROWSE", "closes a cursor's query", 16907)]
    [InlineData("DECLARE k CURSOR LOCAL FOR SELECT 1 AS a UNION ALL SELECT 2 FOR BROWSE", "closes a cursor's query", 16907)]
    [InlineData("DECLARE @n int; SELECT @n = id FROM dbo.item FOR BROWSE", "closes a SELECT that sets a variable", 114)]
    public void A_for_browse_on_a_statement_that_returns_no_rows_refuses_its_module(string body, string place, int error)
    {
        foreach (var kind in new[] { "procedure", "trigger" })
        {
            var (name, noun) = Named(kind);
            Assert.Equal([$"{name}: its FOR BROWSE {place}, which SQL Server refuses (error {error}), so the {noun}; remove FOR BROWSE."], Refusals(BodyIn(kind, body).Outcome).Select(d => d.Message));
        }
    }

    [Theory]
    [InlineData("SELECT id AS z FROM dbo.item FOR BROWSE")]
    [InlineData("WITH c AS (SELECT 1 AS x) SELECT x AS z FROM c FOR BROWSE")]
    [InlineData("WITH c AS (SELECT 1 AS x) SELECT 5 AS z FOR BROWSE")]
    [InlineData("(SELECT id AS z FROM dbo.item) FOR BROWSE")]
    public void A_for_browse_on_a_select_that_returns_its_rows_is_not_warned_of(string body)
    {
        foreach (var kind in new[] { "procedure", "trigger", "file" })
            Assert.Empty(Refusals(BodyIn(kind, body).Outcome));
    }

    [Theory]
    // In the text's order, a SELECT of values alone only where its statement ends.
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
    public void What_is_refused_as_it_is_parsed_is_named_in_the_text_s_order(string body, int error) =>
        Assert.Contains($"(error {error})", Assert.Single(Refusals(BodyIn("procedure", body, level: 160).Outcome)).Message, StringComparison.Ordinal);
}
