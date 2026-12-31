using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What happens to a JSON parameter passed whole to a procedure or a function of the project, observed and kept as tests: what a
/// caller's schema taken from its callee's rests on (decision 0181, as amended on 8 Dec 2026). A callee's strict read fails the caller's
/// call only where the call runs and the read runs inside it, so each link of that chain has a case of its own; a function's call,
/// or a read inside it, may be skipped by the optimiser where its value isn't needed. Observed on SQL Server 2025 RTM-CU10, at
/// compatibility levels 160 and 170 alike.
/// </summary>
public class CalleeReadObservationTests(SqlServerFixture server)
{
    /// <summary>The callee: rows of <c>OPENJSON … WITH</c>, a strict <c>sku</c> and a lax <c>qty</c>.</summary>
    private const string PlaceLines = """
        CREATE PROCEDURE dbo.obs_place_lines @lines nvarchar(max) AS
        SELECT sku, qty FROM OPENJSON(@lines) WITH (sku varchar(20) 'strict $.sku', qty int '$.qty');
        """;

    /// <summary>A caller of the parameters <c>@order</c> and <c>@f</c> whose body is <paramref name="body"/>.</summary>
    private static string Caller(string body) => $"""
        CREATE PROCEDURE dbo.obs_caller @order nvarchar(max), @f bit AS
        {body}
        """;

    private async Task<int?> Error(string[] setup, string order) =>
        (await ObservedCall.Run(server, setup, $"EXEC dbo.obs_caller @order = N'{order}', @f = 0;")).Error;

    /// <summary>
    /// A parameter passed whole reaches the callee unchanged, however it is passed: by name, by place, through a procedure between,
    /// or by <c>INSERT … EXEC</c>. A strict key the callee doesn't find, and a key only the callee reads whose value doesn't convert,
    /// fail the caller's call; a key no one reads is lost without an error.
    /// </summary>
    [Theory]
    [InlineData("EXEC dbo.obs_place_lines @lines = @order;", "[{\"qty\":1}]", 13608)]
    [InlineData("EXEC dbo.obs_place_lines @order;", "[{\"qty\":1}]", 13608)]
    [InlineData("EXEC dbo.obs_middle @lines = @order;", "[{\"qty\":1}]", 13608)]
    [InlineData("DECLARE @t TABLE (sku varchar(20), qty int); INSERT @t EXEC dbo.obs_place_lines @lines = @order;", "[{\"qty\":1}]", 13608)]
    [InlineData("DECLARE @rc int; EXEC @rc = dbo.obs_place_lines @LINES = @order;", "[{\"qty\":1}]", 13608)]
    [InlineData("EXEC dbo.obs_place_lines @lines = @order;", "[{\"sku\":\"a\",\"qty\":\"x\"}]", 245)]
    [InlineData("EXEC dbo.obs_place_lines @lines = @order;", "[{\"sku\":\"a\",\"colour\":\"red\"}]", null)]
    [InlineData("EXEC dbo.obs_place_lines @lines = @order;", "3", 13609)]
    public async Task A_parameter_passed_whole_is_read_by_the_callee_and_its_failures_fail_the_caller(string body, string order, int? error) =>
        Assert.Equal(error, await Error(
            [PlaceLines, "CREATE PROCEDURE dbo.obs_middle @lines nvarchar(max) AS EXEC dbo.obs_place_lines @lines = @lines;", Caller(body)],
            order));

    /// <summary>
    /// Each link of a strict read's chain must run for it to fail the caller: a call in a branch not taken, a call inside
    /// <c>TRY</c> (below), a call after the caller's <c>SET ROWCOUNT</c> (which stops the callee's
    /// rows too), and a callee whose own strict read is in a branch not taken. None fails.
    /// </summary>
    [Theory]
    [InlineData("IF @f = 1 EXEC dbo.obs_place_lines @lines = @order;")]
    [InlineData("SET ROWCOUNT 1; EXEC dbo.obs_place_lines @lines = @order;")]
    [InlineData("EXEC dbo.obs_branchy @lines = @order, @f = @f;")]
    public async Task A_strict_read_of_a_callee_fails_nothing_where_any_link_may_not_run(string body) =>
        Assert.Null(await Error(
            [
                PlaceLines,
                """
                CREATE PROCEDURE dbo.obs_branchy @lines nvarchar(max), @f bit AS
                IF @f = 1 SELECT sku FROM OPENJSON(@lines) WITH (sku varchar(20) 'strict $.sku');
                """,
                Caller(body),
            ],
            "[{\"sku\":\"a\"},{\"qty\":1}]"));

