using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

// INSERT … EXEC of a procedure that catches the error of one it calls: the rows sent before the error stay in the table.
// Observed: Rows_sent_before_an_error_the_procedure_catches_stay_in_the_table.
public partial class ExecTests
{
    private const string Last = "BEGIN CATCH SELECT 'last' AS v; END CATCH";

    private static IrDocument Stored(string sent, string caught, string stored = "CREATE TABLE #n (v varchar(100) NULL); INSERT #n EXEC dbo.t_caught; SELECT n.v FROM #n AS n;") => Infer(
        ("t_sent", $"CREATE PROCEDURE dbo.t_sent AS {sent}"),
        ("t_leaf", "CREATE PROCEDURE dbo.t_leaf AS SELECT 1 AS v;"),
        ("t_middle", "CREATE PROCEDURE dbo.t_middle AS EXEC dbo.t_sent;"),
        ("t_caught", $"CREATE PROCEDURE dbo.t_caught AS {caught}"),
        ("p", $"CREATE PROCEDURE dbo.p AS {stored}"));

    [Theory]
    [InlineData("SELECT CAST(NULL AS varchar(10)) AS v; THROW 50001, 'x', 1;", "EXEC dbo.t_sent")]
    [InlineData("SELECT CAST(NULL AS varchar(10)) AS v; THROW 50001, 'x', 1;", "EXEC dbo.t_middle")]
    [InlineData("SELECT CAST(NULL AS varchar(10)) AS v; IF DATEPART(year, GETDATE()) > 2000 THROW 50001, 'x', 1; SELECT 'x' AS v;", "EXEC dbo.t_sent")]
    [InlineData("SELECT CAST(NULL AS varchar(10)) AS v; THROW 50001, 'x', 1;", "EXEC dbo.t_sent WITH RESULT SETS ((v varchar(10) NULL))")]
    [InlineData("SELECT CAST(NULL AS varchar(10)) AS v; THROW 50001, 'x', 1;", "EXEC dbo.t_sent WITH RESULT SETS ((v varchar(10) NULL), (v varchar(10) NOT NULL))")]
    [InlineData("SELECT CAST(NULL AS varchar(10)) AS v; SELECT 'b' AS v;", "EXEC dbo.t_sent WITH RESULT SETS ((v varchar(10) NULL))")]
    [InlineData("SELECT CAST(NULL AS varchar(10)) AS v; CREATE TABLE #m (v int); INSERT #m EXEC dbo.t_leaf;", "EXEC dbo.t_sent")]
    [InlineData("SELECT CAST(NULL AS varchar(10)) AS v; CREATE TABLE #m (v int); INSERT #m EXEC dbo.t_leaf;", "EXEC dbo.t_middle")]
    public void Rows_a_callee_sent_before_an_error_the_procedure_catches_are_in_the_table(string sent, string call)
    {
        var doc = Stored(sent, $"BEGIN TRY {call}; END TRY {Last};");

        Assert.True(Field(doc, "v").Nullable);
        Assert.Null(Scalar(Field(doc, "v")).Facets?.Values);
    }

    [Fact]
    public void A_table_variable_holds_the_rows_sent_before_the_error_too()
    {
        // The callee's row isn't JSON, so the column isn't known to hold the document the CATCH sends.
        var doc = Stored(
            "SELECT CAST('not json' AS nvarchar(max)) AS v; THROW 50001, 'x', 1;",
            "BEGIN TRY EXEC dbo.t_sent; END TRY BEGIN CATCH DECLARE @j nvarchar(max) = (SELECT 1 AS a FOR JSON PATH); SELECT @j AS v; END CATCH;",
            "DECLARE @n TABLE (v nvarchar(max)); INSERT @n EXEC dbo.t_caught; SELECT n.v FROM @n AS n;");

        Assert.IsType<IrScalar>(Field(doc, "v").Type);
    }

    [Theory]
    [InlineData("EXEC dbo.t_sent")]
    [InlineData("EXEC dbo.t_middle")]
    public void Rows_a_callee_sent_from_a_call_not_followed_before_the_error_are_not_known(string call)
    {
        var doc = Stored("EXEC (N'SELECT CAST(NULL AS varchar(10)) AS v'); THROW 50001, 'x', 1;", $"BEGIN TRY {call}; END TRY {Last};", "DECLARE @n TABLE (v varchar(100) NULL); INSERT @n EXEC dbo.t_caught; SELECT n.v FROM @n AS n;");

        Assert.True(Field(doc, "v").Nullable);
    }

