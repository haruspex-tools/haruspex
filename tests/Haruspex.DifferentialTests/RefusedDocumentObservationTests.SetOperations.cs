using System.Globalization;

namespace Haruspex.DifferentialTests;

// FOR XML and FOR JSON on a query of a set operation: refused as the text is parsed (1086) unless an INTERSECT stands beside that query,
// and then that query's alone. SetOperationFor and HAR2109 for it (RefusedObjectTests.SetOperationDocuments). At the lowest level, at 160
// and at 170, and one form at each level.
public partial class RefusedDocumentObservationTests
{
    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task A_for_clause_on_a_query_of_a_set_operation_is_refused_unless_an_intersect_stands_beside_it(string kind)
    {
        var forms = SetOperationDocuments.Forms.SelectMany(f => SetOperationDocuments.Clauses.Select(c => (Query: string.Format(CultureInfo.InvariantCulture, f.Query, c), f.Refused)))
            .SelectMany(f => new (string With, string Query, bool Refused)[]
            {
                ("", $"SELECT CASE WHEN ({f.Query}) IS NULL THEN 1 END AS z", f.Refused),
                ("", $"SELECT 5 AS z FROM ({f.Query}) AS d (doc)", f.Refused),
                ($"WITH c (doc) AS ({f.Query})", "SELECT 5 AS z FROM c", f.Refused),
                ("", $"SELECT 5 AS z WHERE EXISTS ({f.Query})", f.Refused),
            }).ToList();
        foreach (var level in Server.Levels(LowAndHighLevels))
            Assert.Equal(forms.Select(f => $"{f.With} {f.Query}: {(f.Refused ? "! 1086" : "")}"), await EachCreated(level, kind, forms.Select(f => (f.With, f.Query))));
    }

    /// <summary>
    /// A view's and an inline function's own query is one like any other, though the parser reads its clause as a statement's; a
    /// statement's own takes the clause as a whole, after any operator.
    /// </summary>
    [Theory]
    [InlineData("view", true)]
    [InlineData("inline", true)]
    [InlineData("procedure", false)]
    [InlineData("batch", false)]
    public async Task A_set_operation_that_is_a_view_s_own_query_is_refused_for_its_for_clause_and_a_statement_s_is_not(string kind, bool refused)
    {
        (string Query, bool Refused)[] forms =
        [
            ("SELECT N'a' AS a UNION SELECT N'b' {0}", refused),
            ("SELECT N'a' AS a UNION ALL SELECT N'b' {0}", refused),
            ("SELECT N'a' AS a EXCEPT SELECT N'b' {0}", refused),
            ("SELECT N'a' AS a INTERSECT SELECT N'b' AS b {0}", false),
        ];
        foreach (var level in Server.Levels(LowAndHighLevels))
        {
            foreach (var clause in new[] { "FOR XML RAW", "FOR JSON PATH" })
            {
                var outcomes = await EachCreated(level, kind, forms.Select(f => ("", string.Format(CultureInfo.InvariantCulture, f.Query, clause))));
                Assert.Equal(forms.Select(f => f.Refused ? "! 1086" : ""), outcomes.Select(o => o[(o.LastIndexOf(':') + 1)..].Trim()));
            }
        }
    }

    [Theory]
    [InlineData(100)]
    [InlineData(110)]
    [InlineData(120)]
    [InlineData(130)]
    [InlineData(140)]
    [InlineData(150)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_for_clause_after_a_union_is_refused_and_after_an_intersect_is_not_at_each_level(int level)
    {
        const string Refused = "SELECT 5 AS z FROM (SELECT N'a' AS a UNION SELECT N'b' FOR XML RAW) AS d (doc)";
        const string Created = "SELECT 5 AS z FROM (SELECT N'a' AS a INTERSECT SELECT N'b' AS b FOR JSON PATH) AS d";
        Assert.Equal([$" {Refused}: ! 1086", $" {Created}: "], await EachCreated(level, "procedure", [("", Refused), ("", Created)]));
    }

    /// <summary>A document without <c>TYPE</c> is an <c>nvarchar(max)</c> beside the other query's column, so it is refused or not as a cast to that is.</summary>
    [Fact]
    public async Task A_document_beside_an_intersect_is_compared_as_the_nvarchar_max_it_is()
    {
        string[] types = ["int", "sql_variant", "xml", "date", "text", "ntext", "uniqueidentifier", "varbinary(9)", "money", "varchar(9)", "rowversion", "hierarchyid"];
        foreach (var level in Server.Levels(LowAndHighLevels))
        {
            foreach (var clause in new[] { "FOR JSON PATH", "FOR XML PATH" })
            {
                var documents = await EachCreated(level, "view", types.Select(t => ("", $"SELECT 5 AS z WHERE EXISTS (SELECT CAST(NULL AS {t}) AS a INTERSECT SELECT 1 AS b {clause})")));
                var casts = await EachCreated(level, "view", types.Select(t => ("", $"SELECT 5 AS z WHERE EXISTS (SELECT CAST(NULL AS {t}) AS a INTERSECT SELECT CAST(label AS nvarchar(max)) FROM dbo.item)")));
                Assert.Equal(casts.Select(Outcome), documents.Select(Outcome));
                Assert.Contains("", documents.Select(Outcome));
                Assert.Contains("! 5335", documents.Select(Outcome));
            }
        }

        static string Outcome(string said) => said[(said.LastIndexOf(':') + 1)..].Trim();
    }

    /// <summary>The column of a derived table over such a set operation is of the document's type too, not of what its query selects.</summary>
    [Fact]
    public async Task A_derived_table_over_a_document_beside_an_intersect_is_read_as_the_nvarchar_max_it_is()
    {
        const string Relation = "(SELECT label AS a FROM dbo.item INTERSECT SELECT id FROM dbo.item FOR JSON PATH) AS d";
        foreach (var level in Server.Levels(LowAndHighLevels))
        {
            foreach (var (type, equal, together) in new[] { ("date", "", ""), ("uniqueidentifier", "", ""), ("text", "! 402", ""), ("sql_variant", "! 206", "! 206"), ("rowversion", "! 260", "! 257") })
            {
                var compared = $"SELECT 5 AS z FROM {Relation} WHERE d.a = CAST(NULL AS {type})";
                var united = $"SELECT 5 AS z WHERE EXISTS (SELECT CAST(NULL AS {type}) AS a UNION ALL SELECT d.a FROM {Relation})";
                Assert.Equal([$" {compared}: {equal}", $" {united}: {together}"], await EachCreated(level, "view", [("", compared), ("", united)]));
            }
        }
    }

    /// <summary>With <c>TYPE</c> it is an <c>xml</c>, which is refused with another error than an <c>nvarchar(max)</c> is.</summary>
    [Fact]
    public async Task A_document_with_type_beside_an_intersect_is_refused_as_the_xml_it_is()
    {
        const string AsXml = "SELECT 5 AS z WHERE EXISTS (SELECT CAST(NULL AS rowversion) AS a INTERSECT SELECT id FROM dbo.item FOR XML PATH, TYPE)";
        const string AsText = "SELECT 5 AS z WHERE EXISTS (SELECT CAST(NULL AS rowversion) AS a INTERSECT SELECT id FROM dbo.item FOR XML PATH)";
        foreach (var level in Server.Levels(LowAndHighLevels))
            Assert.Equal([$" {AsXml}: ! 206", $" {AsText}: ! 257"], await EachCreated(level, "view", [("", AsXml), ("", AsText)]));
    }
}
