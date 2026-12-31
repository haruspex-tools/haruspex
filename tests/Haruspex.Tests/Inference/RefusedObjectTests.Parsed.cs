using System.Globalization;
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
            Assert.Equal([detail], Refusals(outcome).Select(d => d.Message));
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

        Assert.Equal([detail], Refusals(outcome).Select(d => d.Message));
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
    [InlineData("SELECT id FROM dbo.item UNION ALL SELECT id FROM dbo.item FOR BROWSE", "closes a set operation", "198")]
    [InlineData("((SELECT id FROM dbo.item UNION ALL SELECT id FROM dbo.item)) FOR BROWSE", "closes a set operation", "198")]
    [InlineData("SELECT id INTO #q FROM dbo.item UNION ALL SELECT 1 FOR BROWSE", "closes a set operation", "198")]
    [InlineData("DECLARE k CURSOR LOCAL FOR (SELECT 1 AS a) FOR BROWSE", "closes a cursor's query", "16907")]
    [InlineData("DECLARE @n int; (SELECT @n = 1) FOR BROWSE", "closes a SELECT that sets a variable", "114")]
    [InlineData("SELECT id INTO #q FROM dbo.item FOR BROWSE", "closes a SELECT INTO", "171")]
    [InlineData("DECLARE k CURSOR LOCAL FOR SELECT id FROM dbo.item FOR BROWSE", "closes a cursor's query", "16907")]
    [InlineData("DECLARE k CURSOR LOCAL FOR SELECT 1 AS a UNION ALL SELECT 2 FOR BROWSE", "closes a cursor's query", "198 on SQL Server 2022, 16907 on 2025")]
    [InlineData("DECLARE k CURSOR LOCAL FOR (SELECT 1 AS a UNION ALL SELECT 2) FOR BROWSE", "closes a cursor's query", "198 on SQL Server 2022, 16907 on 2025")]
    [InlineData("DECLARE @n int; SELECT @n = id FROM dbo.item FOR BROWSE", "closes a SELECT that sets a variable", "114")]
    public void A_for_browse_on_a_statement_that_returns_no_rows_refuses_its_module(string body, string place, string error)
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
    [InlineData("PRINT (SELECT -'a')", 1046)]
    [InlineData("PRINT -'a' + (SELECT 1)", 403)]
    [InlineData("PRINT (SELECT 1 AS z FOR BROWSE)", 1046)]
    [InlineData("SELECT COALESCE(NULL, NULL) AS z; PRINT (SELECT 1)", 1046)]
    [InlineData("PRINT (SELECT 1); DELETE dbo.item OUTPUT (SELECT 1) AS z", 1046)]
    [InlineData("DELETE dbo.item OUTPUT (SELECT 1) AS z; PRINT (SELECT 1)", 10705)]
    [InlineData("DELETE dbo.item OUTPUT -'a' AS y, (SELECT 1) AS z", 403)]
    [InlineData("DELETE dbo.item OUTPUT (SELECT 1) AS z WHERE id = -'a'", 10705)]
    [InlineData("WITH c AS (SELECT 1 AS x) SELECT 5 AS z; PRINT (SELECT 1)", 422)]
    [InlineData("DECLARE @t TABLE (z int); DELETE dbo.nowhere OUTPUT (SELECT 1) INTO @t", 10705)]
    public void What_is_refused_as_it_is_parsed_is_named_in_the_text_s_order(string body, int error) =>
        Assert.Contains($"(error {error})", Assert.Single(Refusals(BodyIn("procedure", body, level: 160).Outcome)).Message, StringComparison.Ordinal);

    [Fact]
    public void A_call_by_a_name_in_brackets_or_quotes_is_refused_for_where_it_stands()
    {
        var wrong = new List<string>();
        foreach (var (body, error) in BracketedCalls.All)
        {
            var said = Refusals(InKind("procedure", "", body, "Latin1_General_100_CI_AS", 170, "CREATE TABLE dbo.t (a int);\nGO\nCREATE FUNCTION dbo.f (@a varchar(9)) RETURNS int AS BEGIN RETURN 1; END;").Outcome);
            if (error is null ? said.Count > 0 : said.Count != 1 || !said[0].Message.Contains($"(error {error})", StringComparison.Ordinal))
                wrong.Add($"{body}: {string.Join(" | ", said.Select(s => s.Message))}");
        }

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Theory]
    [InlineData(100, 325)]
    [InlineData(110, 156)]
    public void Before_try_convert_a_call_by_a_name_in_brackets_has_the_level_s_error(int level, int error) =>
        Assert.Contains($"(error {error})", Assert.Single(Refusals(InKind("procedure", "", "SELECT [LEN](TRY_CONVERT(int, 1)) AS a", "Latin1_General_100_CI_AS", level).Outcome)).Message, StringComparison.Ordinal);

    [Fact]
    public void A_function_whose_returned_table_calls_by_a_name_in_brackets_is_refused_for_that_before_its_body()
    {
        foreach (var (function, error) in BracketedCalls.Returned)
            Assert.Equal([error.ToString(CultureInfo.InvariantCulture)], Errors(function, "dbo.p"));
    }

    [Fact]
    public void In_a_view_or_inline_function_a_call_by_a_name_in_brackets_starts_no_other_statement()
    {
        foreach (var level in new[] { 100, 170 })
        {
            foreach (var (query, error) in BracketedCalls.Queries)
            {
                foreach (var module in BracketedCalls.Holding(query))
                {
                    var warning = Assert.Single(Refusals(InKind("procedure", "", "SELECT 1 AS one", "Latin1_General_100_CI_AS", level, $"CREATE TABLE dbo.t (a int);\nGO\n{module};").Outcome));
                    Assert.True(warning.Message.StartsWith("dbo.p: ", StringComparison.Ordinal) && warning.Message.Contains($"(error {error})", StringComparison.Ordinal), $"{level}: {module}: {warning.Message}");
                }
            }
        }
    }

    [Fact]
    public void A_name_in_brackets_before_a_subquery_that_may_be_another_statement_is_not_warned_of_and_leaves_the_module_unknown()
    {
        foreach (var (body, _) in BracketedCalls.Unsure)
        {
            var outcome = Inferred("Latin1_General_100_CI_AS", "CREATE TABLE dbo.t (a int);", body);
            Assert.Empty(Refusals(outcome));
            Assert.Contains(outcome.Expected().Unknowns, u => u.Detail.Contains("before a subquery in parentheses, which SQL Server either refuses or takes for a column and another statement; write ", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void A_call_by_a_name_in_brackets_is_named_in_the_warning() =>
        Assert.Equal(
            "dbo.p1: it calls [LEN] by a name in brackets or quotes without a schema, which SQL Server refuses (error 102), so the procedure cannot be created; write LEN without them, or with its schema if it is a function of the project.",
            Assert.Single(Refusals(InKind("procedure", "", "SELECT [LEN]('a') AS a", "Latin1_General_100_CI_AS", 170).Outcome)).Message);

    [Theory]
    // Beside what is found as the text is parsed, in its order, and before what is found as the module is bound, wherever it stands.
    [InlineData("WITH c AS (SELECT 1 AS x) SELECT (-'a') AS y", 403)]
    [InlineData("WITH c AS (SELECT 1 AS x) SELECT -'a'", 403)]
    [InlineData("WITH c AS (SELECT 1 AS x) SELECT 5 AS z; SELECT -'a' AS y", 422)]
    [InlineData("SELECT b.a FROM (SELECT 1 AS a FOR BROWSE) AS b; SELECT -'a' AS y", 176)]
    [InlineData("SELECT b.a FROM (SELECT -'a' AS a FOR BROWSE) AS b", 403)]
    [InlineData("SELECT LEN((SELECT 5 AS a FOR XML AUTO)) AS z; SELECT -'a' AS y", 403)]
    [InlineData("SELECT -'a' AS y, LEN((SELECT 5 AS a FOR XML AUTO)) AS z", 403)]
    [InlineData("SELECT LEN((SELECT 5 AS a, 6 AS a FOR JSON PATH)) AS z, -'a' AS y", 403)]
    [InlineData("SELECT -'a' AS y; SELECT LEN((SELECT 5 AS a, 6 AS a FOR JSON PATH)) AS z", 403)]
    [InlineData("DECLARE @n int = GETDATE(); SELECT -N'a' AS y", 403)]
    [InlineData("SELECT n.id FROM dbo.nowhere AS n WHERE n.id = -(+0x01)", 403)]
    [InlineData("SELECT -{d '2020-01-01'} AS y, LEN((SELECT 5 AS a FOR XML AUTO)) AS z", 403)]
    [InlineData("SELECT LEN((SELECT 5 AS a FOR XML AUTO)) AS z, -({ts '2020-01-01 10:00:00'}) AS y", 403)]
    [InlineData("SELECT n.id FROM dbo.nowhere AS n WHERE n.id = -+{guid '6F9619FF-8B86-D011-B42D-00C04FC964FF'}", 403)]
    [InlineData("SELECT -CAST('a' AS varchar(3)) AS y", 8117)]
    [InlineData("SELECT -('a' COLLATE Latin1_General_BIN) AS y", 8117)]
    public void A_minus_before_a_literal_is_refused_as_the_text_is_parsed(string body, int error) =>
        Assert.Contains($"(error {error})", Assert.Single(Refusals(InKind("procedure", "", body, "Latin1_General_100_CI_AS", 170).Outcome)).Message, StringComparison.Ordinal);

    [Theory]
    [InlineData("DEFAULT -'a'")]
    [InlineData("CHECK (z = -'a')")]
    [InlineData(", y AS (-'a')")]
    public void A_minus_before_a_literal_in_the_table_a_function_returns_refuses_it(string held)
    {
        var (outcome, _) = InKind("procedure", "", "SELECT 5 AS z", "Latin1_General_100_CI_AS", 170, $"CREATE FUNCTION dbo.q() RETURNS @r TABLE (z int {held}) AS BEGIN WITH c AS (SELECT 1 AS x) INSERT INTO @r (z) SELECT 5; RETURN; END;");

        Assert.Equal("dbo.q: -'…' has an operand of varchar, which SQL Server refuses (error 403), so the function cannot be created; convert it to a number, or write it as one.", Assert.Single(Refusals(outcome)).Message);
    }

    [Theory]
    [InlineData("-'2' * 3")]
    [InlineData("2 * -('2') / 3")]
    [InlineData("-'2' /* of both */ % 3")]
    [InlineData("+'a'")]
    [InlineData("1 - '2'")]
    public void A_sign_of_a_product_or_a_plus_is_not_refused(string value) =>
        Assert.Empty(Refusals(InKind("procedure", "", $"SELECT {value} AS z", "Latin1_General_100_CI_AS", 170).Outcome));

    [Theory]
    // The server refuses these as the module is bound, with 8117 and 257 (observed): not as it parses the text.
    [InlineData("-{t '10:00:00'}")]
    [InlineData("-{d '2020-01-01'} * 2")]
    public void A_minus_before_an_odbc_time_or_a_product_is_not_taken_for_403(string value) =>
        Assert.DoesNotContain(Refusals(InKind("procedure", "", $"SELECT {value} AS z", "Latin1_General_100_CI_AS", 170).Outcome), d => d.Message.Contains("(error 403)", StringComparison.Ordinal));
}