    [Theory]
    [InlineData("SELECT 'a' AS v; SELECT 'b' AS v;", "(v varchar(10) NOT NULL)")]
    [InlineData("SELECT 'a' AS v; SELECT 'b' AS v; SELECT 'c' AS v;", "(v varchar(10) NOT NULL), (v varchar(10) NOT NULL)")]
    public void A_declaration_is_not_said_to_fail_where_the_callee_catches_the_error_after_as_many_sets_as_it_declares(string sent, string declared)
    {
        // The callee's own TRY takes the 11535, and the call succeeds.
        // Observed: A_callees_own_try_takes_the_error_of_a_set_more_than_its_caller_declares.
        var run = Run(
            ("t_sent", $"CREATE PROCEDURE dbo.t_sent AS {sent}"),
            ("t_caught", "CREATE PROCEDURE dbo.t_caught AS BEGIN TRY EXEC dbo.t_sent; END TRY BEGIN CATCH PRINT 'caught'; END CATCH;"),
            ("t_declares", $"CREATE PROCEDURE dbo.t_declares AS EXEC dbo.t_caught WITH RESULT SETS ({declared});"),
            ("p", "CREATE PROCEDURE dbo.p AS CREATE TABLE #n (v varchar(100) NULL); INSERT #n EXEC dbo.t_declares; SELECT n.v FROM #n AS n;"));

        Assert.DoesNotContain("HAR2105", Codes(run));
        Assert.Single(Results(run.Expected()));
    }

    [Theory]
    [InlineData("CREATE TABLE #n", "#n")]
    [InlineData("DECLARE @n TABLE", "@n")]
    public void An_insert_exec_whose_own_error_is_caught_leaves_none_of_its_rows(string made, string table)
    {
        // The rows go with the statement. Observed: An_insert_exec_that_fails_leaves_none_of_the_rows_sent_before_the_error.
        var doc = Stored(
            "SELECT CAST(NULL AS varchar(10)) AS v; THROW 50001, 'x', 1;",
            "RETURN;",
            $"{made} (v varchar(100) NULL); INSERT {table} VALUES ('a'); BEGIN TRY INSERT {table} EXEC dbo.t_sent; END TRY BEGIN CATCH PRINT 'failed'; END CATCH; SELECT n.v FROM {table} AS n;");

        Assert.False(Field(doc, "v").Nullable);
    }

    private const string SentOnlyBeforeAnError = """
        CREATE PROCEDURE dbo.quiet @n int AS
        IF @n = 0 BEGIN SELECT CAST(NULL AS varchar(10)) AS v; THROW 50001, 'x', 1; END
        BEGIN TRY EXEC dbo.quiet 0; END TRY BEGIN CATCH PRINT 'caught'; END CATCH;
        """;

    [Fact]
    public void A_recursive_call_sends_what_it_sends_only_before_an_error_that_is_caught()
    {
        // Observed: What_a_recursive_call_sent_before_an_error_it_catches_has_arrived.
        var doc = Infer(("quiet", SentOnlyBeforeAnError));

        var sent = Assert.Single(Results(doc, "dbo.quiet"));
        Assert.True(sent.MayBeAbsentOrMissing);
        Assert.True(Field(doc, "v", id: "dbo.quiet").Nullable);
    }

    [Fact]
    public void A_recursive_call_under_insert_exec_stores_what_it_sends_only_before_an_error_that_is_caught()
    {
        var doc = Infer(
            ("quiet", SentOnlyBeforeAnError),
            ("p", "CREATE PROCEDURE dbo.p AS CREATE TABLE #n (w varchar(10) NULL); INSERT #n VALUES ('a'); INSERT #n EXEC dbo.quiet 1; SELECT n.w FROM #n AS n;"));

        Assert.True(Field(doc, "w").Nullable);
    }

    [Fact]
    public void A_recursion_that_may_send_more_before_an_error_at_each_depth_is_unknown()
    {
        var doc = Infer(
            ("never", "CREATE PROCEDURE dbo.never @n int AS SELECT CAST(NULL AS varchar(10)) AS v; IF @n > 0 BEGIN TRY EXEC dbo.never 0; END TRY BEGIN CATCH PRINT 'caught'; END CATCH; THROW 50001, 'x', 1;"),
            ("p", "CREATE PROCEDURE dbo.p AS BEGIN TRY EXEC dbo.never 1; END TRY BEGIN CATCH SELECT 'last' AS v; END CATCH;"));

        Assert.Equal(IrUnknownReason.UnresolvedRecursion, Assert.Single(doc.Unknowns, u => u.Object == "dbo.p").Reason);
    }
}
