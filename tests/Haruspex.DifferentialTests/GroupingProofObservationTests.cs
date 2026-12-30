using System.Globalization;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What <c>GROUPING</c> and <c>GROUPING_ID</c> say, in a query with subtotal rows, of whether a grouped column or expression is NULL in a row. Decision 0283; what haruspex claims of each form is in
/// <c>GroupingProofTests</c>. Observed on SQL Server 2025 RTM-CU10.
/// </summary>
public class GroupingProofObservationTests(SqlServerFixture server)
{
    private const string Jars = """
        CREATE TABLE dbo.jar (id int NOT NULL PRIMARY KEY, label varchar(5) NULL, size int NULL, shelf int NOT NULL, kind varchar(5) NOT NULL, sort AS ISNULL(label, 'none'), same AS (kind));
        INSERT dbo.jar (id, label, size, shelf, kind) VALUES (1, 'aa', 1, 1, 'x'), (2, 'bb', 2, 2, 'y'), (3, NULL, NULL, 3, 'x'), (4, 'aa', 1, 4, 'y');
        """;

    private const string Label = "ISNULL(j.label, 'none')";

    /// <summary>Items that are never null in a group's own row.</summary>
    private static readonly string[] Items = [Label, "j.kind", "j.shelf", "j.sort", "j.same", "UPPER(j.kind)", "CONCAT(j.label, '')", "ISNULL(j.size, 0)"];

    /// <summary>Ways to group by <c>{0}</c>, beside items that share no column with it.</summary>
    private static readonly string[] Groupings =
    [
        "ROLLUP ({0})", "CUBE ({0}, j.id)", "ROLLUP (j.id, {0})", "GROUPING SETS (({0}), ())", "GROUPING SETS (({0}), ({0}, j.id), (j.id))", "{0}, ROLLUP ({0})", "ROLLUP ({0}, {0})", "{0}, ROLLUP (j.id)", "ROLLUP (({0}, j.id))",
        "ROLLUP ({0}), CUBE ({0})", "{0}, j.id WITH ROLLUP", "j.id, {0} WITH CUBE",
    ];

    private static readonly string[] OfThree = ["CUBE (j.kind, j.shelf, j.id)", "ROLLUP (j.kind, j.shelf, j.id)"];

    /// <summary>
    /// What a grouped query's one column holds: <c>null</c> where a row has NULL, <c>never</c> where none of its rows has, or the error it is refused with. The rows are kept in a table first, as a caller is
    /// sent them, so that counting them doesn't change the plan.
    /// </summary>
    private async Task<string> Seen(string expression, string grouping, string having = "")
    {
        var query = $"""
            DECLARE @seen TABLE (v nvarchar(max) NULL);
            INSERT @seen EXEC (N'DECLARE @u int = NULL; SELECT {expression.Replace("'", "''", StringComparison.Ordinal)} AS v FROM dbo.jar AS j GROUP BY {grouping.Replace("'", "''", StringComparison.Ordinal)} {having.Replace("'", "''", StringComparison.Ordinal)};');
            SELECT CASE WHEN COUNT(*) > COUNT(x.v) THEN 'null' WHEN COUNT(*) > 0 THEN 'never' ELSE 'no row' END AS seen FROM @seen AS x;
            """;
        var outcome = await ObservedCall.Run(server, [Jars], query);
        return outcome.Error is { } error ? error.ToString(CultureInfo.InvariantCulture) : outcome.ToString().Replace("seen: ", "", StringComparison.Ordinal);
    }

