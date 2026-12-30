using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>What <c>FOR XML AUTO</c> and <c>FOR JSON</c> refuse, where, and in what order beside another refusal.</summary>
public partial class RefusedObjectTests
{
    [Theory]
    // Refused as the text is parsed, a set operation before FOR XML or FOR JSON (1086), a construct the level refuses and a MERGE
    // that sets a variable beside a column (10723) are reported in the text's order, before anything bound; FOR JSON's names are
    // checked where its derived table is, before that derived table's own columns (observed:
    // What_the_server_refuses_as_it_parses_is_reported_in_the_text_s_order, Each_derived_table_cte_or_values_list_whose_columns_are_not_each_named_once_is_refused_at_create).
    [InlineData("SELECT 5 AS z FROM (SELECT 1) AS d; SELECT h.doc FROM (SELECT id FROM dbo.item UNION SELECT qty FROM dbo.item FOR XML RAW) AS h (doc)", 1086)]
    [InlineData("SELECT 1 AS a WHERE REGEXP_LIKE(N'a', N'a'); SELECT h.doc FROM (SELECT id FROM dbo.item UNION SELECT qty FROM dbo.item FOR XML RAW) AS h (doc)", 195)]
    [InlineData("SELECT h.doc FROM (SELECT id FROM dbo.item UNION SELECT qty FROM dbo.item FOR XML RAW) AS h (doc); SELECT 1 AS a WHERE REGEXP_LIKE(N'a', N'a')", 1086)]
    [InlineData("DECLARE @v int; MERGE dbo.item AS t USING (SELECT 1 AS k) AS s ON t.id = s.k WHEN MATCHED THEN UPDATE SET @v = qty = 1; SELECT 1 AS a WHERE REGEXP_LIKE(N'a', N'a')", 10723)]
    [InlineData("DECLARE @v int; SELECT 1 AS a WHERE REGEXP_LIKE(N'a', N'a'); MERGE dbo.item AS t USING (SELECT 1 AS k) AS s ON t.id = s.k WHEN MATCHED THEN UPDATE SET @v = qty = 1", 195)]
    [InlineData("DECLARE @v int; SELECT h.doc FROM (SELECT id FROM dbo.item UNION SELECT qty FROM dbo.item FOR XML RAW) AS h (doc); MERGE dbo.item AS t USING (SELECT 1 AS k) AS s ON t.id = s.k WHEN MATCHED THEN UPDATE SET @v = qty = 1", 1086)]
    [InlineData("DECLARE @v int; MERGE dbo.item AS t USING (SELECT 1 AS k) AS s ON t.id = s.k WHEN MATCHED THEN UPDATE SET @v = qty = 1; SELECT h.doc FROM (SELECT id FROM dbo.item UNION SELECT qty FROM dbo.item FOR XML RAW) AS h (doc)", 10723)]
    [InlineData("SELECT 5 AS z FROM (SELECT 1) AS d; SELECT j.doc FROM (SELECT id AS a, qty AS a FROM dbo.item FOR JSON PATH) AS j (doc)", 8155)]
    [InlineData("SELECT j.doc FROM (SELECT id AS a, qty AS a FROM dbo.item FOR JSON PATH) AS j (doc); SELECT 5 AS z FROM (SELECT 1) AS d", 13601)]
    [InlineData("SELECT 5 AS z FROM (SELECT id AS a, qty AS a FROM dbo.item FOR JSON PATH) AS j", 13601)]
    [InlineData("SELECT 5 AS z FROM (SELECT id AS a, qty AS a FROM dbo.item FOR JSON PATH) AS j (doc) CROSS JOIN (SELECT 1) AS d", 13601)]
    [InlineData("SELECT 5 AS z FROM (SELECT 1) AS d CROSS JOIN (SELECT id AS a, qty AS a FROM dbo.item FOR JSON PATH) AS j (doc)", 8155)]
    public void Where_a_for_clause_and_another_are_refused_the_warning_names_the_one_sql_server_reports(string body, int error)
    {
        var (outcome, reader) = BodyIn("procedure", body, level: 160);

        Assert.Contains($"(error {error})", Assert.Single(Refusals(outcome)).Message, StringComparison.Ordinal);
        Assert.Null(Object(outcome.Expected(), reader).Results);
    }

