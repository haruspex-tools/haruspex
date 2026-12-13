using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

public partial class FunctionTests
{
    [Fact]
    public void Min_and_max_of_a_bit_are_unknown_with_or_without_a_window()
    {
        // Observed: Min_and_max_of_a_bit_are_refused_with_or_without_a_window (8117).
        var doc = Procedure("SELECT MIN(CAST(n AS bit)) AS a, MAX(CAST(n AS bit)) OVER () AS b, MAX(CAST(n AS bit)) AS c FROM dbo.t GROUP BY n;");
        Unknown(doc, "a");
        Unknown(doc, "b");
        Unknown(doc, "c");
    }

    [Fact]
    public void Ranking_is_bigint_and_never_null()
    {
        // Ranking_is_never_null_and_percentiles_are_null_only_over_all_null_input.
        var doc = Procedure("SELECT ROW_NUMBER() OVER (ORDER BY id) AS a, RANK() OVER (PARTITION BY g ORDER BY v) AS b, DENSE_RANK() OVER (ORDER BY v) AS c, NTILE(4) OVER (ORDER BY id) AS d FROM dbo.t;");
        Assert.Equal("bigint", Typed(doc, "a"));
        Assert.Equal("bigint", Typed(doc, "b"));
        Assert.Equal("bigint", Typed(doc, "c"));
        Assert.Equal("bigint", Typed(doc, "d"));
    }

    [Fact]
    public void An_aggregate_over_a_window_is_null_as_its_values_are_or_when_its_frame_may_be_empty()
    {
        // A_frame_that_may_leave_out_the_current_row_can_be_empty_and_give_null_over_a_never_null_column.
        var doc = Procedure("""
            SELECT COUNT(*) OVER () AS a, COUNT_BIG(v) OVER (PARTITION BY g) AS b, SUM(n) OVER (PARTITION BY g) AS c, SUM(v) OVER () AS d,
                   SUM(n) OVER (ORDER BY id ROWS BETWEEN 2 PRECEDING AND 1 PRECEDING) AS e, MAX(s) OVER (ORDER BY id) AS f,
                   MIN(n) OVER (ORDER BY id ROWS BETWEEN 1 FOLLOWING AND UNBOUNDED FOLLOWING) AS g2, SUM(d) OVER (ORDER BY id ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW) AS h,
                   COUNT(n) OVER (ORDER BY id ROWS BETWEEN 1 FOLLOWING AND 2 FOLLOWING) AS i, MAX(status) OVER () AS j, SUM(n) OVER (ORDER BY id ROWS 2 PRECEDING) AS k
            FROM dbo.t;
            """);

        // COUNT is an int, which over more than 2,147,483,647 rows would overflow, as for COUNT without a window.
        Assert.Equal("int count-overflow", Typed(doc, "a"));
        Assert.Equal("bigint", Typed(doc, "b"));
        Assert.Equal("int arithmetic-overflow", Typed(doc, "c"));
        Assert.Equal("int nullable-column arithmetic-overflow", Typed(doc, "d"));
        Assert.Equal("int arithmetic-overflow empty-frame", Typed(doc, "e"));
        Assert.Equal("varchar(10)", Typed(doc, "f"));
        Assert.Equal("int empty-frame", Typed(doc, "g2"));
        Assert.Equal("decimal(38,2)", Typed(doc, "h"));
        Assert.Equal("int count-overflow", Typed(doc, "i"));
        Assert.Equal("int arithmetic-overflow", Typed(doc, "k"));

        // MIN and MAX give one of the column's values, so its CHECK set holds.
        Assert.NotNull(((IrScalar)Field(doc, "j").Type).Facets?.Values);
    }

