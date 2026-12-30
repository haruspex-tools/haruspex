using Haruspex.Diagnostics;
using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

// EXEC … WITH RESULT SETS over a callee that takes the error a set of its own raises: the set doesn't arrive, it keeps its place, and the call goes on.
// Observed: ExecObservationTests.RefusedSets.cs in the differential tests.
public partial class ExecTests
{
    private const string Ends = " END TRY BEGIN CATCH PRINT 'taken'; END CATCH; ", Throws = " END TRY BEGIN CATCH THROW; END CATCH; ", Tries = "BEGIN TRY ";
    private const string Good = "SELECT 'a' AS v; ", TwoColumns = "SELECT 'a' AS v, 'b' AS w; ", Day = "SELECT CAST('20260101' AS date) AS v; ";
    private const string Declared1 = "(p1 varchar(10) NULL)", Declared2 = Declared1 + ", (p2 varchar(10) NULL)", Declared3 = Declared2 + ", (p3 varchar(10) NULL)", Declared4 = Declared3 + ", (p4 varchar(10) NULL)";
    private const string Number = "(p1 int NULL)";

    /// <summary>Each result set of a document's only query, by its columns: a <c>/</c> between the statements it may be of, and a <c>?</c> where it may be missing.</summary>
    private static string Arriving(IrDocument doc) => string.Join(" ", Results(doc).Select(r =>
        string.Join("/", (r.Type is IrUnion union ? union.Variants : [r.Type]).Select(t => string.Join(",", Names(doc, t)))) + (r.MayBeMissing ? "?" : "")));

    /// <summary>Whether a warning says that every call <c>dbo.p</c> makes fails, and not one that its callee makes.</summary>
    private static bool FailsFurtherOut(Diagnostic warning) => warning.Code.ToString() == "HAR2105" && warning.Message.StartsWith("EXEC dbo.q ", StringComparison.Ordinal);

    /// <summary>What <c>dbo.p</c> sends, whose call declares <paramref name="declared"/> over <paramref name="body"/>.</summary>
    private static Outcome<IrDocument> Over(string body, string declared) => InferProcedure.Inferred("dbo.p",
        ("one.sql", "CREATE PROCEDURE dbo.one AS " + Good),
        ("two.sql", $"CREATE PROCEDURE dbo.two AS {Good}{Good}"),
        ("wide.sql", "CREATE PROCEDURE dbo.wide AS " + TwoColumns),
        ("tried.sql", $"CREATE PROCEDURE dbo.tried AS {Tries}{Good}{Good}{Ends}{Good}"),
        ("three.sql", $"CREATE PROCEDURE dbo.three AS {Tries}{Good}{Ends}{Tries}{Good}{Ends}{Tries}{Good}{Ends}"),
        ("q.sql", $"CREATE PROCEDURE dbo.q AS {body}"),
        ("p.sql", $"CREATE PROCEDURE dbo.p AS EXEC dbo.q WITH RESULT SETS ({declared});"));

    [Theory]
    [InlineData(Tries + TwoColumns + Ends, Declared1, "p1?")]
    [InlineData(Tries + "EXEC dbo.wide;" + Ends, Declared1, "p1?")]
    [InlineData(Tries + Day + Ends, Number, "p1?")]
    [InlineData(Tries + Tries + TwoColumns + Throws + Ends, Declared1, "p1?")]
    [InlineData(Tries + "IF DATEPART(year, GETDATE()) > 2000 " + TwoColumns + "ELSE " + Good + Ends, Declared1, "p1?")]
    // The refused set keeps its place, so the next one, held to the second declared, arrives first.
    [InlineData(Tries + TwoColumns + Ends + Good, Declared2, "p1/p2 p2?")]
    [InlineData(Good + Tries + TwoColumns + Ends, Declared2, "p1 p2?")]
    public void A_set_whose_error_the_callee_takes_may_not_arrive_and_keeps_its_place(string body, string declared, string arriving)
    {
        var run = Over(body, declared);

        Assert.DoesNotContain("HAR2105", Codes(run));
        Assert.Equal(arriving, Arriving(run.Expected()));
    }

