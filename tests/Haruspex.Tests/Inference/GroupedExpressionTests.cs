using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// An expression grouped under <c>ROLLUP</c>, <c>CUBE</c> or <c>GROUPING SETS</c> is NULL as a whole in a row that totals over it, though what it is made of would never give NULL.
/// Every form here is run on the server by the differential tests' <c>GroupedExpressionObservationTests</c>; decision 0269.
/// </summary>
public class GroupedExpressionTests
{
    private const string Jar = "CREATE TABLE dbo.jar (id int NOT NULL PRIMARY KEY, label varchar(5) NULL, size int NULL CHECK (size IN (1, 2)), shelf int NOT NULL, kind varchar(5) NOT NULL, sort AS ISNULL(label, 'none'));";
    private const string Label = "ISNULL(j.label, 'none')";

    private static IrDocument Query(string query) => InferProcedure.Infer("dbo.p", ("t.sql", Jar), ("p.sql", $"CREATE PROCEDURE dbo.p AS\n{query};"));

    private static IrField Read(string expression, string grouping, string more = "")
    {
        var doc = Query($"SELECT {expression} AS v FROM dbo.jar AS j {more} GROUP BY {grouping}");
        AllTyped(doc);
        return Field(doc, "v");
    }

    private static void Totalled(IrField field) => Assert.Contains(field.NullableBecause, r => r.Rule == IrNullRule.SubtotalRow);

    [Theory]
    [InlineData(Label)]
    [InlineData("COALESCE(j.label, 'none')")]
    [InlineData("CONCAT(j.label, '')")]
    [InlineData("CASE WHEN j.label IS NULL THEN 'none' ELSE j.label END")]
    [InlineData("CASE WHEN j.label IS NULL THEN 1 ELSE 0 END")]
    [InlineData("IIF(j.size > 1, 'big', 'small')")]
    [InlineData("ISNULL(j.kind, 'none')")]
    [InlineData("GREATEST(j.size, 0)")]
    [InlineData("ISNUMERIC(j.label)")]
    [InlineData("JSON_OBJECT('a': ISNULL(j.label, 'none'))")]
    public void An_expression_that_is_never_null_is_null_where_a_row_totals_over_it(string expression)
    {
        foreach (var grouping in new[] { "ROLLUP ({0})", "CUBE ({0})", "GROUPING SETS (({0}), ())", "{0} WITH ROLLUP", "{0} WITH CUBE", "ROLLUP (({0}, j.shelf))", "GROUPING SETS (({0}, j.shelf), (j.shelf))", "GROUPING SETS (ROLLUP ({0}), CUBE (j.shelf))" })
            Totalled(Read(expression, grouping.Replace("{0}", expression, StringComparison.Ordinal)));
        Assert.Empty(Read(expression, expression).NullableBecause);
    }

    [Theory]
    [InlineData("isnull( J.label , /* why */ 'none' )")]
    [InlineData("ISNULL([j].[label], 'none')")]
    [InlineData("ISNULL(label, 'none')")]
    [InlineData("(ISNULL(j.label, 'none'))")]
    [InlineData("ISNULL((j.label), 'none')")]
    [InlineData("ISNULL(j.label, ('none'))")]
    [InlineData("ISNULL(CAST(j.label AS varchar(5)), 'none')")]
    [InlineData("ISNULL(j.label, 'none') COLLATE DATABASE_DEFAULT")]
    [InlineData("CAST(ISNULL(j.label, 'none') AS varchar(5))")]
    public void It_is_the_same_expression_however_it_is_written(string written) => Totalled(Read(written, $"ROLLUP ({Label})"));

    [Theory]
    [InlineData("isnull(j.label, 'none')")]
    [InlineData("IsNull( j.label, /* why */ 'none' )")]
    [InlineData("ISNULL(J.LABEL, 'none')")]
    public void An_item_listed_plainly_covers_its_columns_however_it_is_written(string written) => Assert.Empty(Read(Label, $"{written}, ROLLUP (j.shelf)").NullableBecause);

    [Theory]
    [InlineData("MAX({0})")]
    [InlineData("MIN(CONCAT({0}, '!'))")]
    [InlineData("STRING_AGG({0}, ',')")]
    public void An_aggregate_reads_it_from_the_rows_of_the_group_where_it_is_not_null(string aggregate) =>
        Assert.DoesNotContain(Read(aggregate.Replace("{0}", Label, StringComparison.Ordinal), $"ROLLUP ({Label})").NullableBecause, r => r.Rule == IrNullRule.SubtotalRow);