    /// <summary>
    /// A call inside <c>TRY</c> fails, but its <c>CATCH</c> takes the error, so the caller may handle it. (The test's own transaction
    /// can't then commit, 3998, which a caller outside one doesn't meet.)
    /// </summary>
    [Fact]
    public async Task A_call_inside_try_is_caught_by_its_catch()
    {
        var outcome = await ObservedCall.Run(
            server,
            [PlaceLines, Caller("BEGIN TRY EXEC dbo.obs_place_lines @lines = @order; END TRY BEGIN CATCH SELECT ERROR_NUMBER() AS caught; END CATCH;")],
            "EXEC dbo.obs_caller @order = N'[{\"qty\":1}]', @f = 0;");

        Assert.Equal("caught: 13608", outcome.Sets[^1]);
    }

    /// <summary>Passed as <c>OUTPUT</c>, the parameter holds what the callee sets it to after the call.</summary>
    [Fact]
    public async Task A_parameter_passed_as_output_may_be_replaced_by_the_callee()
    {
        var outcome = await ObservedCall.Run(
            server,
            [
                "CREATE PROCEDURE dbo.obs_changes @lines nvarchar(max) OUTPUT AS SET @lines = N'{\"changed\":1}';",
                Caller("EXEC dbo.obs_changes @lines = @order OUTPUT; SELECT @order AS after;"),
            ],
            "EXEC dbo.obs_caller @order = N'{\"a\":1}', @f = 0;");

        Assert.Equal(["after: {\"changed\":1}"], outcome.Sets);
    }

    /// <summary>A caller of a procedure that isn't there is created, and every call of it fails (2812).</summary>
    [Fact]
    public async Task A_callee_missing_when_the_caller_is_created_fails_every_call() =>
        Assert.Equal(2812, await Error([Caller("EXEC dbo.obs_not_yet @lines = @order;")], "[]"));

    /// <summary>
    /// What the callee sees of the caller's text, by the two parameters' types: <c>nvarchar</c> to <c>varchar</c> replaces a character
    /// outside the code page, in a key as in a value; <c>varchar</c> to <c>nvarchar</c> keeps it; a string to <c>json</c> is parsed,
    /// keeping the first of two keys; <c>json</c> to a string fails every call (257); a shorter string is cut without an error, and the
    /// cut text isn't JSON.
    /// </summary>
    [Theory]
    [InlineData("nvarchar(max)", "varchar(max)", "{\"Ω\":\"Ω\"}", "seen: {\"O\":\"O\"}")]
    [InlineData("varchar(max)", "nvarchar(max)", "{\"a\":\"é\"}", "seen: {\"a\":\"é\"}")]
    [InlineData("nvarchar(max)", "json", "{ \"a\" : 1, \"a\" : 2 }", "seen: {\"a\":1}")]
    [InlineData("nvarchar(max)", "json", "{\"Ω\":1}", "seen: {\"Ω\":1}")]
    [InlineData("json", "nvarchar(max)", "{\"a\":1}", " ! 257")]
    [InlineData("nvarchar(max)", "nvarchar(8)", "{\"a\":\"xyz\"}", "seen: {\"a\":\"xy")]
    public async Task A_callee_s_parameter_type_decides_what_text_it_sees(string caller, string callee, string order, string outcome)
    {
        await server.NeedsAnyInAsync($"@order {caller}, @lines {callee}");
        Assert.Equal(outcome, (await ObservedCall.Run(
            server,
            [
                $"CREATE PROCEDURE dbo.obs_echo @lines {callee} AS SELECT CONVERT(nvarchar(max), @lines) AS seen;",
                $"CREATE PROCEDURE dbo.obs_typed @order {caller} AS EXEC dbo.obs_echo @lines = @order;",
            ],
            $"DECLARE @o {caller} = N'{order}'; EXEC dbo.obs_typed @order = @o;")).ToString());
    }

    /// <summary>A cut text isn't JSON, so a read of it fails (13609): a shorter callee only moves a failure, never a key.</summary>
    [Fact]
    public async Task A_text_cut_by_a_shorter_callee_fails_its_read() =>
        Assert.Equal(13609, (await ObservedCall.Run(
            server,
            [
                "CREATE PROCEDURE dbo.obs_short @lines nvarchar(12) AS SELECT sku FROM OPENJSON(@lines) WITH (sku nvarchar(20) '$.sku');",
                Caller("EXEC dbo.obs_short @lines = @order;"),
            ],
            "EXEC dbo.obs_caller @order = N'{\"sku\":\"abcdefghij\"}', @f = 0;")).Error);