    [Theory]
    [InlineData(Tries + Good + Ends, Declared1, "p1")]
    [InlineData(Tries + Good + Ends + Good, Declared2, "p1 p2")]
    [InlineData(Tries + Good + " END TRY BEGIN CATCH THROW; END CATCH;", Declared1, "p1")]
    [InlineData(Tries + TwoColumns + Ends, "(p1 varchar(10) NULL, x varchar(10) NULL)", "p1,x")]
    // A set that fits a declared type its value may not: the error comes at the row, after the set.
    [InlineData(Tries + Good + Ends, Number, "p1")]
    public void A_right_declaration_over_a_callee_that_has_a_try_loses_nothing(string body, string declared, string arriving) =>
        Assert.Equal(arriving, Arriving(Over(body, declared).Expected()));

    [Theory]
    [InlineData(Throws)]
    [InlineData(" END TRY BEGIN CATCH RAISERROR('failed', 16, 1); END CATCH;")]
    [InlineData(" END TRY BEGIN CATCH RAISERROR('failed', 16, 1); RETURN; END CATCH;")]
    [InlineData(" END TRY BEGIN CATCH IF @@TRANCOUNT > 0 ROLLBACK; THROW; END CATCH;")]
    [InlineData(" END TRY BEGIN CATCH IF ERROR_NUMBER() = 1 THROW 50001, 'x', 1; ELSE BEGIN PRINT 'x'; THROW; END; END CATCH;")]
    public void A_catch_that_surely_raises_an_error_takes_none(string caught)
    {
        var run = Over(Tries + TwoColumns + caught, Declared1);

        Assert.Contains("HAR2105", Codes(run));
        Assert.Empty(Results(run.Expected()));
    }

    [Theory]
    [InlineData(" END TRY BEGIN CATCH RAISERROR('noted', 10, 1); END CATCH;")]
    [InlineData(" END TRY BEGIN CATCH IF ERROR_NUMBER() = 1 THROW; END CATCH;")]
    [InlineData(" END TRY BEGIN CATCH IF ERROR_NUMBER() = 1 RETURN; THROW; END CATCH;")]
    [InlineData(" END TRY BEGIN CATCH BEGIN TRY THROW 50001, 'x', 1; END TRY BEGIN CATCH PRINT 'x'; END CATCH; END CATCH;")]
    public void A_catch_that_may_raise_none_may_take_one(string caught)
    {
        var run = Over(Tries + TwoColumns + caught, Declared1);

        Assert.DoesNotContain("HAR2105", Codes(run));
        Assert.Equal("p1?", Arriving(run.Expected()));
    }

    [Theory]
    // The inner declaration's error (11537) is taken; its place is used.
    [InlineData("EXEC dbo.wide WITH RESULT SETS (" + Declared1 + ");", "", Declared1, "p1?")]
    [InlineData("EXEC dbo.wide WITH RESULT SETS (" + Declared1 + ");", Good, Declared2, "p1/p2 p2?")]
    // One set refused for the count (11535).
    [InlineData("EXEC dbo.two WITH RESULT SETS (" + Declared1 + ");", "", Declared1, "p1")]
    [InlineData("EXEC dbo.two WITH RESULT SETS (" + Declared1 + ");", "", Declared2, "p1")]
    [InlineData("EXEC dbo.two WITH RESULT SETS (" + Declared1 + ");", Good, Declared3, "p1 p2/p3 p3?")]
    // Two: one in the callee's TRY and one after it, and none from the third on (observed: 1 to 3 succeed, 4 with a good set after).
    [InlineData("EXEC dbo.tried WITH RESULT SETS (" + Declared1 + ");", "", Declared3, "p1")]
    [InlineData("EXEC dbo.tried WITH RESULT SETS (" + Declared1 + ");", Good, Declared4, "p1 p2/p3/p4 p3/p4? p4?")]
    [InlineData("EXEC dbo.three WITH RESULT SETS (" + Declared1 + ");", Good, Declared4, "p1 p2/p3/p4 p3/p4? p4?")]
    public void A_set_an_inner_declaration_refuses_uses_a_place_of_one_further_out(string call, string after, string declared, string arriving)
    {
        var run = Over(Tries + call + Ends + after, declared);

        Assert.DoesNotContain(run.Diagnostics, FailsFurtherOut);
        Assert.Equal(arriving, Arriving(run.Expected()));
    }

