using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

// What EXEC @r = … leaves in @r: a procedure's return code, a scalar function's value, or what it held before. Observed on SQL Server 2022 CU28 and 2025 CU10, with the same
// answers. docs/decisions/0306-a-return-code-is-never-null-only-where-a-procedure-surely-runs.md says what haruspex claims from it.
public partial class ExecObservationTests
{
    private const string NoValue = "CREATE FUNCTION dbo.obs_no_value(@a int) RETURNS int AS BEGIN RETURN NULL; END";

    [Theory]
    [InlineData("EXEC @r = dbo.obs_no_value 1;")]
    [InlineData("EXEC @r = obs_no_value 1;")]
    [InlineData("EXEC @r = dbo.obs_alias 1;")]
    [InlineData("DECLARE @name sysname = N'dbo.obs_no_value'; EXEC @r = @name 1;")]
    [InlineData("EXEC @r = dbo.obs_no_value;1 1;")]
    [InlineData("EXEC @r = dbo.obs_no_value;2 1;")]
    [InlineData("EXEC @r = dbo.obs_no_value 1 WITH RESULT SETS NONE;")]
    [InlineData("EXEC @r = dbo.obs_no_value 1 WITH RESULT SETS UNDEFINED;")]
    [InlineData("DECLARE @t TABLE (a int); INSERT INTO @t EXEC @r = dbo.obs_no_value 1;")]
    [InlineData("CREATE TABLE #t (a int); INSERT INTO #t EXEC @r = dbo.obs_no_value 1;")]
    [InlineData("EXEC @r = dbo.sp_obs_mine 1;")]
    [InlineData("EXEC @r = sp_obs_mine 1;")]
    [InlineData("EXEC @r = dbo.xp_obs_mine 1;")]
    public async Task An_exec_of_a_scalar_function_assigns_its_value_which_may_be_null(string call)
    {
        // The number after a name is for procedures, and a function's is ignored.
        string[] setup =
        [
            NoValue,
            "CREATE SYNONYM dbo.obs_alias FOR dbo.obs_no_value;",
            "CREATE FUNCTION dbo.sp_obs_mine(@a int) RETURNS int AS BEGIN RETURN NULL; END",
            "CREATE FUNCTION dbo.xp_obs_mine(@a int) RETURNS int AS BEGIN RETURN NULL; END",
        ];

        Assert.Equal("r: null", (await Run(setup, $"DECLARE @r int = 5; {call} SELECT @r AS r;")).ToString());
    }

    [Fact]
    public async Task An_exec_of_another_database_s_scalar_function_assigns_its_value()
    {
        var token = TestContext.Current.CancellationToken;
        await using var other = await server.ScratchAsync();
        await other.ExecuteAsync(NoValue, token);

        Assert.Equal("r: null", (await Run([], $"DECLARE @r int = 5; EXEC @r = {other.Name}.dbo.obs_no_value 1; SELECT @r AS r;")).ToString());
    }

    [Fact]
    public async Task A_procedure_s_return_code_is_never_null_by_a_synonym_or_a_variable_and_a_table_function_is_refused()
    {
        string[] setup =
        [
            "CREATE PROCEDURE dbo.obs_gives_null AS RETURN NULL;",
            "CREATE SYNONYM dbo.obs_alias FOR dbo.obs_gives_null;",
            "CREATE FUNCTION dbo.obs_rows() RETURNS TABLE AS RETURN SELECT 1 AS a;",
        ];

        Assert.Equal("r: 0", (await Run(setup, "DECLARE @r int = 5; EXEC @r = dbo.obs_alias; SELECT @r AS r;")).ToString());
        Assert.Equal("r: 0", (await Run(setup, "DECLARE @r int = 5, @name sysname = N'dbo.obs_gives_null'; EXEC @r = @name; SELECT @r AS r;")).ToString());
        Assert.Equal(2809, (await Run(setup, "DECLARE @r int = 5; EXEC @r = dbo.obs_rows;")).Error);
    }

