using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>What <c>GROUPING</c> and <c>GROUPING_ID</c> prove in a query with subtotal rows (observed: <c>GroupingProofObservationTests</c>; docs/decisions/0283).</summary>
public class GroupingProofTests
{
    private const string Jar = "CREATE TABLE dbo.jar (id int NOT NULL PRIMARY KEY, label varchar(5) NULL, size int NULL, shelf int NOT NULL, kind varchar(5) NOT NULL, sort AS ISNULL(label, 'none'), same AS (kind));";
    private const string Label = "ISNULL(j.label, 'none')";
    private const string Kind = "j.kind";

    private static Nulls Read(string expression, string grouping, string more = "", string from = "")
    {
        var doc = InferProcedure.Infer("dbo.p", ("t.sql", Jar), ("p.sql", $"CREATE PROCEDURE dbo.p AS\nDECLARE @u int = NULL;\nSELECT {expression} AS v FROM dbo.jar AS j {from} GROUP BY {grouping} {more};"));
        AllTyped(doc);
        return new Nulls([.. Field(doc, "v").NullableBecause.Select(r => r.Rule)]);
    }

    private sealed record Nulls(IReadOnlyList<IrNullRule> Rules)
    {
        public void Never() => Assert.Empty(Rules);

        public void Totalled() => Assert.Contains(IrNullRule.SubtotalRow, Rules);

        public void Only(params IrNullRule[] rules) => Assert.Equal(rules, Rules);
    }

    public static TheoryData<string> Items { get; } = new(Label, Kind, "LEN(j.kind)", "j.sort", "j.shelf");

    [Theory]
    [MemberData(nameof(Items))]
    public void A_test_that_the_row_does_not_total_over_an_item_takes_the_subtotal_away(string item)
    {
        foreach (var kept in new[]
        {
            $"GROUPING({item}) = 0", $"0 = GROUPING({item})", $"GROUPING({item}) <> 1", $"NOT (GROUPING({item}) = 1)", $"GROUPING({item}) IN (0)", $"GROUPING({item}) NOT IN (1, 2)", $"(GROUPING(({item})) = 0) AND COUNT(*) > 1",
            $"GROUPING_ID({item}) = 0", $"GROUPING({item}) = 0 OR (GROUPING_ID({item}) = 0 AND COUNT(*) > 1)",
        })
        {
            Read(item, $"ROLLUP ({item}, j.id)", $"HAVING {kept}").Never();
            Read($"CASE WHEN {kept} THEN {item} ELSE {item} END", $"ROLLUP ({item}, j.id)").Totalled();
            Read($"IIF({kept}, CAST({item} AS varchar(20)), 'all')", $"CUBE ({item}, j.id)").Never();
        }

        Read($"CASE WHEN GROUPING({item}) = 1 THEN 'all' ELSE CAST({item} AS varchar(20)) END", $"ROLLUP ({item})").Never();
        Read($"CASE GROUPING({item}) WHEN 1 THEN 'all' ELSE CAST({item} AS varchar(20)) END", $"ROLLUP ({item})").Never();
        Read($"CASE GROUPING({item}) WHEN 0 THEN CAST({item} AS varchar(20)) ELSE 'all' END", $"GROUPING SETS (({item}), ())").Never();
        Read($"CASE WHEN GROUPING({item}) = 1 THEN 'all' WHEN COUNT(*) > 1 THEN 'many' ELSE CAST({item} AS varchar(20)) END", $"{item}, j.id WITH ROLLUP").Never();
        Read($"CASE WHEN GROUPING({item}) = 1 THEN 'all' WHEN COUNT(*) > 1 THEN CAST({item} AS varchar(20)) ELSE 'one' END", $"{item}, j.id WITH ROLLUP").Never();
    }

