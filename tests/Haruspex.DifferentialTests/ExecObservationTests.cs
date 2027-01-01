using Haruspex.DifferentialTests.Server;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What SQL Server does when a procedure calls another, observed and kept as tests: the rules that following
/// <c>EXEC</c> rests on (Haruspex.SqlServer.Inference's README.md, "Calls"). Where a callee's result sets arrive,
/// what a callee can do to its caller's temporary tables, what <c>INSERT … EXEC</c> accepts, how deep calls nest, and
/// which procedure a name runs. Each test creates what it needs in a write session, rolled back, alone in the test
/// database while it lasts. Observed on SQL Server 2025 RTM-CU10.
/// </summary>
public partial class ExecObservationTests(SqlServerFixture server)
{
    private Task<CallOutcome> Run(string[] setup, string call, bool errorsAsMessages = false) =>
        ObservedCall.Run(server, setup, call, errorsAsMessages);

    // ---- result sets through a call ---------------------------------------------------------------------

    [Fact]
    public async Task A_callees_result_sets_arrive_in_the_callers_stream_where_it_is_called()
    {
        // So the callee's results are spliced into the caller's at the EXEC, in order, and a callee that returns none adds
        // none.
        string[] setup = [
            "CREATE PROCEDURE dbo.obs_inner @a int AS SELECT 2 AS b; IF @a = 1 SELECT 3 AS c;",
            "CREATE PROCEDURE dbo.obs_quiet AS DECLARE @x int = 1;",
            "CREATE PROCEDURE dbo.obs_outer @a int AS SELECT 1 AS a; EXEC dbo.obs_inner @a; EXECUTE dbo.obs_quiet; SELECT 4 AS d;",
        ];

        Assert.Equal("a: 1 | b: 2 | c: 3 | d: 4", (await Run(setup, "EXEC dbo.obs_outer 1")).ToString());
        Assert.Equal("a: 1 | b: 2 | d: 4", (await Run(setup, "EXEC dbo.obs_outer 0")).ToString());
    }

    [Fact]
    public async Task With_result_sets_renames_and_converts_the_callees_columns_or_refuses_them()
    {
        // WITH RESULT SETS gives the callee's rows the columns it declares, their names and types, converting each value:
        // 1000 into varchar(3) is *, into tinyint error 8114. NONE refuses a callee that returns a result set (11535).
        // UNDEFINED is as no clause.
        string[] setup = [
            "CREATE TABLE dbo.obs_k (id int NOT NULL);",
            "INSERT INTO dbo.obs_k VALUES (7), (1000);",
            "CREATE PROCEDURE dbo.obs_one AS SELECT id AS one FROM dbo.obs_k ORDER BY id;",
        ];

        Assert.Equal("renamed: 7;*", (await Run(setup, "EXEC dbo.obs_one WITH RESULT SETS ((renamed varchar(3) NULL))")).ToString());
        Assert.Equal(" ! 8114", (await Run(setup, "EXEC dbo.obs_one WITH RESULT SETS ((renamed tinyint NOT NULL))")).ToString());
        Assert.Equal(" ! 11535", (await Run(setup, "EXEC dbo.obs_one WITH RESULT SETS NONE")).ToString());
        Assert.Equal("one: 7;1000", (await Run(setup, "EXEC dbo.obs_one WITH RESULT SETS UNDEFINED")).ToString());
    }

