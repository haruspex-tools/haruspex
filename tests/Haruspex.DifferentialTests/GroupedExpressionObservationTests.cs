using System.Globalization;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// An expression a query is grouped by under <c>ROLLUP</c>, <c>CUBE</c> or <c>GROUPING SETS</c>: in which rows it is NULL as a whole, and which expressions the server takes for it.
/// What <c>GroupedExpressions</c> in Haruspex.SqlServer.Inference rests on; decision 0269. Observed on SQL Server 2025 RTM-CU10.
/// </summary>
public class GroupedExpressionObservationTests(SqlServerFixture server)
{
    private const string Jars = """
        CREATE TABLE dbo.jar (id int NOT NULL PRIMARY KEY, label varchar(5) NULL, size int NULL, shelf int NOT NULL, kind varchar(5) NOT NULL, sort AS ISNULL(label, 'none'), kept AS COALESCE(label, 'none') PERSISTED);
        INSERT dbo.jar (id, label, size, shelf, kind) VALUES (1, 'aa', 1, 1, 'x'), (2, 'bb', 2, 2, 'y'), (3, NULL, NULL, 3, 'x'), (4, 'aa', 1, 4, 'y');
        """;

    private const string View = "CREATE VIEW dbo.jars AS SELECT j.id, j.label, ISNULL(j.label, 'none') AS sort FROM dbo.jar AS j;";
    private const string Label = "ISNULL(j.label, 'none')";
    private const string LabelAsCase = "CASE WHEN j.label IS NOT NULL THEN j.label ELSE 'none' END";

    /// <summary>Ways to list <c>{0}</c> beside subtotals.</summary>
    private static readonly string[] Beside =
    [
        "{0}, ROLLUP (j.shelf)", "ROLLUP (j.shelf), {0}", "{0}, CUBE (j.shelf, j.kind)", "{0}, GROUPING SETS ((j.shelf), ())", "{0}, ()", "{0}, ROLLUP (ISNULL(j.size, 0))", "{0}, ROLLUP ({0})", "{0}, ROLLUP (j.sort)",
    ];

    private static readonly string[] PlainOver = ["UPPER(ISNULL(j.label, 'none'))", "UPPER(COALESCE(j.label, 'none'))", "LEN(ISNULL(j.sort, 'none'))"];

    /// <summary>What a grouped query's one column holds: <c>null</c> where a row has NULL, <c>never</c> where none of its rows has, or the error it is refused with.</summary>
    private async Task<string> Seen(string expression, string grouping, string from = "dbo.jar AS j")
    {
        var query = $"SELECT CASE WHEN COUNT(*) > COUNT(x.v) THEN 'null' WHEN COUNT(*) > 0 THEN 'never' END AS seen FROM (SELECT {expression} AS v FROM {from} GROUP BY {grouping}) AS x;";
        var outcome = await ObservedCall.Run(server, [Jars, View], query);
        return outcome.Error is { } error ? error.ToString(CultureInfo.InvariantCulture) : outcome.ToString().Replace("seen: ", "", StringComparison.Ordinal);
    }

    /// <summary>Checks several forms, and says which differ.</summary>
    private async Task All(string expected, IEnumerable<(string Expression, string Grouping)> forms)
    {
        var wrong = new List<string>();
        foreach (var (expression, grouping) in forms)
        {
            var seen = await Seen(expression, grouping);
            if (seen != expected)
                wrong.Add($"{seen}: SELECT {expression} ... GROUP BY {grouping}");
        }

        Assert.Empty(wrong);
    }

    [Fact]
    public async Task A_grouped_expression_is_null_as_a_whole_in_a_row_that_totals_over_it()
    {
        string[] expressions =
        [
            Label, "COALESCE(j.label, 'none')", "CONCAT(j.label, '')", "CASE WHEN j.label IS NULL THEN 'none' ELSE j.label END", "CASE WHEN j.label IS NULL THEN 1 ELSE 0 END", "IIF(j.size > 1, 'big', 'small')",
            "ISNULL(j.kind, 'none')", "GREATEST(j.size, 0)", "ISNUMERIC(j.label)", "JSON_OBJECT('a': ISNULL(j.label, 'none'))",
        ];
        await All("null", expressions.SelectMany(e => new[]
        {
            $"ROLLUP ({e})", $"CUBE ({e})", $"GROUPING SETS (({e}), ())", $"{e} WITH ROLLUP", $"{e} WITH CUBE", $"ROLLUP (({e}, j.shelf))", $"GROUPING SETS (({e}, j.shelf), (j.shelf))", $"GROUPING SETS (ROLLUP ({e}), CUBE (j.shelf))",
        }.Select(g => (e, g))));
        await All("never", expressions.Select(e => (e, e)));
    }