    [Theory]
    [MemberData(nameof(Items))]
    public void A_test_that_may_pass_where_the_row_totals_over_it_takes_nothing_away(string item)
    {
        foreach (var kept in new[]
        {
            $"GROUPING({item}) = 1", $"GROUPING({item}) IN (0, 1)", $"GROUPING({item}) = 0 OR COUNT(*) > 1", $"GROUPING({item}) = @u", $"GROUPING({item}) <= 0", $"GROUPING({item}) BETWEEN 0 AND 0", $"GROUPING(j.id) = 0",
            $"GROUPING({item}) = '0'", $"GROUPING({item}) + 0 = 0", "COUNT(*) > 1", $"GROUPING({item}) IS NOT NULL", $"GROUPING_ID({item}, j.id) = 2",
        })
        {
            Read(item, $"ROLLUP ({item}, j.id)", $"HAVING {kept}").Totalled();
        }
    }

    [Theory]
    [InlineData("GROUPING(j.kind) = 1 AND COUNT(*) > 1")]
    [InlineData("GROUPING(j.kind) = 1 AND @u = 1")]
    [InlineData("GROUPING(j.kind) = @u")]
    [InlineData("NOT (GROUPING(j.kind) = @u)")]
    [InlineData("j.kind = 'q'")]
    [InlineData("GROUPING(j.kind) = 1 AND j.kind = 'q'")]
    public void A_branch_that_failed_may_have_been_unknown(string failed) => Read($"CASE WHEN {failed} THEN 'q' ELSE j.kind END", "ROLLUP (j.kind)").Totalled();

    [Fact]
    public void An_unknown_beside_it_does_not_keep_a_branch_that_must_have_been_true_from_proving() =>
        Read("CASE WHEN GROUPING(j.kind) = 1 OR @u = 1 THEN 'q' ELSE j.kind END", "ROLLUP (j.kind)").Never();

    [Fact]
    public void Only_the_subtotal_goes_and_not_what_makes_the_groups_own_value_null()
    {
        Read("j.label", "ROLLUP (j.label)", "HAVING GROUPING(j.label) = 0").Only(IrNullRule.NullableColumn);
        Read("LEN(j.label)", "ROLLUP (LEN(j.label))", "HAVING GROUPING(LEN(j.label)) = 0").Only(IrNullRule.NullableColumn);
        Read("i.kind", "ROLLUP (i.kind)", "HAVING GROUPING(i.kind) = 0", "LEFT JOIN dbo.jar AS i ON i.id = j.shelf").Only(IrNullRule.UnmatchedRow);
    }

    [Theory]
    [InlineData("GROUPING_ID(j.kind, j.shelf) = 0", true, true)]
    [InlineData("GROUPING_ID(j.kind, j.shelf) = 1", true, false)]
    [InlineData("GROUPING_ID(j.kind, j.shelf) = 2", false, true)]
    [InlineData("GROUPING_ID(j.kind, j.shelf) = 3", false, false)]
    [InlineData("GROUPING_ID(j.kind, j.shelf) IN (0, 1)", true, false)]
    [InlineData("GROUPING_ID(j.kind, j.shelf, j.kind) = 2", true, false)]
    [InlineData("GROUPING_ID(j.kind, j.shelf, j.kind) = 4", true, true)]
    [InlineData("GROUPING_ID(j.kind, j.shelf) <> 3", false, false)]
    [InlineData("GROUPING_ID(j.kind) <> 1", true, false)]
    public void A_number_of_several_says_which_it_does_not_total_over(string kept, bool first, bool second)
    {
        Check("j.kind", first);
        Check("j.shelf", second);

        void Check(string item, bool isProved)
        {
            var read = Read(item, "CUBE (j.kind, j.shelf)", $"HAVING {kept}");
            if (isProved)
                read.Never();
            else
                read.Totalled();
        }
    }

    [Theory]
    [InlineData("LEN(j.kind)", "LEN(j.kind), ROLLUP (j.kind)")]
    [InlineData("LEN(j.kind)", "GROUPING SETS ((LEN(j.kind)), (j.kind), ())")]
    [InlineData("j.shelf + 0", "ROLLUP ((j.shelf + 0, j.id), j.shelf)")]
    [InlineData("LEN(j.sort)", "ROLLUP (LEN(j.sort), ISNULL(j.label, 'none'))")]
    [InlineData("LEN(j.kind)", "ROLLUP (LEN(j.kind), j.same)")]
    public void An_expression_that_shares_a_column_with_another_item_may_be_null_with_that(string item, string grouping)
    {
        Read(item, grouping, $"HAVING GROUPING({item}) = 0").Totalled();
        Read($"CASE WHEN GROUPING({item}) = 1 THEN NULL ELSE {item} END", grouping).Totalled();
    }

