using System.Globalization;
using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

// FOR XML or FOR JSON on a query of a set operation refuses its module (1086) but beside an INTERSECT, where it is that query's alone
// (observed: RefusedDocumentObservationTests.SetOperations).
// Why: docs/decisions/0232-a-derived-table-cte-or-construct-sql-server-refuses-refuses-its-module.md.
public partial class RefusedObjectTests
{
    /// <summary>Each form in each place that holds one, in each kind.</summary>
    public static TheoryData<string, string, bool> DocumentsOfSetOperations { get; } = [.. ModuleKinds.SelectMany(k => SetOperationDocuments.Forms.Select(f => (k, f.Query, f.Refused)))];

    [Theory]
    [MemberData(nameof(DocumentsOfSetOperations))]
    public void A_for_clause_on_a_query_of_a_set_operation_refuses_its_module_unless_an_intersect_stands_beside_it(string kind, string query, bool refused)
    {
        foreach (var clause in SetOperationDocuments.Clauses)
        {
            var document = string.Format(CultureInfo.InvariantCulture, query, clause);
            foreach (var (with, read, place) in new[]
            {
                ("", $"SELECT CASE WHEN ({document}) IS NULL THEN 1 END AS z", "a subquery in it"),
                ("", $"SELECT 5 AS z FROM ({document}) AS d (doc)", "its derived table d"),
                ($"WITH c (doc) AS ({document})", "SELECT 5 AS z FROM c", "its CTE c"),
                ("", $"SELECT 5 AS z WHERE EXISTS ({document})", "a subquery in it"),
            })
            {
                var (outcome, reader) = InKind(kind, with, read, "Latin1_General_100_CI_AS", null);
                var said = outcome.Expected().Unknowns.Where(u => u.Object == reader).Select(u => u.Detail).ToList();
                if (!refused)
                {
                    Assert.Empty(Refusals(outcome));
                    Assert.All(said, d => Assert.DoesNotContain("refuse", d, StringComparison.Ordinal));
                    continue;
                }

                // A group inside the operation is a query in it, where the clause is in the group.
                var why = $"(?:{place}|a query in it) has {clause[..clause.IndexOf(' ', 5)]} (?:after|on one query of) a set operation, which SQL Server refuses \\(error 1086\\)";
                Assert.Contains(said, d => System.Text.RegularExpressions.Regex.IsMatch(d, why));
                if (kind != "file")
                    Assert.Matches($"{why}, so the .* cannot be created; (?:put the set operation in a derived table of its own|select that query's document as a value instead)", Assert.Single(Refusals(outcome)).Message);
            }
        }
    }

