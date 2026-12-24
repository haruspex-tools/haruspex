using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// <c>PIVOT</c> and <c>UNPIVOT</c> as table sources. The engine rules each test leans on are observed in the differential tests'
/// <c>PivotObservationTests</c>, named where they matter.
/// </summary>
public class PivotTests
{
    private const string Tables = """
        CREATE TABLE shop.orders (
            order_id int NOT NULL PRIMARY KEY, region varchar(10) NULL, yr int NULL, total decimal(9,2) NOT NULL, qty int NOT NULL,
            price money NOT NULL, ratio float NOT NULL, label varchar(20) NOT NULL, placed date NOT NULL);
        GO
        CREATE TABLE shop.order_parts (
            order_id int NOT NULL PRIMARY KEY, wheels int NULL, frames int NOT NULL, saddles int NULL, wide bigint NULL,
            v10 varchar(10) NULL, v20 varchar(20) NULL, c10 varchar(10) COLLATE Latin1_General_BIN NULL,
            k10 varchar(10) COLLATE Latin1_General_CS_AS NULL,
            d1 decimal(9,2) NULL, n1 numeric(9,2) NULL, [Odd Name] int NULL,
            CONSTRAINT ck_frames CHECK (frames BETWEEN 1 AND 9));
        GO
        CREATE VIEW shop.v_parts AS SELECT order_id, WHEELS, frames AS Fr FROM shop.order_parts;
        GO
        """;

    private static IrDocument Procedure(string body) =>
        InferProcedure.Infer("shop.p", ("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE shop.p AS\n{body}"));

    private static IrScalar Scalar(IrDocument doc, string name) => Assert.IsType<IrScalar>(Field(doc, name).Type);

    private static IrCardinality Rows(IrDocument doc) => Assert.Single(Results(doc)).Cardinality;

    private const string Pivoted = "FROM (SELECT o.region, o.yr, o.total, o.qty FROM shop.orders AS o) AS s";

    // ---- PIVOT -----------------------------------------------------------------------------------------------------

    [Fact]
    public void A_pivot_gives_the_columns_it_does_not_name_then_one_for_each_in_name()
    {
        // A_pivot_gives_its_grouping_columns_then_one_for_each_in_name: qty, read by neither the aggregate nor FOR, is grouped by.
        var doc = Procedure($"SELECT * {Pivoted} PIVOT (SUM(s.total) FOR s.yr IN ([2025], [2026])) AS p;");

        AllTyped(doc);
        Assert.Equal(["region", "qty", "2025", "2026"], Names(doc, Assert.Single(Results(doc)).Type));
    }

    [Fact]
    public void A_grouping_column_keeps_its_type_and_its_null_group()
    {
        // A_pivot_groups_by_every_column_it_does_not_name_and_returns_no_row_over_no_rows: a NULL region is a group of its own.
        var doc = Procedure($"SELECT p.region, p.qty {Pivoted} PIVOT (SUM(total) FOR yr IN ([2025])) AS p;");

        Assert.Equal("varchar(10)", Scalar(doc, "region").Sql);
        Assert.Equal([IrNullRule.NullableColumn], Rules(doc, "region"));
        Assert.Equal("int", Scalar(doc, "qty").Sql);
        Assert.Empty(Rules(doc, "qty"));
    }

    [Theory]
    [InlineData("SUM(total)", "decimal(38,2)")]
    [InlineData("SUM(qty)", "int")]
    [InlineData("AVG(qty)", "int")]
    [InlineData("AVG(total)", "decimal(38,6)")]
    [InlineData("MIN(total)", "decimal(9,2)")]
    [InlineData("MAX(total)", "decimal(9,2)")]
    public void A_pivot_column_has_its_aggregates_type_and_is_null_where_no_row_matches(string aggregate, string sql)
    {
        // A_pivot_column_with_no_matching_row_is_null_but_a_count_is_zero, typed as the aggregate is in a grouped query.
        var doc = Procedure($"SELECT p.[2025] {Pivoted} PIVOT ({aggregate} FOR yr IN ([2025])) AS p;");

        Assert.Equal(sql, Scalar(doc, "2025").Sql);
        Assert.Contains(IrNullRule.EmptyAggregate, Rules(doc, "2025"));
    }

