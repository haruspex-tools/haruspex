using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>Where a FOR XML or FOR JSON derived table or CTE is refused beside another refusal, and what isn't said of one.</summary>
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

    [Theory]
    // FOR JSON PATH nests a dotted name, and refuses one that nests under another column's key (13601), which isn't modelled:
    // nothing is said of it, nor of its derived table's columns, whose error may come after.
    [InlineData("SELECT 5 AS z FROM (SELECT id AS a, qty AS [a.b] FROM dbo.item FOR JSON PATH) AS j (doc)")]
    [InlineData("SELECT 5 AS z FROM (SELECT id AS a, qty AS [a.b] FROM dbo.item FOR JSON PATH) AS j")]
    public void A_for_json_path_derived_table_with_a_dotted_name_is_not_warned_of(string body)
    {
        var (outcome, _) = BodyIn("procedure", body);

        Assert.Empty(Refusals(outcome));
    }

    [Theory]
    // FOR BROWSE in a derived table is refused as the text is parsed (176), which isn't modelled: it isn't one column, as FOR XML and
    // FOR JSON are, and nothing is said of it (observed: Each_derived_table_cte_or_values_list_whose_columns_are_not_each_named_once_is_refused_at_create).
    [InlineData("", "SELECT d.a AS z FROM (SELECT id AS a FROM dbo.item FOR BROWSE) AS d")]
    [InlineData("", "SELECT 5 AS z FROM (SELECT id, qty FROM dbo.item FOR BROWSE) AS d (a, b)")]
    [InlineData("WITH c AS (SELECT id AS a FROM dbo.item FOR BROWSE)", "SELECT c.a AS z FROM c")]
    public void A_for_browse_derived_table_is_not_warned_of(string with, string query)
    {
        foreach (var kind in ModuleKinds)
        {
            var (outcome, _) = InKind(kind, with, query, "Latin1_General_100_CI_AS", null);
            Assert.Empty(Refusals(outcome));
        }
    }
}