    [Theory]
    [InlineData("SELECT 1 AS z UNION SELECT 2 FOR JSON PATH", "its own query has FOR JSON after a set operation")]
    [InlineData("SELECT 1 AS z EXCEPT SELECT 2 FOR XML RAW", "its own query has FOR XML after a set operation")]
    [InlineData("SELECT 1 AS z UNION ALL SELECT id FROM dbo.nowhere FOR JSON PATH", "its own query has FOR JSON after a set operation")]
    [InlineData("(SELECT N'a' AS z FOR JSON PATH) UNION SELECT N'b'", "its own query has FOR JSON on one query of a set operation")]
    [InlineData("SELECT N'a' AS z UNION (SELECT N'b' AS b FOR XML RAW)", "its own query has FOR XML on one query of a set operation")]
    [InlineData("SELECT N'a' AS z INTERSECT SELECT N'b' AS b FOR JSON PATH", null)]
    public void A_view_s_own_set_operation_is_refused_for_its_for_clause(string query, string? why)
    {
        foreach (var kind in new[] { "view", "inline" })
        {
            var refusals = Refusals(InKind(kind, "", query, "Latin1_General_100_CI_AS", null).Outcome).Select(d => d.Message).ToList();
            if (why is null)
                Assert.Empty(refusals);
            else
                Assert.Contains($"{why}, which SQL Server refuses (error 1086)", Assert.Single(refusals), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("SELECT 1 AS z UNION SELECT 2 FOR JSON PATH")]
    [InlineData("SELECT 1 AS z UNION ALL SELECT 2 FOR XML RAW")]
    [InlineData("SELECT 1 AS z EXCEPT SELECT 2 FOR JSON PATH")]
    public void A_statement_s_own_set_operation_takes_a_for_clause(string query)
    {
        var (outcome, reader) = InKind("procedure", "", query, "Latin1_General_100_CI_AS", null);

        Assert.Empty(Refusals(outcome));
        Assert.NotNull(Object(outcome.Expected(), reader).Results);
    }

    [Theory]
    [InlineData("SELECT d.a FROM (SELECT label AS a FROM dbo.item INTERSECT SELECT N'x' AS b FOR JSON PATH) AS d", "FOR JSON")]
    [InlineData("SELECT d.a FROM (SELECT label AS a FROM dbo.item INTERSECT SELECT N'x' AS b FOR XML RAW) AS d", "FOR XML")]
    [InlineData("SELECT d.a FROM ((SELECT N'x' AS b FOR JSON PATH) INTERSECT SELECT label FROM dbo.item) AS d (a)", "FOR JSON")]
    [InlineData("SELECT (SELECT label AS a FROM dbo.item INTERSECT SELECT N'x' AS b FOR JSON PATH) AS a", "FOR JSON")]
    public void What_a_document_beside_an_intersect_gives_is_unknown_and_not_the_whole_as_json(string query, string clause)
    {
        // The server gives the first query's text where it is the document's own, so a type of the whole as JSON would be wrong.
        var (outcome, reader) = InKind("procedure", "", query, "Latin1_General_100_CI_AS", null);
        var doc = outcome.Expected();

        Assert.Empty(Refusals(outcome));
        var unknown = Assert.IsType<IrUnknownType>(Assert.Single(Fields(doc, Assert.Single(Object(doc, reader).Results!).Type)).Type);
        Assert.Equal(IrUnknownReason.UnsupportedQuery, unknown.Reason);
        Assert.Contains(doc.Unknowns, u => u.Detail.Contains($"{clause} on a query of an INTERSECT is that query's alone", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("int", "", null)]
    [InlineData("date", "", null)]
    [InlineData("uniqueidentifier", "", null)]
    [InlineData("xml", "", "5335")]
    [InlineData("sql_variant", "", "206")]
    [InlineData("date", ", TYPE", null)]
    [InlineData("rowversion", "", "257")]
    [InlineData("rowversion", ", TYPE", null)]
    public void A_document_beside_an_intersect_is_compared_as_text(string type, string more, string? error)
    {
        // Not as the int its own query selects, which a date can't be beside (206); with TYPE it is xml, and nothing is said.
        var clause = more.Length > 0 ? "FOR XML PATH" + more : "FOR JSON PATH";
        var refusals = Refusals(InKind("procedure", "", $"SELECT 5 AS z WHERE EXISTS (SELECT CAST(NULL AS {type}) AS a INTERSECT SELECT id FROM dbo.item {clause})", "Latin1_General_100_CI_AS", null).Outcome);

        if (error is null)
            Assert.Empty(refusals);
        else
            Assert.Contains($"(error {error})", Assert.Single(refusals).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("date", null, null)]
    [InlineData("uniqueidentifier", null, null)]
    [InlineData("text", "402", null)]
    [InlineData("sql_variant", "206", "206")]
    public void A_derived_table_over_a_document_beside_an_intersect_is_read_as_text(string type, string? equal, string? together)
    {
        // Not as the int the document's query selects, which a date and a uniqueidentifier are refused beside.
        const string Relation = "(SELECT label AS a FROM dbo.item INTERSECT SELECT id FROM dbo.item FOR JSON PATH) AS d";
        foreach (var (query, error) in new[]
        {
            ($"SELECT 5 AS z FROM {Relation} WHERE d.a = CAST(NULL AS {type})", equal),
            ($"SELECT 5 AS z WHERE EXISTS (SELECT CAST(NULL AS {type}) AS a UNION ALL SELECT d.a FROM {Relation})", together),
        })
        {
            var refusals = Refusals(InKind("procedure", "", query, "Latin1_General_100_CI_AS", null).Outcome);
            if (error is null)
                Assert.Empty(refusals);
            else
                Assert.Contains($"(error {error})", Assert.Single(refusals).Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Of_two_for_clauses_refused_the_first_in_the_text_is_named_though_it_stands_inside_the_other_s_query()
    {
        const string Query = "SELECT 5 AS z FROM (SELECT (SELECT N'a' AS a UNION SELECT N'b' FOR XML RAW) AS q UNION SELECT N'c' FOR JSON PATH) AS d";

        Assert.Contains("a subquery in it has FOR XML after a set operation", Assert.Single(Refusals(InKind("procedure", "", Query, "Latin1_General_100_CI_AS", null).Outcome)).Message, StringComparison.Ordinal);
    }
}
