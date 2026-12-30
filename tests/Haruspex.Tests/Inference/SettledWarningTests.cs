using Haruspex.Diagnostics;
using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>
/// Which warnings a text read more than once gives: a loop, a statement that assigns what it reads, a recursive CTE, function or procedure is read again until what
/// is assumed of it holds, and only that reading's warnings are given (<c>WarningLog</c>, decision 0282). Observed:
/// <c>A_path_that_only_a_later_pass_finds_has_a_value</c>, <c>A_recursive_call_sends_as_many_sets_as_it_declares</c>.
/// </summary>
public class SettledWarningTests
{
    private const string TwoOfOne = "EXEC dbo.one WITH RESULT SETS (" + Set + ", " + Set + ");";
    private const string A = "(SELECT 1 AS a FOR JSON PATH, WITHOUT_ARRAY_WRAPPER)", B = "(SELECT 'x' AS b FOR JSON PATH, WITHOUT_ARRAY_WRAPPER)";
    private const string ReadsB = "CREATE FUNCTION dbo.reads_b (@j nvarchar(max)) RETURNS TABLE AS RETURN SELECT JSON_VALUE(@j, '$.b') AS v;";
    private const string Set = "(v varchar(10) NULL)";

    private static Outcome<IrDocument> Run(params string[] objects) => InferProcedure.Inferred("*.*", [.. objects.Select((sql, i) => ($"{i}.sql", sql))]);

    private static string[] Codes(params string[] objects) => [.. Run(objects).Diagnostics.Select(d => d.Code.ToString()).Where(c => c is "HAR2102" or "HAR2104" or "HAR2105" or "HAR2106")];

    [Theory]
    [InlineData("WHILE @i < 3 BEGIN SET @x = JSON_VALUE(@j, '$.b'); SET @j = " + B + "; SET @i += 1; END;")]
    [InlineData("WHILE @i < 3 BEGIN SET @x = (SELECT r.v FROM dbo.reads_b(@j) AS r); SET @j = " + B + "; SET @i += 1; END;")]
    [InlineData("WHILE @i < 3 BEGIN SET @i += 1; IF @i = 1 CONTINUE; SET @x = JSON_VALUE(@j, '$.b'); SET @j = " + B + "; END;")]
    [InlineData("SELECT @x = JSON_VALUE(@j, '$.b'), @j = " + B + " FROM (VALUES (1), (2)) AS q(n);")]
    public void A_path_that_a_later_pass_finds_is_not_said_never_to_be_there(string body) =>
        Assert.Empty(Codes(ReadsB, $"CREATE PROCEDURE dbo.p AS DECLARE @j nvarchar(max) = {A}, @i int = 0, @x nvarchar(50); {body} SELECT @x AS x;"));

    [Fact]
    public void A_path_that_a_later_level_of_a_recursive_cte_finds_is_not_said_never_to_be_there() => Assert.Empty(Codes($"""
        CREATE PROCEDURE dbo.p AS
        WITH c AS (SELECT 1 AS n, {A} AS j, CAST(NULL AS nvarchar(4000)) AS x
            UNION ALL SELECT c.n + 1, {B}, JSON_VALUE(c.j, '$.b') FROM c WHERE c.n < 3)
        SELECT c.n, c.x FROM c;
        """));

    [Theory]
    [InlineData("WHILE @i < 3 BEGIN SET @x = JSON_VALUE(@j, '$.c'); SET @j = " + B + "; SET @i += 1; END;")]
    [InlineData("WHILE @i < 3 BEGIN SET @x = (SELECT v.v FROM dbo.reads_c AS v); SET @j = " + B + "; SET @i += 1; END;")]
    [InlineData("WHILE @i < 3 BEGIN SET @x = dbo.scalar_c(); SET @j = " + B + "; SET @i += 1; END;")]
    [InlineData("WHILE @i < 3 BEGIN SET @x = (SELECT r.v FROM dbo.table_c() AS r); SET @j = " + B + "; SET @i += 1; END;")]
    [InlineData("WHILE @i < 3 BEGIN EXEC dbo.runs_c; SET @j = " + B + "; SET @i += 1; END;")]
    [InlineData("SELECT @x = JSON_VALUE(@j, '$.c'), @j = " + B + " FROM (VALUES (1), (2)) AS q(n);")]
    public void A_path_that_no_pass_finds_is_warned_of_once_wherever_it_is_read(string body)
    {
        // Only what the procedure reads: each object that reads such a path is warned of by itself too.
        (string Name, string Sql)[] readers =
        [
            ("reads_c", $"CREATE VIEW dbo.reads_c AS SELECT JSON_VALUE({A}, '$.c') AS v;"),
            ("scalar_c", $"CREATE FUNCTION dbo.scalar_c () RETURNS nvarchar(50) AS BEGIN RETURN JSON_VALUE({A}, '$.c'); END;"),
            ("table_c", $"CREATE FUNCTION dbo.table_c () RETURNS TABLE AS RETURN SELECT JSON_VALUE({A}, '$.c') AS v;"),
            ("runs_c", $"CREATE PROCEDURE dbo.runs_c AS DECLARE @y nvarchar(50) = JSON_VALUE({A}, '$.c');"),
        ];

        Assert.Equal(["HAR2102"], Codes(
        [
            .. readers.Where(r => body.Contains($"dbo.{r.Name}", StringComparison.Ordinal)).Select(r => r.Sql),
            $"CREATE PROCEDURE dbo.p AS DECLARE @j nvarchar(max) = {A}, @i int = 0, @x nvarchar(50); {body} SELECT @x AS x;",
        ]));
    }