    [Theory]
    [InlineData("COALESCE(j.label, 'none')", "CASE WHEN j.label IS NOT NULL THEN j.label ELSE 'none' END")]
    [InlineData("CASE WHEN j.label IS NOT NULL THEN j.label ELSE 'none' END", "COALESCE(j.label, 'none')")]
    [InlineData("IIF(j.label IS NULL, 1, 0)", "CASE WHEN j.label IS NULL THEN 1 ELSE 0 END")]
    [InlineData("CASE j.size WHEN 1 THEN 'one' ELSE 'more' END", "CASE WHEN j.size = 1 THEN 'one' ELSE 'more' END")]
    [InlineData("CONCAT(CAST(j.size AS varchar(5)), '')", "CONCAT(CONVERT(varchar(5), j.size), '')")]
    [InlineData("CONCAT(NULLIF(j.label, 'aa'), '')", "CONCAT(CASE WHEN j.label = 'aa' THEN NULL ELSE j.label END, '')")]
    [InlineData("CASE WHEN j.shelf BETWEEN 1 AND 2 THEN 1 ELSE 0 END", "CASE WHEN j.shelf >= 1 AND j.shelf <= 2 THEN 1 ELSE 0 END")]
    [InlineData("ISNULL(j.size, 0)", "ISNULL(j.size, 00)")]
    [InlineData("ISNULL(j.size, 0)", "ISNULL(+j.size, 0)")]
    [InlineData("ISNULL(j.size, 0)", "CASE WHEN 1 = 1 THEN ISNULL(j.size, 0) ELSE j.shelf END")]
    public void It_is_the_same_expression_where_only_the_server_says_so(string grouped, string read) => Totalled(Read(read, $"ROLLUP ({grouped})"));

    [Theory]
    [InlineData("UPPER({0})")]
    [InlineData("ISNULL({0}, NULL)")]
    [InlineData("LEN({0})")]
    [InlineData("(SELECT {0})")]
    [InlineData("MIN({0}) OVER (PARTITION BY {0})")]
    [InlineData("FIRST_VALUE({0}) OVER (ORDER BY {0})")]
    [InlineData("STRING_ESCAPE({0}, 'json')")]
    [InlineData("{0} + 'x'")]
    [InlineData("CASE WHEN COUNT(*) > 0 THEN {0} ELSE 'x' END")]
    public void What_is_built_over_it_is_null_with_it(string outer) => Totalled(Read(outer.Replace("{0}", Label, StringComparison.Ordinal), $"ROLLUP ({Label})"));

    [Theory]
    [InlineData("ISNULL({0}, 'all')")]
    [InlineData("isnull({0}, 'all')")]
    [InlineData("COALESCE({0}, 'all')")]
    [InlineData("CONCAT({0}, '!')")]
    [InlineData("CASE WHEN {0} IS NULL THEN 'all' ELSE 'one' END")]
    [InlineData("CASE WHEN {0} IN ('aa', 'none') THEN 'in' ELSE 'out' END")]
    [InlineData("ISNULL(MAX({0}), 'all')")]
    [InlineData("ISNULL(MAX(j.kind), 'all')")]
    [InlineData("CONCAT(j.shelf, '')", "j.shelf, ")]
    public void What_takes_a_null_away_takes_its_away(string outer, string beside = "") => Assert.Empty(Read(outer.Replace("{0}", Label, StringComparison.Ordinal), $"ROLLUP ({beside}{Label})").NullableBecause);

    [Fact]
    public void What_replaces_its_null_is_among_the_values()
    {
        // On its own the 9 could never be read, since the inner ISNULL gives no NULL.
        var replaced = Values(Read("ISNULL(ISNULL(j.size, 0), 9)", "ROLLUP (ISNULL(j.size, 0))"));
        Assert.Equal(["0", "1", "2", "9"], replaced);
        Assert.Equal(["0", "1", "2"], Values(Read("ISNULL(j.size, 0)", "ROLLUP (ISNULL(j.size, 0))")));

        static string[] Values(IrField field) => [.. Assert.IsType<IrValueSet>(Assert.IsType<IrScalar>(field.Type).Facets?.Values).Items.Select(i => i.Text)];
    }

