using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

public partial class RefinementTests
{
    [Fact]
    public void An_inner_joins_on_refines_both_sides()
    {
        var doc = Procedure("SELECT t.n, u.t_id, u.note FROM dbo.t AS t JOIN dbo.u AS u ON u.t_id = t.n;");

        Assert.False(Field(doc, "n").Nullable);
        Assert.False(Field(doc, "t_id").Nullable);
        Assert.Equal([IrNullRule.NullableColumn], Rules(doc, "note"));
    }

    [Fact]
    public void A_where_condition_on_the_optional_side_proves_its_row_matched()
    {
        // A_where_condition_on_the_optional_side_of_an_outer_join_drops_the_rows_that_did_not_match: the condition removes the
        // null-extended rows, so no column of u is null for want of a match; one that is nullable in u still may be.
        var doc = Procedure("SELECT t.id, u.id AS uid, u.label, u.note, u.t_id FROM dbo.t AS t LEFT JOIN dbo.u AS u ON u.t_id = t.id WHERE u.t_id > 0;");

        Assert.False(Field(doc, "uid").Nullable);
        Assert.False(Field(doc, "label").Nullable);
        Assert.False(Field(doc, "t_id").Nullable);
        Assert.Equal([IrNullRule.NullableColumn], Rules(doc, "note"));
    }

    [Fact]
    public void An_outer_joins_on_refines_only_its_optional_side_and_keeps_the_outer_join()
    {
        // A_condition_in_the_on_of_an_outer_join_never_drops_a_row_of_the_kept_side.
        var doc = Procedure("SELECT t.n, u.t_id, u.note FROM dbo.t AS t LEFT JOIN dbo.u AS u ON u.t_id = t.n AND t.name = N'a';");

        Assert.Equal([IrNullRule.NullableColumn], Rules(doc, "n"));
        Assert.Equal([IrNullRule.UnmatchedRow], Rules(doc, "t_id"));
        Assert.Equal([IrNullRule.NullableColumn, IrNullRule.UnmatchedRow], Rules(doc, "note"));
    }

    [Fact]
    public void An_outer_joins_on_and_a_where_on_another_column_of_its_side_together_make_a_column_non_null()
    {
        var doc = Procedure("SELECT u.t_id FROM dbo.t AS t LEFT JOIN dbo.u AS u ON u.t_id = t.id WHERE u.label = N'x';");

        Assert.False(Field(doc, "t_id").Nullable);
    }

    [Fact]
    public void An_inner_join_after_an_outer_join_drops_its_unmatched_rows()
    {
        // An_inner_join_after_an_outer_join_drops_its_unmatched_rows.
        var doc = Procedure("""
            SELECT u.label, u.note FROM dbo.t AS t
            LEFT JOIN dbo.u AS u ON u.t_id = t.id
            JOIN dbo.pair AS p ON p.a = u.id;
            """);

        Assert.False(Field(doc, "label").Nullable);
        Assert.Equal([IrNullRule.NullableColumn], Rules(doc, "note"));
    }

    [Fact]
    public void An_inner_joins_on_inside_the_optional_side_keeps_the_outer_join()
    {
        var doc = Procedure("""
            SELECT u.t_id, p.v FROM dbo.t AS t
            LEFT JOIN (dbo.u AS u JOIN dbo.pair AS p ON p.v = u.t_id) ON u.id = t.id;
            """);

        Assert.Equal([IrNullRule.UnmatchedRow], Rules(doc, "t_id"));
        Assert.Equal([IrNullRule.UnmatchedRow], Rules(doc, "v"));
    }

    [Fact]
    public void An_inner_joins_on_inside_a_right_joins_optional_side_keeps_the_outer_join()
    {
        var doc = Procedure("""
            SELECT u.t_id, p.v FROM (dbo.u AS u JOIN dbo.pair AS p ON p.v = u.t_id)
            RIGHT JOIN dbo.t AS t ON u.id = t.id;
            """);

        Assert.Equal([IrNullRule.UnmatchedRow], Rules(doc, "t_id"));
        Assert.Equal([IrNullRule.UnmatchedRow], Rules(doc, "v"));
    }

    [Fact]
    public void A_condition_on_one_source_of_a_nested_optional_side_proves_only_that_sources_row()
    {
        // u matched, but p is on an outer join of its own inside u's side: it may still be null-extended.
        var doc = Procedure("""
            SELECT u.label, p.a FROM dbo.t AS t
            LEFT JOIN (dbo.u AS u LEFT JOIN dbo.pair AS p ON p.a = u.id) ON u.id = t.id
            WHERE u.label = N'x';
            """);

        Assert.False(Field(doc, "label").Nullable);
        Assert.Equal([IrNullRule.UnmatchedRow], Rules(doc, "a"));
    }

    [Theory]
    [InlineData("dbo.u AS y LEFT JOIN (dbo.u AS u JOIN dbo.pair AS p ON p.v = t.n) ON u.id = y.id")]
    [InlineData("(dbo.u AS u JOIN dbo.pair AS p ON p.v = t.n) RIGHT JOIN dbo.u AS y ON u.id = y.id")]
    [InlineData("dbo.u AS y FULL JOIN (dbo.u AS u JOIN dbo.pair AS p ON p.v = t.n) ON u.id = y.id")]
    [InlineData("(dbo.u AS u JOIN dbo.pair AS p ON p.v = t.n) FULL JOIN dbo.u AS y ON u.id = y.id")]
    public void An_inner_joins_on_inside_an_optional_side_proves_nothing_of_a_source_outside_it(string from)
    {
        // An_inner_joins_on_inside_an_optional_side_keeps_a_row_whose_outer_column_fails_it: the row of t is returned with y's
        // row and no match, whatever the ON says of t.
        var doc = Procedure($"SELECT x.n FROM dbo.t AS t CROSS APPLY (SELECT TOP (3) t.n FROM {from}) AS x;");

        Assert.Equal([IrNullRule.NullableColumn], Rules(doc, "n"));
    }

    [Fact]
    public void An_inner_joins_on_inside_an_optional_side_proves_what_holds_of_every_source_of_that_side()
    {
        // u isn't of the inner join, but is of the same optional side: where its row is there, the ON held of it
        // (An_inner_joins_on_inside_an_optional_side_holds_of_every_row_of_that_side).
        var doc = Procedure("""
            SELECT u.t_id, p.v FROM dbo.t AS t
            LEFT JOIN (dbo.u AS u CROSS APPLY (dbo.pair AS q JOIN dbo.pair AS p ON p.v = u.t_id)) ON u.id = t.id;
            """);

        Assert.Equal([IrNullRule.UnmatchedRow], Rules(doc, "t_id"));
        Assert.Equal([IrNullRule.UnmatchedRow], Rules(doc, "v"));
    }

    [Fact]
    public void An_inner_joins_on_proves_nothing_beyond_the_nearest_of_two_optional_sides()
    {
        // u's row is there without a match of its own OUTER APPLY.
        var doc = Procedure("""
            SELECT u.t_id FROM dbo.t AS t
            LEFT JOIN (dbo.u AS u OUTER APPLY (dbo.pair AS q JOIN dbo.pair AS p ON p.v = u.t_id)) ON u.id = t.id;
            """);

        Assert.Equal([IrNullRule.NullableColumn, IrNullRule.UnmatchedRow], Rules(doc, "t_id"));
    }
}