    [Fact]
    public void Lag_and_lead_are_null_past_the_edge_unless_a_default_never_null_is_given()
    {
        // Lag_and_lead_are_null_past_the_partitions_edge_unless_a_default_is_given_which_is_converted_to_the_columns_type.
        var doc = Procedure("""
            SELECT LAG(n) OVER (ORDER BY id) AS a, LAG(n, 1, 0) OVER (ORDER BY id) AS b, LEAD(s, 1, 'a longer default') OVER (ORDER BY id) AS c,
                   LAG(ti, 1, 1000) OVER (ORDER BY id) AS d, LAG(v, 2, 0) OVER (ORDER BY id) AS e, LAG(n, 1, v) OVER (ORDER BY id) AS f,
                   LAG(n, 1, NULL) OVER (ORDER BY id) AS g2, LAG(n, v) OVER (ORDER BY id) AS h, LAG(n, 0) OVER (ORDER BY id) AS i,
                   LAG(status) OVER (ORDER BY id) AS j, LAG(status, 1, 'none') OVER (ORDER BY id) AS k, LEAD(ti, 1, 1.9) OVER (ORDER BY id) AS l
            FROM dbo.t;
            """);
        Assert.Equal("int window-edge", Typed(doc, "a"));
        Assert.Equal("int", Typed(doc, "b"));
        Assert.Equal("varchar(10)", Typed(doc, "c"));
        Assert.Equal("tinyint arithmetic-overflow", Typed(doc, "d"));
        Assert.Equal("int nullable-column", Typed(doc, "e"));
        Assert.Equal("int nullable-column", Typed(doc, "f"));
        Assert.Equal("int window-edge", Typed(doc, "g2"));
        Assert.Equal("int window-edge nullable-column", Typed(doc, "h"));
        Assert.Equal("int", Typed(doc, "i"));
        Assert.Equal("tinyint", Typed(doc, "l"));

        // Without a default, the column's own values (and its CHECK set); with one, which may be outside it, only the type's.
        Assert.Equal("varchar(10) window-edge", Typed(doc, "j"));
        Assert.NotNull(((IrScalar)Field(doc, "j").Type).Facets?.Values);
        Assert.Null(((IrScalar)Field(doc, "k").Type).Facets?.Values);
    }

    [Fact]
    public void A_branch_proves_nothing_of_the_other_rows_lag_lead_first_value_and_last_value_read()
    {
        // Observed: A_branch_proves_nothing_of_the_other_rows_lag_lead_first_value_and_last_value_read. The
        // value argument is read in another row; LAG's offset and default, a percentile and an aggregate over a frame holding the
        // current row are read in this one, and a filter or a variable holds in every row.
        var doc = Procedure("""
            DECLARE @k int = (SELECT MAX(v) FROM dbo.t);
            SELECT CASE WHEN v IS NOT NULL THEN LAG(v, 1, 0) OVER (ORDER BY id) ELSE 0 END AS a,
                   CASE WHEN v IS NOT NULL THEN LEAD(v, 1, 0) OVER (ORDER BY id) ELSE 0 END AS b,
                   CASE WHEN v IS NOT NULL THEN FIRST_VALUE(v) OVER (ORDER BY id) ELSE 0 END AS c,
                   IIF(v IS NULL, 0, LAST_VALUE(v) OVER (ORDER BY id ROWS BETWEEN UNBOUNDED PRECEDING AND UNBOUNDED FOLLOWING)) AS d,
                   CASE WHEN v IS NOT NULL THEN LAG(v, 0) OVER (ORDER BY id) ELSE 0 END AS e,
                   CASE WHEN v IS NOT NULL THEN LAG(0, 1, v) OVER (ORDER BY id) ELSE 0 END AS f,
                   CASE WHEN v IS NOT NULL THEN PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY v) OVER () ELSE 0 END AS g2,
                   CASE WHEN v IS NOT NULL THEN MAX(v) OVER (ORDER BY id) ELSE 0 END AS h,
                   CASE WHEN @k IS NOT NULL THEN LAG(@k, 1, 0) OVER (ORDER BY id) ELSE 0 END AS i
            FROM dbo.t;
            """);
        Assert.Equal("int nullable-column", Typed(doc, "a"));
        Assert.Equal("int nullable-column", Typed(doc, "b"));
        Assert.Equal("int nullable-column", Typed(doc, "c"));
        Assert.Equal("int nullable-column", Typed(doc, "d"));
        Assert.Equal("int", Typed(doc, "e"));
        Assert.Equal("int", Typed(doc, "f"));
        Assert.Equal("int", Typed(doc, "g2"));
        Assert.Equal("int", Typed(doc, "h"));
        Assert.Equal("int", Typed(doc, "i"));

        // An aggregate a branch proves is the current group's; the previous group's may be NULL.
        var grouped = Procedure("SELECT g, CASE WHEN MAX(v) IS NOT NULL THEN LAG(MAX(v), 1, 0) OVER (ORDER BY g) ELSE 0 END AS a FROM dbo.t GROUP BY g;");
        Assert.StartsWith("int nullable-column", Typed(grouped, "a"), StringComparison.Ordinal);

        // A filter holds of every row the query keeps, so of every row a window reads.
        var filtered = Procedure("""
            SELECT LAG(v, 1, 0) OVER (ORDER BY id) AS a, FIRST_VALUE(v) OVER (ORDER BY id) AS b,
                   CASE WHEN v > 0 THEN LEAD(v, 1, 0) OVER (ORDER BY id) ELSE 0 END AS c
            FROM dbo.t WHERE v IS NOT NULL;
            """);
        Assert.Equal("int", Typed(filtered, "a"));
        Assert.Equal("int", Typed(filtered, "b"));
        Assert.Equal("int", Typed(filtered, "c"));
    }