    [Theory]
    [InlineData("EXEC dbo.tried WITH RESULT SETS (" + Declared1 + ");", Declared4, "11536")]
    [InlineData("EXEC dbo.wide WITH RESULT SETS (" + Declared1 + ");", Declared2, "11536")]
    public void A_declaration_further_out_of_more_places_than_are_used_fails_every_call(string call, string declared, string error)
    {
        var run = Over(Tries + call + Ends, declared);

        Assert.Contains(error, Assert.Single(run.Diagnostics, FailsFurtherOut).Message, StringComparison.Ordinal);
        Assert.Empty(Results(run.Expected()));
    }

    [Theory]
    [InlineData("EXEC (N'SELECT ''a'' AS v');")]
    [InlineData("EXEC sp_executesql N'SELECT ''a'' AS v';")]
    [InlineData("DECLARE @s nvarchar(100) = N'SELECT 1 AS v'; EXEC (@s);")]
    public void Every_declared_set_over_a_callee_that_is_not_read_may_be_missing(string body) =>
        Assert.Equal("p1/p2? p2?", Arriving(Over(body, Declared2).Expected()));

    [Fact]
    public void A_declaration_further_out_over_a_call_that_is_not_read_is_not_said_to_fail()
    {
        var run = Over("EXEC (N'SELECT 1 AS v') WITH RESULT SETS (" + Declared1 + ");", Declared3);

        Assert.DoesNotContain("HAR2105", Codes(run));
        Assert.Equal("p1/p2/p3? p2/p3? p3?", Arriving(run.Expected()));
    }

    [Fact]
    public void A_refused_set_is_no_row_of_the_table_an_insert_exec_fills()
    {
        // Observed: under INSERT … EXEC the refused set stores nothing and the next one its rows.
        var run = InferProcedure.Inferred("dbo.p",
            ("q.sql", $"CREATE PROCEDURE dbo.q AS {Tries}{Good}{TwoColumns}{Ends}"),
            ("w.sql", $"CREATE PROCEDURE dbo.w AS EXEC dbo.q WITH RESULT SETS ((v varchar(10) NOT NULL));"),
            ("p.sql", "CREATE PROCEDURE dbo.p AS DECLARE @n TABLE (v varchar(100) NULL); INSERT @n EXEC dbo.w; SELECT n.v FROM @n AS n;"));

        Assert.DoesNotContain("HAR2105", Codes(run));
        Assert.Equal("v", Arriving(run.Expected()));
        Assert.False(Field(run.Expected(), "v").Nullable);
    }

    [Fact]
    public void The_reason_a_refused_set_may_be_missing_says_so()
    {
        var result = Assert.Single(Results(Over(Tries + TwoColumns + Ends, Declared1).Expected()));

        var because = Assert.Single(result.MissingBecause);
        Assert.Equal(IrNullRule.NotRun, because.Rule);
        Assert.Contains("refuse", because.Detail, StringComparison.Ordinal);
        Assert.Equal("rows, [] when SQL Server refuses a declared result set", IrResultText.Describe(result));
    }

    [Theory]
    [InlineData(Tries + Day + Ends, "(11538), which a CATCH may take")]
    [InlineData("SELECT CAST('20260101' AS date) AS v FROM dbo.one_row;", "fails, even with no rows (11538)")]
    public void A_warning_of_a_type_that_does_not_convert_says_whether_a_catch_may_take_the_error(string body, string says)
    {
        var run = InferProcedure.Inferred("dbo.p",
            ("one_row.sql", "CREATE TABLE dbo.one_row (id int NOT NULL);"),
            ("q.sql", $"CREATE PROCEDURE dbo.q AS {body}"),
            ("p.sql", $"CREATE PROCEDURE dbo.p AS EXEC dbo.q WITH RESULT SETS ({Number});"));

        Assert.Contains(says, Assert.Single(run.Diagnostics, d => d.Code.ToString() == "HAR2104").Message, StringComparison.Ordinal);
    }
}
