using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

// PRODUCT, APPROX_PERCENTILE_CONT and APPROX_PERCENTILE_DISC, observed in the differential tests'
// FunctionObservationTests.ProductAndPercentiles.cs.
public partial class FunctionTests
{
    [Theory]
    // Product_is_typed_by_its_argument_and_a_decimal_with_places_has_6; every type may overflow, and a decimal with places rounds.
    [InlineData("PRODUCT(ti)", "int empty-aggregate arithmetic-overflow")]
    [InlineData("PRODUCT(v)", "int nullable-column empty-aggregate arithmetic-overflow")]
    [InlineData("PRODUCT(bi)", "bigint nullable-column empty-aggregate arithmetic-overflow")]
    [InlineData("PRODUCT(d)", "decimal(38,6) empty-aggregate arithmetic-overflow precision-loss")]
    [InlineData("PRODUCT(nd)", "numeric(38,6) nullable-column empty-aggregate arithmetic-overflow precision-loss")]
    [InlineData("PRODUCT(CAST(n AS decimal(10,0)))", "decimal(38,0) empty-aggregate arithmetic-overflow")]
    [InlineData("PRODUCT(sm)", "money nullable-column empty-aggregate arithmetic-overflow")]
    [InlineData("PRODUCT(r)", "float nullable-column empty-aggregate arithmetic-overflow")]
    [InlineData("PRODUCT(DISTINCT n)", "int empty-aggregate arithmetic-overflow")]
    [InlineData("PRODUCT(n) OVER (ORDER BY id)", "int arithmetic-overflow")]
    [InlineData("PRODUCT(d) OVER (ORDER BY id ROWS BETWEEN 2 PRECEDING AND 1 PRECEDING)", "decimal(38,6) arithmetic-overflow precision-loss empty-frame")]
    [InlineData("COALESCE(PRODUCT(d), 1)", "decimal(38,6)")]
    // The_approximate_percentiles_are_float_or_their_argument_and_null_over_no_values.
    [InlineData("APPROX_PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY d)", "float empty-aggregate")]
    [InlineData("APPROX_PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY v DESC)", "float nullable-column empty-aggregate")]
    [InlineData("APPROX_PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY sm)", "smallmoney nullable-column empty-aggregate")]
    [InlineData("APPROX_PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY ti)", "tinyint empty-aggregate")]
    public void A_product_or_an_approximate_percentile_is_typed_by_its_argument(string call, string expected) =>
        Assert.Equal(expected, Typed(Procedure($"SELECT {call} AS a FROM dbo.t;"), "a"));

    [Fact]
    public void A_product_s_overflow_says_null_or_a_wrong_value_whatever_the_order_of_the_rows()
    {
        // Product_past_its_type_is_null_or_a_wrong_value_by_the_order_of_its_rows.
        var field = Field(Procedure("SELECT PRODUCT(n) AS a FROM dbo.t GROUP BY g;"), "a");
        var overflow = Assert.Single(field.NullableBecause);
        Assert.Equal(IrNullRule.ArithmeticOverflow, overflow.Rule);
        Assert.Equal("the product may pass its type's range on the way, which leaves NULL or a wrong value", overflow.Detail);
    }