    [Theory]
    [InlineData("ROLLUP (j.label, {0})")]
    [InlineData("ROLLUP ({0}, label)")]
    [InlineData("GROUPING SETS ((j.label), ({0}), ())")]
    [InlineData("j.label, ROLLUP ({0})")]
    [InlineData("ROLLUP (j.label)")]
    [InlineData("ROLLUP ((j.label), {0})")]
    public void Where_its_column_is_grouped_alone_the_server_works_it_out_from_that(string grouping)
    {
        foreach (var expression in new[] { Label, "CASE WHEN j.label IS NOT NULL THEN j.label ELSE 'none' END", "ISNUMERIC(j.label)" })
            Assert.Empty(Read(expression, grouping.Replace("{0}", expression, StringComparison.Ordinal)).NullableBecause);
    }

    [Fact]
    public void Each_of_its_columns_must_be_grouped_alone()
    {
        const string Both = "ISNULL(j.label, 'none') + ISNULL(j.kind, '')";
        Totalled(Read(Both, $"ROLLUP (j.label, {Both})"));
        Totalled(Read(Both, $"ROLLUP ({Both}, j.kind)"));
        Assert.Empty(Read(Both, $"ROLLUP (j.label, j.kind, {Both})").NullableBecause);
    }

    [Fact]
    public void Where_a_part_of_it_is_grouped_too_the_server_works_it_out_from_that()
    {
        const string Larger = $"CONCAT({Label}, '!')";
        foreach (var grouping in new[] { $"ROLLUP ({Larger}, {Label})", $"ROLLUP ({Label}, {Larger})", $"GROUPING SETS (({Larger}), ({Label}))" })
        {
            Assert.Empty(Read(Larger, grouping).NullableBecause);
            Totalled(Read(Label, grouping));
        }

        Totalled(Read(Larger, $"ROLLUP ({Larger})"));
    }

    [Theory]
    [InlineData("{0}, ROLLUP (j.shelf)")]
    [InlineData("ROLLUP (j.shelf), {0}")]
    [InlineData("{0}, CUBE (j.shelf, j.kind)")]
    [InlineData("{0}, GROUPING SETS ((j.shelf), ())")]
    [InlineData("{0}, ()")]
    [InlineData("{0}, ROLLUP (ISNULL(j.size, 0))")]
    public void No_row_totals_over_one_listed_beside_the_subtotals(string grouping) => Assert.Empty(Read(Label, grouping.Replace("{0}", Label, StringComparison.Ordinal)).NullableBecause);

    [Theory]
    [InlineData("UPPER(ISNULL(j.label, 'none'))", "ISNULL(j.label, 'none')")]
    [InlineData("UPPER(COALESCE(j.label, 'none'))", "CASE WHEN j.label IS NOT NULL THEN j.label ELSE 'none' END")]
    [InlineData("LEN(j.kind)", "j.kind")]
    [InlineData("LEN(j.sort)", "ISNULL(j.label, 'none')")]
    public void A_plain_expression_over_one_that_is_totalled_over_is_null_with_it(string plain, string totalled) => Totalled(Read(plain, $"{plain}, ROLLUP ({totalled})"));

    [Theory]
    [InlineData("UPPER(ISNULL(j.label, 'none'))")]
    [InlineData("UPPER(COALESCE(j.label, 'none'))")]
    [InlineData("LEN(ISNULL(j.sort, 'none'))")]
    public void One_over_nothing_that_is_totalled_over_is_never_null(string plain) => Assert.Empty(Read(plain, $"{plain}, ROLLUP (j.shelf)").NullableBecause);

    [Theory]
    [InlineData("j.sort", Label, "")]
    [InlineData("a.k", Label, "CROSS APPLY (SELECT ISNULL(j.label, 'none') AS k) AS a")]
    [InlineData("a.k", "j.kind", "CROSS APPLY (SELECT j.kind AS k) AS a")]
    public void A_column_that_is_the_grouped_expression_under_another_name_is_null_with_it(string column, string grouped, string applied)
    {
        Totalled(Read(column, $"ROLLUP ({grouped})", applied));
        Totalled(Read($"UPPER({column})", $"ROLLUP ({grouped})", applied));
    }