    [Fact]
    public async Task The_return_code_is_never_null()
    {
        // EXEC @rc = p: a RETURN without a value, no RETURN at all, and RETURN NULL (a warning) all give 0. So the variable is
        // a non-null int after a call that succeeds.
        string[] setup = [
            "CREATE PROCEDURE dbo.obs_rc @a int AS IF @a = 1 RETURN; IF @a = 2 RETURN NULL; IF @a = 3 RETURN 7;",
            """
            CREATE PROCEDURE dbo.obs_rc_all AS
            DECLARE @r1 int = -1, @r2 int = -1, @r3 int = -1, @r4 int = -1;
            EXEC @r1 = dbo.obs_rc 1; EXEC @r2 = dbo.obs_rc 2; EXEC @r3 = dbo.obs_rc 3; EXEC @r4 = dbo.obs_rc 4;
            SELECT @r1 AS r1, @r2 AS r2, @r3 AS r3, @r4 AS r4;
            """,
        ];

        Assert.Equal("r1,r2,r3,r4: 0,0,7,0", (await Run(setup, "EXEC dbo.obs_rc_all")).ToString());
    }

    [Fact]
    public async Task The_return_code_of_a_clr_procedure_is_never_null()
    {
        // A method that returns a null SqlInt32 gives 0, one that returns nothing 0, and an int its value.
        await using var clr = await server.ClrAsync();
        await clr.ExecuteAsync("CREATE PROCEDURE dbo.gives_null @a int AS EXTERNAL NAME Shelf.Shelf.Nothing;");
        await clr.ExecuteAsync("CREATE PROCEDURE dbo.gives_nothing @group nvarchar(64) AS EXTERNAL NAME Shelf.Shelf.Apply;");
        await clr.ExecuteAsync("CREATE PROCEDURE dbo.gives_eight @a int AS EXTERNAL NAME Shelf.Shelf.Plain;");

        Assert.Equal("r1,r2,r3: 0,0,8", (await clr.CallAsync("""
            DECLARE @r1 int = -1, @r2 int = -1, @r3 int = -1;
            EXEC @r1 = dbo.gives_null 1; EXEC @r2 = dbo.gives_nothing N'a'; EXEC @r3 = dbo.gives_eight 1;
            SELECT @r1 AS r1, @r2 AS r2, @r3 AS r3;
            """)).ToString());
    }

    [Fact]
    public async Task An_output_parameter_the_callee_does_not_set_keeps_the_value_passed_in()
    {
        // So after a call a variable passed as OUTPUT holds whatever it held or whatever the callee set: its declared type,
        // and null unless both are proved not to be.
        string[] setup = [
            "CREATE PROCEDURE dbo.obs_out @a int, @v int OUTPUT AS IF @a = 1 SET @v = 5;",
            "CREATE PROCEDURE dbo.obs_out_all AS DECLARE @x int = 3, @y int = 3; EXEC dbo.obs_out 0, @x OUTPUT; EXEC dbo.obs_out 1, @y OUTPUT; SELECT @x AS x, @y AS y;",
        ];

        Assert.Equal("x,y: 3,5", (await Run(setup, "EXEC dbo.obs_out_all")).ToString());
    }

    // ---- temporary tables across a call ------------------------------------------------------------------

    [Fact]
    public async Task A_callee_writes_its_callers_temporary_table_and_the_rows_stay()
    {
        // INSERT and UPDATE in the callee change the caller's table, and what they wrote is there after the call.
        string[] setup = [
            "CREATE PROCEDURE dbo.obs_fill AS INSERT INTO #obs_t (v, w) VALUES (NULL, N'b'); UPDATE #obs_t SET w = N'x' WHERE v IS NULL;",
            "CREATE PROCEDURE dbo.obs_fill_caller AS DECLARE @one int = 1; SELECT @one AS v, N'a' AS w INTO #obs_t; EXEC dbo.obs_fill; SELECT ISNULL(CONVERT(nvarchar(5), t.v), N'null') AS v, t.w FROM #obs_t AS t ORDER BY t.v;",
        ];

        Assert.Equal("v,w: null,x;1,a", (await Run(setup, "EXEC dbo.obs_fill_caller")).ToString());
    }