    [Fact]
    public void A_product_claims_no_range_of_its_arguments_and_a_discrete_percentile_claims_its_own()
    {
        // A CHECK holds each value to 1 to 5, but a product of them passes int, and then may be any value
        // (Product_past_its_type_is_null_or_a_wrong_value_by_the_order_of_its_rows). APPROX_PERCENTILE_DISC gives one of them
        // (Approx_percentile_disc_gives_a_value_of_its_input), and APPROX_PERCENTILE_CONT a value between.
        const string Rated = "CREATE TABLE dbo.rated (id int NOT NULL PRIMARY KEY, stars int NOT NULL CHECK (stars BETWEEN 1 AND 5), part decimal(5,2) NOT NULL CHECK (part >= 0));";
        var doc = InferProcedure.Infer("dbo.p", ("tables.sql", Rated), ("p.sql", """
            CREATE PROCEDURE dbo.p AS
            SELECT PRODUCT(stars) AS p, PRODUCT(part) AS q, APPROX_PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY stars) AS d,
                   APPROX_PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY stars) AS c, MAX(stars) AS m, MAX(PRODUCT(stars)) OVER () AS w FROM dbo.rated;
            """));
        static string? Facets(IrField field) => Assert.IsType<IrScalar>(field.Type).Facets?.ToString();
        var plain = InferProcedure.Infer("dbo.p", ("tables.sql", Rated), ("p.sql", "CREATE PROCEDURE dbo.p AS SELECT PRODUCT(id) AS p, PRODUCT(CAST(id AS decimal(5,2))) AS q, APPROX_PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY id) AS c FROM dbo.rated;"));
        Assert.Equal(Facets(Field(plain, "p")), Facets(Field(doc, "p")));
        Assert.Equal(Facets(Field(plain, "q")), Facets(Field(doc, "q")));
        Assert.Equal(Facets(Field(plain, "c")), Facets(Field(doc, "c")));
        Assert.Equal(Facets(Field(doc, "m")), Facets(Field(doc, "d")));
        Assert.NotEqual(Facets(Field(doc, "p")), Facets(Field(doc, "d")));
    }

    /// <summary>The values a field is one of, in order: <c>2,3</c>; empty where it claims no set.</summary>
    private static string Closed(IrDocument doc, string name) =>
        string.Join(",", (Assert.IsType<IrScalar>(Field(doc, name).Type).Facets?.Values?.Items ?? []).Select(v => v.Text).Order(StringComparer.Ordinal));

    [Theory]
    // Of a = 3 alone, MIN is 3 whatever the grouping, and so is a percentile of a plain group.
    [InlineData("a", "HAVING a = 3", "3", "3")]
    [InlineData("a", "HAVING a IS NOT NULL", "2,3", "2,3")]
    // An_approximate_percentile_of_a_rollup_cube_or_grouping_set_may_be_another_groups_value: of any of the three, and either form
    // of it, only what holds of every row read, the CHECK and WHERE, holds of the percentile.
    [InlineData("ROLLUP(a)", "HAVING a = 3", "3", "2,3")]
    [InlineData("CUBE(a)", "HAVING a = 3", "3", "2,3")]
    [InlineData("GROUPING SETS ((a), ())", "HAVING a = 3", "3", "2,3")]
    [InlineData("a WITH ROLLUP", "HAVING a = 3", "3", "2,3")]
    [InlineData("a WITH CUBE", "HAVING a = 3", "3", "2,3")]
    public void Having_bounds_an_approximate_percentile_of_a_plain_group_and_not_of_a_grouping_set(string grouping, string having, string least, string percentile)
    {
        const string Sized = "CREATE TABLE dbo.sized (id int NOT NULL PRIMARY KEY, a int NOT NULL CHECK (a IN (2, 3)));";
        string Values(string call, string where = "") =>
            Closed(InferProcedure.Infer("dbo.p", ("tables.sql", Sized), ("p.sql", $"CREATE PROCEDURE dbo.p AS SELECT {call} AS x FROM dbo.sized {where} GROUP BY {grouping} {having};")), "x");
        const string Percentile = "APPROX_PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY a)";
        Assert.Equal(least, Values("MIN(a)"));
        Assert.Equal(percentile, Values(Percentile));
        Assert.Equal("2", Values(Percentile, "WHERE a = 2"));
    }

