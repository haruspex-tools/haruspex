using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A statement that assigns a variable it also reads: <c>SELECT @a = …, @b = @a</c>, an UPDATE's or a MERGE's
/// <c>SET @t = @t + …</c>, and a column set from such a variable. Each row may read what an earlier assignment of the same row
/// or of an earlier row gave, in an order no statement keeps, so the statement is read to a fixed point. Observed in the
/// differential tests' <c>StatementFlowObservationTests.Assignments</c>.
/// </summary>
public partial class StatementFlowTests
{
    [Fact]
    public void A_select_that_assigns_a_variable_reads_it_as_any_value_it_takes_in_the_statement()
    {
        // Observed: A_select_assigns_its_variables_left_to_right_within_a_row.
        var doc = Procedure("DECLARE @a int = 1, @b int = 0;\nSELECT @a = NULL, @b = @a;\nSELECT @b AS b;");

        Assert.True(Field(doc, "b").Nullable);
    }

    [Fact]
    public void A_select_over_many_rows_carries_each_rows_assignments_to_the_next()
    {
        // Left to right within a row @d reads the value from before the row, which is never NULL on the first; the second row
        // reads the first row's @c, which may be. Observed: A_select_carries_each_rows_assignments_to_the_next_row.
        var doc = Procedure("DECLARE @c int = 0, @d int = 0;\nSELECT @d = @c, @c = NULLIF(t.code, 0) FROM dbo.t AS t ORDER BY t.id;\nSELECT @d AS d;");

        Assert.True(Field(doc, "d").Nullable);
    }

    [Fact]
    public void A_chain_of_assignments_is_followed_until_nothing_changes()
    {
        // The NULL reaches @d only in the fourth row, one link a row: a walk that stopped after two or three passes would claim
        // @d is never NULL.
        var doc = Procedure("DECLARE @a int = 1, @b int = 2, @c int = 3, @d int = 4;\nSELECT @d = @c, @c = @b, @b = @a, @a = NULLIF(t.code, t.code) FROM dbo.t AS t;\nSELECT @d AS d;");

        Assert.True(Field(doc, "d").Nullable);
    }

    [Fact]
    public void A_select_that_reads_none_of_the_variables_it_assigns_is_read_once()
    {
        // What a guard proves still holds: the values are the row's, read once.
        var doc = Procedure("DECLARE @a int, @b int;\nSELECT @a = t.code, @b = t.id FROM dbo.t AS t WHERE t.id = @x;\nIF @@ROWCOUNT = 0 RETURN;\nSELECT @a AS a, @b AS b;", "@x int");

        Assert.False(Field(doc, "a").Nullable);
        Assert.False(Field(doc, "b").Nullable);
    }

    [Fact]
    public void A_select_of_one_row_that_reads_a_variable_only_in_its_own_assignment_is_read_once()
    {
        // On one row the expression is read before its assignment, so @j is nested once, and its content is known.
        var doc = Procedure("""
            DECLARE @j nvarchar(max) = N'{"a":1}';
            SELECT @j = (SELECT JSON_QUERY(@j) AS c FOR JSON PATH, WITHOUT_ARRAY_WRAPPER);
            SELECT JSON_QUERY(@j) AS j FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;
            """);

        AllTyped(doc);
        Assert.False(Assert.Single(Fields(doc)).Nullable);
    }

    [Fact]
    public void A_variable_one_select_assigns_twice_holds_either_value()
    {
        // Seen left to right, @a ends as 1; no order of the list is assumed. Observed:
        // A_select_assigns_its_variables_left_to_right_within_a_row.
        var doc = Procedure("DECLARE @a int = 0;\nSELECT @a = NULL, @a = 1;\nSELECT @a AS a;");

        Assert.True(Field(doc, "a").Nullable);
    }

    [Fact]
    public void A_guard_that_proves_a_row_was_read_keeps_what_the_fixed_point_read()
    {
        // A row was read, and @b took the NULL the same row gave @a.
        var doc = Procedure("DECLARE @a int = 1, @b int = 0;\nSELECT @a = NULLIF(t.code, t.code), @b = @a FROM dbo.t AS t WHERE t.id = @x;\nIF @@ROWCOUNT = 0 RETURN;\nSELECT @b AS b;", "@x int");

        Assert.True(Field(doc, "b").Nullable);
    }

    [Fact]
    public void A_running_total_reaches_a_fixed_point_and_keeps_its_type()
    {
        var doc = Procedure("DECLARE @s int = 0;\nSELECT @s = @s + t.code FROM dbo.t AS t;\nSELECT @s AS s;");

        // Its only reason to be NULL is an overflow under a caller's ANSI_WARNINGS off, as for one addition.
        Assert.Equal("int", Scalar(Field(doc, "s")).Sql);
        Assert.DoesNotContain(IrNullRule.Variable, Rules(Field(doc, "s")));
        AllTyped(doc);
    }

