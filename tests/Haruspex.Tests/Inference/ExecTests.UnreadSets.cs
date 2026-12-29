using Haruspex.Diagnostics;
using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

// INSERT … EXEC of a procedure whose own call declares its sets, over a callee that isn't all read: what isn't read may send any number of sets,
// at any place. Observed: A_declaration_over_dynamic_sql_is_held_to_what_it_sends_under_insert_exec.
public partial class ExecTests
{
    private const string One = "(v varchar(10) NOT NULL)", Two = "(v varchar(10) NOT NULL), (v varchar(10) NOT NULL)", Wide = "(v varchar(10) NOT NULL, w varchar(10) NOT NULL)";
    private const string Dynamic = "EXEC (N'SELECT ''a'' AS v');", Read = "SELECT 'a' AS v;";

    private static Outcome<IrDocument> Declares(string sent, string declared, string call = "EXEC dbo.t_sent", string columns = "v varchar(100) NULL") => Run(
        ("t_sent", $"CREATE PROCEDURE dbo.t_sent AS {sent}"),
        ("t_middle", "CREATE PROCEDURE dbo.t_middle AS EXEC dbo.t_sent;"),
        ("t_caught", "CREATE PROCEDURE dbo.t_caught AS BEGIN TRY EXEC dbo.t_sent; END TRY BEGIN CATCH PRINT 'caught'; END CATCH;"),
        ("t_declares", $"CREATE PROCEDURE dbo.t_declares AS {call} WITH RESULT SETS {declared};"),
        ("p", $"CREATE PROCEDURE dbo.p AS DECLARE @n TABLE ({columns}); INSERT @n EXEC dbo.t_declares; SELECT n.v FROM @n AS n;"));

    [Theory]
    [InlineData(Dynamic, $"({One})")]
    [InlineData("EXEC (N'SELECT ''a'' AS v; SELECT ''b'' AS v');", $"({Two})")]
    [InlineData("EXEC sp_executesql N'SELECT ''a'' AS v';", $"({One})")]
    [InlineData(Read + " " + Dynamic, $"({Two})")]
    [InlineData(Dynamic + " " + Read, $"({Two})")]
    [InlineData("SELECT 'a' AS v, 'b' AS w; " + Dynamic, $"({One}, {Wide})")]
    [InlineData("IF DATEPART(year, GETDATE()) > 2000 EXEC (N'SELECT ''a'' AS v');", $"({One})")]
    [InlineData(Dynamic, "NONE")]
    public void A_declaration_is_not_said_to_fail_where_part_of_the_callee_is_not_read(string sent, string declared)
    {
        foreach (var call in new[] { "EXEC dbo.t_sent", "EXEC dbo.t_middle", "EXEC dbo.t_caught" })
        {
            var run = Declares(sent, declared, call);

            Assert.DoesNotContain("HAR2105", Codes(run));
            Assert.Single(Results(run.Expected()));
        }
    }

    [Theory]
    [InlineData(Dynamic)]
    [InlineData(Read + " " + Dynamic)]
    [InlineData("SELECT CAST(NULL AS varchar(10)) AS v; " + Dynamic)]
    public void A_declared_not_null_over_a_callee_not_all_read_may_be_null(string sent)
    {
        var run = Declares(sent, $"({Two})");

        Assert.True(Field(run.Expected(), "v").Nullable);
        Assert.DoesNotContain("HAR2104", Codes(run));
    }

    [Theory]
    [InlineData(Read + " " + Read + " " + Dynamic, $"({One})", "declares 1 result set, but dbo.t_sent returns at least 2, so every call fails (11535)")]
    [InlineData(Read + " " + Dynamic, "NONE", "declares 0 result sets, but dbo.t_sent returns at least 1, so every call fails (11535)")]
    public void A_declaration_of_fewer_sets_than_are_read_still_fails_every_call(string sent, string declared, string message)
    {
        var run = Declares(sent, declared);

        Assert.Contains(message, Assert.Single(run.Diagnostics, d => d.Code.ToString() == "HAR2105").Message, StringComparison.Ordinal);
        Assert.Empty(Results(run.Expected()));
    }

    [Fact]
    public void A_recursive_call_passes_on_that_part_of_it_is_not_read()
    {
        var run = Run(
            ("again", "CREATE PROCEDURE dbo.again @n int AS IF @n = 0 EXEC (N'SELECT ''a'' AS v'); ELSE EXEC dbo.again 0 WITH RESULT SETS ((v varchar(10) NOT NULL));"),
            ("p", "CREATE PROCEDURE dbo.p AS DECLARE @n TABLE (v varchar(100) NULL); INSERT @n EXEC dbo.again 1; SELECT n.v FROM @n AS n;"));

        Assert.DoesNotContain("HAR2105", Codes(run));
        Assert.True(Field(run.Expected(), "v").Nullable);
    }
}
