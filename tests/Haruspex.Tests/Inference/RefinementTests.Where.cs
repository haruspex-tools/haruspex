using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

public partial class RefinementTests
{
    [Theory]
    [InlineData("t.name IS NOT NULL")]
    [InlineData("t.name = N'a'")]
    [InlineData("N'a' = t.name")]
    [InlineData("t.name <> N'a'")]
    [InlineData("t.name != N'a'")]
    [InlineData("t.name < N'm'")]
    [InlineData("N'm' > t.name")]
    [InlineData("t.name >= N'a' AND t.name <= N'z'")]
    [InlineData("t.name BETWEEN N'a' AND N'z'")]
    [InlineData("t.name IN (N'a', N'b')")]
    [InlineData("t.name LIKE N'a%'")]
    [InlineData("N'abc' LIKE t.name")]
    [InlineData("(t.name = N'a')")]
    [InlineData("t.id > 0 AND (t.name = N'a' AND t.n > 1)")]
    [InlineData("t.name = @x")]
    [InlineData("t.name = t.name")]
    public void A_conjunct_that_is_never_true_for_null_makes_the_column_non_null(string predicate)
    {
        // A_comparison_with_a_null_column_is_unknown_and_keeps_no_row, Like_is_unknown_when_the_value_or_the_pattern_is_null.
        var doc = Procedure($"SELECT t.name, t.n FROM dbo.t AS t WHERE {predicate};", "@x nvarchar(10)");

        Assert.False(Field(doc, "name").Nullable);
    }

    [Fact]
    public void A_conjunct_refines_only_the_columns_it_compares()
    {
        var doc = Procedure("SELECT t.name, t.n, t.status FROM dbo.t AS t WHERE t.name = N'a';");

        Assert.False(Field(doc, "name").Nullable);
        Assert.Equal([IrNullRule.NullableColumn], Rules(doc, "n"));
        Assert.Equal([IrNullRule.NullableColumn], Rules(doc, "status"));
    }

    [Fact]
    public void Both_columns_of_a_comparison_between_columns_are_refined()
    {
        var doc = Procedure("SELECT t.name, t.n, u.t_id FROM dbo.t AS t, dbo.u AS u WHERE u.t_id = t.n;");

        Assert.False(Field(doc, "n").Nullable);
        Assert.False(Field(doc, "t_id").Nullable);
        Assert.True(Field(doc, "name").Nullable);
    }

    [Fact]
    public void Between_refines_its_bounds_too()
    {
        // 5 BETWEEN a AND b is 5 >= a AND 5 <= b, which is never TRUE when a or b is null.
        var doc = Procedure("SELECT t.n, u.t_id FROM dbo.t AS t, dbo.u AS u WHERE 5 BETWEEN t.n AND u.t_id;");

        Assert.False(Field(doc, "n").Nullable);
        Assert.False(Field(doc, "t_id").Nullable);
    }

    [Theory]
    [InlineData("t.name = N'a' OR t.name = N'b'")]
    [InlineData("t.name IN (N'a') OR t.name LIKE N'b%'")]
    [InlineData("(t.name = N'a' AND t.n = 1) OR t.name = N'b'")]
    public void Under_or_every_disjunct_must_prove_it(string predicate) =>
        // Or_keeps_a_null_when_any_disjunct_can_be_true.
        Assert.False(Field(Procedure($"SELECT t.name FROM dbo.t AS t WHERE {predicate};"), "name").Nullable);

    [Theory]
    [InlineData("t.name = N'a' OR t.n = 1")]
    [InlineData("t.name = N'a' OR t.name IS NULL")]
    [InlineData("t.name = N'a' OR 1 = 1")]
    public void Under_or_one_disjunct_that_does_not_prove_it_is_enough_to_keep_it_nullable(string predicate)
    {
        var doc = Procedure($"SELECT t.name FROM dbo.t AS t WHERE {predicate};");

        Assert.Equal([IrNullRule.NullableColumn], Rules(doc, "name"));
    }

    [Theory]
    [InlineData("@x IS NULL OR t.name = @x")]
    [InlineData("t.name = @x OR @x IS NULL")]
    [InlineData("(@x IS NULL OR t.name = @x) AND (@y IS NULL OR t.n = @y)")]
    public void The_catch_all_filter_does_not_narrow_the_column(string predicate)
    {
        // The_catch_all_filter_keeps_every_row_when_its_parameter_is_null: with @x null, every row comes back, null names included.
        var doc = Procedure($"SELECT t.name, t.n FROM dbo.t AS t WHERE {predicate};", "@x nvarchar(10), @y int");

        Assert.Equal([IrNullRule.NullableColumn], Rules(doc, "name"));
        Assert.Equal([IrNullRule.NullableColumn], Rules(doc, "n"));
    }

