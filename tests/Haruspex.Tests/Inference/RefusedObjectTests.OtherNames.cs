using Haruspex.Cli;
using Haruspex.Tests.Sources;

namespace Haruspex.Tests.Inference;

// A column that is what a query is grouped by, or selects, under another name (observed: RefusedClauseObservationTests).
public partial class RefusedObjectTests
{
    private const string Jar = "CREATE TABLE dbo.jar (id int NOT NULL PRIMARY KEY, label varchar(5) NULL, kind varchar(5) NOT NULL, sort AS ISNULL(label, 'none'), sort2 AS ISNULL(label, 'none'), same AS (kind));";
    private const string Applied = "dbo.jar AS j CROSS APPLY (SELECT ISNULL(j.label, 'none') AS k, j.kind AS o) AS a";

    [Theory]
    [InlineData("SELECT j.sort AS z FROM dbo.jar AS j GROUP BY ISNULL(j.label, 'none')")]
    [InlineData("SELECT j.sort AS z FROM dbo.jar AS j GROUP BY ROLLUP (ISNULL(j.label, 'none'))")]
    [InlineData("SELECT 5 AS z FROM dbo.jar AS j GROUP BY ISNULL(j.label, 'none') HAVING j.sort > ''")]
    [InlineData("SELECT 5 AS z FROM dbo.jar AS j GROUP BY ISNULL(j.label, 'none') ORDER BY j.sort")]
    [InlineData("SELECT DISTINCT ISNULL(j.label, 'none') AS z FROM dbo.jar AS j ORDER BY j.sort")]
    [InlineData($"SELECT a.k AS z FROM {Applied} GROUP BY ISNULL(j.label, 'none')")]
    [InlineData("SELECT a.k AS z FROM dbo.jar AS j CROSS APPLY (VALUES (ISNULL(j.label, 'none'))) AS a(k) GROUP BY ISNULL(j.label, 'none')")]
    [InlineData($"SELECT DISTINCT ISNULL(j.label, 'none') AS z FROM {Applied} ORDER BY a.k")]
    [InlineData($"SELECT a.o AS z FROM {Applied} GROUP BY j.kind")]
    [InlineData($"SELECT 5 AS z FROM {Applied} GROUP BY j.kind ORDER BY a.o")]
    [InlineData($"SELECT DISTINCT j.kind AS z FROM {Applied} ORDER BY a.o")]
    [InlineData("SELECT j.same AS z FROM dbo.jar AS j GROUP BY j.kind")]
    [InlineData("SELECT DISTINCT j.kind AS z FROM dbo.jar AS j ORDER BY j.same")]
    // Its place among the columns isn't its place in the select list, where a star comes before it.
    [InlineData("SELECT a.o AS z FROM dbo.jar AS j CROSS APPLY (SELECT b.*, ISNULL(j.label, 'none') AS k FROM (SELECT j.id AS i, j.kind AS o) AS b) AS a GROUP BY j.kind")]
    [InlineData("DECLARE @t TABLE (label varchar(5) NULL, sort AS ISNULL(label, 'none')); SELECT t.sort AS z FROM @t AS t GROUP BY ISNULL(t.label, 'none')")]
    public void A_column_that_is_a_grouped_or_selected_expression_under_another_name_refuses_nothing(string body)
    {
        var (outcome, _) = InKind("procedure", "", body, "Latin1_General_100_CI_AS", 170, Jar);

        Assert.Empty(Refusals(outcome));
    }

    [Theory]
    [InlineData("SELECT ISNULL(j.label, 'none') AS z FROM dbo.jar AS j GROUP BY j.sort", "8120")]
    [InlineData("SELECT ISNULL(j.label, 'none') AS z FROM dbo.jar AS j GROUP BY ROLLUP (j.sort)", "8120")]
    [InlineData("SELECT j.sort AS z FROM dbo.jar AS j GROUP BY j.label", "8120")]
    [InlineData("SELECT j.sort2 AS z FROM dbo.jar AS j GROUP BY j.sort", "8120")]
    [InlineData("SELECT DISTINCT j.sort AS z FROM dbo.jar AS j ORDER BY j.sort2", "145")]
    [InlineData("SELECT s.sort AS z FROM (SELECT j.label, ISNULL(j.label, 'none') AS sort FROM dbo.jar AS j) AS s GROUP BY ISNULL(s.label, 'none')", "8120")]
    [InlineData($"SELECT j.kind AS z FROM {Applied} GROUP BY a.o", "8120")]
    [InlineData($"SELECT a.k AS z FROM {Applied} GROUP BY j.label", "8120")]
    [InlineData("SELECT a.k AS z FROM dbo.jar AS j CROSS APPLY (VALUES (ISNULL(j.label, 'none'))) AS a(k) GROUP BY j.label", "8120")]
    // Without a GROUP BY there is no item for it to be.
    [InlineData($"SELECT a.o, COUNT(*) AS z FROM {Applied}", "8120")]
    [InlineData("SELECT q.c, COUNT(*) AS z FROM (SELECT 1 AS c) AS q", "8120")]
    public void A_column_that_is_no_other_item_is_still_refused(string body, string error)
    {
        var (outcome, _) = InKind("procedure", "", body, "Latin1_General_100_CI_AS", 170, Jar);

        Assert.Contains($"(error {error})", Assert.Single(Refusals(outcome)).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_column_of_a_derived_table_without_a_from_goes_unsaid_beside_an_expression_though_the_server_refuses_it()
    {
        // Such a table may be applied and read the row outside it, so what gives its column may be the item. haruspex doesn't look at what gives it, a literal here.
        const string Derived = "SELECT q.other + 1 AS z, COUNT(*) AS n FROM (SELECT 1 AS id, 2 AS other) AS q GROUP BY ";

        Assert.Empty(Refusals(InKind("procedure", "", Derived + "q.id + 1", "Latin1_General_100_CI_AS", 170, Jar).Outcome));
        Assert.Contains("(error 8120)", Assert.Single(Refusals(InKind("procedure", "", Derived + "q.id", "Latin1_General_100_CI_AS", 170, Jar).Outcome)).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("ISNULL(j.label, 'none')", 0)]
    [InlineData("j.label", 1)]
    public void A_computed_column_read_from_a_package_is_as_one_read_from_a_script(string grouped, int refusals)
    {
        const string Computed = """<Entry><Element Type="SqlComputedColumn" Name="[dbo].[jar].[sort]"><Property Name="ExpressionScript"><Value><![CDATA[ISNULL(label, 'none')]]></Value></Property></Element></Entry>""";
        using var dir = new TempDirectory();
        var path = Path.Combine(dir.Path, "a.dacpac");
        var table = TestPackage.Table("dbo", "jar", "id int", "label varchar(5)?");
        var end = table.LastIndexOf("</Relationship></Element>", StringComparison.Ordinal);
        TestPackage.Write(path, table[..end] + Computed + table[end..] + TestPackage.Procedure("dbo", "p", $"SELECT j.sort AS z FROM dbo.jar AS j GROUP BY {grouped};"));
        var project = SqlProject.LoadPackage(path, []);
        Assert.Empty(project.Diagnostics);

        Assert.Equal(refusals, Refusals(project.Infer(project.Procedures)).Count);
    }
}