    [Theory]
    [InlineData("a", "int")]
    [InlineData("ROLLUP(a)", "int nullable-column")]
    public void A_proof_that_a_key_is_not_null_says_nothing_of_a_grouping_sets_percentile(string grouping, string having)
    {
        // What the group of NULLs gives may be read in another group's percentile (the observation above), and WHERE drops its rows.
        const string Sized = "CREATE TABLE dbo.sized (id int NOT NULL PRIMARY KEY, a int NULL CHECK (a IN (2, 3)));";
        IrDocument Read(string call, string filter, string kept) =>
            InferProcedure.Infer("dbo.p", ("tables.sql", Sized), ("p.sql", $"CREATE PROCEDURE dbo.p AS SELECT {call} AS x FROM dbo.sized {filter} GROUP BY {grouping} {kept};"));
        const string Percentile = "APPROX_PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY a)";
        Assert.Equal(having, Typed(Read(Percentile, "", "HAVING a IS NOT NULL"), "x"));
        Assert.Equal("int", Typed(Read(Percentile, "WHERE a IS NOT NULL", ""), "x"));

        // A branch tests the group it is read in, and no other.
        Assert.Equal("int nullable-column", Typed(Read($"CASE WHEN a IS NOT NULL THEN {Percentile} ELSE 0 END", "", ""), "x"));
    }

    [Fact]
    public void Having_proves_a_product_and_an_approximate_percentile_written_alike()
    {
        // The_approximate_percentiles_differ_between_computations_and_a_query_computes_each_once: one computation of one call, so its
        // proof holds, and not that of another percentile or another order.
        var doc = Procedure("""
            SELECT g, PRODUCT(v) AS p, APPROX_PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY v) AS a, APPROX_PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY bi) AS b
            FROM dbo.t GROUP BY g HAVING PRODUCT(v) IS NOT NULL AND APPROX_PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY v) > 0;
            """);
        Assert.Equal("int", Typed(doc, "p"));
        Assert.Equal("float", Typed(doc, "a"));
        Assert.Equal("float nullable-column", Typed(doc, "b"));

        // A subquery is computed again where COALESCE reads it again, and an overflow may leave NULL then and not before.
        doc = Procedure("SELECT COALESCE((SELECT PRODUCT(n) FROM dbo.t), 1) AS c;");
        Assert.Equal("int read-twice", Typed(doc, "c"));
    }

    [Fact]
    public void A_query_of_a_product_or_an_approximate_percentile_alone_is_one_row()
    {
        // So a subquery of it is never without a row (empty-subquery), where one with GROUP BY may be.
        foreach (var call in new[] { "PRODUCT(v)", "APPROX_PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY v)", "APPROX_PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY v)" })
        {
            var doc = Procedure($"SELECT (SELECT {call} FROM dbo.t) AS a, (SELECT TOP (1) {call} FROM dbo.t GROUP BY g) AS b;");
            Assert.DoesNotContain("empty-subquery", Typed(doc, "a"), StringComparison.Ordinal);
            Assert.Contains("empty-subquery", Typed(doc, "b"), StringComparison.Ordinal);
        }
    }

    [Theory]
    // Product_and_the_approximate_percentiles_refuse_what_they_cannot_read.
    [InlineData("PRODUCT(s)", "varchar(10)", 8117)]
    [InlineData("PRODUCT(CAST(n AS bit))", "bit", 8117)]
    [InlineData("PRODUCT(da) OVER ()", "date", 8117)]
    public void A_procedure_with_a_product_of_what_is_no_number_is_not_typed(string call, string given, int error) => Refused(call, given, error);

    [Theory]
    // Product_and_the_approximate_percentiles_refuse_what_they_cannot_read.
    [InlineData("APPROX_PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY s)")]
    [InlineData("APPROX_PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY d)")]
    [InlineData("APPROX_PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY da)")]
    [InlineData("APPROX_PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY 1)")]
    [InlineData("APPROX_PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY n, id)")]
    public void An_approximate_percentile_sql_server_refuses_is_unknown_and_says_so(string call)
    {
        var doc = Procedure($"SELECT {call} AS a FROM dbo.t;");
        Unknown(doc, "a");
        Assert.Contains("SQL Server refuses", Assert.Single(doc.Unknowns).Detail, StringComparison.Ordinal);
    }
}