    /// <summary>A callee of <c>json</c> keeps the first of two keys, as a read of text does, and fails on none.</summary>
    [Fact]
    public async Task A_json_callee_takes_a_duplicate_key_as_a_read_of_text_does()
    {
        await server.NeedsAsync(ServerFeature.JsonType);
        Assert.Equal("sku: a", (await ObservedCall.Run(
            server,
            [
                "CREATE PROCEDURE dbo.obs_json @lines json AS SELECT sku FROM OPENJSON(@lines) WITH (sku varchar(20) 'strict $.sku');",
                Caller("EXEC dbo.obs_json @lines = @order;"),
            ],
            "EXEC dbo.obs_caller @order = N'{\"sku\":\"a\",\"sku\":\"b\"}', @f = 0;")).ToString());
    }

    /// <summary>A procedure that passes its parameter to itself reads it at each depth, and fails at the first.</summary>
    [Fact]
    public async Task A_recursive_call_reads_the_parameter_at_each_depth() =>
        Assert.Equal(13608, (await ObservedCall.Run(
            server,
            [
                """
                CREATE PROCEDURE dbo.obs_recursive @order nvarchar(max), @depth int AS
                SELECT sku FROM OPENJSON(@order) WITH (sku varchar(20) 'strict $.sku');
                IF @depth > 0 BEGIN DECLARE @d int = @depth - 1; EXEC dbo.obs_recursive @order = @order, @depth = @d; END
                """,
            ],
            "EXEC dbo.obs_recursive @order = N'[{\"qty\":1}]', @depth = 2;")).Error);

    // ---- functions -----------------------------------------------------------------------------------------------------

    /// <summary>The functions: scalar, inlined or not; inline and multi-statement table-valued.</summary>
    private static readonly string[] Functions =
    [
        "CREATE TABLE dbo.obs_one (id int); INSERT dbo.obs_one VALUES (1);",
        "CREATE TABLE dbo.obs_none (id int);",
        "CREATE FUNCTION dbo.obs_count (@lines nvarchar(max)) RETURNS int AS BEGIN RETURN (SELECT COUNT(*) FROM OPENJSON(@lines) WITH (sku varchar(20) 'strict $.sku')); END",
        "CREATE FUNCTION dbo.obs_sku (@line nvarchar(max)) RETURNS varchar(20) AS BEGIN RETURN JSON_VALUE(@line, 'strict $.sku'); END",
        "CREATE FUNCTION dbo.obs_sku_off (@line nvarchar(max)) RETURNS varchar(20) WITH INLINE = OFF AS BEGIN RETURN JSON_VALUE(@line, 'strict $.sku'); END",
        "CREATE FUNCTION dbo.obs_unused (@line nvarchar(max)) RETURNS int AS BEGIN DECLARE @s varchar(20) = JSON_VALUE(@line, 'strict $.sku'); RETURN 1; END",
        "CREATE FUNCTION dbo.obs_unused_off (@line nvarchar(max)) RETURNS int WITH INLINE = OFF AS BEGIN DECLARE @s varchar(20) = JSON_VALUE(@line, 'strict $.sku'); RETURN 1; END",
        "CREATE FUNCTION dbo.obs_if_return (@line nvarchar(max), @g bit) RETURNS varchar(20) AS BEGIN IF @g = 1 RETURN JSON_VALUE(@line, 'strict $.sku'); RETURN NULL; END",
        "CREATE FUNCTION dbo.obs_lines (@lines nvarchar(max)) RETURNS TABLE AS RETURN SELECT sku, qty FROM OPENJSON(@lines) WITH (sku varchar(20) 'strict $.sku', qty int '$.qty')",
        "CREATE FUNCTION dbo.obs_value (@line nvarchar(max)) RETURNS TABLE AS RETURN SELECT JSON_VALUE(@line, 'strict $.sku') AS sku",
        "CREATE FUNCTION dbo.obs_count_having (@lines nvarchar(max), @g bit) RETURNS TABLE AS RETURN SELECT COUNT(*) AS n FROM OPENJSON(@lines) WITH (sku varchar(20) 'strict $.sku') HAVING @g = 1",
        """
        CREATE FUNCTION dbo.obs_ms (@lines nvarchar(max)) RETURNS @t TABLE (sku varchar(20)) AS
        BEGIN DECLARE @s varchar(20) = JSON_VALUE(@lines, 'strict $[0].sku'); INSERT @t SELECT sku FROM OPENJSON(@lines) WITH (sku varchar(20) 'strict $.sku'); RETURN; END
        """,
        "CREATE FUNCTION dbo.obs_outer (@o nvarchar(max)) RETURNS int AS BEGIN RETURN dbo.obs_count(@o); END",
    ];