    /// <summary>
    /// Each query that <c>FOR JSON</c> or <c>AUTO</c> refuses at CREATE where it is a value or a relation, what the message says before the
    /// error, and the error. At 170, where every rowset function is found.
    /// </summary>
    private static readonly (string Query, string Why, int Error)[] RefusedDocuments =
    [
        ("SELECT id AS a, qty AS a FROM dbo.item FOR JSON PATH", "names a twice", 13601),
        ("SELECT id AS a, qty AS a FROM dbo.item FOR JSON PATH, ROOT('r'), INCLUDE_NULL_VALUES", "names a twice", 13601),
        ("SELECT id AS a, qty AS a FROM dbo.item FOR JSON PATH, WITHOUT_ARRAY_WRAPPER", "names a twice", 13601),
        ("SELECT id AS a, qty AS [a.b] FROM dbo.item FOR JSON PATH", "can't nest a.b beside the columns before it", 13601),
        ("SELECT id AS [a.b], qty AS a FROM dbo.item FOR JSON PATH", "can't nest a beside the columns before it", 13601),
        ("SELECT id AS [a.b], 3 AS q, qty AS [a.c] FROM dbo.item FOR JSON PATH", "can't nest a.c beside the columns before it", 13601),
        ("SELECT id AS [a.b.c], qty AS [a.b] FROM dbo.item FOR JSON PATH", "can't nest a.b beside the columns before it", 13601),
        ("SELECT 1 AS a, 2 AS a, 3 AS [b.] FOR JSON PATH", "names a twice", 13601),
        ("SELECT 3 AS [b.], 1 AS a, 2 AS a FOR JSON PATH", "names a column b., which has an empty part and SQL Server refuses", 13603),
        ("SELECT 1 AS [.a] FOR JSON PATH", "names a column .a, which has an empty part and SQL Server refuses", 13603),
        ("SELECT 1 AS [a..b] FOR JSON PATH", "names a column a..b, which has an empty part and SQL Server refuses", 13603),
        ("SELECT 1 AS a, 2 AS a, 3 FOR JSON PATH", "has no name for column 3", 13605),
        ("SELECT id + 1, qty FROM dbo.item FOR JSON AUTO", "has no name for column 1", 13605),
        ("SELECT 1 AS a FOR XML AUTO", "is AUTO over no table", 6800),
        ("SELECT 1 FOR XML AUTO, ELEMENTS, TYPE", "is AUTO over no table", 6800),
        ("SELECT 1, 2 AS b FOR JSON AUTO", "is AUTO over no table", 13600),
    ];

    /// <summary>What <c>AUTO</c> refuses for reading rowset functions alone, and the highest level that lacks one of them; in a body, one the level may lack counts as a name that may be missing.</summary>
    private static readonly (string Query, int Error, int Lacks)[] AutoOverRowsets =
    [
        ("SELECT value FROM STRING_SPLIT('a', ',') FOR XML AUTO", 6800, 120),
        ("SELECT value FROM OPENJSON('[1]') FOR JSON AUTO", 13600, 120),
        ("SELECT v FROM OPENJSON('[1]') WITH (v int) FOR XML AUTO", 6800, 120),
        ("SELECT s.value FROM (GENERATE_SERIES(1, 2) AS s CROSS JOIN OPENJSON('[1]') AS j) FOR XML AUTO", 6800, 150),
        ("SELECT value FROM REGEXP_SPLIT_TO_TABLE('a', ',') FOR JSON AUTO", 13600, 160),
    ];

    /// <summary>What the server takes wherever it stands.</summary>
    public static TheoryData<string> TakenDocuments { get; } =
    [
        "SELECT id AS [a.b], qty AS [a.c] FROM dbo.item FOR JSON PATH",
        "SELECT id AS [a.b.c], qty AS [a.b.d], 3 AS [a.e] FROM dbo.item FOR JSON PATH",
        "SELECT id AS a, qty AS A FROM dbo.item FOR JSON PATH",
        "SELECT id AS [a.b], qty AS [A.c] FROM dbo.item FOR JSON PATH",
        "SELECT id AS a, qty AS [a ] FROM dbo.item FOR JSON PATH",
        "SELECT id AS a, qty AS a FROM dbo.item FOR JSON AUTO",
        "SELECT id AS a, qty AS [a.b] FROM dbo.item FOR JSON AUTO",
        "SELECT id FROM dbo.item FOR XML AUTO",
        "SELECT 1 AS a FROM dbo.item FOR XML AUTO",
        "SELECT a FROM (VALUES (1)) AS v (a) FOR XML AUTO",
        "SELECT a FROM (SELECT 1 AS a) AS d FOR JSON AUTO",
        "SELECT 1 AS a FOR XML RAW",
        "SELECT 1 AS a FOR XML PATH",
        "SELECT 1 AS a FOR JSON PATH",
    ];