    [Theory]
    [InlineData("IF @n = 1 BEGIN EXEC dbo.p 0 WITH RESULT SETS (" + Set + "); SELECT 'b' AS v; RETURN; END; EXEC dbo.p 1 WITH RESULT SETS (" + Set + ", " + Set + ");")]
    [InlineData("IF @n = 1 BEGIN EXEC dbo.p 0; SELECT 'b' AS v, 'c' AS w; RETURN; END; EXEC dbo.p 1 WITH RESULT SETS (" + Set + ", (v varchar(10) NULL, w varchar(10) NULL));")]
    public void A_recursive_procedure_that_sends_the_declared_sets_a_level_down_is_not_said_to_fail(string body) =>
        Assert.Empty(Codes($"CREATE PROCEDURE dbo.p @n int AS IF @n = 0 BEGIN SELECT 'a' AS v; RETURN; END; {body}"));

    [Fact]
    public void A_recursion_inside_another_waits_for_the_outer_one_to_settle() => Assert.Empty(Codes(
        "CREATE PROCEDURE dbo.p @n int AS IF @n = 0 BEGIN SELECT 'a' AS v; RETURN; END; IF @n = 1 BEGIN EXEC dbo.p 0; SELECT 'b' AS v; RETURN; END; EXEC dbo.q @n;",
        $"CREATE PROCEDURE dbo.q @n int AS IF @n = 5 BEGIN EXEC dbo.q 6; RETURN; END; IF @n = 6 BEGIN EXEC dbo.p 1 WITH RESULT SETS ({Set}, {Set}); RETURN; END; EXEC dbo.p 0;"));

    [Fact]
    public void A_recursive_procedure_that_never_sends_the_declared_sets_is_said_to_fail() => Assert.Equal(["HAR2105"], Codes(
        $"CREATE PROCEDURE dbo.p @n int AS IF @n = 0 BEGIN SELECT 'a' AS v; RETURN; END; EXEC dbo.p 0 WITH RESULT SETS ({Set}, {Set}, {Set});"));

    [Fact]
    public void A_procedure_read_in_an_early_walk_of_its_caller_keeps_its_warnings() => Assert.Equal(["HAR2105"], Codes(
        "CREATE PROCEDURE dbo.one AS SELECT 'a' AS v;",
        $"CREATE PROCEDURE dbo.fails AS EXEC dbo.one WITH RESULT SETS ({Set}, {Set});",
        "CREATE PROCEDURE dbo.p @n int AS IF @n = 0 BEGIN SELECT 'a' AS v; RETURN; END; IF @n = 1 EXEC dbo.fails; EXEC dbo.p 0;"));

    [Fact]
    public void A_loop_that_is_not_read_to_its_end_keeps_the_warnings_that_stay_true() =>

        // The loop returns a set, so it is read once only. That a column has no name is true whatever a later pass finds; that a path finds nothing need not be.
        Assert.Equal(["HAR2106"], Codes($"CREATE PROCEDURE dbo.p AS DECLARE @j nvarchar(max) = {A}, @i int = 0; WHILE @i < 3 BEGIN SELECT JSON_VALUE(@j, '$.b'); SET @j = {B}; SET @i += 1; END;"));