    [Fact]
    public void A_pivoted_statistic_is_float_and_its_sample_forms_null_over_one_value()
    {
        var doc = Procedure("SELECT p.[2025] FROM (SELECT region, yr, ratio FROM shop.orders) AS s PIVOT (STDEV(ratio) FOR yr IN ([2025])) AS p;");

        Assert.Equal("float", Scalar(doc, "2025").Sql);
        Assert.Contains(IrNullRule.EmptyAggregate, Rules(doc, "2025"));
        Assert.Contains(IrNullRule.TooFewValues, Rules(doc, "2025"));
    }

    [Theory]
    [InlineData("COUNT(qty)", "int")]
    [InlineData("COUNT_BIG(qty)", "bigint")]
    public void A_pivoted_count_is_zero_where_no_row_matches_not_null(string aggregate, string sql)
    {
        // A_pivot_column_with_no_matching_row_is_null_but_a_count_is_zero. COUNT keeps only its overflow.
        var doc = Procedure($"SELECT p.[2025] {Pivoted} PIVOT ({aggregate} FOR yr IN ([2025])) AS p;");

        Assert.Equal(sql, Scalar(doc, "2025").Sql);
        Assert.DoesNotContain(IrNullRule.EmptyAggregate, Rules(doc, "2025"));
        Assert.Equal(sql == "int" ? [IrNullRule.CountOverflow] : [], Rules(doc, "2025"));
    }

    [Fact]
    public void An_enclosing_query_s_grouping_does_not_reach_a_pivot_s_aggregate()
    {
        // The enclosing query's GROUP BY and HAVING are its own: the pivot's SUM is still null where its group has no match.
        var doc = Procedure($"SELECT p.region, MAX(p.[2025]) AS m {Pivoted} PIVOT (SUM(total) FOR yr IN ([2025])) AS p GROUP BY p.region HAVING SUM(total) > 0;");

        Assert.Contains(IrNullRule.EmptyAggregate, Rules(doc, "m"));
    }

    [Theory]
    [InlineData("[02025]", "02025")]
    [InlineData("[ 2025]", " 2025")]
    [InlineData("[+2025]", "+2025")]
    public void A_pivot_column_is_named_as_its_in_item_is_written(string item, string name)
    {
        var doc = Procedure($"SELECT * {Pivoted} PIVOT (SUM(total) FOR yr IN ({item})) AS p;");

        Assert.Contains(name, Names(doc, Assert.Single(Results(doc)).Type));
    }

    [Fact]
    public void A_pivot_with_columns_to_group_by_returns_many_rows_and_keeps_no_key()
    {
        // The table's key is a grouping column here, but the pivot's result keeps no key, so a filter on it bounds nothing.
        var doc = Procedure("SELECT p.order_id FROM shop.orders PIVOT (SUM(total) FOR yr IN ([2025])) AS p WHERE p.order_id = 1;");

        Assert.Equal(IrCardinality.Many, Rows(doc));
    }

    [Fact]
    public void A_pivot_without_columns_to_group_by_returns_at_most_one_row()
    {
        // A_pivot_groups_by_every_column_it_does_not_name_and_returns_no_row_over_no_rows: none over no rows, not one.
        var doc = Procedure("SELECT p.[2025] FROM (SELECT yr, total FROM shop.orders) AS s PIVOT (SUM(total) FOR yr IN ([2025])) AS p;");

        Assert.Equal(IrCardinality.AtMostOne, Rows(doc));
    }

    [Fact]
    public void A_filter_on_a_pivot_column_proves_it_non_null()
    {
        var doc = Procedure($"SELECT p.[2025] {Pivoted} PIVOT (SUM(total) FOR yr IN ([2025])) AS p WHERE p.[2025] > 0;");

        Assert.Empty(Rules(doc, "2025"));
    }