    public static TheoryData<string> AllKinds { get; } = [.. ModuleKinds];

    [Theory]
    [MemberData(nameof(AllKinds))]
    public void A_for_json_or_auto_that_is_a_value_or_a_relation_refuses_its_module(string kind)
    {
        foreach (var (query, why, error) in RefusedDocuments)
        {
            (string With, string Query, string Relation)[] places =
            [
                ("", $"SELECT CASE WHEN ({query}) IS NULL THEN 1 END AS z", "query at "),
                ("", $"SELECT 5 AS z WHERE EXISTS ({query})", "query at "),
                ("", $"SELECT 5 AS z FROM ({query}) AS d (doc)", "derived table d"),
                ("", $"SELECT 5 AS z FROM (({query})) AS d", "derived table d"),
                ($"WITH c (doc) AS ({query})", "SELECT 5 AS z FROM c", "CTE c"),
            ];
            foreach (var (with, outer, relation) in places)
            {
                var (outcome, reader) = InKind(kind, with, outer, "Latin1_General_100_CI_AS", 170);
                var (_, noun) = Named(kind);
                var details = Refusals(outcome).Select(d => d.Message);
                var detail = details.FirstOrDefault(d => d.Contains($"(error {error})", StringComparison.Ordinal));
                Assert.True(detail is not null, $"{with} {outer}: {string.Join(" | ", details)}");
                Assert.Contains($"of its {relation}", detail, StringComparison.Ordinal);
                Assert.Contains(why, detail, StringComparison.Ordinal);
                Assert.Contains(noun, detail, StringComparison.Ordinal);
                if (kind != "trigger")
                    Assert.Contains(outcome.Expected().Unknowns, u => u.Object == reader && u.Detail == detail);
            }
        }
    }