    [Fact]
    public void Respect_nulls_gives_what_the_call_without_it_gives()
    {
        // Observed: Respect_nulls_is_the_call_without_it_and_ignore_nulls_keeps_the_arguments_type_and_collation.
        const string Calls = """
            FIRST_VALUE(n) {0} OVER (ORDER BY id) AS a, LAST_VALUE(s) {0} OVER (ORDER BY id ROWS BETWEEN 1 FOLLOWING AND 2 FOLLOWING) AS b,
            FIRST_VALUE(v) {0} OVER (PARTITION BY g ORDER BY id) AS c, LAST_VALUE(status) {0} OVER (ORDER BY id) AS d,
            LAG(n) {0} OVER (ORDER BY id) AS e, LAG(n, 1, 0) {0} OVER (ORDER BY id) AS f, LEAD(s, 1, 'a longer default') {0} OVER (ORDER BY id) AS g2,
            LAG(ti, 1, 1000) {0} OVER (ORDER BY id) AS h, LAG(v, 2, 0) {0} OVER (ORDER BY id) AS i, LAG(n, 0) {0} OVER (ORDER BY id) AS j,
            LEAD(status) {0} OVER (ORDER BY id) AS k, LAG(status, 1, 'none') {0} OVER (ORDER BY id) AS l,
            CASE WHEN v IS NOT NULL THEN LAG(v, 0) {0} OVER (ORDER BY id) ELSE 0 END AS m,
            CASE WHEN v IS NOT NULL THEN LEAD(v, 1, 0) {0} OVER (ORDER BY id) ELSE 0 END AS o
            """;
        var plain = Procedure($"SELECT {string.Format(System.Globalization.CultureInfo.InvariantCulture, Calls, "")} FROM dbo.t;");
        var respected = Procedure($"SELECT {string.Format(System.Globalization.CultureInfo.InvariantCulture, Calls, "RESPECT NULLS")} FROM dbo.t;");
        foreach (var name in new[] { "a", "b", "c", "d", "e", "f", "g2", "h", "i", "j", "k", "l", "m", "o" })
        {
            Assert.DoesNotContain("unknown", Typed(respected, name), StringComparison.Ordinal);
            Assert.Equal((name, Typed(plain, name)), (name, Typed(respected, name)));
            Assert.Equal((name, Facets(plain, name)), (name, Facets(respected, name)));
        }
    }