    [Fact]
    public async Task A_callee_can_alter_and_drop_its_callers_temporary_table()
    {
        // ALTER TABLE in the callee adds a column the caller then reads; DROP TABLE removes the caller's table, so the caller
        // reading it afterwards fails (208). So a callee's ALTER and DROP apply to the caller's state after the call.
        string[] setup = [
            "CREATE PROCEDURE dbo.obs_widen AS ALTER TABLE #obs_t ADD extra nvarchar(3) NULL;",
            "CREATE PROCEDURE dbo.obs_drop AS DROP TABLE #obs_t;",
        ];

        Assert.Equal("v,extra: 1,null", (await Run(setup, "CREATE TABLE #obs_t (v int); INSERT INTO #obs_t (v) VALUES (1); EXEC dbo.obs_widen; EXEC (N'SELECT * FROM #obs_t');")).ToString());
        Assert.Equal(208, (await Run(setup, "CREATE TABLE #obs_t (v int); EXEC dbo.obs_drop; SELECT v FROM #obs_t;")).Error);
    }

    [Fact]
    public async Task A_temporary_table_a_callee_creates_is_gone_when_it_returns()
    {
        // So what a callee creates never reaches its caller: a read of it afterwards fails (208).
        string[] setup = ["CREATE PROCEDURE dbo.obs_make AS CREATE TABLE #obs_made (v int); INSERT INTO #obs_made VALUES (1);"];

        Assert.Equal(208, (await Run(setup, "EXEC dbo.obs_make; SELECT v FROM #obs_made;")).Error);
    }

    [Fact]
    public async Task Dynamic_sql_can_change_its_callers_temporary_tables() =>
        // Dynamic SQL runs as a nested scope with the caller's temporary tables in reach, so after it nothing is known of them.
        Assert.Equal("v,extra: 1,null", (await Run([], "CREATE TABLE #obs_t (v int); INSERT INTO #obs_t (v) VALUES (1); EXEC (N'ALTER TABLE #obs_t ADD extra int NULL'); EXEC sp_executesql N'SELECT * FROM #obs_t';")).ToString());

    // ---- INSERT … EXEC ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task Insert_exec_inserts_the_rows_of_every_result_set_and_returns_none_to_the_client()
    {
        string[] setup = ["CREATE PROCEDURE dbo.obs_two @a int AS SELECT 1 AS v, N'one' AS w; IF @a = 1 SELECT 2, N'two';"];

        Assert.Equal("n: 2", (await Run(setup, "CREATE TABLE #obs_t (v int, w nvarchar(5)); INSERT INTO #obs_t EXEC dbo.obs_two 1; SELECT COUNT(*) AS n FROM #obs_t;")).ToString());
        Assert.Equal("n: 1", (await Run(setup, "CREATE TABLE #obs_t (v int, w nvarchar(5)); INSERT INTO #obs_t EXEC dbo.obs_two 0; SELECT COUNT(*) AS n FROM #obs_t;")).ToString());
    }

    [Fact]
    public async Task Insert_exec_fails_on_a_result_set_with_the_wrong_number_of_columns_even_with_no_rows()
    {
        // Error 213. So a successful INSERT … EXEC never received a result set of another width, and nothing of it is kept.
        string[] setup = ["CREATE PROCEDURE dbo.obs_wide @rows int AS SELECT 1 AS v; SELECT 1 AS v, 2 AS w WHERE @rows = 1;"];

        Assert.Equal(213, (await Run(setup, "CREATE TABLE #obs_t (v int); INSERT INTO #obs_t EXEC dbo.obs_wide 1;")).Error);
        Assert.Equal(213, (await Run(setup, "CREATE TABLE #obs_t (v int); INSERT INTO #obs_t EXEC dbo.obs_wide 0;")).Error);
    }