    /// <summary>Checks several forms, and says which differ.</summary>
    private async Task All(string expected, IEnumerable<(string Expression, string Grouping, string Having)> forms)
    {
        var wrong = new List<string>();
        foreach (var (expression, grouping, having) in forms)
        {
            var seen = await Seen(expression, grouping, having);
            if (seen != expected)
                wrong.Add($"{seen}: SELECT {expression} ... GROUP BY {grouping} {having}");
        }

        Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong));
    }

    [Fact]
    public async Task An_item_with_grouping_0_is_the_groups_own_value()
    {
        await All("never", Items.SelectMany(i => Groupings.Select(g => (i, g.Replace("{0}", i, StringComparison.Ordinal), $"HAVING GROUPING({i}) = 0"))));
        await All("never", Items.SelectMany(i => Groupings.Select(g => ($"CASE WHEN GROUPING({i}) = 1 THEN 'all' ELSE CAST({i} AS varchar(20)) END", g.Replace("{0}", i, StringComparison.Ordinal), ""))));

        // The group's own value may be null.
        await All("null", [("j.label", "ROLLUP (j.label)", "HAVING GROUPING(j.label) = 0"), ("UPPER(j.label)", "ROLLUP (UPPER(j.label))", "HAVING GROUPING(UPPER(j.label)) = 0")]);
    }

    [Fact]
    public async Task An_expression_that_shares_a_column_with_an_item_that_is_totalled_over_is_null_with_grouping_0()
    {
        (string Item, string Grouping)[] forms =
        [
            ("UPPER(j.kind)", "UPPER(j.kind), ROLLUP (j.kind)"), ("UPPER(j.kind)", "GROUPING SETS ((UPPER(j.kind)), (j.kind), ())"), ("j.shelf + 0", "ROLLUP ((j.shelf + 0, j.id), j.shelf)"), ($"UPPER({Label})", $"CUBE (UPPER({Label}), {Label})"),
            ("UPPER(j.sort)", "ROLLUP (UPPER(j.sort), j.sort)"),
        ];
        await All("null", forms.Select(f => (f.Item, f.Grouping, $"HAVING GROUPING({f.Item}) = 0")));
        await All("null", forms.Select(f => ($"CASE WHEN GROUPING({f.Item}) = 1 THEN 1 ELSE LEN({f.Item}) END", f.Grouping, "")));

        // With both proved it isn't.
        await All("never", [("UPPER(j.kind)", "CUBE (UPPER(j.kind), j.kind)", "HAVING GROUPING_ID(UPPER(j.kind), j.kind) = 0"), ($"UPPER({Label})", $"CUBE (UPPER({Label}), {Label})", $"HAVING GROUPING(UPPER({Label})) = 0 AND GROUPING({Label}) = 0")]);
    }

    [Fact]
    public async Task A_column_with_grouping_0_is_its_own_value_whatever_reads_it()
    {
        (string Column, string Other)[] pairs = [("j.kind", "UPPER(j.kind)"), ("j.sort", Label), ("j.sort", "UPPER(j.sort)"), ("j.same", "j.kind"), ("j.kind", "j.same"), ("j.kind", "CONCAT(j.kind, '!')")];
        string[] groupings = ["ROLLUP ({0}, {1})", "ROLLUP ({1}, {0})", "CUBE ({0}, {1})", "{0}, ROLLUP ({1})", "GROUPING SETS (({0}), ({1}), ())"];
        await All("never", pairs.SelectMany(p => groupings.Select(g => (p.Column, string.Format(CultureInfo.InvariantCulture, g, p.Column, p.Other), $"HAVING GROUPING({p.Column}) = 0"))));
    }

    [Fact]
    public async Task Grouping_1_does_not_say_that_an_item_is_null() => await All("never", [("CONCAT(j.kind, '!')", "ROLLUP (j.kind, CONCAT(j.kind, '!'))", "HAVING GROUPING(CONCAT(j.kind, '!')) = 1")]);

    [Fact]
    public async Task Grouping_id_has_a_bit_for_each_argument_the_last_ones_lowest()
    {
        (string Call, string Bits)[] calls =
        [
            ("GROUPING_ID(j.kind)", "GROUPING(j.kind)"), ("GROUPING_ID(j.kind, j.shelf)", "2 * GROUPING(j.kind) + GROUPING(j.shelf)"), ("GROUPING_ID(j.shelf, j.kind)", "2 * GROUPING(j.shelf) + GROUPING(j.kind)"),
            ("GROUPING_ID(j.kind, j.shelf, j.id)", "4 * GROUPING(j.kind) + 2 * GROUPING(j.shelf) + GROUPING(j.id)"), ("GROUPING_ID(j.kind, j.shelf, j.kind)", "5 * GROUPING(j.kind) + 2 * GROUPING(j.shelf)"),
        ];
        await All("never", calls.SelectMany(c => OfThree.Select(g => ($"IIF({c.Call} = {c.Bits}, 1, NULL)", g, ""))));
        await All("never", [("j.kind", "CUBE (j.kind, j.shelf)", "HAVING GROUPING_ID(j.kind, j.shelf) = 1"), ("j.shelf", "CUBE (j.kind, j.shelf)", "HAVING GROUPING_ID(j.kind, j.shelf) = 2")]);
        await All("null", [("j.shelf", "CUBE (j.kind, j.shelf)", "HAVING GROUPING_ID(j.kind, j.shelf) = 1"), ("j.kind", "CUBE (j.kind, j.shelf)", "HAVING GROUPING_ID(j.kind, j.shelf) = 2")]);
    }

    [Fact]
    public async Task A_branch_whose_test_was_unknown_reads_a_row_that_totals_over_the_item()
    {
        foreach (var item in new[] { "j.kind", Label })
        {
            await All("null", new[] { $"GROUPING({item}) = 1 AND @u = 1", $"GROUPING({item}) = @u", $"NOT (GROUPING({item}) = @u)", $"GROUPING({item}) = 1 AND MAX(j.size) > 100" }
                .Select(w => ($"CASE WHEN {w} THEN 'q' ELSE {item} END", $"ROLLUP ({item})", "")));
            await All("never", [($"CASE WHEN GROUPING({item}) = 1 OR @u = 1 THEN 'q' ELSE {item} END", $"ROLLUP ({item})", "")]);
        }
    }

    [Fact]
    public async Task A_branch_says_nothing_of_the_other_rows_a_window_reads_and_having_does()
    {
        foreach (var (item, other) in new[] { ("j.shelf", "9"), (Label, "'q'") })
        {
            string[] windows =
            [
                $"FIRST_VALUE({item}) OVER (ORDER BY GROUPING({item}) DESC)", $"LAST_VALUE({item}) OVER (ORDER BY GROUPING({item}) ROWS BETWEEN CURRENT ROW AND UNBOUNDED FOLLOWING)", $"LAG({item}, 1, {other}) OVER (ORDER BY GROUPING({item}) DESC)",
                $"LEAD({item}, 1, {other}) OVER (ORDER BY GROUPING({item}))",
            ];
            await All("null", windows.Select(w => ($"CASE WHEN GROUPING({item}) = 0 THEN {w} ELSE {other} END", $"ROLLUP ({item})", "")));
            await All("never", windows.Select(w => (w, $"ROLLUP ({item})", $"HAVING GROUPING({item}) = 0")));
        }
    }

    [Fact]
    public async Task A_query_inside_reads_the_same_value()
    {
        foreach (var item in new[] { "j.kind", Label })
            await All("never", [($"CASE WHEN GROUPING({item}) = 0 THEN (SELECT {item}) ELSE 'q' END", $"ROLLUP ({item})", ""), ($"(SELECT {item})", $"ROLLUP ({item})", $"HAVING GROUPING({item}) = 0")]);
    }
}