    [Fact]
    public void Auto_over_rowset_functions_alone_is_refused_at_a_level_that_has_them()
    {
        foreach (var (query, error, lacks) in AutoOverRowsets)
        {
            foreach (var kind in new[] { "view", "inline" })
            {
                Assert.Contains($"(error {error})", Assert.Single(Refusals(InKind(kind, "", $"SELECT ({query}) AS z", null, 170).Outcome)).Message, StringComparison.Ordinal);

                // At a level that lacks the function it is a missing object (208), and at one not known it may be.
                Assert.DoesNotContain(Refusals(InKind(kind, "", $"SELECT ({query}) AS z", null, lacks).Outcome), d => d.Message.Contains($"(error {error})", StringComparison.Ordinal));
                Assert.DoesNotContain(Refusals(InKind(kind, "", $"SELECT ({query}) AS z", null, null).Outcome), d => d.Message.Contains($"(error {error})", StringComparison.Ordinal));
            }

            // A procedure's body puts the statement off only where the level may lack the function (observed: What_refuses_a_statement_that_reads_a_rowset_function_the_level_has_is_said).
            var (outcome, reader) = InKind("procedure", "", $"SELECT ({query}) AS z", null, 170);
            Assert.Contains($"(error {error})", Assert.Single(Refusals(outcome)).Message, StringComparison.Ordinal);
            Assert.Null(Object(outcome.Expected(), reader).Results);
            Assert.DoesNotContain(Refusals(InKind("procedure", "", $"SELECT ({query}) AS z", null, lacks).Outcome), d => d.Message.Contains($"(error {error})", StringComparison.Ordinal));
            Assert.DoesNotContain(Refusals(InKind("procedure", "", $"SELECT ({query}) AS z", null, null).Outcome), d => d.Message.Contains($"(error {error})", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("XML", 6800)]
    [InlineData("JSON", 13600)]
    public void Auto_over_chunks_alone_leaves_its_module_unknown_and_not_warned_of(string document, int error)
    {
        // The server refuses it at 170 (observed: A_document_is_refused_alike_at_every_level); what else the call names isn't checked.
        var query = $"SELECT (SELECT chunk FROM AI_GENERATE_CHUNKS(SOURCE = 'abc', CHUNK_TYPE = FIXED, CHUNK_SIZE = 2) AS c FOR {document} AUTO) AS z";
        foreach (var kind in new[] { "view", "procedure" })
        {
            var (outcome, reader) = InKind(kind, "", query, null, 170);
            Assert.Empty(Refusals(outcome));
            Assert.Contains($"(error {error})", Assert.Single(outcome.Expected().Unknowns, u => u.Object == reader).Detail, StringComparison.Ordinal);
        }
    }

    [Theory]
    [MemberData(nameof(TakenDocuments))]
    public void A_for_json_or_auto_the_server_takes_refuses_nothing(string query)
    {
        foreach (var kind in ModuleKinds)
        {
            Assert.Empty(Refusals(InKind(kind, "", $"SELECT CASE WHEN ({query}) IS NULL THEN 1 END AS z", null, 170).Outcome));
            Assert.Empty(Refusals(InKind(kind, "", $"SELECT 5 AS z FROM ({query}) AS d (doc)", null, 170).Outcome));
        }
    }

    [Theory]
    // Checked only when the statement runs, so the module is created; TYPE has it checked at CREATE for a missing table.
    [InlineData("SELECT id AS a, qty AS a FROM dbo.item FOR JSON PATH", 13601, false)]
    [InlineData("SELECT id AS a, qty AS [a.b] FROM dbo.item FOR JSON PATH", 13601, false)]
    [InlineData("SELECT 1 AS [a.] FOR JSON PATH", 13603, false)]
    [InlineData("SELECT 1, 2 AS b FOR JSON PATH", 13605, false)]
    [InlineData("SELECT 1 AS a FOR JSON AUTO", 13600, false)]
    [InlineData("SELECT 1 AS a FOR XML AUTO", 6800, false)]
    [InlineData("SELECT 1 AS a FOR XML AUTO, TYPE", 6800, true)]
    [InlineData("SELECT 1 AS a FOR XML AUTO, ELEMENTS, TYPE, ROOT('r')", 6800, true)]
    [InlineData("(SELECT 1 AS a) FOR XML AUTO, TYPE", 6800, true)]
    public void A_view_s_own_document_is_refused_and_a_statement_s_own_only_with_auto_and_type(string query, int error, bool statement)
    {
        foreach (var kind in new[] { "view", "inline" })
        {
            // The parser takes no clause after parentheses in a view.
            if (query[0] != '(')
                Assert.Contains($"(error {error})", Assert.Single(Refusals(InKind(kind, "", query, null, 170).Outcome)).Message, StringComparison.Ordinal);
        }

        foreach (var kind in new[] { "procedure", "trigger" })
        {
            var refused = Refusals(BodyIn(kind, query, level: 170).Outcome);
            if (statement)
                Assert.Contains($"(error {error})", Assert.Single(refused).Message, StringComparison.Ordinal);
            else
                Assert.Empty(refused);
        }
    }

    [Theory]
    // A cursor and a SELECT INTO refuse the clause itself, before what its document would be refused for.
    [InlineData("DECLARE k CURSOR LOCAL FOR SELECT 1 AS a FOR XML AUTO, TYPE", 6819)]
    [InlineData("DECLARE k CURSOR LOCAL FOR SELECT 1 AS a, 2 AS a FOR JSON PATH", 13602)]
    [InlineData("SELECT 1 AS a INTO #q FOR XML AUTO, TYPE", 6819)]
    public void A_document_where_the_clause_itself_is_refused_is_warned_of_for_that(string body, int error) =>
        Assert.Contains($"(error {error})", Assert.Single(Refusals(BodyIn("procedure", body, level: 170).Outcome)).Message, StringComparison.Ordinal);

    [Theory]
    [InlineData("SELECT (SELECT id AS a, qty AS a FROM dbo.nowhere FOR JSON PATH) AS z", 13601)]
    [InlineData("SELECT (SELECT 1 AS a FOR XML AUTO) AS z FROM dbo.nowhere", 6800)]
    [InlineData("CREATE TABLE #w (a int); SELECT (SELECT 1 AS a, 2 AS a FROM #w FOR JSON PATH) AS z", 13601)]
    public void A_document_in_a_module_over_a_name_that_may_be_missing_is_unknown_and_not_warned_of(string body, int error)
    {
        var (outcome, reader) = BodyIn("procedure", body, level: 170);

        Assert.Empty(Refusals(outcome));
        Assert.Contains(outcome.Expected().Unknowns, u => u.Object == reader && u.Detail.Contains($"(error {error})", StringComparison.Ordinal)
            && u.Detail.Contains("either refuses to create the procedure or creates it and fails when it reaches the statement at", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("SELECT (SELECT 1 AS a FOR XML AUTO) AS z")]
    [InlineData("SELECT (SELECT 1 AS a FOR JSON AUTO) AS z")]
    [InlineData("SELECT (SELECT 1 AS a, 2 AS a FOR JSON PATH) AS z")]
    [InlineData("SELECT 5 AS z FROM (SELECT 1 FOR JSON PATH) AS j")]
    [InlineData("SELECT 5 AS z FROM (SELECT 1 FOR JSON PATH) AS j (a)")]
    public void A_document_is_refused_at_a_level_it_was_observed_at_or_an_unknown_one(string query)
    {
        foreach (var level in new int?[] { null, 100, 170 })
            Assert.Single(Refusals(InKind("procedure", "", query, "Latin1_General_100_CI_AS", level).Outcome));
        foreach (var level in new[] { 90, 180 })
            Assert.Empty(Refusals(InKind("procedure", "", query, "Latin1_General_100_CI_AS", level).Outcome));
    }

    [Fact]
    public void A_document_whose_key_a_deployment_changes_is_not_said_to_be_refused()
    {
        // Which error it is depends on the value: [$(Key)] twice is 13601 for a, and 13603 for a..b.
        var (outcome, reader) = InKind("procedure", "", "SELECT (SELECT 1 AS [$(Key)], 2 AS [$(Key)] FOR JSON PATH) AS z", null, 170);

        Assert.Empty(Refusals(outcome));
        Assert.Contains(outcome.Expected().Unknowns, u => u.Object == reader && u.Detail.Contains("$(Key)", StringComparison.Ordinal));
    }

    [Theory]
    // After what its query holds, and before its relation's columns; two in a select list from the left; a statement's own never.
    [InlineData("SELECT (SELECT 1 AS a, 2 AS a FROM (SELECT 1) AS e FOR JSON PATH) AS z", 8155)]
    [InlineData("SELECT (SELECT 1 AS a FROM (SELECT 1) AS e FOR JSON AUTO) AS z", 8155)]
    [InlineData("SELECT (SELECT 1 AS a, 2 AS a FOR JSON PATH) AS z WHERE EXISTS (SELECT * FROM (SELECT 1) AS e)", 8155)]
    [InlineData("SELECT (SELECT 1 AS a, 2 AS a FOR JSON PATH) AS z, (SELECT 1 AS a FOR XML AUTO) AS y", 13601)]
    [InlineData("SELECT (SELECT 1 AS a FOR XML AUTO) AS y, (SELECT 1 AS a, 2 AS a FOR JSON PATH) AS z", 6800)]
    [InlineData("SELECT (SELECT 1 AS a, 2 AS a FOR JSON PATH) AS z; SELECT 1 AS z FROM (SELECT 1) AS d", 13601)]
    [InlineData("SELECT 1 AS a FOR XML AUTO; SELECT 5 AS z FROM (SELECT 1) AS d", 8155)]
    [InlineData("SELECT 5 AS z FROM (SELECT 1 AS a FOR XML AUTO) AS d", 6800)]
    [InlineData("SELECT 5 AS z FROM (SELECT id AS a, qty AS [a.b] FROM dbo.item FOR JSON PATH) AS j", 13601)]
    [InlineData("SELECT 5 AS z FROM (SELECT id AS [a.b], qty AS [a.c] FROM dbo.item FOR JSON PATH) AS j", 8155)]
    public void A_document_s_refusal_is_named_in_the_server_s_order(string body, int error) =>
        Assert.Contains($"(error {error})", Assert.Single(Refusals(BodyIn("procedure", body, level: 170).Outcome)).Message, StringComparison.Ordinal);

    [Theory]
    // The view's or inline function's own column has no name either (4511, 4514), which the server finds after its documents.
    [InlineData("SELECT (SELECT 1 AS a FOR XML AUTO)", 6800)]
    [InlineData("SELECT (SELECT 1 AS a, 2 AS a FOR JSON PATH)", 13601)]
    [InlineData("SELECT 1 FOR JSON PATH", 13605)]
    [InlineData("SELECT 1 FOR XML AUTO", 6800)]
    public void A_document_is_refused_before_a_view_s_column_without_a_name(string query, int error)
    {
        foreach (var kind in new[] { "view", "inline" })
            Assert.Contains($"(error {error})", Assert.Single(Refusals(InKind(kind, "", query, "Latin1_General_100_CI_AS", 170).Outcome)).Message, StringComparison.Ordinal);
    }
}