    private async Task<int?> FunctionError(string batch) => (await ObservedCall.Run(server, Functions, batch)).Error;

    /// <summary>
    /// A scalar function's call runs where its value is the whole value of <c>SET</c>, a <c>DECLARE</c>, a select list with no
    /// <c>FROM</c>, or <c>RETURN</c>, and a strict read in its <c>RETURN</c> fails the caller there; so does a table function as the
    /// only source of a query, whose <c>OPENJSON … WITH</c> strict columns are read whether selected or not.
    /// </summary>
    [Theory]
    [InlineData("SELECT dbo.obs_count(@p) AS n;")]
    [InlineData("DECLARE @n int; SET @n = dbo.obs_count(@p);")]
    [InlineData("DECLARE @n int = dbo.obs_count(@p);")]
    [InlineData("DECLARE @n int; SELECT @n = dbo.obs_count(@p);")]
    [InlineData("SELECT dbo.obs_outer(@p) AS n;")]
    [InlineData("SELECT * FROM dbo.obs_lines(@p);")]
    [InlineData("SELECT COUNT(*) AS n FROM dbo.obs_lines(@p);")]
    [InlineData("SELECT qty FROM dbo.obs_lines(@p);")]
    [InlineData("SELECT * FROM dbo.obs_ms(@p);")]
    [InlineData("DECLARE @s varchar(20) = dbo.obs_sku(JSON_QUERY(@p, '$[0]'));")]
    public async Task A_function_whose_value_is_needed_runs_its_strict_read(string statement) =>
        Assert.Equal(13608, await FunctionError($"DECLARE @p nvarchar(max) = N'[{{\"qty\":1}}]'; {statement}"));

    /// <summary>
    /// A scalar function's call is skipped wherever its value isn't needed, inlined or not: a column not selected, a <c>WHERE</c>
    /// that keeps no row, <c>TOP (0)</c>, a <c>CASE</c> branch not taken, <c>ISNULL</c>'s second argument, <c>EXISTS</c>. A strict
    /// read in a <c>RETURN</c> under <c>IF</c> doesn't run where the branch isn't taken. An inline table function's select-list
    /// <c>JSON_VALUE</c> is skipped where its column isn't read, and its rows under <c>TOP (0)</c>, <c>WHERE 1 = 0</c> or a join to
    /// an empty table.
    /// </summary>
    [Theory]
    [InlineData("SELECT id FROM (SELECT id, dbo.obs_count(@p) AS c FROM dbo.obs_one) AS d;")]
    [InlineData("SELECT dbo.obs_count(@p) AS n FROM dbo.obs_one WHERE 1 = 0;")]
    [InlineData("SELECT TOP (0) dbo.obs_count(@p) AS n;")]
    [InlineData("SELECT CASE WHEN @g = 1 THEN dbo.obs_count(@p) END AS n;")]
    [InlineData("SELECT ISNULL(1, dbo.obs_count(@p)) AS n;")]
    [InlineData("IF EXISTS (SELECT dbo.obs_count(@p)) SELECT 1 AS yes;")]
    [InlineData("SELECT id FROM (SELECT id, dbo.obs_sku(@o) AS c FROM dbo.obs_one) AS d;")]
    [InlineData("SELECT id FROM (SELECT id, dbo.obs_sku_off(@o) AS c FROM dbo.obs_one) AS d;")]
    [InlineData("SELECT dbo.obs_if_return(@o, @g) AS s;")]
    [InlineData("SELECT 1 AS x FROM dbo.obs_value(@o);")]
    [InlineData("SELECT COUNT(*) AS n FROM dbo.obs_value(@o);")]
    [InlineData("SELECT TOP (0) * FROM dbo.obs_lines(@p);")]
    [InlineData("SELECT * FROM dbo.obs_lines(@p) WHERE 1 = 0;")]
    [InlineData("SELECT l.sku FROM dbo.obs_none AS n CROSS JOIN dbo.obs_lines(@p) AS l;")]
    [InlineData("IF @g = 1 SELECT * FROM dbo.obs_ms(@p);")]
    public async Task A_function_whose_value_isn_t_needed_is_skipped(string statement) =>
        Assert.Null(await FunctionError($"DECLARE @p nvarchar(max) = N'[{{\"qty\":1}}]', @o nvarchar(max) = N'{{\"qty\":1}}', @g bit = 0; {statement}"));