    [Fact]
    public void Two_that_share_a_column_are_proved_together()
    {
        Read("LEN(j.kind)", "ROLLUP (LEN(j.kind), j.kind)", "HAVING GROUPING_ID(LEN(j.kind), j.kind) = 0").Never();
        Read("LEN(j.kind)", "ROLLUP (LEN(j.kind), j.kind)", "HAVING GROUPING(LEN(j.kind)) = 0 AND GROUPING(j.kind) = 0").Never();
        Read("LEN(j.kind)", "ROLLUP (LEN(j.kind), j.kind)", "HAVING GROUPING_ID(LEN(j.kind), j.kind) = 1").Totalled();

        // Of three, each of the others must be proved.
        const string Three = "ROLLUP (LEN(j.kind), CONCAT(j.kind, '!'), LEN(j.kind) + 1)";
        Read("LEN(j.kind)", Three, "HAVING GROUPING_ID(LEN(j.kind), CONCAT(j.kind, '!')) = 0").Totalled();
        Read("LEN(j.kind)", Three, "HAVING GROUPING_ID(LEN(j.kind), CONCAT(j.kind, '!'), LEN(j.kind) + 1) = 0").Never();
    }

    [Theory]
    [InlineData("j.kind", "LEN(j.kind)")]
    [InlineData("j.sort", "ISNULL(j.label, 'none')")]
    [InlineData("j.same", "j.kind")]
    public void A_column_is_proved_whatever_else_reads_it(string column, string other)
    {
        Read(column, $"ROLLUP ({column}, {other})", $"HAVING GROUPING({column}) = 0").Never();
        Read(column, $"{column}, ROLLUP ({other})", $"HAVING GROUPING({column}) = 0").Never();
    }

    [Fact]
    public void The_same_item_listed_twice_is_one()
    {
        foreach (var grouping in new[] { $"{Label}, ROLLUP ({Label})", $"ROLLUP ({Label}, {Label})", $"GROUPING SETS (({Label}), ({Label}, j.id), (j.id))" })
            Read(Label, grouping, $"HAVING GROUPING({Label}) = 0").Never();
    }

    [Fact]
    public void One_written_another_way_is_not_known_to_be_it()
    {
        const string Written = "CASE WHEN j.label IS NOT NULL THEN j.label ELSE 'none' END";
        Read(Written, "ROLLUP (COALESCE(j.label, 'none'))", "HAVING GROUPING(COALESCE(j.label, 'none')) = 0").Totalled();
        Read("isnull( J.LABEL, /* why */ 'none')", $"ROLLUP ({Label})", $"HAVING GROUPING({Label}) = 0").Never();
    }

    [Fact]
    public void A_number_it_can_never_be_says_nothing_where_it_is_not()
    {
        Read("CASE WHEN GROUPING(j.kind) = 3 THEN 'q' ELSE j.kind END", "ROLLUP (j.kind)").Totalled();
        Read("CASE WHEN GROUPING_ID(j.kind, j.shelf) = 6 THEN 'q' ELSE j.kind END", "ROLLUP (j.kind, j.shelf)").Totalled();
        Read("j.kind", "ROLLUP (j.kind)", "HAVING GROUPING(j.kind) <> 3").Totalled();
    }

    [Fact]
    public void What_another_call_says_beside_it_can_be_anything()
    {
        Read("j.kind", "ROLLUP (j.shelf, j.kind)", "HAVING GROUPING(j.kind) = 0 OR GROUPING(j.shelf) = 0").Totalled();
        Read("j.kind", "ROLLUP (j.shelf, j.kind)", "HAVING GROUPING(j.kind) = 0 AND GROUPING(j.shelf) = 0").Never();
    }

    [Fact]
    public void A_call_with_an_argument_not_known_to_be_an_item_says_nothing() =>
        Read("j.kind", "ROLLUP (j.kind, COALESCE(j.label, 'none'))", "HAVING GROUPING_ID(j.kind, CASE WHEN j.label IS NOT NULL THEN j.label ELSE 'none' END) = 0").Totalled();