    [Fact]
    public async Task Insert_exec_converts_each_value_to_the_columns_type_or_fails()
    {
        // As INSERT does: a string that reads as a number goes into int, one that does not fails (8114), a null fails a NOT
        // NULL column (515), and a longer string fails (8152, or 2628 with verbose truncation messages) rather than being cut
        // short. So a declared column holds its
        // declaration after INSERT … EXEC, as after INSERT.
        string[] setup = ["CREATE PROCEDURE dbo.obs_conv @v varchar(10) AS SELECT @v AS v;"];
        const string Table = "CREATE TABLE #obs_t (v int NOT NULL);";

        Assert.Equal("v: 12", (await Run(setup, Table + " INSERT INTO #obs_t EXEC dbo.obs_conv '12'; SELECT v FROM #obs_t;")).ToString());
        Assert.Equal(8114, (await Run(setup, Table + " INSERT INTO #obs_t EXEC dbo.obs_conv 'x';")).Error);
        Assert.Equal(515, (await Run(setup, Table + " INSERT INTO #obs_t EXEC dbo.obs_conv NULL;")).Error);
        Assert.Contains((await Run(setup, "CREATE TABLE #obs_s (v varchar(2)); INSERT INTO #obs_s EXEC dbo.obs_conv 'abc';")).Error, new int?[] { 8152, 2628 });
    }

    [Fact]
    public async Task Insert_exec_of_a_procedure_that_runs_for_json_fails()
    {
        // Error 13602: FOR JSON is not allowed in an INSERT statement, and inside INSERT … EXEC the callee's queries are part of
        // one. It is raised when the FOR JSON query runs, not when one is only in the callee: a branch not taken is fine. So
        // a successful INSERT … EXEC received no JSON result set, and the result sets it received are the rowsets.
        string[] setup = ["CREATE PROCEDURE dbo.obs_json @a int AS SELECT 1 AS v; IF @a = 1 SELECT 2 AS v FOR JSON PATH;"];

        Assert.Equal(13602, (await Run(setup, "CREATE TABLE #obs_t (v nvarchar(max)); INSERT INTO #obs_t EXEC dbo.obs_json 1;")).Error);
        Assert.Equal("n: 1", (await Run(setup, "CREATE TABLE #obs_t (v nvarchar(max)); INSERT INTO #obs_t EXEC dbo.obs_json 0; SELECT COUNT(*) AS n FROM #obs_t;")).ToString());
    }

    [Fact]
    public async Task Insert_exec_cannot_be_nested()
    {
        // Error 8164 when a procedure run by INSERT … EXEC runs INSERT … EXEC itself.
        string[] setup = [
            "CREATE PROCEDURE dbo.obs_leaf AS SELECT 1 AS v;",
            "CREATE PROCEDURE dbo.obs_mid AS CREATE TABLE #obs_m (v int); INSERT INTO #obs_m EXEC dbo.obs_leaf; SELECT v FROM #obs_m;",
        ];

        Assert.Equal(8164, (await Run(setup, "CREATE TABLE #obs_t (v int); INSERT INTO #obs_t EXEC dbo.obs_mid;")).Error);
    }

    [Fact]
    public async Task Select_into_copies_identity_and_insert_exec_without_a_column_list_skips_it()
    {
        // A column read unchanged from one table keeps its IDENTITY; an insert without a column list then fills the other
        // columns only, so a one-column result set goes into n. Through an expression the property is not copied.
        string[] setup = [
            "CREATE TABLE dbo.obs_item (id int IDENTITY(1, 1) NOT NULL PRIMARY KEY, q int NULL); INSERT INTO dbo.obs_item (q) VALUES (5);",
            "CREATE PROCEDURE dbo.obs_one AS SELECT CAST(NULL AS int) AS q;",
        ];

        Assert.Equal("ident: True | id,n: 1,1;2,null", (await Run(setup, """
            DECLARE @v int = 1;
            SELECT i.id, @v AS n INTO #t FROM dbo.obs_item AS i;
            SELECT c.is_identity AS ident FROM tempdb.sys.columns AS c WHERE c.object_id = OBJECT_ID(N'tempdb..#t') AND c.name = N'id';
            INSERT INTO #t EXEC dbo.obs_one;
            SELECT t.id, ISNULL(CONVERT(nvarchar(5), t.n), N'null') AS n FROM #t AS t ORDER BY t.id;
            """)).ToString());
        Assert.Equal("ident: False", (await Run(setup, """
            SELECT i.id + 0 AS id INTO #t FROM dbo.obs_item AS i;
            SELECT c.is_identity AS ident FROM tempdb.sys.columns AS c WHERE c.object_id = OBJECT_ID(N'tempdb..#t') AND c.name = N'id';
            """)).ToString());
    }

