using System.Globalization;

namespace Haruspex.DifferentialTests;

// A view, function or procedure whose WITH names a CTE twice is refused at CREATE (error 239), so it never exists:
// a procedure that reads it is created and fails each time it runs (208), and a view or inline function over it is refused (208).
// Under a collation that counts case, a and A are two CTEs and the view is created, reading the first. Binder.ViewColumns and
// Binder.FunctionColumns list no columns for one the collation may take for one name.
public partial class NameComparisonObservationTests
{
    private const string WidgetTable = "CREATE TABLE dbo.widget (id int NOT NULL PRIMARY KEY, qty int NOT NULL); INSERT INTO dbo.widget VALUES (7, 9);";

    [Theory]
    [InlineData("Latin1_General_100_CI_AS", "a")]
    [InlineData("Latin1_General_100_CI_AS", "A")]
    [InlineData("Latin1_General_100_CI_AS", "[a ]")]
    [InlineData("Latin1_General_100_CS_AS", "a")]
    [InlineData("Latin1_General_100_CS_AS", "[a ]")]
    public async Task A_view_or_inline_function_whose_with_names_a_cte_twice_is_refused_at_create(string collation, string second)
    {
        var with = $"WITH a AS (SELECT id FROM dbo.widget), {second} AS (SELECT qty FROM dbo.widget) SELECT * FROM a";

        Assert.Equal("! 239", await OnCollation(collation, $"CREATE VIEW dbo.v AS {with};", WidgetTable));
        Assert.Equal("! 239", await OnCollation(collation, $"CREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN {with};", WidgetTable));
    }

    [Fact]
    public async Task A_view_or_inline_function_whose_ctes_differ_only_in_case_is_created_where_the_collation_counts_case()
    {
        const string With = "WITH a AS (SELECT id FROM dbo.widget), A AS (SELECT qty FROM dbo.widget) SELECT * FROM a";

        Assert.Equal("7", await OnCollation("Latin1_General_100_CS_AS", "SELECT * FROM dbo.v;", WidgetTable, $"CREATE VIEW dbo.v AS {With};"));
        Assert.Equal("7", await OnCollation("Latin1_General_100_CS_AS", "SELECT * FROM dbo.f();", WidgetTable, $"CREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN {With};"));
    }

    [Theory]
    [InlineData("CREATE FUNCTION dbo.f() RETURNS @t TABLE (x int) AS BEGIN {0} INSERT @t SELECT id FROM a; RETURN; END;")]
    [InlineData("CREATE FUNCTION dbo.f() RETURNS @t TABLE (x int) AS BEGIN INSERT @t VALUES (1); RETURN; {0} INSERT @t SELECT id FROM a; RETURN; END;")]
    [InlineData("CREATE FUNCTION dbo.f() RETURNS int AS BEGIN DECLARE @x int; {0} SELECT @x = id FROM a; RETURN @x; END;")]
    [InlineData("CREATE FUNCTION dbo.f() RETURNS int AS BEGIN DECLARE @x int = 1; IF @x = 1 RETURN @x; {0} SELECT @x = id FROM a; RETURN @x; END;")]
    [InlineData("CREATE PROCEDURE dbo.f AS BEGIN SELECT 1 AS x; RETURN; {0} SELECT id FROM a; END;")]
    // The body is compiled whole at CREATE, so a WITH after the RETURN, which never runs, refuses it too. Under a collation that
    // counts case, a and A are two, and the function or procedure is created.
    public async Task A_function_or_procedure_whose_body_names_a_cte_twice_is_refused_at_create(string definition)
    {
        string Twice(string second) => string.Format(CultureInfo.InvariantCulture, definition, $"WITH a AS (SELECT id FROM dbo.widget), {second} AS (SELECT qty FROM dbo.widget)");

        Assert.Equal("! 239", await OnCollation("Latin1_General_100_CI_AS", Twice("a"), WidgetTable));
        Assert.Equal("! 239", await OnCollation("Latin1_General_100_CI_AS", Twice("A"), WidgetTable));
        Assert.Equal("! 239", await OnCollation("Latin1_General_100_CS_AS", Twice("[a ]"), WidgetTable));
        Assert.Equal("", await OnCollation("Latin1_General_100_CS_AS", Twice("A"), WidgetTable));
    }

    [Theory]
    [InlineData("Latin1_General_100_CI_AS")]
    [InlineData("Latin1_General_100_CS_AS")]
    public async Task A_query_file_whose_with_names_a_cte_twice_after_a_return_returns_nothing(string collation)
    {
        // A query file runs through sp_executesql, which compiles the whole text first: the WITH after the RETURN refuses it, and the
        // result set before it never comes back. a and [a ] are one name under either collation, though they differ in more than case.
        Assert.Equal("! 239", await OnCollation(collation, "EXEC sp_executesql N'SELECT 1 AS one; RETURN; WITH a AS (SELECT 1 AS v), a AS (SELECT 2 AS v) SELECT * FROM a;';"));
        Assert.Equal("! 239", await OnCollation(collation, "EXEC sp_executesql N'SELECT 1 AS one; RETURN; WITH a AS (SELECT 1 AS v), [a ] AS (SELECT 2 AS v) SELECT * FROM a;';"));
    }

    [Fact]
    public async Task What_reads_a_view_refused_for_a_repeated_cte_fails_when_it_runs_or_is_refused_at_create()
    {
        const string Collation = "Latin1_General_100_CI_AS";
        const string Refused = "CREATE VIEW dbo.v AS WITH a AS (SELECT id FROM dbo.widget), a AS (SELECT qty FROM dbo.widget) SELECT * FROM a;";

        // The view is never created, so the procedure is created by deferred name resolution and fails when it runs.
        Assert.Equal("! 239", await OnCollation(Collation, Refused, WidgetTable));
        Assert.Equal("! 208", await OnCollation(Collation, "EXEC dbo.reads_v;", WidgetTable, "CREATE PROCEDURE dbo.reads_v AS SELECT * FROM dbo.v;"));
        Assert.Equal("! 208", await OnCollation(Collation, "CREATE VIEW dbo.over_v AS SELECT * FROM dbo.v;", WidgetTable));
        Assert.Equal("! 208", await OnCollation(Collation, "CREATE FUNCTION dbo.over_f() RETURNS TABLE AS RETURN SELECT * FROM dbo.v;", WidgetTable));
    }
}