    [Fact]
    public void An_update_that_assigns_a_variable_reads_it_as_any_value_it_takes_in_the_statement()
    {
        // Observed: An_update_assigns_its_variables_left_to_right_and_carries_them_from_row_to_row.
        var doc = Procedure("DECLARE @a int = 1, @b int = 0;\nUPDATE dbo.t SET @a = NULL, @b = @a WHERE id = @x;\nSELECT @b AS b;", "@x int");

        Assert.True(Field(doc, "b").Nullable);
    }

    [Fact]
    public void An_update_carries_a_variable_from_row_to_row()
    {
        var doc = Procedure("DECLARE @c int = 0, @d int = 0;\nUPDATE dbo.t SET @d = @c, @c = NULLIF(code, 0);\nSELECT @d AS d;");

        Assert.True(Field(doc, "d").Nullable);
    }

    [Fact]
    public void An_update_whose_filter_reads_a_variable_it_assigns_proves_nothing_of_it_per_row()
    {
        // The filter is read once, before the statement (observed), and the second row reads the NULL the first assigned.
        var doc = Procedure("DECLARE @a int = 1, @b int = 0;\nUPDATE dbo.t SET @b = @a, @a = NULL WHERE @a IS NOT NULL;\nSELECT @b AS b;");

        Assert.True(Field(doc, "b").Nullable);
    }

    [Fact]
    public void A_column_an_update_sets_from_a_variable_reads_what_the_same_set_assigns_it()
    {
        // The column comes first in the list, and still reads the variable after its assignment. Observed:
        // An_update_writes_its_columns_after_all_its_variables.
        var doc = Procedure("CREATE TABLE #t (id int NOT NULL, n int NULL);\nINSERT INTO #t (id, n) VALUES (1, 0);\nDECLARE @v int = 4;\nUPDATE #t SET n = @v, @v = NULL;\nSELECT x.n FROM #t AS x;");

        Assert.True(Field(doc, "n").Nullable);
    }

    [Fact]
    public void A_merge_that_assigns_a_variable_assumes_no_order_of_its_set_list()
    {
        // Read left to right @b would take @a from before the statement, never NULL; MERGE assigns in another order. Observed:
        // A_merge_assigns_its_variables_in_no_order_of_the_text.
        var doc = Procedure("DECLARE @a int = 1, @b int = 0;\nMERGE dbo.t AS d USING (SELECT @x AS id) AS s ON d.id = s.id WHEN MATCHED THEN UPDATE SET @b = @a, @a = NULL;\nSELECT @b AS b;", "@x int");

        Assert.True(Field(doc, "b").Nullable);
    }

    [Fact]
    public void Json_one_statement_copies_from_a_variable_it_assigns_holds_either_value()
    {
        // @k may hold the array of rows the same statement gave @j, not only the object @j held before.
        var doc = Procedure("""
            DECLARE @j nvarchar(max) = N'{"a":1}', @k nvarchar(max) = N'{"z":true}';
            SELECT @j = (SELECT t.id FROM dbo.t AS t FOR JSON PATH), @k = @j;
            SELECT JSON_QUERY(@k) AS k FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;
            """);

        // Or nothing, when the table is empty and FOR JSON gives NULL.
        var k = Assert.Single(Fields(doc));
        Assert.IsType<IrUnion>(k.Type);
        Assert.True(k.Nullable);
    }

    [Fact]
    public void Json_a_variable_reads_from_itself_row_after_row_holds_what_each_row_left()
    {
        // One row leaves {"a":5}; two leave NULL, and the key is left out. The fixed point holds all three without widening.
        var doc = Procedure("""
            DECLARE @j nvarchar(max) = N'{"a":{"a":5}}';
            SELECT @j = JSON_QUERY(@j, '$.a') FROM dbo.t AS t;
            SELECT JSON_QUERY(@j) AS j FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;
            """);

        var j = Assert.Single(Fields(doc));
        Assert.True(j.Nullable);
        Assert.IsType<IrUnion>(Assert.Single(Fields(doc, j.Type)).Type);
        AllTyped(doc);
    }

    [Fact]
    public void Json_a_variable_builds_from_itself_row_after_row_is_widened_to_unknown_content()
    {
        // Each row nests the last one deeper, so no number of passes settles it.
        var doc = Procedure("""
            DECLARE @j nvarchar(max) = N'{"c":1}';
            SELECT @j = (SELECT JSON_QUERY(@j) AS c FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) FROM dbo.t AS t;
            SELECT JSON_QUERY(@j) AS j FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;
            """);

        AssertUnknown(doc, "results[0].j", IrUnknownReason.JsonShapeUnknown);
        Assert.Contains("from row to row in the statement", Unknown(doc, "results[0].j").Detail, StringComparison.Ordinal);
    }
}