    [Fact]
    public async Task Insert_exec_into_a_table_variable_works()
    {
        string[] setup = ["CREATE PROCEDURE dbo.obs_leaf AS SELECT 1 AS v;"];

        Assert.Equal("v: 1", (await Run(setup, "DECLARE @t TABLE (v int); INSERT INTO @t EXEC dbo.obs_leaf; SELECT v FROM @t;")).ToString());
    }

    [Theory]
    [InlineData("SELECT CAST(NULL AS varchar(10)) AS v; THROW 50001, 'x', 1;", "EXEC dbo.obs_sent")]
    [InlineData("SELECT CAST(NULL AS varchar(10)) AS v; THROW 50001, 'x', 1;", "EXEC dbo.obs_mid")]
    [InlineData("SELECT CAST(NULL AS varchar(10)) AS v; RAISERROR('x', 16, 1);", "EXEC dbo.obs_sent")]
    [InlineData("EXEC (N'SELECT CAST(NULL AS varchar(10)) AS v'); THROW 50001, 'x', 1;", "EXEC dbo.obs_sent")]
    [InlineData("SELECT CAST(NULL AS varchar(10)) AS v; THROW 50001, 'x', 1;", "EXEC dbo.obs_sent WITH RESULT SETS ((v varchar(10) NULL))")]
    [InlineData("SELECT CAST(NULL AS varchar(10)) AS v; SELECT 'b' AS v;", "EXEC dbo.obs_sent WITH RESULT SETS ((v varchar(10) NULL))")] // 11535
    [InlineData("SELECT CAST(NULL AS varchar(10)) AS v;", "EXEC dbo.obs_sent WITH RESULT SETS ((v varchar(10) NULL), (v varchar(10) NULL))")] // 11536
    [InlineData("SELECT CAST(NULL AS varchar(10)) AS v; CREATE TABLE #m (v int); INSERT #m EXEC dbo.obs_leaf;", "EXEC dbo.obs_sent")] // 8164
    public async Task Rows_sent_before_an_error_the_procedure_catches_stay_in_the_table(string sent, string call)
    {
        string[] setup = [
            "CREATE PROCEDURE dbo.obs_leaf AS SELECT 1 AS v;",
            $"CREATE PROCEDURE dbo.obs_sent AS {sent}",
            "CREATE PROCEDURE dbo.obs_mid AS EXEC dbo.obs_sent;",
            $"CREATE PROCEDURE dbo.obs_caught AS BEGIN TRY {call}; END TRY BEGIN CATCH SELECT 'last' AS v; END CATCH;",
        ];

        foreach (var (made, table) in new[] { ("CREATE TABLE #obs_t", "#obs_t"), ("DECLARE @t TABLE", "@t") })
        {
            Assert.Equal("v: last;null", (await Run(setup, $"{made} (v varchar(100) NULL); INSERT {table} EXEC dbo.obs_caught; SELECT ISNULL(t.v, 'null') AS v FROM {table} AS t ORDER BY 1;")).ToString());
        }
    }

    [Fact]
    public async Task An_insert_exec_that_fails_leaves_none_of_the_rows_sent_before_the_error()
    {
        string[] setup = ["CREATE PROCEDURE dbo.obs_sent AS SELECT CAST(NULL AS varchar(10)) AS v; THROW 50001, 'x', 1;"];

        foreach (var (made, table) in new[] { ("CREATE TABLE #obs_t", "#obs_t"), ("DECLARE @t TABLE", "@t") })
        {
            Assert.Equal("v: a", (await Run(setup, $"{made} (v varchar(100) NULL); INSERT {table} VALUES ('a'); BEGIN TRY INSERT {table} EXEC dbo.obs_sent; END TRY BEGIN CATCH PRINT 'failed'; END CATCH; SELECT t.v FROM {table} AS t;")).ToString());
        }
    }