    [Theory]
    [InlineData("WHILE @n < 3 BEGIN SET @n += 1; IF @n = 2 " + TwoOfOne + " END;", true)]
    [InlineData("WHILE @n < 3 BEGIN SET @n += 1; IF @n = 2 " + TwoOfOne + " SELECT 1 AS a; END;", false)]
    [InlineData("WHILE @n < 3 BEGIN SET @n += 1; IF @n = 2 " + TwoOfOne + " EXEC (N'SELECT 1 AS a'); END;", false)]
    [InlineData("IF @n = 0 RETURN; IF @n = 1 " + TwoOfOne + " EXEC dbo.p 0; SELECT 'b' AS v;", false)]
    public void A_call_that_always_fails_is_not_warned_of_in_a_loop_or_a_recursion_that_makes_the_results_unknown(string body, bool warned) =>
        Assert.Equal(warned, Codes("CREATE PROCEDURE dbo.one AS SELECT 'a' AS v;", $"CREATE PROCEDURE dbo.p @n int AS {body}").Contains("HAR2105"));

    [Theory]
    [InlineData("again: SET @x = JSON_VALUE(@j, '$.b'); SET @j = " + B + "; SET @i += 1; IF @i < 3 GOTO again;")]
    [InlineData("again: SET @x = JSON_VALUE(@j, '$.b'); EXEC (N'PRINT 1'); SET @j = " + B + "; SET @i += 1; IF @i < 3 GOTO again;")]
    [InlineData("again: IF @i = 1 SET @x = (SELECT r.v FROM dbo.reads_b(@j) AS r); SET @j = " + B + "; SET @i += 1; IF @i < 3 BEGIN PRINT 'x'; GOTO again; END;")]
    public void A_path_that_a_jump_back_reads_again_is_not_said_never_to_be_there(string body) => Assert.Empty(Codes(
        ReadsB,
        $"CREATE PROCEDURE dbo.p AS DECLARE @j nvarchar(max) = {A}, @i int = 0, @x nvarchar(50); {body} SELECT @x AS x;"));

    [Fact]
    public void A_function_that_jumps_back_is_not_said_never_to_find_a_path() => Assert.Empty(Codes(
        $"CREATE FUNCTION dbo.f () RETURNS @r TABLE (v nvarchar(50) NULL) AS BEGIN DECLARE @j nvarchar(max) = {A}, @i int = 0; again: INSERT @r SELECT JSON_VALUE(@j, '$.b'); SET @j = {B}; SET @i += 1; IF @i < 3 GOTO again; RETURN; END;",
        $"CREATE FUNCTION dbo.s () RETURNS nvarchar(50) AS BEGIN DECLARE @j nvarchar(max) = {A}, @i int = 0, @x nvarchar(50); again: SET @x = JSON_VALUE(@j, '$.b'); SET @j = {B}; SET @i += 1; IF @i < 3 GOTO again; RETURN @x; END;",
        "CREATE PROCEDURE dbo.p AS SELECT f.v, dbo.s() AS s FROM dbo.f() AS f;"));

    // Whatever comes back to a label, dbo.one sends one set and @j has no key c. The body is read once, so which warnings of it stay true isn't known.
    [Theory]
    [InlineData("again: " + TwoOfOne + " IF @i < 3 GOTO again;", null)]
    [InlineData("again: SET @x = JSON_VALUE(@j, '$.c'); IF @i < 3 GOTO again;", null)]
    [InlineData("IF @i = 0 GOTO done; " + TwoOfOne + " done:", "HAR2105")]
    [InlineData("SET @x = JSON_VALUE(@j, '$.c'); IF @i = 0 GOTO done; SET @i = 1; done:", "HAR2102")]
    public void Only_a_body_with_no_jump_back_is_warned_of_what_never_happens(string body, string? code) => Assert.Equal(code is null ? [] : [code], Codes(
        "CREATE PROCEDURE dbo.one AS SELECT 'a' AS v;",
        $"CREATE PROCEDURE dbo.p AS DECLARE @j nvarchar(max) = {A}, @i int = 0, @x nvarchar(50); {body} SELECT @x AS x;"));

    [Fact]
    public void A_recursion_that_never_settles_is_not_said_to_fail() => Assert.Empty(Codes(
        $"CREATE PROCEDURE dbo.p @n int AS IF @n = 0 BEGIN SELECT 'a' AS v; RETURN; END; IF @n = 1 BEGIN EXEC dbo.p 0 WITH RESULT SETS ({Set}, {Set}, {Set}); RETURN; END; EXEC dbo.p 0; SELECT 'b' AS v;"));
}
