namespace Haruspex.Tests.Inference;

// A name in an ORDER BY is the select list's in parentheses too, and a source's under a COLLATE (decision 0230).
public partial class ColumnNotFoundTests
{
    [Theory]
    [InlineData("SELECT o.note AS r FROM shop.orders AS o ORDER BY (r)")]
    [InlineData("SELECT o.note AS r FROM shop.orders AS o ORDER BY ((r)) DESC")]
    [InlineData("SELECT TOP (1) o.note AS r FROM shop.orders AS o ORDER BY (r)")]
    [InlineData("SELECT TOP (1) o.note AS r FROM shop.orders AS o ORDER BY ((r)) DESC")]
    [InlineData("SELECT DISTINCT o.note AS r FROM shop.orders AS o ORDER BY (r)")]
    [InlineData("SELECT DISTINCT o.note AS r FROM shop.orders AS o ORDER BY ((r)) DESC")]
    [InlineData("SELECT o.note AS r FROM shop.orders AS o ORDER BY +r")]
    [InlineData("SELECT DISTINCT o.note AS r FROM shop.orders AS o ORDER BY (+(r))")]
    [InlineData("SELECT o.note AS r FROM shop.orders AS o GROUP BY o.note ORDER BY (r)")]
    [InlineData("SELECT COUNT(*) AS r FROM shop.orders AS o ORDER BY (r)")]
    [InlineData("SELECT *, o.note AS r FROM shop.orders AS o ORDER BY (r)")]
    [InlineData("SELECT d.r FROM (SELECT TOP (1) o.note AS r FROM shop.orders AS o ORDER BY (r)) AS d")]
    [InlineData("SELECT o.note AS r FROM shop.orders AS o UNION SELECT N'z' ORDER BY (r)")]
    [InlineData("SELECT o.note AS r FROM shop.orders AS o UNION ALL SELECT N'z' ORDER BY ((r)) DESC")]
    [InlineData("SELECT o.note AS r FROM shop.orders AS o UNION ALL SELECT N'z' ORDER BY +r")]
    // A source has the column a COLLATE is given, so an xml column of its name isn't what is sorted.
    [InlineData("SELECT o.doc AS note FROM shop.orders AS o ORDER BY note COLLATE Latin1_General_BIN2")]
    [InlineData("SELECT o.doc AS note FROM shop.orders AS o ORDER BY (note) COLLATE Latin1_General_BIN2")]
    [InlineData("SELECT CAST(o.id AS nvarchar(9)) AS note FROM shop.orders AS o ORDER BY note COLLATE Latin1_General_BIN2")]
    [InlineData("SELECT * FROM shop.orders AS o ORDER BY (note) COLLATE Latin1_General_BIN2")]
    public void A_query_sorted_by_a_name_of_its_select_list_is_not_warned_of(string query) =>
        Assert.DoesNotContain(Run($"CREATE PROCEDURE shop.p AS {query};").Diagnostics, d => d.Code.ToString() is "HAR2109" or "HAR2110");

    [Theory]
    [InlineData("SELECT o.note AS r FROM shop.orders AS o ORDER BY r COLLATE Latin1_General_BIN2", "r")]
    [InlineData("SELECT o.note AS r FROM shop.orders AS o ORDER BY (r COLLATE Latin1_General_BIN2)", "r")]
    [InlineData("SELECT o.note AS r FROM shop.orders AS o ORDER BY ((r)) COLLATE Latin1_General_BIN2 DESC", "r")]
    [InlineData("SELECT TOP (1) o.note AS r FROM shop.orders AS o ORDER BY r COLLATE Latin1_General_BIN2", "r")]
    [InlineData("SELECT DISTINCT o.note AS r FROM shop.orders AS o ORDER BY r COLLATE Latin1_General_BIN2", "r")]
    [InlineData("SELECT *, o.note AS r FROM shop.orders AS o ORDER BY r COLLATE Latin1_General_BIN2", "r")]
    [InlineData("SELECT o.note AS r FROM shop.orders AS o ORDER BY -(r)", "r")]
    [InlineData("SELECT o.note AS r FROM shop.orders AS o ORDER BY (missing)", "missing")]
    public void A_query_sorted_by_more_than_a_name_of_its_select_list_reads_its_sources(string query, string name)
    {
        var warned = Warned($"CREATE PROCEDURE shop.p AS {query};");
        Assert.Contains($"column {name}", warned, StringComparison.Ordinal);
        Assert.Contains("(error 207", warned, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SELECT o.doc AS r FROM shop.orders AS o ORDER BY (r)", "305")]
    [InlineData("SELECT o.doc AS r FROM shop.orders AS o ORDER BY +r", "305")]
    [InlineData("SELECT o.id AS note FROM shop.orders AS o GROUP BY o.id ORDER BY note COLLATE Latin1_General_BIN2", "8127")]
    [InlineData("SELECT o.id AS note FROM shop.orders AS o GROUP BY o.id ORDER BY (note) COLLATE Latin1_General_BIN2", "8127")]
    public void A_sort_by_a_name_is_refused_for_the_column_it_is(string query, string error) =>
        Assert.Contains($"(error {error}", Assert.Single(Run($"CREATE PROCEDURE shop.p AS {query};").Diagnostics, d => d.Code.ToString() == "HAR2109").Message, StringComparison.Ordinal);
}