    [Theory]
    [InlineData("SELECT 'a' AS v; SELECT 'b' AS v;", "(v varchar(10) NOT NULL)", "v: a")]
    [InlineData("SELECT 'a' AS v; SELECT 'b' AS v; SELECT 'c' AS v;", "(v varchar(10) NOT NULL), (v varchar(10) NOT NULL)", "v: a;b")]
    public async Task A_callees_own_try_takes_the_error_of_a_set_more_than_its_caller_declares(string sent, string declared, string stored)
    {
        string[] setup = [
            $"CREATE PROCEDURE dbo.obs_sent AS {sent}",
            "CREATE PROCEDURE dbo.obs_caught AS BEGIN TRY EXEC dbo.obs_sent; END TRY BEGIN CATCH PRINT 'caught'; END CATCH;",
            $"CREATE PROCEDURE dbo.obs_declares AS EXEC dbo.obs_caught WITH RESULT SETS ({declared});",
        ];

        Assert.Equal(stored, (await Run(setup, "CREATE TABLE #obs_t (v varchar(100) NULL); INSERT #obs_t EXEC dbo.obs_declares; SELECT t.v FROM #obs_t AS t ORDER BY t.v;")).ToString());
    }

    [Theory]
    [InlineData("EXEC (N'SELECT ''a'' AS v');", "((v varchar(10) NOT NULL))", "n: 1")]
    [InlineData("EXEC sp_executesql N'SELECT ''a'' AS v';", "((v varchar(10) NOT NULL))", "n: 1")]
    [InlineData("SELECT 'a' AS v; EXEC (N'SELECT ''a'' AS v');", "((v varchar(10) NOT NULL), (v varchar(10) NOT NULL))", "n: 2")]
    [InlineData("EXEC (N'SELECT ''a'' AS v'); SELECT 'a' AS v;", "((v varchar(10) NOT NULL), (v varchar(10) NOT NULL))", "n: 2")]
    [InlineData("SELECT 'a' AS v; EXEC (N'SELECT ''a'' AS v');", "((v varchar(10) NOT NULL))", "11535")]
    [InlineData("EXEC (N'SELECT ''a'' AS v');", "((v varchar(10) NOT NULL), (v varchar(10) NOT NULL))", "11536")]
    [InlineData("EXEC (N'SELECT ''a'' AS v, ''b'' AS w');", "((v varchar(10) NOT NULL))", "11537")]
    [InlineData("EXEC (N'SELECT ''a'' AS v');", "NONE", "11535")]
    public async Task A_declaration_over_dynamic_sql_is_held_to_what_it_sends_under_insert_exec(string sent, string declared, string expected)
    {
        string[] setup = [$"CREATE PROCEDURE dbo.obs_sent AS {sent}", $"CREATE PROCEDURE dbo.obs_declares AS EXEC dbo.obs_sent WITH RESULT SETS {declared};"];

        var outcome = await Run(setup, "CREATE TABLE #obs_t (v varchar(100) NULL); INSERT #obs_t EXEC dbo.obs_declares; SELECT COUNT(*) AS n FROM #obs_t AS t;");

        Assert.Equal(expected, outcome.Error is { } error ? error.ToString(System.Globalization.CultureInfo.InvariantCulture) : outcome.ToString());
    }

    // ---- nesting and recursion ---------------------------------------------------------------------------------------