    [Theory]
    [InlineData("t.name IS NULL")]
    [InlineData("ISNULL(t.name, N'') = N'a'")]
    [InlineData("COALESCE(t.name, N'') = N'a'")]
    [InlineData("CASE WHEN t.name IS NULL THEN 1 ELSE 0 END = 1")]
    [InlineData("t.name IS DISTINCT FROM N'a'")]
    [InlineData("t.name IS NOT DISTINCT FROM @x")]
    [InlineData("t.name NOT IN (SELECT u.note FROM dbo.u AS u)")]
    [InlineData("N'a' IN (t.name, N'a')")]
    [InlineData("EXISTS (SELECT 1 FROM dbo.u AS u WHERE u.note = t.name)")]
    [InlineData("NOT (t.name IS NOT NULL)")]
    public void Forms_that_can_be_true_for_a_null_do_not_refine(string predicate)
    {
        // A_null_inside_isnull_coalesce_or_case_can_make_the_predicate_true, Is_distinct_from_is_never_unknown,
        // In_a_subquery_with_no_rows_is_false_and_not_in_it_is_true_even_for_a_null.
        var doc = Procedure($"SELECT t.name FROM dbo.t AS t WHERE {predicate};", "@x nvarchar(10)");

        Assert.Equal([IrNullRule.NullableColumn], Rules(doc, "name"));
    }

    [Theory]
    [InlineData("NOT (t.name IS NULL)")]
    [InlineData("NOT (t.name = N'a')")]
    [InlineData("NOT (NOT (t.name = N'a'))")]
    [InlineData("t.name NOT IN (N'a', N'b')")]
    [InlineData("t.name NOT BETWEEN N'a' AND N'b'")]
    [InlineData("t.name NOT LIKE N'a%'")]
    [InlineData("t.name IN (SELECT u.note FROM dbo.u AS u)")]
    [InlineData("NOT (t.name = N'a' OR t.name IS NULL)")]
    public void Not_refines_exactly_where_three_valued_logic_says_it_is_never_true_for_null(string predicate) =>
        // Not_of_an_unknown_comparison_is_unknown_and_keeps_no_null: NOT UNKNOWN is UNKNOWN, and NOT (c IS NULL) is FALSE for
        // a null c. IN (subquery) is FALSE or UNKNOWN for a null, never TRUE.
        Assert.False(Field(Procedure($"SELECT t.name FROM dbo.t AS t WHERE {predicate};"), "name").Nullable);

    [Fact]
    public void A_procedure_created_with_ansi_nulls_off_does_not_refine_from_a_comparison_with_a_value()
    {
        // A_procedure_created_with_ansi_nulls_off_keeps_a_null_that_equals_a_null_variable: off, c = @x is TRUE when both are
        // null and c <> 1 is TRUE for a null c; a comparison of two columns is not affected.
        var doc = Infer(("tables.sql", Tables), ("p.sql", """
            SET ANSI_NULLS OFF;
            GO
            CREATE PROCEDURE dbo.p @x nvarchar(10) AS
            SELECT t.name, t.n, u.t_id FROM dbo.t AS t JOIN dbo.u AS u ON u.t_id = t.n WHERE t.name = @x AND t.status <> 'open';
            """));

        Assert.Equal([IrNullRule.NullableColumn], Rules(doc, "name"));
        Assert.False(Field(doc, "n").Nullable);
        Assert.False(Field(doc, "t_id").Nullable);
    }

    /// <summary>One procedure created with ANSI_NULLS off.</summary>
    private static IrDocument WithNullsOff(string body, string parameters = "") =>
        Infer(("tables.sql", Tables), ("p.sql", $"SET ANSI_NULLS OFF;\nGO\nCREATE PROCEDURE dbo.p {parameters} AS\n{body}"));