    [Theory]
    [InlineData("SELECT * FROM shop.orders AS o JOIN shop.order_parts AS op ON op.order_id = o.order_id PIVOT (SUM(total) FOR yr IN ([2025])) AS p;", "two columns named order_id (8156)")]
    [InlineData($"SELECT * {Pivoted} PIVOT (SUM(total) FOR yr IN ([2025], [2025])) AS p;", "names 2025 twice (8156)")]
    [InlineData("SELECT * FROM (SELECT region, label, qty FROM shop.orders) AS s PIVOT (SUM(qty) FOR label IN ([a], [A])) AS p;", "two names of its IN list the names a and A, which SQL Server refuses if it takes them for one")]
    [InlineData("SELECT * FROM (SELECT region, label, qty FROM shop.orders) AS s PIVOT (SUM(qty) FOR label IN ([a], [a ])) AS p;", "twice (8156)")]
    [InlineData($"SELECT * {Pivoted} PIVOT (SUM(total) FOR yr IN ([REGION])) AS p;", "a column of its input and a name of its IN list the names region and REGION")]
    [InlineData("SELECT * FROM (SELECT region, label, qty FROM shop.orders) AS s PIVOT (SUM(qty) FOR label IN ([label])) AS p;", "a column of its input (265)")]
    [InlineData("SELECT * FROM (SELECT region, label, qty FROM shop.orders) AS s PIVOT (SUM(qty) FOR label IN ([QTY])) AS p;", "the names qty and QTY")]
    [InlineData($"SELECT * {Pivoted} PIVOT (SUM(total) FOR yr IN ([yr])) AS p;", "a column of its input (265)")]
    [InlineData($"SELECT * {Pivoted} PIVOT (CHECKSUM_AGG(qty) FOR yr IN ([2025])) AS p;", "not invariant to NULLs (406)")]
    [InlineData($"SELECT * {Pivoted} PIVOT (SUM(missing) FOR yr IN ([2025])) AS p;", "not a column of its input")]
    [InlineData($"SELECT * {Pivoted} PIVOT (SUM(total) FOR yr IN ([2025], [x])) AS p;", "x is not a value of its FOR column's type (8114, 473)")]
    [InlineData($"SELECT * {Pivoted} PIVOT (SUM(total) FOR yr IN ([2025.0])) AS p;", "473)")]
    public void A_pivot_sql_server_refuses_is_unknown_with_its_reason(string query, string why) =>
        // Pivot_refuses_a_name_given_twice, Pivot_refuses_an_aggregate_that_is_not_invariant_to_nulls,
        // Pivot_refuses_an_in_name_that_does_not_convert_to_the_for_columns_type. Every column a star reads is unknown so.
        Refused(Procedure(query), why);

    private static void Refused(IrDocument doc, string why)
    {
        Assert.NotEmpty(doc.Unknowns);
        Assert.All(doc.Unknowns, u => Assert.Equal(IrUnknownReason.UnsupportedSource, u.Reason));
        Assert.All(doc.Unknowns, u => Assert.Contains(why, u.Detail, StringComparison.Ordinal));
    }

    [Fact]
    public void A_pivot_aggregate_not_observed_leaves_its_columns_unknown()
    {
        var doc = Procedure($"SELECT p.region, p.[2025] {Pivoted} PIVOT (APPROX_COUNT_DISTINCT(qty) FOR yr IN ([2025])) AS p;");

        Assert.Equal("varchar(10)", Scalar(doc, "region").Sql);
        AssertUnknown(doc, "results[0][][\"2025\"]", IrUnknownReason.UnsupportedExpression);
    }

    [Fact]
    public void A_pivots_input_is_seen_by_the_pivot_alone()
    {
        // The_input_of_pivot_and_unpivot_is_seen_by_the_operator_alone: s.region after the PIVOT is 4104.
        var doc = Procedure($"SELECT s.region {Pivoted} PIVOT (SUM(total) FOR yr IN ([2025])) AS p;");

        Assert.Single(doc.Unknowns);
    }

    [Theory]
    [InlineData("WITH c AS (SELECT region, yr, total FROM shop.orders) SELECT p.region, p.[2025] FROM c PIVOT (SUM(total) FOR yr IN ([2025])) AS p;")]
    [InlineData("SELECT p.region, p.[2025] FROM (SELECT o.region, o.yr, o.total FROM shop.orders AS o JOIN shop.order_parts AS op ON op.order_id = o.order_id) AS s PIVOT (SUM(total) FOR yr IN ([2025])) AS p;")]
    [InlineData("SELECT x.region, x.[2025] FROM shop.order_parts AS op CROSS APPLY (SELECT p.region, p.[2025] FROM (SELECT region, yr, total FROM shop.orders) AS s PIVOT (SUM(total) FOR yr IN ([2025])) AS p) AS x;")]
    public void A_pivot_reads_a_cte_a_join_in_a_derived_table_and_sits_under_apply(string query)
    {
        var doc = Procedure(query);

        AllTyped(doc);
        Assert.Equal("decimal(38,2)", Scalar(doc, "2025").Sql);
        Assert.Contains(IrNullRule.EmptyAggregate, Rules(doc, "2025"));
    }