    [Theory]
    [InlineData("EXEC @r = sp_executesql N'DECLARE @a int;';", "0")]
    [InlineData("EXEC @r = sp_executesql N'RETURN;';", "0")]
    [InlineData("EXEC @r = sp_executesql N'';", "0")]
    [InlineData("DECLARE @sql nvarchar(10); EXEC @r = sp_executesql @sql;", "0")]
    [InlineData("EXEC @r = sp_executesql N'BEGIN TRY SELECT 1 / 0 AS a; END TRY BEGIN CATCH END CATCH;' WITH RESULT SETS ((a int));", "0")]
    [InlineData("EXEC @r = sp_executesql N'DECLARE @a int;' WITH RESULT SETS NONE;", "0")]
    [InlineData("DECLARE @t TABLE (a int); INSERT INTO @t EXEC @r = sp_executesql N'SELECT 1;';", "0")]
    [InlineData("EXEC @r = sp_executesql N'DECLARE @a int = 1 / 0;';", "8134")]
    public async Task Sp_executesql_s_return_code_is_never_null(string call, string code)
    {
        // 0, or the number of the error its last statement ended with.
        var outcome = await Run([], $"DECLARE @r int = 5; {call} SELECT @r AS r;", errorsAsMessages: true);

        Assert.Equal($"r: {code}", outcome.Sets[^1]);
    }

    [Fact]
    public async Task A_string_run_by_exec_gives_no_return_code() =>
        Assert.Equal(102, (await Run([], "DECLARE @r int, @sql nvarchar(20) = N'SELECT 1;'; EXEC @r = (@sql);")).Error);

    [Theory]
    [InlineData("sp_executesql", "N'DECLARE @a int;'")]
    [InlineData("sp_getapplock", "N'obs_lock', 'Shared', 'Session'")]
    public async Task The_servers_own_procedures_run_where_the_database_has_a_function_of_the_name(string name, string arguments)
    {
        // Each function gives NULL, and the procedure 0. Only one in a schema [DBO], which a case-sensitive database can have beside dbo, is what its name runs.
        var token = TestContext.Current.CancellationToken;
        await using var database = await server.ScratchAsync("Latin1_General_100_CS_AS");
        await database.ExecuteAsync("CREATE SCHEMA [DBO];", token);
        foreach (var schema in new[] { "dbo", "[DBO]" })
            await database.ExecuteAsync($"CREATE FUNCTION {schema}.{name}(@a nvarchar(20), @b varchar(20) = '', @c varchar(20) = '') RETURNS int AS BEGIN RETURN NULL; END", token);

        await using var connection = await database.OpenAsync(token);
        foreach (var (written, r) in new[] { ("", "0"), ("dbo.", "0"), ("sys.", "0"), ($"{database.Name}.dbo.", "0"), ($"{database.Name}..", "0"), ("[DBO].", "null") })
        {
            // A function takes no argument by default but as DEFAULT, so each call gives three, of which sp_executesql takes one.
            var given = name == "sp_executesql" && written == "[DBO]." ? $"{arguments}, DEFAULT, DEFAULT" : arguments;
#pragma warning disable CA2100 // The test's own batches.
            await using var command = new Microsoft.Data.SqlClient.SqlCommand($"DECLARE @r int = 5; EXEC @r = {written}{name} {given}; SELECT @r AS r;", connection);
#pragma warning restore CA2100
            Assert.Equal($"{written} r: {r}", $"{written} {await ObservedCall.Read(command, errorsAsMessages: false, token)}");
        }
    }

    [Fact]
    public async Task A_function_may_run_a_scalar_function_by_exec()
    {
        // 557 is for a procedure (A_function_that_calls_a_procedure_is_created_and_every_call_of_it_fails).
        string[] setup =
        [
            NoValue,
            "CREATE FUNCTION dbo.obs_scalar() RETURNS int AS BEGIN DECLARE @r int = 5; EXEC @r = dbo.obs_no_value 1; RETURN @r; END",
            "CREATE FUNCTION dbo.obs_table() RETURNS @t TABLE (r int) AS BEGIN DECLARE @r int = 5; EXEC @r = dbo.obs_no_value 1; INSERT @t VALUES (@r); RETURN; END",
        ];

        Assert.Equal("a,b: null,null", (await Run(setup, "SELECT dbo.obs_scalar() AS a, t.r AS b FROM dbo.obs_table() AS t;")).ToString());
    }