    [Fact]
    public void First_and_last_value_ignoring_nulls_are_null_as_without_the_clause()
    {
        // Observed: First_and_last_value_ignoring_nulls_are_null_only_when_every_value_the_frame_reaches_is_or_it_is_empty. NULL
        // when every value the frame reaches is, which only a column that may be NULL can be, and over an empty frame; the value
        // is read in another row, and keeps the column's facets.
        var doc = Procedure("""
            SELECT FIRST_VALUE(n) IGNORE NULLS OVER (ORDER BY id) AS a, LAST_VALUE(s) IGNORE NULLS OVER (ORDER BY id ROWS BETWEEN 1 FOLLOWING AND 2 FOLLOWING) AS b,
                   FIRST_VALUE(v) IGNORE NULLS OVER (PARTITION BY g ORDER BY id) AS c, LAST_VALUE(status) IGNORE NULLS OVER (ORDER BY id) AS d,
                   LAST_VALUE(v) IGNORE NULLS OVER (ORDER BY id ROWS BETWEEN UNBOUNDED PRECEDING AND UNBOUNDED FOLLOWING) AS e,
                   CASE WHEN v IS NOT NULL THEN FIRST_VALUE(v) IGNORE NULLS OVER (ORDER BY id ROWS BETWEEN 1 FOLLOWING AND 1 FOLLOWING) ELSE 0 END AS f,
                   FIRST_VALUE(n) IGNORE NULLS OVER w AS h
            FROM dbo.t WINDOW w AS (ORDER BY id ROWS BETWEEN 2 PRECEDING AND 1 PRECEDING);
            """);
        Assert.Equal("int", Typed(doc, "a"));
        Assert.Equal("varchar(10) empty-frame", Typed(doc, "b"));
        Assert.Equal("int nullable-column", Typed(doc, "c"));
        Assert.Equal("varchar(10)", Typed(doc, "d"));
        Assert.NotNull(Facets(doc, "d")?.Values);
        Assert.Equal("int nullable-column", Typed(doc, "e"));
        Assert.Equal("int nullable-column empty-frame", Typed(doc, "f"));
        Assert.Equal("int empty-frame", Typed(doc, "h"));
    }

    [Fact]
    public void Lag_and_lead_ignoring_nulls_are_null_past_the_edge_or_over_rows_of_nulls_whatever_the_default()
    {
        // Observed: Lag_and_lead_ignoring_nulls_give_the_default_only_past_the_partitions_edge_and_null_after_rows_of_nulls. The default is
        // given only past the edge, so where the rows before are all NULL the result is NULL whatever the default (c, d): only a
        // column never NULL with a default never NULL is never NULL (b).
        var doc = Procedure("""
            SELECT LAG(n) IGNORE NULLS OVER (ORDER BY id) AS a, LAG(n, 1, 0) IGNORE NULLS OVER (ORDER BY id) AS b,
                   LAG(v, 1, 0) IGNORE NULLS OVER (ORDER BY id) AS c, LEAD(v, 2, -1) IGNORE NULLS OVER (PARTITION BY g ORDER BY id) AS d,
                   LEAD(v) IGNORE NULLS OVER (ORDER BY id) AS e, LEAD(s, 1, 'a longer default') IGNORE NULLS OVER (ORDER BY id) AS f,
                   LAG(ti, 1, 1000) IGNORE NULLS OVER (ORDER BY id) AS g2, LAG(n, v) IGNORE NULLS OVER (ORDER BY id) AS h,
                   LAG(status) IGNORE NULLS OVER (ORDER BY id) AS i, LAG(status, 1, 'none') IGNORE NULLS OVER (ORDER BY id) AS j,
                   CASE WHEN v IS NOT NULL THEN LEAD(v, 1, 0) IGNORE NULLS OVER (ORDER BY id) ELSE 0 END AS k
            FROM dbo.t;
            """);
        Assert.Equal("int window-edge", Typed(doc, "a"));
        Assert.Equal("int", Typed(doc, "b"));
        Assert.Equal(Typed(Procedure("SELECT LAG(n, 1, 0) OVER (ORDER BY id) AS b FROM dbo.t;"), "b"), Typed(doc, "b"));
        Assert.Equal("int nullable-column", Typed(doc, "c"));
        Assert.Equal("int nullable-column", Typed(doc, "d"));
        Assert.Equal("int nullable-column window-edge", Typed(doc, "e"));
        Assert.Equal("varchar(10)", Typed(doc, "f"));
        Assert.Equal("tinyint arithmetic-overflow", Typed(doc, "g2"));
        Assert.Equal("int window-edge nullable-column", Typed(doc, "h"));
        Assert.Equal("varchar(10) window-edge", Typed(doc, "i"));
        Assert.NotNull(Facets(doc, "i")?.Values);
        Assert.Null(Facets(doc, "j")?.Values);
        Assert.Equal("int nullable-column", Typed(doc, "k"));
    }