    [Theory]
    [InlineData("t.name IN (SELECT u.note FROM dbo.u AS u)")]
    [InlineData("NOT (t.name NOT IN (SELECT u.note FROM dbo.u AS u))")]
    [InlineData("t.name IN (t.status)")]
    [InlineData("t.name IN (N'a', t.status)")]
    [InlineData("t.status IN (t.name)")]
    [InlineData("N'a' IN (t.name)")]
    [InlineData("NOT (t.name NOT IN (t.status))")]
    [InlineData("t.name NOT IN (t.status)")]
    [InlineData("t.name IN (t.status) AND t.status = @x")]
    public void With_ansi_nulls_off_in_proves_nothing_whatever_is_on_its_other_side(string predicate)
    {
        // In_and_a_simple_case_match_null_with_null_under_ansi_nulls_off_whatever_they_compare.
        Assert.Equal([IrNullRule.NullableColumn], Rules(WithNullsOff($"SELECT t.name FROM dbo.t AS t WHERE {predicate};", "@x nvarchar(10)"), "name"));
        Assert.Equal([IrNullRule.NullableColumn], Rules(WithNullsOff($"SELECT CASE WHEN {predicate} THEN t.name ELSE N'z' END AS c FROM dbo.t AS t;", "@x nvarchar(10)"), "c"));
    }

    [Theory]
    [InlineData("CASE t.name WHEN t.status THEN t.name ELSE N'z' END")]
    [InlineData("CASE t.status WHEN t.name THEN t.name ELSE N'z' END")]
    [InlineData("CASE t.name WHEN N'a' THEN N'b' WHEN t.status THEN t.name ELSE N'z' END")]
    public void With_ansi_nulls_off_a_simple_case_proves_nothing_of_what_it_compares(string expression)
    {
        // In_and_a_simple_case_match_null_with_null_under_ansi_nulls_off_whatever_they_compare.
        Assert.Equal([IrNullRule.NullableColumn], Rules(WithNullsOff($"SELECT {expression} AS c FROM dbo.t AS t;"), "c"));
        Assert.False(Field(Procedure($"SELECT {expression} AS c FROM dbo.t AS t;"), "c").Nullable);
    }

    [Theory]
    [InlineData("@x = t.name")]
    [InlineData("t.name = @x")]
    [InlineData("@x <> t.name")]
    [InlineData("NOT (@x <> t.name)")]
    [InlineData("@x IN (t.name)")]
    [InlineData("t.name IN (@x)")]
    [InlineData("@x IN (SELECT u.note FROM dbo.u AS u)")]
    public void With_ansi_nulls_off_a_variable_equal_to_a_column_may_be_null(string predicate)
    {
        // A_variable_equal_to_a_column_may_be_null_under_ansi_nulls_off: = and <> of a variable match NULL whatever the other side is.
        const string Parameter = "@x nvarchar(10)";
        Assert.True(Field(WithNullsOff($"SELECT @x AS x FROM dbo.t AS t WHERE {predicate};", Parameter), "x").Nullable);
        Assert.True(Field(WithNullsOff($"SELECT CASE WHEN {predicate} THEN @x ELSE N'z' END AS x FROM dbo.t AS t;", Parameter), "x").Nullable);
        Assert.True(Field(WithNullsOff($"SELECT @x AS x FROM dbo.u AS u JOIN dbo.t AS t ON t.id = u.id AND {predicate};", Parameter), "x").Nullable);
        Assert.False(Field(Procedure($"SELECT @x AS x FROM dbo.t AS t WHERE {predicate};", Parameter), "x").Nullable);
    }

    [Theory]
    [InlineData("DECLARE @v int;")]
    [InlineData("DECLARE @v int = 5; SET @v = NULL;")]
    [InlineData("DECLARE @v int; SELECT @v = u.t_id FROM dbo.u AS u WHERE u.id = 1;")]
    public void With_ansi_nulls_off_a_local_variable_compared_with_a_column_may_be_null(string assigned)
    {
        // A_variable_is_null_beside_a_column_under_ansi_nulls_off_wherever_its_value_came_from: also with <> of a column never null.
        Assert.True(Field(WithNullsOff($"{assigned} SELECT @v AS v FROM dbo.t AS t WHERE @v = t.n;"), "v").Nullable);
        Assert.True(Field(WithNullsOff($"{assigned} SELECT @v AS v FROM dbo.t AS t WHERE @v <> t.id;"), "v").Nullable);
        Assert.False(Field(Procedure($"{assigned} SELECT @v AS v FROM dbo.t AS t WHERE @v <> t.id;"), "v").Nullable);
    }