    [Fact]
    public async Task The_server_takes_an_expression_written_another_way_for_the_grouped_one()
    {
        foreach (var written in new[]
        {
            "isnull( J.label , /* why */ 'none' )", "ISNULL([j].[label], 'none')", "ISNULL(label, 'none')", "(ISNULL(j.label, 'none'))", "ISNULL((j.label), 'none')", "ISNULL(j.label, ('none'))",
            "ISNULL(CAST(j.label AS varchar(5)), 'none')", "ISNULL(j.label, 'none') COLLATE DATABASE_DEFAULT", "CAST(ISNULL(j.label, 'none') AS varchar(5))",
        })
        {
            await All("null", [(written, $"ROLLUP ({Label})")]);
        }

        await All("null",
        [
            (LabelAsCase, "ROLLUP (COALESCE(j.label, 'none'))"),
            ("COALESCE(j.label, 'none')", $"ROLLUP ({LabelAsCase})"),
            ("CASE WHEN j.label IS NULL THEN 1 ELSE 0 END", "ROLLUP (IIF(j.label IS NULL, 1, 0))"),
            ("CASE WHEN j.size = 1 THEN 'one' ELSE 'more' END", "ROLLUP (CASE j.size WHEN 1 THEN 'one' ELSE 'more' END)"),
            ("CONCAT(CONVERT(varchar(5), j.size), '')", "ROLLUP (CONCAT(CAST(j.size AS varchar(5)), ''))"),
            ("CONCAT(CASE WHEN j.label = 'aa' THEN NULL ELSE j.label END, '')", "ROLLUP (CONCAT(NULLIF(j.label, 'aa'), ''))"),
            ("CASE WHEN j.shelf >= 1 AND j.shelf <= 2 THEN 1 ELSE 0 END", "ROLLUP (CASE WHEN j.shelf BETWEEN 1 AND 2 THEN 1 ELSE 0 END)"),
            ("ISNULL(j.size, 00)", "ROLLUP (ISNULL(j.size, 0))"),
            ("ISNULL(+j.size, 0)", "ROLLUP (ISNULL(j.size, 0))"),
            ("CASE WHEN 1 = 1 THEN ISNULL(j.size, 0) ELSE j.shelf END", "ROLLUP (ISNULL(j.size, 0))"),
        ]);

        // It is no rule to compare by: these mean the same too, and are refused.
        await All("8120", [("COALESCE(j.label, 'none')", $"ROLLUP ({Label})"), ("CASE WHEN 1 = j.shelf THEN 1 ELSE 0 END", "ROLLUP (CASE WHEN j.shelf = 1 THEN 1 ELSE 0 END)")]);
    }