    [Fact]
    public void Lag_and_lead_ignoring_nulls_at_offset_0_are_the_row_itself_only_where_it_is_not_null()
    {
        // Observed: Lag_and_lead_ignoring_nulls_at_offset_0_read_on_from_a_null_row_and_never_give_the_default. Offset 0 never
        // reaches past the edge, so is never the default; over a NULL it reads on to another row, so it is the row itself only
        // where the value is proved not NULL there (c), and otherwise another row's, which a branch proves nothing of (d, e).
        var doc = Procedure("""
            SELECT LAG(n, 0) IGNORE NULLS OVER (ORDER BY id) AS a, LAG(n, 0, v) IGNORE NULLS OVER (ORDER BY id) AS b,
                   CASE WHEN v IS NOT NULL THEN LAG(v, 0) IGNORE NULLS OVER (ORDER BY id) ELSE 0 END AS c,
                   LAG(v, 0) IGNORE NULLS OVER (ORDER BY id) AS d, LEAD(v, 0, 0) IGNORE NULLS OVER (ORDER BY id) AS e,
                   LEAD(status, 00) IGNORE NULLS OVER (ORDER BY id) AS f
            FROM dbo.t;
            """);
        Assert.Equal("int", Typed(doc, "a"));
        Assert.Equal("int", Typed(doc, "b"));
        Assert.Equal("int", Typed(doc, "c"));
        Assert.Equal("int nullable-column", Typed(doc, "d"));
        Assert.Equal("int nullable-column", Typed(doc, "e"));
        Assert.Equal("varchar(10)", Typed(doc, "f"));

        // A branch that proves the current row's v NULL proves nothing of what it reads on to; a filter holds of every row, so
        // over the rows it keeps offset 0 is the row itself.
        var branched = Procedure("SELECT CASE WHEN v IS NULL THEN LAG(v, 0) IGNORE NULLS OVER (ORDER BY id) END AS a FROM dbo.t;");
        Assert.StartsWith("int nullable-column", Typed(branched, "a"), StringComparison.Ordinal);
        var filtered = Procedure("SELECT LAG(v, 0) IGNORE NULLS OVER (ORDER BY id) AS a, LEAD(v, 0, 0) IGNORE NULLS OVER (ORDER BY id) AS b FROM dbo.t WHERE v IS NOT NULL;");
        Assert.Equal("int", Typed(filtered, "a"));
        Assert.Equal("int", Typed(filtered, "b"));
    }