    [Fact]
    public async Task What_a_recursive_call_sent_before_an_error_it_catches_has_arrived()
    {
        string[] setup = ["""
            CREATE PROCEDURE dbo.obs_quiet @n int AS
            IF @n = 0 BEGIN SELECT CAST(NULL AS varchar(10)) AS v; THROW 50001, 'x', 1; END
            BEGIN TRY EXEC dbo.obs_quiet 0; END TRY BEGIN CATCH PRINT 'caught'; END CATCH;
            """];

        Assert.Equal("v: null", (await Run(setup, "EXEC dbo.obs_quiet 1;")).ToString());
        Assert.Equal("n: 1", (await Run(setup, "CREATE TABLE #obs_t (v varchar(10) NULL); INSERT #obs_t EXEC dbo.obs_quiet 1; SELECT COUNT(*) AS n FROM #obs_t AS t WHERE t.v IS NULL;")).ToString());
    }

    [Fact]
    public async Task A_recursive_call_sends_as_many_sets_as_it_declares()
    {
        string[] setup = ["""
            CREATE PROCEDURE dbo.obs_levels @n int AS
            IF @n = 0 BEGIN SELECT 'a' AS v; RETURN; END;
            IF @n = 1 BEGIN EXEC dbo.obs_levels 0 WITH RESULT SETS ((v varchar(10) NULL)); SELECT 'b' AS v, 'c' AS w; RETURN; END;
            EXEC dbo.obs_levels 1 WITH RESULT SETS ((v varchar(10) NULL), (v varchar(10) NULL, w varchar(10) NULL));
            """];

        Assert.Null((await Run(setup, "EXEC dbo.obs_levels 2;")).Error);
        Assert.Equal("n: 2", (await Run(
            ["""
            CREATE PROCEDURE dbo.obs_levels @n int AS
            IF @n = 0 BEGIN SELECT 'a' AS v; RETURN; END;
            IF @n = 1 BEGIN EXEC dbo.obs_levels 0; SELECT 'b' AS v; RETURN; END;
            EXEC dbo.obs_levels 1 WITH RESULT SETS ((v varchar(10) NULL), (v varchar(10) NULL));
            """],
            "CREATE TABLE #obs_t (v varchar(10) NULL); INSERT #obs_t EXEC dbo.obs_levels 2; SELECT COUNT(*) AS n FROM #obs_t AS t;")).ToString());
    }

    [Fact]
    public async Task Calls_nest_at_most_32_deep()
    {
        // Error 217 at the 33rd level. A recursion that has not ended by then fails the call, so it returns nothing the IR
        // describes; the IR does not express the bound.
        string[] setup = ["""
            CREATE PROCEDURE dbo.obs_deep @n int AS
            IF @n > 0 BEGIN DECLARE @m int = @n - 1; EXEC dbo.obs_deep @m; END
            ELSE SELECT @@NESTLEVEL AS lvl;
            """];

        Assert.Equal("lvl: 32", (await Run(setup, "EXEC dbo.obs_deep 31")).ToString());
        Assert.Equal(217, (await Run(setup, "EXEC dbo.obs_deep 32")).Error);
    }

    // ---- which procedure a name runs ---------------------------------------------------------------------------------

    [Fact]
    public async Task A_system_procedures_name_runs_the_system_procedure_whatever_the_project_defines()
    {
        // A procedure of the database named like a system one (sp_help) is never what EXEC sp_help runs, nor EXEC
        // dbo.sp_help. One whose name no system procedure has runs as any other.
        string[] setup = [
            "CREATE PROCEDURE dbo.sp_help @objname nvarchar(776) = NULL AS SELECT N'mine' AS who;",
            "CREATE PROCEDURE dbo.sp_obs_own AS SELECT N'mine' AS who;",
        ];

        Assert.NotEqual("who: mine", (await Run(setup, "EXEC sp_help N'dbo.sp_obs_own'")).ToString());
        Assert.NotEqual("who: mine", (await Run(setup, "EXEC dbo.sp_help N'dbo.sp_obs_own'")).ToString());
        Assert.Equal("who: mine", (await Run(setup, "EXEC sp_obs_own")).ToString());
        Assert.Equal("who: mine", (await Run(setup, "EXEC dbo.sp_obs_own")).ToString());
    }