    [Fact]
    public async Task A_return_code_that_does_not_fit_leaves_its_variable_in_a_try_where_an_output_value_is_an_error()
    {
        string[] setup =
        [
            "CREATE PROCEDURE dbo.obs_code AS RETURN 300;",
            "CREATE PROCEDURE dbo.obs_output @v int OUTPUT AS SET @v = 300;",
            "CREATE PROCEDURE dbo.obs_reads AS DECLARE @r tinyint; EXEC @r = dbo.obs_code; SELECT @r AS r;",
        ];
        const string Catch = "BEGIN CATCH SELECT ERROR_NUMBER() AS caught; END CATCH";

        // Outside a TRY each is an error. Inside one, the code is lost without an error, and the variable keeps what it held, NULL included.
        Assert.Equal(" ! 8114", (await Run(setup, "DECLARE @r tinyint = 5; EXEC @r = dbo.obs_code; SELECT @r AS r;")).ToString());
        Assert.Equal(" ! 8114", (await Run(setup, "DECLARE @v tinyint = 5; EXEC dbo.obs_output @v OUTPUT; SELECT @v AS v;")).ToString());
        Assert.Equal("r: 5", (await Run(setup, $"DECLARE @r tinyint = 5; BEGIN TRY EXEC @r = dbo.obs_code; SELECT @r AS r; END TRY {Catch}")).ToString());
        Assert.Equal("r: null", (await Run(setup, $"DECLARE @r tinyint; BEGIN TRY EXEC @r = dbo.obs_code; SELECT @r AS r; END TRY {Catch}")).ToString());
        Assert.Equal(["caught: 8114"], (await Run(setup, $"DECLARE @v tinyint = 5; BEGIN TRY EXEC dbo.obs_output @v OUTPUT; SELECT @v AS v; END TRY {Catch}")).Sets);

        // A caller's ANSI_WARNINGS and ARITHABORT off, under which another conversion gives NULL, change nothing.
        Assert.Equal("r: 5", (await Run(setup, $"SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; DECLARE @r tinyint = 5; BEGIN TRY EXEC @r = dbo.obs_code; SELECT @r AS r; END TRY {Catch}")).ToString());

        // The TRY may be a caller's.
        Assert.Equal(" ! 8114", (await Run(setup, "EXEC dbo.obs_reads;")).ToString());
        Assert.Equal("r: null", (await Run(setup, $"BEGIN TRY EXEC dbo.obs_reads; END TRY {Catch}")).ToString());
    }

    [Theory]
    [InlineData("bit", true)]
    [InlineData("tinyint", false)]
    [InlineData("smallint", false)]
    [InlineData("int", true)]
    [InlineData("bigint", true)]
    [InlineData("real", true)]
    [InlineData("float", true)]
    [InlineData("money", true)]
    [InlineData("smallmoney", false)]
    [InlineData("sql_variant", true)]
    [InlineData("decimal(10, 0)", true)]
    [InlineData("decimal(12, 2)", true)]
    [InlineData("decimal(11, 2)", false)]
    [InlineData("numeric(9, 0)", false)]
    [InlineData("char(1)", true)]
    [InlineData("varchar(1)", true)]
    [InlineData("varchar(max)", true)]
    [InlineData("binary(1)", true)]
    [InlineData("varbinary(1)", true)]
    [InlineData("varbinary(max)", true)]
    [InlineData("nchar(10)", false)]
    [InlineData("nchar(11)", true)]
    [InlineData("nvarchar(10)", false)]
    [InlineData("nvarchar(11)", true)]
    [InlineData("nvarchar(max)", true)]
    [InlineData("sysname", true)]
    [InlineData("datetime", false)]
    public async Task These_types_hold_every_return_code(string type, bool every)
    {
        string[] setup = ["CREATE PROCEDURE dbo.obs_code @c int AS RETURN @c;"];
        var held = new List<string>();
        foreach (var code in new[] { "-2147483648", "2147483647", "-300", "300", "0", "100000000" })
        {
            held.Add((await Run(setup, $"""
                DECLARE @r {type};
                BEGIN TRY EXEC @r = dbo.obs_code {code}; SELECT IIF(@r IS NULL, 0, 1) AS held; END TRY
                BEGIN CATCH SELECT ERROR_NUMBER() AS caught; END CATCH
                """)).ToString());
        }

        Assert.Equal(every, held.All(h => h == "held: 1"));
        if (!every)
            Assert.Contains("held: 0", held);
    }