    [Fact]
    public void A_computed_columns_simple_case_and_in_go_by_its_tables_ansi_nulls()
    {
        // A_computed_columns_simple_case_and_in_match_null_by_its_tables_ansi_nulls.
        static IrDocument Read(string setting) => Infer(("tables.sql", $"SET ANSI_NULLS {setting};\nGO\n" + """
            CREATE TABLE dbo.pairs (a int NULL, b int NULL, c AS (CASE a WHEN b THEN a ELSE 7 END), i AS (CASE WHEN a IN (b) THEN a ELSE 7 END),
                e AS (CASE WHEN a = b THEN a ELSE 7 END));
            """), ("p.sql", "CREATE PROCEDURE dbo.p AS SELECT p.c, p.i, p.e FROM dbo.pairs AS p;"));

        var off = Read("OFF");
        Assert.True(Field(off, "c").Nullable);
        Assert.True(Field(off, "i").Nullable);
        Assert.False(Field(off, "e").Nullable);
        Assert.All(["c", "i", "e"], name => Assert.False(Field(Read("ON"), name).Nullable));
    }

    [Fact]
    public void A_filter_decides_a_simple_case_that_has_the_column_in_its_when() =>
        // Each WHEN is still read as =, which a set of values decides on either side, unless ANSI_NULLS is off.
        Assert.False(Field(Procedure("SELECT CASE 2 WHEN t.n THEN NULL ELSE 1 END AS c FROM dbo.t AS t WHERE t.n = 1;"), "c").Nullable);

    [Fact]
    public void With_ansi_nulls_off_a_guard_by_in_a_subquery_leaves_the_variable_nullable() =>
        // In_and_a_simple_case_match_null_with_null_under_ansi_nulls_off_whatever_they_compare.
        Assert.True(Field(WithNullsOff("IF @x IN (SELECT u.note FROM dbo.u AS u) SELECT @x AS x;", "@x nvarchar(10)"), "x").Nullable);

    [Fact]
    public void With_ansi_nulls_off_in_does_not_prove_an_outer_joins_row()
    {
        var doc = WithNullsOff("SELECT t.name, u.id FROM dbo.t AS t LEFT JOIN dbo.u AS u ON u.t_id = t.id WHERE u.note IN (t.name);");

        Assert.Equal([IrNullRule.UnmatchedRow], Rules(doc, "id"));
        Assert.Equal([IrNullRule.NullableColumn], Rules(doc, "name"));
    }

    [Theory]
    [InlineData("t.name = t.status")]
    [InlineData("NOT (t.name <> t.status)")]
    [InlineData("t.name >= @x")]
    [InlineData("t.name BETWEEN @x AND @x")]
    [InlineData("t.name LIKE @x")]
    [InlineData("t.name IS NOT NULL")]
    public void With_ansi_nulls_off_what_never_matches_null_still_refines(string predicate)
    {
        // Two_columns_an_order_and_like_match_no_null_under_ansi_nulls_off.
        Assert.False(Field(WithNullsOff($"SELECT t.name FROM dbo.t AS t WHERE {predicate};", "@x nvarchar(10)"), "name").Nullable);
        Assert.False(Field(WithNullsOff($"SELECT CASE WHEN {predicate} THEN t.name ELSE N'z' END AS c FROM dbo.t AS t;", "@x nvarchar(10)"), "c").Nullable);
    }

    [Fact]
    public void A_view_and_an_inline_function_created_with_ansi_nulls_off_keep_a_null_that_in_matches()
    {
        // A_view_and_an_inline_function_match_null_by_the_setting_they_were_created_with.
        var doc = Infer(("tables.sql", Tables), ("modules.sql", """
            SET ANSI_NULLS OFF;
            GO
            CREATE VIEW dbo.v AS SELECT t.name FROM dbo.t AS t WHERE t.name IN (t.status);
            GO
            CREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN SELECT t.name AS again FROM dbo.t AS t WHERE t.name IN (SELECT u.note FROM dbo.u AS u);
            """), ("p.sql", "CREATE PROCEDURE dbo.p AS SELECT v.name, f.again FROM dbo.v AS v CROSS JOIN dbo.f() AS f;"));

        Assert.True(Field(doc, "name").Nullable);
        Assert.True(Field(doc, "again").Nullable);
    }

    [Fact]
    public void A_procedure_created_with_ansi_nulls_on_after_off_refines()
    {
        var doc = Infer(("tables.sql", Tables), ("p.sql", """
            SET ANSI_NULLS OFF;
            GO
            SET ANSI_NULLS ON;
            GO
            CREATE PROCEDURE dbo.p @x nvarchar(10) AS SELECT t.name FROM dbo.t AS t WHERE t.name = @x;
            """));

        Assert.False(Field(doc, "name").Nullable);
    }
}