    // ---- the catalogue of system procedures -----------------------------------------------------------------------------

    public static TheoryData<string> SystemProcedureNames { get; } = [.. SystemProcedures.All.Select(p => p.Name.Name)];

    [Theory]
    [MemberData(nameof(SystemProcedureNames))]
    public async Task Each_system_procedure_of_the_catalogue_has_the_parameters_it_lists(string name)
    {
        // 2022 has the procedure for a REST call without @retry_count, and answers a call with 2813: it isn't for that edition.
        await server.RequireAsync();
        Assert.SkipWhen(server.Version == ServerVersion.V2022 && name == "sp_invoke_external_rest_endpoint", "SQL Server 2022's has a parameter fewer.");

        // Each parameter's name, its type as T-SQL writes it, and whether it is OUTPUT, from sys.all_parameters.
        var entry = Assert.Single(SystemProcedures.All, p => p.Name.Name == name);
        var expected = string.Join(";", entry.Parameters.Select(p => $"{p.Name},{p.Type},{(p.IsOutput ? 1 : 0)}"));
        Assert.Equal($"p: {expected}", (await Run([], $"""
            SELECT p.name + ',' + CASE WHEN t.name = 'sysname' THEN t.name
                                       WHEN t.name IN ('nvarchar', 'varchar', 'nchar', 'char') THEN t.name + '(' + IIF(p.max_length = -1, 'max', CAST(p.max_length / IIF(t.name LIKE 'n%', 2, 1) AS varchar(5))) + ')'
                                       ELSE t.name END + ',' + CAST(p.is_output AS char(1)) AS p
            FROM sys.all_parameters AS p JOIN sys.types AS t ON t.user_type_id = p.user_type_id
            WHERE p.object_id = OBJECT_ID(N'sys.{name}') ORDER BY p.parameter_id;
            """)).ToString().Replace(" | ", ";", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Sp_getapplock_and_sp_releaseapplock_return_no_result_set_and_an_int()
    {
        // Granted and released: 0 each, and no result set but the SELECT. Released when not held, or given an argument it
        // refuses: -999, with a message (1223) but no error that ends the call. The schema written doesn't matter.
        Assert.Equal(
            "taken,released,again,refused: 0,0,-999,-999 ~ 1223",
            (await Run([], """
                DECLARE @taken int, @released int, @again int, @refused int;
                EXEC @taken = sys.sp_getapplock @Resource = N'shop.nightly', @LockMode = N'Exclusive', @LockOwner = N'Session';
                EXEC @released = sp_releaseapplock @Resource = N'shop.nightly', @LockOwner = N'Session';
                EXEC @again = dbo.sp_releaseapplock @Resource = N'shop.nightly', @LockOwner = N'Session';
                EXEC @refused = sys.sp_getapplock @Resource = N'shop.nightly', @LockMode = N'Bogus', @LockOwner = N'Session';
                SELECT @taken AS taken, @released AS released, @again AS again, @refused AS refused;
                """, errorsAsMessages: true)).ToString());
    }

    [Fact]
    public async Task Sp_invoke_external_rest_endpoint_is_disabled_by_default()
    {
        await server.RequireAsync();
        // 'external rest endpoint enabled' is 0, its default on SQL Server 2025, so a call fails (31643) before it sends anything.
        // What a call does where it is on is observed on a server of its own (RestEndpointObservationTests).
        Assert.Equal(server.Version == ServerVersion.V2022 ? " ! 2813" : " ! 31643", (await Run([], """
            DECLARE @response nvarchar(max);
            EXEC sys.sp_invoke_external_rest_endpoint @url = N'https://example.invalid/shop', @method = N'GET', @response = @response OUTPUT;
            """)).ToString());
    }
}