    [Theory]
    [InlineData("EXEC @r = dbo.obs_no_value 1 WITH RESULT SETS ((a int));", "caught,r,v: 11536,null,5")] // A function sends no set.
    [InlineData("EXEC @r = dbo.obs_quiet @v OUTPUT WITH RESULT SETS ((a int));", "caught,r,v: 11536,7,null")]
    [InlineData("EXEC @r = sp_executesql N'SET @a = NULL;', N'@a int OUTPUT', @v OUTPUT WITH RESULT SETS ((a int));", "caught,r,v: 11536,0,null")]
    [InlineData("INSERT INTO dbo.obs_filled EXEC @r = dbo.obs_one @v OUTPUT;", "caught,r,v: 515,7,null")]
    [InlineData("INSERT INTO dbo.obs_fired EXEC @r = dbo.obs_one @v OUTPUT;", "caught,r,v: 50001,7,null")]
    [InlineData("DECLARE @small tinyint; EXEC @r = dbo.obs_two @v OUTPUT, @small OUTPUT;", "caught,r,v: 8114,5,null")] // The first argument is assigned, and the code not.
    [InlineData("EXEC @r = dbo.obs_one @v OUTPUT WITH RESULT SETS NONE;", "caught,r,v: 11535,5,5")]
    [InlineData("EXEC @r = dbo.obs_one @v OUTPUT WITH RESULT SETS ((a int NOT NULL));", "caught,r,v: 11553,5,5")]
    [InlineData("EXEC @r = dbo.obs_fails @v OUTPUT;", "caught,r,v: 8134,5,5")]
    public async Task A_call_that_fails_after_it_assigned_leaves_what_it_assigned(string call, string caught)
    {
        string[] setup =
        [
            NoValue,
            "CREATE TABLE dbo.obs_filled (a int NOT NULL);",
            "CREATE TABLE dbo.obs_fired (a int NULL);",
            "CREATE TRIGGER dbo.obs_refuses ON dbo.obs_fired AFTER INSERT AS THROW 50001, N'refused', 1;",
            "CREATE PROCEDURE dbo.obs_quiet @v int OUTPUT AS SET @v = NULL; RETURN 7;",
            "CREATE PROCEDURE dbo.obs_one @v int OUTPUT AS SET @v = NULL; SELECT CAST(NULL AS int) AS a; RETURN 7;",
            "CREATE PROCEDURE dbo.obs_two @v int OUTPUT, @w int OUTPUT AS SET @v = NULL; SET @w = 300; RETURN 7;",
            "CREATE PROCEDURE dbo.obs_fails @v int OUTPUT AS SET @v = NULL; DECLARE @a int = 1 / 0; RETURN 7;",
        ];

        var outcome = await Run(setup, $"""
            DECLARE @r int = 5, @v int = 5;
            BEGIN TRY {call} END TRY
            BEGIN CATCH IF @@TRANCOUNT > 0 AND XACT_STATE() = -1 ROLLBACK; SELECT ERROR_NUMBER() AS caught, @r AS r, @v AS v; END CATCH
            """);
        Assert.Equal(caught, outcome.Sets[^1]);
    }
}