    [Fact]
    public void A_pivot_for_json_path_leaves_out_an_empty_cell()
    {
        var doc = Procedure($"SELECT p.region, p.[2025] {Pivoted} PIVOT (SUM(total) FOR yr IN ([2025])) AS p FOR JSON PATH;");

        AllTyped(doc);
    }

    // ---- UNPIVOT ---------------------------------------------------------------------------------------------------

    [Fact]
    public void An_unpivot_gives_the_other_columns_then_the_value_then_the_name()
    {
        // Unpivot_gives_the_other_columns_then_the_value_then_the_name.
        var doc = Procedure("SELECT * FROM (SELECT order_id, wheels, frames, saddles FROM shop.order_parts) AS s UNPIVOT (qty FOR part IN (wheels, frames, saddles)) AS u;");

        AllTyped(doc);
        Assert.Equal(["order_id", "qty", "part"], Names(doc, Assert.Single(Results(doc)).Type));
    }

    [Theory]
    [InlineData("wheels, frames")]
    [InlineData("frames, wheels")]
    public void An_unpivot_s_value_is_never_null_and_holds_only_what_every_column_holds(string columns)
    {
        // Unpivot_drops_a_null_and_gives_a_row_for_each_other_value: wheels is nullable, frames is not; a NULL makes no row.
        // frames's check bounds it from 1, but wheels has only int's bound, so the value has only that, in either order.
        var doc = Procedure($"SELECT u.qty FROM shop.order_parts UNPIVOT (qty FOR part IN ({columns})) AS u;");

        Assert.Equal("int", Scalar(doc, "qty").Sql);
        Assert.Empty(Rules(doc, "qty"));
        Assert.Equal(IrFactSourceKind.Type, Scalar(doc, "qty").Facets?.Min?.From.Kind);
    }

    [Fact]
    public void An_unpivot_s_value_keeps_a_fact_its_only_column_has()
    {
        var doc = Procedure("SELECT u.qty FROM shop.order_parts UNPIVOT (qty FOR part IN (frames)) AS u;");

        Assert.Equal(IrFactSourceKind.Check, Scalar(doc, "qty").Facets?.Min?.From.Kind);
    }

    [Theory]
    [InlineData("SELECT u.part FROM shop.order_parts UNPIVOT (qty FOR part IN (WHEELS, [Frames], saddles)) AS u;", new[] { "wheels", "frames", "saddles" })]
    [InlineData("SELECT u.part FROM (SELECT order_id, WHEELS, Frames FROM shop.order_parts) AS s UNPIVOT (qty FOR part IN (wheels, frames)) AS u;", new[] { "WHEELS", "Frames" })]
    [InlineData("SELECT u.part FROM shop.v_parts UNPIVOT (qty FOR part IN (wheels, fr)) AS u;", new[] { "WHEELS", "Fr" })]
    [InlineData("SELECT u.part FROM shop.order_parts UNPIVOT (qty FOR part IN (wheels, [Odd Name])) AS u;", new[] { "wheels", "Odd Name" })]
    public void An_unpivot_s_name_is_one_of_its_columns_names_as_the_input_declares_them(string query, string[] names)
    {
        // Unpivot_names_each_value_by_its_column_as_the_input_declares_it.
        var doc = Procedure(query);

        var part = Scalar(doc, "part");
        Assert.Equal("nvarchar(128)", part.Sql);
        Assert.Empty(Rules(doc, "part"));
        Assert.Equal(names, part.Facets?.Values?.Items.Select(v => v.Text));
    }

    [Theory]
    [InlineData("wheels, wide", "wide")]
    [InlineData("v10, v20", "v20")]
    [InlineData("d1, n1", "n1")]
    [InlineData("c10, k10", "collations")]
    public void An_unpivot_of_columns_of_different_types_is_unknown(string columns, string why)
    {
        // Unpivot_refuses_columns_of_different_types_even_of_one_family (8167).
        var doc = Procedure($"SELECT u.v FROM shop.order_parts UNPIVOT (v FOR c IN ({columns})) AS u;");

        Refused(doc, "(8167)");
        Refused(doc, why);
    }