    [Theory]
    [InlineData("CROSS APPLY (SELECT ISNULL(j.label, 'none') AS k) AS a", true)]
    [InlineData("CROSS APPLY (VALUES (ISNULL(j.label, 'none'))) AS a(k)", true)]
    [InlineData("CROSS APPLY (SELECT TOP (1) ISNULL(j.label, 'none') AS k FROM dbo.jar AS i) AS a", true)]
    [InlineData("CROSS APPLY (VALUES (ISNULL(j.label, 'none')), ('other')) AS a(k)", false)]
    [InlineData("JOIN (SELECT i.id, ISNULL(i.label, 'none') AS k FROM dbo.jar AS i) AS a ON a.id = j.id", false)]
    public void A_column_of_an_applied_query_is_the_expression_that_gives_it(string applied, bool isReadThrough)
    {
        var doc = Query($"SELECT UPPER(ISNULL(a.k, 'q')) AS v FROM dbo.jar AS j {applied} GROUP BY UPPER(ISNULL(a.k, 'q')), ROLLUP (ISNULL(ISNULL(j.label, 'none'), 'q'))");
        AllTyped(doc);
        if (isReadThrough)
            Totalled(Field(doc, "v"));
        else
            Assert.Empty(Field(doc, "v").NullableBecause);
    }

    [Fact]
    public void A_plain_one_may_be_null_where_a_column_of_its_is_read_by_another_though_the_server_gives_none()
    {
        // haruspex doesn't tell these from the ones above.
        Totalled(Read(Label, $"{Label}, ROLLUP ({Label})"));
        Totalled(Read(Label, $"{Label}, ROLLUP (j.sort)"));
    }

    [Theory]
    [InlineData("{0}, j.shelf WITH ROLLUP")]
    [InlineData("j.shelf, {0} WITH ROLLUP")]
    [InlineData("j.shelf, {0} WITH CUBE")]
    public void With_rollup_and_with_cube_total_over_all_that_is_listed(string grouping) => Totalled(Read(Label, grouping.Replace("{0}", Label, StringComparison.Ordinal)));

    [Fact]
    public void A_filter_on_its_column_says_nothing_of_the_row_that_totals_over_it() => Totalled(Read(Label, $"ROLLUP ({Label})", "WHERE j.label IS NOT NULL"));

    [Theory]
    [InlineData("SELECT x.v FROM ({0}) AS x")]
    [InlineData("WITH x AS ({0}) SELECT x.v FROM x")]
    [InlineData("{0} UNION ALL SELECT 'none'")]
    [InlineData("SELECT x.w AS v FROM (SELECT (SELECT y.v) AS w FROM ({0}) AS y) AS x")]
    [InlineData("SELECT ISNULL(o.label, 'none') AS v FROM dbo.jar AS o JOIN dbo.jar AS j ON j.id = o.id GROUP BY ROLLUP (ISNULL(j.label, 'none'), ISNULL(o.label, 'none'))")]
    public void It_is_null_wherever_the_row_goes(string query)
    {
        var doc = Query(query.Replace("{0}", $"SELECT {Label} AS v FROM dbo.jar AS j GROUP BY ROLLUP ({Label})", StringComparison.Ordinal));
        AllTyped(doc);
        Totalled(Field(doc, "v"));
    }

    [Fact]
    public void A_query_inside_reads_it_as_the_query_around_it_does()
    {
        Totalled(Read("(SELECT (SELECT ISNULL(j.label, 'none')))", $"ROLLUP ({Label})"));

        // The copy of the table inside is read row by row, though its column has the same name.
        Assert.DoesNotContain(Read("(SELECT TOP (1) ISNULL(i.label, 'none') FROM dbo.jar AS i ORDER BY i.id)", $"ROLLUP ({Label})").NullableBecause, r => r.Rule == IrNullRule.SubtotalRow);
    }

    [Fact]
    public void A_computed_column_that_reads_one_haruspex_does_not_find_may_be_made_of_any()
    {
        const string Tin = "CREATE TABLE dbo.tin (id int NOT NULL PRIMARY KEY, label varchar(5) NULL, sort AS ISNULL(missing, 'none'));";
        const string Plain = "ISNULL(t.label, 'none')";
        var doc = InferProcedure.Infer("dbo.p", ("t.sql", Tin), ("p.sql", $"CREATE PROCEDURE dbo.p AS\nSELECT {Plain} AS v FROM dbo.tin AS t GROUP BY {Plain}, ROLLUP (t.sort);"));

        Totalled(Field(doc, "v"));
    }
}