    [Fact]
    public async Task What_is_built_over_a_grouped_expression_reads_its_null()
    {
        const string Rolled = $"ROLLUP ({Label})";
        await All("null", new[]
        {
            $"UPPER({Label})", $"ISNULL({Label}, NULL)", $"LEN({Label})", $"(SELECT {Label})", $"(SELECT (SELECT {Label}))", $"MIN({Label}) OVER (PARTITION BY {Label})", $"FIRST_VALUE({Label}) OVER (ORDER BY {Label})", $"STRING_ESCAPE({Label}, 'json')",
            $"{Label} + 'x'", $"CASE WHEN COUNT(*) > 0 THEN {Label} ELSE 'x' END",
        }.Select(e => (e, Rolled)));
        await All("never", new[]
        {
            $"ISNULL({Label}, 'all')", $"isnull({Label}, 'all')", $"COALESCE({Label}, 'all')", $"CONCAT({Label}, '!')", $"CASE WHEN {Label} IS NULL THEN 'all' ELSE 'one' END", $"CASE WHEN {Label} IN ('aa', 'none') THEN 'in' ELSE 'out' END",
            $"ISNULL(MAX({Label}), 'all')", "ISNULL(MAX(j.kind), 'all')", "(SELECT TOP (1) ISNULL(i.label, 'none') FROM dbo.jar AS i ORDER BY i.id)",
        }.Select(e => (e, Rolled)));
        await All("never", [("CONCAT(j.shelf, '')", $"ROLLUP (j.shelf, {Label})")]);

        // The null is replaced, so 9 comes though the expression inside is never null in a row of its own.
        Assert.Equal("v: 0;1;2;9", (await ObservedCall.Run(server, [Jars], "SELECT ISNULL(ISNULL(j.size, 0), 9) AS v FROM dbo.jar AS j GROUP BY ROLLUP (ISNULL(j.size, 0)) ORDER BY v;")).ToString());

        // A filter on its column is of the rows a group is made of, not of the row that totals over them.
        Assert.Equal("null", await Seen(Label, Rolled, "dbo.jar AS j WHERE j.label IS NOT NULL"));
        Assert.Equal("null", await Seen("ISNULL(o.label, 'none')", $"ROLLUP ({Label}, ISNULL(o.label, 'none'))", "dbo.jar AS o JOIN dbo.jar AS j ON j.id = o.id"));
    }

    [Fact]
    public async Task An_expression_whose_columns_are_grouped_alone_is_worked_out_from_them()
    {
        await All("never", new[] { Label, LabelAsCase, "ISNUMERIC(j.label)" }.SelectMany(e => new[]
        {
            $"ROLLUP (j.label, {e})", $"ROLLUP ({e}, label)", $"GROUPING SETS ((j.label), ({e}), ())", $"j.label, ROLLUP ({e})", "ROLLUP (j.label)", $"ROLLUP ((j.label), {e})",
        }.Select(g => (e, g))));

        // Each of them must be: with one alone, the whole is still the grouped expression.
        const string Both = "ISNULL(j.label, 'none') + ISNULL(j.kind, '')";
        await All("null", [(Both, $"ROLLUP (j.label, {Both})"), (Both, $"ROLLUP ({Both}, j.kind)")]);
        await All("never", [(Both, $"ROLLUP (j.label, j.kind, {Both})")]);
    }

    [Fact]
    public async Task An_expression_with_a_grouped_one_inside_it_is_worked_out_from_that()
    {
        const string Larger = $"CONCAT({Label}, '!')";
        string[] groupings = [$"ROLLUP ({Larger}, {Label})", $"ROLLUP ({Label}, {Larger})", $"GROUPING SETS (({Larger}), ({Label}))"];
        await All("never", groupings.Select(g => (Larger, g)));
        await All("null", groupings.Select(g => (Label, g)));
        await All("null", [(Larger, $"ROLLUP ({Larger})")]);
    }

    [Fact]
    public async Task No_row_totals_over_an_expression_listed_beside_the_subtotals()
    {
        await All("never", Beside.Select(g => (Label, g.Replace("{0}", Label, StringComparison.Ordinal))));
        await All("never", PlainOver.Select(e => (e, $"{e}, ROLLUP (j.shelf)")));

        // WITH ROLLUP and WITH CUBE total over all that is listed.
        await All("null", [(Label, $"{Label}, j.shelf WITH ROLLUP"), (Label, $"j.shelf, {Label} WITH ROLLUP"), (Label, $"j.shelf, {Label} WITH CUBE")]);
    }

    [Fact]
    public async Task A_plain_expression_over_one_that_is_totalled_over_is_null_with_it() => await All("null",
    [
        ("UPPER(ISNULL(j.label, 'none'))", $"UPPER(ISNULL(j.label, 'none')), ROLLUP ({Label})"),
        ("UPPER(COALESCE(j.label, 'none'))", $"UPPER(COALESCE(j.label, 'none')), ROLLUP ({LabelAsCase})"),
        ("LEN(j.kind)", "LEN(j.kind), ROLLUP (j.kind)"),
        ("LEN(j.sort)", $"LEN(j.sort), ROLLUP ({Label})"),
    ]);
}