    [Theory]
    [InlineData("SELECT * FROM shop.order_parts UNPIVOT (v FOR c IN (wheels, wheels)) AS u;", "(277)")]
    [InlineData("SELECT * FROM shop.order_parts UNPIVOT (order_id FOR c IN (wheels, saddles)) AS u;", "(265)")]
    [InlineData("SELECT * FROM shop.order_parts UNPIVOT (v FOR v IN (wheels, saddles)) AS u;", "(8156)")]
    [InlineData("SELECT * FROM shop.order_parts UNPIVOT (v FOR c IN (absent)) AS u;", "(207")]
    [InlineData("SELECT * FROM shop.order_parts AS o JOIN shop.orders AS r ON r.order_id = o.order_id UNPIVOT (n FOR c IN (wheels, saddles)) AS u;", "(8156)")]
    public void An_unpivot_sql_server_refuses_is_unknown_with_its_reason(string query, string why) =>
        // Unpivot_refuses_a_column_it_cannot_find_or_a_name_given_twice.
        Refused(Procedure(query), why);

    [Fact]
    public void An_unpivot_after_an_unpivot_and_a_pivot_after_an_unpivot_are_typed()
    {
        var twice = Procedure("SELECT * FROM (SELECT order_id, wheels, frames, saddles FROM shop.order_parts) AS s UNPIVOT (n FOR part IN (wheels, frames)) AS u UNPIVOT (m FOR part2 IN (saddles, n)) AS v;");
        AllTyped(twice);
        Assert.Equal(["saddles", "n"], Scalar(twice, "part2").Facets?.Values?.Items.Select(v => v.Text));

        var back = Procedure("SELECT * FROM (SELECT order_id, wheels, frames FROM shop.order_parts) AS s UNPIVOT (n FOR part IN (wheels, frames)) AS u PIVOT (MAX(n) FOR part IN ([wheels], [frames])) AS p;");
        AllTyped(back);
        Assert.Contains(IrNullRule.EmptyAggregate, Rules(back, "wheels"));
    }

    [Fact]
    public void An_unpivot_keeps_no_key_of_its_input()
    {
        var doc = Procedure("SELECT u.order_id FROM shop.order_parts UNPIVOT (v FOR c IN (wheels, saddles)) AS u WHERE u.order_id = 1;");

        Assert.Equal(IrCardinality.Many, Rows(doc));
    }

    [Fact]
    public void An_unpivot_for_json_path_is_typed()
    {
        var doc = Procedure("SELECT u.order_id, u.v, u.c FROM shop.order_parts UNPIVOT (v FOR c IN (wheels, frames)) AS u FOR JSON PATH;");

        AllTyped(doc);
    }
    [Theory]
    [InlineData("SELECT p.[2025] FROM (SELECT region, yr, qty FROM shop.orders) AS s PIVOT (SUM(qty) FOR yr IN ([2025])) AS p WHERE p.[2025] IN (1, 2);", "2025")]
    [InlineData("SELECT u.qty FROM shop.order_parts UNPIVOT (qty FOR part IN (wheels, frames)) AS u WHERE u.qty IN (1, 2);", "qty")]
    public void A_filter_over_a_pivot_or_unpivot_proves_the_values_it_compares_a_column_with(string query, string name)
    {
        // Decision 0153, over these relations as over any: the filter's set, and the column non-null.
        var doc = Procedure(query);

        var values = Scalar(doc, name).Facets?.Values;
        Assert.Equal(IrValueMatch.Exact, values?.Match);
        Assert.Equal(["1", "2"], values?.Items.Select(v => v.Text));
        Assert.Equal([IrFactSourceKind.Filter], values?.From.Select(f => f.Kind));
        Assert.Empty(Rules(doc, name));
    }

    [Theory]
    [InlineData("'wheels'")]
    [InlineData("'WHEELS'")]
    public void A_string_filter_on_an_unpivot_s_name_keeps_the_names_the_engine_gives(string literal)
    {
        // The name is compared under the column's collation, which the project doesn't give here, so the filter proves no set
        // of its own ('WHEELS' keeps the row named wheels under a case-insensitive one), as over a derived table's column.
        var doc = Procedure($"SELECT u.part FROM shop.order_parts UNPIVOT (qty FOR part IN (wheels, frames)) AS u WHERE u.part = {literal};");

        var values = Scalar(doc, "part").Facets?.Values;
        Assert.Equal(["wheels", "frames"], values?.Items.Select(v => v.Text));
        Assert.Equal([IrFactSourceKind.Engine], values?.From.Select(f => f.Kind));
    }
}