    [Theory]
    [InlineData("MAX(v) IGNORE NULLS OVER (ORDER BY id)")]
    [InlineData("ROW_NUMBER() RESPECT NULLS OVER (ORDER BY id)")]
    [InlineData("FIRST_VALUE(v IGNORE NULLS) OVER (ORDER BY id)")]
    [InlineData("FIRST_VALUE(v) IGNORE NULLS RESPECT NULLS OVER (ORDER BY id)")]
    public void A_null_treatment_sql_server_refuses_is_a_syntax_error_not_a_type(string call)
    {
        // Observed: Ignore_nulls_and_respect_nulls_are_taken_at_every_compatibility_level_and_only_by_four_window_functions
        // (16208 on another function, 102 inside the parentheses or both at once). ScriptDom refuses each too, so the file isn't read.
        using var dir = new TempDirectory();
        dir.File("tables.sql", Tables);
        dir.File("p.sql", $"CREATE PROCEDURE dbo.p AS\nSELECT {call} AS a FROM dbo.t;");
        var refused = Assert.Single(Haruspex.Cli.SqlProject.Load(dir.Path).Diagnostics);
        Assert.Equal("HAR1001", refused.Code.ToString());
        Assert.Contains("p.sql", refused.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void First_and_last_value_and_percentiles()
    {
        // A_frame_that_may_leave_out_the_current_row_can_be_empty_…; Ranking_is_never_null_and_percentiles_are_null_only_over_all_null_input.
        var doc = Procedure("""
            SELECT FIRST_VALUE(n) OVER (ORDER BY id) AS a, LAST_VALUE(s) OVER (ORDER BY id ROWS BETWEEN 1 FOLLOWING AND 2 FOLLOWING) AS b,
                   FIRST_VALUE(v) OVER (PARTITION BY g ORDER BY id) AS c, LAST_VALUE(n) OVER (ORDER BY id ROWS BETWEEN UNBOUNDED PRECEDING AND UNBOUNDED FOLLOWING) AS d,
                   PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY n) OVER () AS e, PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY v) OVER (PARTITION BY g) AS f,
                   PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY d) OVER () AS h, PERCENTILE_DISC(0.25) WITHIN GROUP (ORDER BY s DESC) OVER () AS i,
                   PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY CAST(n AS bit)) OVER () AS j, PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY s) OVER () AS k
            FROM dbo.t;
            """);
        Assert.Equal("int", Typed(doc, "a"));
        Assert.Equal("varchar(10) empty-frame", Typed(doc, "b"));
        Assert.Equal("int nullable-column", Typed(doc, "c"));
        Assert.Equal("int", Typed(doc, "d"));
        Assert.Equal("float", Typed(doc, "e"));
        Assert.Equal("int nullable-column", Typed(doc, "f"));
        Assert.Equal("float", Typed(doc, "h"));
        Assert.Equal("varchar(10)", Typed(doc, "i"));

        // A bit is a number to PERCENTILE_CONT; a string is an error.
        Assert.Equal("float", Typed(doc, "j"));
        Unknown(doc, "k");
    }

    [Fact]
    public void A_function_over_a_window_named_in_a_window_clause_takes_its_frame()
    {
        // A_window_named_in_a_window_clause_brings_its_frame_to_every_function_over_it: the name's frame may be empty.
        var doc = Procedure("""
            SELECT FIRST_VALUE(n) OVER w AS a, SUM(n) OVER w AS b, ROW_NUMBER() OVER w AS c, SUM(n) OVER W AS d
            FROM dbo.t WINDOW w AS (ORDER BY id ROWS BETWEEN 2 PRECEDING AND 1 PRECEDING);
            """);
        Assert.Equal("int empty-frame", Typed(doc, "a"));
        Assert.Equal("int arithmetic-overflow empty-frame", Typed(doc, "b"));
        Assert.Equal("bigint", Typed(doc, "c"));
        Assert.Equal("int arithmetic-overflow empty-frame", Typed(doc, "d"));
    }

    [Fact]
    public void A_window_defined_on_another_named_window_takes_the_elements_of_both()
    {
        // A_window_defined_on_another_named_window_takes_the_elements_of_both: the frame may come from the window named, from
        // the one defined on it (written before it or after), or from OVER itself.
        var doc = Procedure("""
            SELECT FIRST_VALUE(n) OVER w2 AS a, FIRST_VALUE(n) OVER w3 AS b, FIRST_VALUE(n) OVER (w1 ROWS BETWEEN 1 FOLLOWING AND 2 FOLLOWING) AS c,
                   FIRST_VALUE(n) OVER w1 AS d, FIRST_VALUE(n) OVER (w4 ORDER BY id) AS e
            FROM dbo.t
            WINDOW w3 AS (w2), w1 AS (ORDER BY id), w2 AS (w1 ROWS BETWEEN 2 PRECEDING AND 1 PRECEDING), w4 AS (PARTITION BY g);
            """);
        Assert.Equal("int empty-frame", Typed(doc, "a"));
        Assert.Equal("int empty-frame", Typed(doc, "b"));
        Assert.Equal("int empty-frame", Typed(doc, "c"));
        Assert.Equal("int", Typed(doc, "d"));
        Assert.Equal("int", Typed(doc, "e"));
    }

    [Theory]
    [InlineData("OVER x WINDOW w AS (ORDER BY id)", "doesn't define (5362)")]
    [InlineData("OVER w1 WINDOW w1 AS (w2), w2 AS (W1)", "defined on itself (5365)")]
    [InlineData("OVER (w ORDER BY id) WINDOW w AS (ORDER BY g)", "given again where 'w' gives it (4123)")]
    [InlineData("OVER w2 WINDOW w1 AS (ORDER BY id ROWS BETWEEN 1 PRECEDING AND CURRENT ROW), w2 AS (w1 ROWS BETWEEN 2 PRECEDING AND 1 PRECEDING)", "given again where 'w1' gives it (4123)")]
    public void A_named_window_sql_server_refuses_is_unknown(string window, string why)
    {
        var doc = Procedure($"SELECT SUM(n) {window.Replace(" WINDOW", " AS a FROM dbo.t WINDOW", StringComparison.Ordinal)};");
        Assert.Contains(why, Assert.Single(doc.Unknowns).Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_window_function_not_modelled_is_unknown()
    {
        // SQL Server takes CHECKSUM_AGG over a window, and inference doesn't read it there.
        var doc = Procedure("SELECT CHECKSUM_AGG(n) OVER (PARTITION BY g) AS a FROM dbo.t;");
        Unknown(doc, "a");
    }

    [Fact]
    public void Cume_dist_and_percent_rank_are_floats_from_0_to_1_whatever_their_rows_are_ordered_by()
    {
        // Cume_dist_and_percent_rank_are_floats_from_0_to_1_and_never_null, over a key that may be null too. A caller can't rely on
        // less than the whole range: CUME_DIST reaches 1, and PERCENT_RANK is 0 in the first row.
        foreach (var function in new[] { "CUME_DIST", "PERCENT_RANK" })
        {
            var doc = Procedure($"SELECT {function}() OVER (ORDER BY v) AS a, {function}() OVER w AS b, 1 + {function}() OVER w AS c FROM dbo.t WINDOW w AS (PARTITION BY g ORDER BY id);");
            foreach (var name in new[] { "a", "b" })
            {
                Assert.Equal("float", Typed(doc, name));
                var facets = Facets(doc, name)!;
                Assert.Equal(("0", true, IrFactSourceKind.Engine), (facets.Min!.Value, facets.Min.Inclusive, facets.Min.From.Kind));
                Assert.Equal(("1", true, function), (facets.Max!.Value, facets.Max.Inclusive, facets.Max.From.Ref));
            }

            Assert.StartsWith("float", Typed(doc, "c"), StringComparison.Ordinal);
        }
    }
}
