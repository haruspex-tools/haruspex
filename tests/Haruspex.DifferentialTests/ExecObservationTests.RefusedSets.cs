namespace Haruspex.DifferentialTests;

// A set that a WITH RESULT SETS refuses, whose error a TRY in the callee takes: the set doesn't arrive, the call goes on, and the set keeps its place among
// those a declaration counts. What Walker.Held rests on (decision 0276).
public partial class ExecObservationTests
{
    private const string Ends = " END TRY BEGIN CATCH PRINT 'taken'; END CATCH; ", Throws = " END TRY BEGIN CATCH THROW; END CATCH; ";
    private const string A = "SELECT 'a' AS v; ", B = "SELECT 'b' AS v; ", C = "SELECT 'c' AS v; ", Wide = "SELECT 'x' AS v, 'y' AS w; ", Day = "SELECT CAST('20260101' AS date) AS v; ";
    private const string P1 = "(p1 varchar(10) NULL)", P2 = P1 + ", (p2 varchar(10) NULL)", P3 = P2 + ", (p3 varchar(10) NULL)", P4 = P3 + ", (p4 varchar(10) NULL)";

    /// <summary>What a call that declares its sets gives, of a procedure whose body is <paramref name="body"/>.</summary>
    private async Task<string> Declaring(string body, string declared) => (await Run(
        [
            $"CREATE PROCEDURE dbo.obs_two_sets AS {A}{B}",
            $"CREATE PROCEDURE dbo.obs_wide AS {Wide}",
            $"CREATE PROCEDURE dbo.obs_tried AS BEGIN TRY {A}{B}{Ends}{C}",
            $"CREATE PROCEDURE dbo.obs_body AS {body}",
        ],
        $"EXEC dbo.obs_body WITH RESULT SETS ({declared});")).ToString();

    [Theory]
    [InlineData("BEGIN TRY " + Wide + Ends, P1, "")]
    [InlineData("BEGIN TRY EXEC dbo.obs_wide;" + Ends, P1, "")]
    [InlineData("BEGIN TRY " + Day + Ends, "(p1 int NULL)", "")]
    [InlineData("BEGIN TRY BEGIN TRY " + Wide + Throws + Ends, P1, "")]
    [InlineData("EXEC (N'BEGIN TRY SELECT ''x'' AS v, ''y'' AS w; END TRY BEGIN CATCH PRINT ''taken''; END CATCH');", P1, "")]
    [InlineData("BEGIN TRY " + Wide + Ends + B, P2, "p2: b")]
    [InlineData(A + "BEGIN TRY " + Wide + Ends, P2, "p1: a")]
    [InlineData("BEGIN TRY " + A + B + Ends, P1, "p1: a")]
    [InlineData("BEGIN TRY " + Wide + Ends, P2, " ! 11536")]
    [InlineData("BEGIN TRY " + Wide + Throws, P1, " ! 11537")]
    [InlineData("BEGIN TRY " + Wide + " END TRY BEGIN CATCH RAISERROR('failed', 16, 1); END CATCH;", P1, " ! 50000")]
    public async Task A_set_whose_error_the_callee_takes_does_not_arrive_and_keeps_its_place(string body, string declared, string expected) =>
        Assert.Equal(expected, await Declaring(body, declared));

    [Theory]
    [InlineData("dbo.obs_wide", "", P1, "")]
    [InlineData("dbo.obs_wide", C, P1, " ! 11535")]
    [InlineData("dbo.obs_wide", C, P2, "p2: c")]
    [InlineData("dbo.obs_two_sets", "", P2, "p1: a")]
    [InlineData("dbo.obs_two_sets", "", P3, "p1: a ! 11536")]
    [InlineData("dbo.obs_two_sets", C, P2, "p1: a ! 11535")]
    [InlineData("dbo.obs_two_sets", C, P3, "p1: a | p3: c")]
    // Two sets past the one declared: one inside the callee's TRY, and one after it, whose error the caller takes.
    [InlineData("dbo.obs_tried", "", P3, "p1: a")]
    [InlineData("dbo.obs_tried", "", P4, "p1: a ! 11536")]
    [InlineData("dbo.obs_tried", C, P3, "p1: a ! 11535")]
    [InlineData("dbo.obs_tried", C, P4, "p1: a | p4: c")]
    public async Task A_set_that_an_inner_declaration_refuses_uses_a_place_of_the_one_further_out(string callee, string after, string declared, string expected) =>
        Assert.Equal(expected, await Declaring($"BEGIN TRY EXEC {callee} WITH RESULT SETS ({P1});{Ends}{after}", declared));