    [Fact]
    public void Of_a_derived_tables_column_it_says_nothing_of_the_column_beside_it()
    {
        const string Derived = "CROSS APPLY (SELECT i.kind AS a, i.kind AS b FROM dbo.jar AS i WHERE i.id = j.id) AS d";
        Read("d.a", "ROLLUP (d.a, d.b)", "HAVING GROUPING(d.a) = 0", Derived).Never();
        Read("d.b", "ROLLUP (d.a, d.b)", "HAVING GROUPING(d.a) = 0", Derived).Totalled();
    }

    [Theory]
    [InlineData("GROUPING(j.kind) = 0")]
    public void Of_a_row_a_cursor_fetches_it_says_nothing(string kept)
    {
        var doc = InferProcedure.Infer("dbo.p", ("t.sql", Jar), ("p.sql", $"""
            CREATE PROCEDURE dbo.p AS
            DECLARE @kind varchar(5) = 'q';
            DECLARE c CURSOR LOCAL FOR SELECT j.kind FROM dbo.jar AS j GROUP BY ROLLUP (j.kind) HAVING {kept};
            OPEN c;
            FETCH NEXT FROM c INTO @kind;
            SELECT @kind AS v;
            """));

        Assert.Contains(Field(doc, "v").NullableBecause, r => r.Rule == IrNullRule.SubtotalRow);
    }

    [Fact]
    public void What_is_built_over_it_and_a_query_inside_read_it_as_proved()
    {
        Read($"CONCAT_WS('-', LEN({Label}), 'x')", $"ROLLUP ({Label})", $"HAVING GROUPING({Label}) = 0").Never();
        Read($"LEN({Label})", $"ROLLUP ({Label})", $"HAVING GROUPING({Label}) = 0").Never();
        Read($"CASE WHEN GROUPING({Kind}) = 0 THEN (SELECT j.kind) ELSE 'q' END", "ROLLUP (j.kind)").Never();
    }

    [Theory]
    [InlineData("FIRST_VALUE({0}) OVER (ORDER BY GROUPING({0}) DESC)")]
    [InlineData("LAST_VALUE({0}) OVER (ORDER BY GROUPING({0}))")]
    [InlineData("LAG({0}, 1, 'q') OVER (ORDER BY GROUPING({0}))")]
    [InlineData("LEAD({0}, 1, 'q') OVER (ORDER BY GROUPING({0}))")]
    public void Of_another_row_a_branch_says_nothing_and_having_does(string window)
    {
        foreach (var item in new[] { Label, Kind })
        {
            var read = window.Replace("{0}", item, StringComparison.Ordinal);
            Read($"CASE WHEN GROUPING({item}) = 0 THEN {read} ELSE 'q' END", $"ROLLUP ({item})").Totalled();
            Read(read, $"ROLLUP ({item})", $"HAVING GROUPING({item}) = 0").Never();
        }
    }

    [Fact]
    public void Shown_by_a_derived_table_it_says_nothing_of_the_column_beside_it()
    {
        var doc = InferProcedure.Infer("dbo.p", ("t.sql", Jar), ("p.sql", "CREATE PROCEDURE dbo.p AS\nSELECT d.v FROM (SELECT GROUPING(j.kind) AS g, j.kind AS v FROM dbo.jar AS j GROUP BY ROLLUP (j.kind)) AS d WHERE d.g = 0;"));

        Assert.Contains(Field(doc, "v").NullableBecause, r => r.Rule == IrNullRule.SubtotalRow);
    }

    [Fact]
    public void Of_a_query_around_it_says_nothing()
    {
        var doc = InferProcedure.Infer("dbo.p", ("t.sql", Jar), ("p.sql", "CREATE PROCEDURE dbo.p AS\nSELECT (SELECT CASE WHEN GROUPING(j.kind) = 0 THEN j.kind ELSE 'q' END) AS v FROM dbo.jar AS j GROUP BY ROLLUP (j.kind);"));

        Assert.Contains(Field(doc, "v").NullableBecause, r => r.Rule == IrNullRule.SubtotalRow);
    }
}