    /// <summary>
    /// Inside an inlined scalar function, a strict read whose variable doesn't reach its <c>RETURN</c> is skipped where the caller
    /// selects the call, and runs where the caller sets a variable from it, or where the function isn't inlined: whether it runs
    /// depends on the caller. A multi-statement table function's body runs its every statement whenever it is read.
    /// </summary>
    [Theory]
    [InlineData("SELECT dbo.obs_unused(@o) AS n;", null)]
    [InlineData("DECLARE @n int; SET @n = dbo.obs_unused(@o);", 13608)]
    [InlineData("SELECT dbo.obs_unused_off(@o) AS n;", 13608)]
    [InlineData("SELECT * FROM dbo.obs_ms(N'[{\"qty\":1}]') WHERE 1 = 0;", 13608)]
    [InlineData("SELECT COUNT(*) AS n FROM dbo.obs_ms(N'[{\"qty\":1}]') HAVING 1 = 0;", 13608)]
    public async Task A_read_inside_a_function_whose_result_isn_t_needed_may_be_skipped(string statement, int? error) =>
        Assert.Equal(error, await FunctionError($"DECLARE @o nvarchar(max) = N'{{\"qty\":1}}'; {statement}"));

    /// <summary>
    /// A <c>HAVING</c> that keeps no group stops a strict read before it runs, as a <c>WHERE</c> does: <c>OPENJSON … WITH</c> read
    /// directly, with or without <c>GROUP BY</c>, in <c>INSERT … SELECT</c>, through an inline table function, and inside one; and
    /// <c>JSON_VALUE</c> or a scalar function's call in a select list with no <c>FROM</c>.
    /// </summary>
    [Theory]
    [InlineData("SELECT COUNT(*) AS n FROM OPENJSON(@p) WITH (sku varchar(20) 'strict $.sku') HAVING @g = 1;")]
    [InlineData("SELECT COUNT(*) AS n FROM OPENJSON(@p) WITH (sku varchar(20) 'strict $.sku') HAVING 1 = 0;")]
    [InlineData("SELECT sku FROM OPENJSON(@p) WITH (sku varchar(20) 'strict $.sku') GROUP BY sku HAVING 1 = 0;")]
    [InlineData("DECLARE @t TABLE (n int); INSERT @t SELECT COUNT(*) FROM OPENJSON(@p) WITH (sku varchar(20) 'strict $.sku') HAVING @g = 1;")]
    [InlineData("SELECT COUNT(*) AS n FROM dbo.obs_lines(@p) HAVING @g = 1;")]
    [InlineData("SELECT * FROM dbo.obs_count_having(@p, @g);")]
    [InlineData("DECLARE @v varchar(20); SELECT @v = JSON_VALUE(@p, 'strict $[0].sku') HAVING 1 = 0;")]
    [InlineData("DECLARE @v varchar(20); SELECT @v = JSON_VALUE(@p, 'strict $[0].sku') HAVING @g = 1;")]
    [InlineData("SELECT JSON_VALUE(@p, 'strict $[0].sku') AS sku HAVING @g = 1;")]
    [InlineData("DECLARE @n int; SELECT @n = dbo.obs_count(@p) HAVING @g = 1;")]
    public async Task A_having_that_keeps_no_group_stops_a_strict_read(string statement) =>
        Assert.Null(await FunctionError($"DECLARE @p nvarchar(max) = N'[{{\"qty\":1}}]', @g bit = 0; {statement}"));

    /// <summary>The same reads where the <c>HAVING</c> keeps the group: the strict read runs and fails.</summary>
    [Theory]
    [InlineData("SELECT COUNT(*) AS n FROM OPENJSON(@p) WITH (sku varchar(20) 'strict $.sku') HAVING @g = 1;")]
    [InlineData("SELECT COUNT(*) AS n FROM dbo.obs_lines(@p) HAVING @g = 1;")]
    [InlineData("SELECT * FROM dbo.obs_count_having(@p, @g);")]
    [InlineData("DECLARE @v varchar(20); SELECT @v = JSON_VALUE(@p, 'strict $[0].sku') HAVING @g = 1;")]
    [InlineData("SELECT JSON_VALUE(@p, 'strict $[0].sku') AS sku HAVING @g = 1;")]
    [InlineData("DECLARE @n int; SELECT @n = dbo.obs_count(@p) HAVING @g = 1;")]
    public async Task A_having_that_keeps_the_group_runs_the_strict_read(string statement) =>
        Assert.Equal(13608, await FunctionError($"DECLARE @p nvarchar(max) = N'[{{\"qty\":1}}]', @g bit = 1; {statement}"));
}