    [Fact]
    public async Task A_refused_set_stores_no_row_under_insert_exec_and_the_next_one_does()
    {
        string[] setup = [
            $"CREATE PROCEDURE dbo.obs_body AS BEGIN TRY {Wide}{Ends}{B}",
            $"CREATE PROCEDURE dbo.obs_declares AS EXEC dbo.obs_body WITH RESULT SETS ({P2});",
        ];

        Assert.Equal("v: b", (await Run(setup, "CREATE TABLE #obs_t (v varchar(10) NULL); INSERT #obs_t EXEC dbo.obs_declares; SELECT t.v FROM #obs_t AS t;")).ToString());
    }

    private const string PlaceUsed = "BEGIN TRY EXEC (N'SELECT 1 AS a, 2 AS b') WITH RESULT SETS ((x int NULL));" + Ends;

    [Theory]
    [InlineData("(j nvarchar(max) NULL)")]
    [InlineData("(j nvarchar(max) NULL)", "(j nvarchar(max) NULL), (k nvarchar(max) NULL)")]
    public async Task Declared_results_say_what_arrives_and_not_the_places_used_before_it(string declared, string? further = null)
    {
        // Called directly, dbo.obs_body returns the one JSON document. The set refused before it used the first place, so the JSON is one set too many.
        string[] setup = [
            $"CREATE PROCEDURE dbo.obs_body AS {PlaceUsed}BEGIN TRY SELECT 1 AS a FOR JSON PATH; {Ends}",
            $"CREATE PROCEDURE dbo.obs_declares AS EXEC dbo.obs_body WITH RESULT SETS ({declared});",
        ];

        Assert.Equal("", (await Run(setup, further is null ? "EXEC dbo.obs_declares;" : $"EXEC dbo.obs_declares WITH RESULT SETS ({further});")).ToString());
    }

    [Fact]
    public async Task A_place_used_in_the_callee_puts_a_null_into_the_next_one_declared_not_null()
    {
        // The rounded set arrives first when dbo.obs_body is called directly, and second under the declaration, whose NOT NULL the server doesn't check there (decision 0268).
        string[] setup = [
            "CREATE TABLE dbo.obs_item (fine decimal(20,10) NOT NULL, coarse decimal(38,5) NOT NULL); INSERT dbo.obs_item VALUES (0.0000000001, 1);",
            $"""
            CREATE PROCEDURE dbo.obs_body AS {PlaceUsed}
            BEGIN TRY EXEC (N'SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; SET NUMERIC_ROUNDABORT ON; SELECT i.fine AS v FROM dbo.obs_item AS i UNION ALL SELECT i.coarse FROM dbo.obs_item AS i');{Ends}
            BEGIN TRY SELECT i.coarse AS v FROM dbo.obs_item AS i;{Ends}
            """,
        ];

        Assert.Equal(
            "seen: 1 null of 2",
            (await Run(setup, """
                CREATE TABLE #obs_t (v decimal(38,5) NULL);
                INSERT #obs_t EXEC (N'EXEC dbo.obs_body WITH RESULT SETS ((v decimal(38,5) NOT NULL), (w decimal(38,5) NOT NULL))');
                SELECT CONCAT(COUNT(*) - COUNT(t.v), ' null of ', COUNT(*)) AS seen FROM #obs_t AS t;
                """)).ToString());
    }
}
