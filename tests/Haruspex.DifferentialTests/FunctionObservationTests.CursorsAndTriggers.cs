using System.Globalization;

namespace Haruspex.DifferentialTests;

// The cursor functions, the trigger functions, IDENT_SEED, IDENT_INCR and @@DATEFIRST. Each has a type the server fixes, and is
// nullable unless it is never NULL in any state (decision 0146): a cursor, a trigger, a table and a user are each made by the
// test, in a database of its own, at compatibility levels 160 and 170. docs/built-in-functions.md, "Cursors and triggers", gives the
// rules these rest on.
public partial class FunctionObservationTests
{
    private static readonly int[] RecentLevels = [160, 170];

    /// <summary>What the server describes a query's columns as, each with <c>null</c> or <c>not null</c>, in a database of a test's own.</summary>
    private static async Task<string> DescribeIn(Server.ScratchDatabase scratch, string select, CancellationToken token)
    {
        var query = select.Replace("'", "''", StringComparison.Ordinal);
        var described = await InScratch(
            scratch,
            $"SELECT name + ' ' + system_type_name + IIF(is_nullable = 1, ' null', ' not null') AS c FROM sys.dm_exec_describe_first_result_set(N'{query}', NULL, 0) ORDER BY column_ordinal;",
            token);
        return described["c: ".Length..].Replace(";", ", ", StringComparison.Ordinal);
    }

    /// <summary>A table of three rows, for a cursor to read and a trigger to fire on.</summary>
    private const string Toys = """
        CREATE TABLE dbo.obs_toy (id int NOT NULL PRIMARY KEY, name nvarchar(20) NULL, qty int NULL);
        INSERT INTO dbo.obs_toy VALUES (1, N'kite', 1), (2, N'yo-yo', 2), (3, N'top', 3);
        """;

    [Fact]
    public async Task Fetch_status_and_cursor_rows_are_int_and_never_null_before_any_cursor_and_through_a_cursors_life()
    {
        // The server describes both as int, never null, and each has a value before any cursor and at each step of one: declared,
        // opened, fetched, past its end, after a row it read was deleted, closed and deallocated. @@CURSOR_ROWS is a STATIC or
        // KEYSET cursor's count of rows, -1 for a DYNAMIC one. A procedure's, a function's and dynamic SQL's are the session's
        // (The_session_and_server_values_are_never_null_in_a_batch_a_module_a_trigger_dynamic_sql_a_transaction_or_activation).
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync(Toys, token);
        foreach (var level in server.Levels(RecentLevels))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            Assert.Equal("a int not null, b int not null", await DescribeIn(scratch, "SELECT @@FETCH_STATUS AS a, @@CURSOR_ROWS AS b", token));
            Assert.Equal(
                "fresh: 0,0 | declared: 0,0 | opened: 0,3 | fetched: 0,3 | past: -1,3 | gone: -2,3 | closed: -2,0 | deallocated: -2,0 | dynamic: -1,-1 | empty: -1,0",
                await InScratch(scratch, """
                    SELECT CONCAT(@@FETCH_STATUS, ',', @@CURSOR_ROWS) AS fresh;
                    DECLARE @id int;
                    DECLARE obs_k CURSOR KEYSET FOR SELECT id FROM dbo.obs_toy ORDER BY id;
                    SELECT CONCAT(@@FETCH_STATUS, ',', @@CURSOR_ROWS) AS declared;
                    OPEN obs_k;
                    SELECT CONCAT(@@FETCH_STATUS, ',', @@CURSOR_ROWS) AS opened;
                    FETCH NEXT FROM obs_k INTO @id;
                    SELECT CONCAT(@@FETCH_STATUS, ',', @@CURSOR_ROWS) AS fetched;
                    FETCH ABSOLUTE 10 FROM obs_k INTO @id;
                    SELECT CONCAT(@@FETCH_STATUS, ',', @@CURSOR_ROWS) AS past;
                    BEGIN TRANSACTION;
                    DELETE FROM dbo.obs_toy WHERE id = 2;
                    FETCH ABSOLUTE 2 FROM obs_k INTO @id;
                    SELECT CONCAT(@@FETCH_STATUS, ',', @@CURSOR_ROWS) AS gone;
                    ROLLBACK;
                    CLOSE obs_k;
                    SELECT CONCAT(@@FETCH_STATUS, ',', @@CURSOR_ROWS) AS closed;
                    DEALLOCATE obs_k;
                    SELECT CONCAT(@@FETCH_STATUS, ',', @@CURSOR_ROWS) AS deallocated;
                    DECLARE obs_d CURSOR DYNAMIC FOR SELECT id FROM dbo.obs_toy;
                    OPEN obs_d;
                    FETCH NEXT FROM obs_d INTO @id;
                    FETCH NEXT FROM obs_d INTO @id;
                    FETCH NEXT FROM obs_d INTO @id;
                    FETCH NEXT FROM obs_d INTO @id;
                    SELECT CONCAT(@@FETCH_STATUS, ',', @@CURSOR_ROWS) AS dynamic;
                    CLOSE obs_d;
                    DEALLOCATE obs_d;
                    DECLARE obs_e CURSOR STATIC FOR SELECT id FROM dbo.obs_toy WHERE id < 0;
                    OPEN obs_e;
                    SELECT CONCAT(@@FETCH_STATUS, ',', @@CURSOR_ROWS) AS empty;
                    CLOSE obs_e;
                    DEALLOCATE obs_e;
                    """, token));
        }
    }

    [Fact]
    public async Task Cursor_status_is_a_smallint_from_minus_3_to_1_never_null_and_refuses_a_null_argument()
    {
        // -3 for a name that names no cursor under each source, a variable that holds none included; -2 for a cursor variable not
        // yet set or deallocated; -1 for a cursor declared or closed; 0 for one open with no rows; 1 for one open with rows. A NULL
        // source or name, and a source that isn't one, is an error (16902), never NULL.
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync(Toys, token);
        foreach (var level in server.Levels(RecentLevels))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            Assert.Equal(
                "a smallint not null, b smallint not null, c smallint not null",
                await DescribeIn(scratch, "SELECT CURSOR_STATUS('global', 'x') AS a, CURSOR_STATUS('local', 'x') AS b, CURSOR_STATUS('variable', '@x') AS c", token));
            Assert.Equal(
                "a,b,c,d,e,f: -3,-3,-3,-3,-3,-3 | declared,opened,empty,closed,deallocated: -1,1,0,-1,-3 | unset,set,opened,deallocated: -2,-1,1,-2",
                await InScratch(scratch, """
                    DECLARE @n int, @source varchar(10) = 'global';
                    SELECT CURSOR_STATUS('global', 'obs_none') AS a, CURSOR_STATUS('local', 'obs_none') AS b, CURSOR_STATUS('variable', '@obs_none') AS c,
                           CURSOR_STATUS('GLOBAL', 'obs_none') AS d, CURSOR_STATUS('variable', '@n') AS e, CURSOR_STATUS(@source, REPLICATE('x', 200)) AS f;
                    DECLARE obs_c CURSOR GLOBAL STATIC FOR SELECT id FROM dbo.obs_toy;
                    DECLARE @declared smallint = CURSOR_STATUS('global', 'obs_c');
                    OPEN obs_c;
                    DECLARE @opened smallint = CURSOR_STATUS('global', 'obs_c');
                    DECLARE obs_e CURSOR LOCAL STATIC FOR SELECT id FROM dbo.obs_toy WHERE id < 0;
                    OPEN obs_e;
                    DECLARE @empty smallint = CURSOR_STATUS('local', 'obs_e');
                    CLOSE obs_c;
                    DECLARE @closed smallint = CURSOR_STATUS('global', 'obs_c');
                    DEALLOCATE obs_c;
                    SELECT @declared AS declared, @opened AS opened, @empty AS empty, @closed AS closed, CURSOR_STATUS('global', 'obs_c') AS deallocated;
                    DECLARE @v CURSOR;
                    DECLARE @unset smallint = CURSOR_STATUS('variable', '@v');
                    SET @v = CURSOR LOCAL STATIC FOR SELECT id FROM dbo.obs_toy;
                    DECLARE @set smallint = CURSOR_STATUS('variable', '@v');
                    OPEN @v;
                    DECLARE @opened_v smallint = CURSOR_STATUS('variable', '@v');
                    CLOSE @v;
                    DEALLOCATE @v;
                    SELECT @unset AS unset, @set AS [set], @opened_v AS opened, CURSOR_STATUS('variable', '@v') AS deallocated;
                    """, token));
            Assert.Equal(
                "16902 16902 16902 16902",
                string.Join(' ', [
                    await Outcome(scratch, "SELECT CURSOR_STATUS(NULL, 'x');", token),
                    await Outcome(scratch, "SELECT CURSOR_STATUS('global', NULL);", token),
                    await Outcome(scratch, "SELECT CURSOR_STATUS('nowhere', 'x');", token),
                    await Outcome(scratch, "SELECT CURSOR_STATUS(' global', 'x');", token),
                ]));
        }
    }

    /// <summary>
    /// A table whose AFTER trigger and a view's INSTEAD OF trigger note what the trigger functions give, and what they give in a
    /// procedure each trigger runs and in dynamic SQL it runs; a DDL trigger of the database notes the same. Each row is the
    /// state, COLUMNS_UPDATED() in hexadecimal and its length, UPDATE(name), TRIGGER_NESTLEVEL(), the trigger's own nest level
    /// by its id as an AFTER and as an INSTEAD OF trigger, and whether EVENTDATA() is NULL.
    /// </summary>
    private static readonly string[] Triggers =
    [
        Toys,
        """
        CREATE TABLE dbo.obs_noted (n int IDENTITY PRIMARY KEY, what varchar(40) NOT NULL, cu varchar(20) NULL, bytes int NULL, up int NULL,
            tn int NULL, tn_after int NULL, tn_instead int NULL, tn_id int NULL, ev varchar(5) NOT NULL);
        """,
        """
        CREATE PROCEDURE dbo.obs_from_trigger @what varchar(40), @trigger int AS
        INSERT INTO dbo.obs_noted (what, cu, bytes, tn, tn_after, tn_instead, tn_id, ev)
        SELECT @what, CONVERT(varchar(20), COLUMNS_UPDATED(), 1), DATALENGTH(COLUMNS_UPDATED()), TRIGGER_NESTLEVEL(),
               TRIGGER_NESTLEVEL(@trigger, 'AFTER', 'DML'), TRIGGER_NESTLEVEL(@trigger, 'IOT', 'DML'), TRIGGER_NESTLEVEL(@trigger),
               IIF(EVENTDATA() IS NULL, 'null', 'value');
        """,
        """
        CREATE TRIGGER dbo.obs_after ON dbo.obs_toy AFTER INSERT, UPDATE, DELETE AS
        BEGIN
            SET NOCOUNT ON;
            DECLARE @what varchar(40) = CASE WHEN EXISTS (SELECT 1 FROM inserted) AND EXISTS (SELECT 1 FROM deleted) THEN 'after update'
                WHEN EXISTS (SELECT 1 FROM inserted) THEN 'after insert' WHEN EXISTS (SELECT 1 FROM deleted) THEN 'after delete' ELSE 'after no rows' END;
            INSERT INTO dbo.obs_noted (what, cu, bytes, up, tn, tn_after, tn_instead, tn_id, ev)
            SELECT @what, CONVERT(varchar(20), COLUMNS_UPDATED(), 1), DATALENGTH(COLUMNS_UPDATED()), IIF(UPDATE(name), 1, 0), TRIGGER_NESTLEVEL(),
                   TRIGGER_NESTLEVEL(@@PROCID, 'AFTER', 'DML'), TRIGGER_NESTLEVEL(@@PROCID, 'IOT', 'DML'), TRIGGER_NESTLEVEL(@@PROCID),
                   IIF(EVENTDATA() IS NULL, 'null', 'value');
            DECLARE @inner varchar(40) = 'procedure from ' + @what, @id int = @@PROCID;
            EXECUTE dbo.obs_from_trigger @inner, @id;
            EXECUTE (N'INSERT INTO dbo.obs_noted (what, cu, tn, ev) SELECT ''dynamic sql'', CONVERT(varchar(20), COLUMNS_UPDATED(), 1), TRIGGER_NESTLEVEL(), IIF(EVENTDATA() IS NULL, ''null'', ''value'');');
        END;
        """,
        "CREATE VIEW dbo.obs_toys AS SELECT id, name, qty FROM dbo.obs_toy;",
        """
        CREATE TRIGGER dbo.obs_instead ON dbo.obs_toys INSTEAD OF INSERT, UPDATE, DELETE AS
        BEGIN
            SET NOCOUNT ON;
            INSERT INTO dbo.obs_noted (what, cu, bytes, up, tn, tn_after, tn_instead, ev)
            SELECT 'instead of', CONVERT(varchar(20), COLUMNS_UPDATED(), 1), DATALENGTH(COLUMNS_UPDATED()), IIF(UPDATE(name), 1, 0), TRIGGER_NESTLEVEL(),
                   TRIGGER_NESTLEVEL(@@PROCID, 'AFTER', 'DML'), TRIGGER_NESTLEVEL(@@PROCID, 'IOT', 'DML'), IIF(EVENTDATA() IS NULL, 'null', 'value');
        END;
        """,
        """
        CREATE TRIGGER obs_ddl ON DATABASE FOR CREATE_TABLE AS
        BEGIN
            SET NOCOUNT ON;
            INSERT INTO dbo.obs_noted (what, cu, tn, tn_after, ev)
            SELECT 'ddl', CONVERT(varchar(20), COLUMNS_UPDATED(), 1), TRIGGER_NESTLEVEL(), TRIGGER_NESTLEVEL(@@PROCID, 'AFTER', 'DDL'), IIF(EVENTDATA() IS NULL, 'null', 'value');
            DECLARE @id int = @@PROCID;
            EXECUTE dbo.obs_from_trigger 'procedure from ddl', @id;
        END;
        """,
    ];

    /// <summary>
    /// Runs <paramref name="check"/> at each of <see cref="RecentLevels"/> in a database of its own, with <see cref="Triggers"/> in it,
    /// each fired.
    /// </summary>
    private async Task WithFiredTriggersAsync(Func<Server.ScratchDatabase, CancellationToken, Task> check)
    {
        await server.RequireAsync();
        foreach (var level in server.Levels(RecentLevels))
            await WithFiredTriggersAsync(level, check);
    }

    private async Task WithFiredTriggersAsync(int level, Func<Server.ScratchDatabase, CancellationToken, Task> check)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await FireAsync(scratch, level, token);
        await check(scratch, token);
    }

    private static async Task FireAsync(Server.ScratchDatabase scratch, int level, CancellationToken token)
    {
        await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
        foreach (var batch in Triggers)
            await scratch.ExecuteAsync(batch, token);
        await scratch.ExecuteAsync("TRUNCATE TABLE dbo.obs_noted;", token);
        foreach (var statement in new[]
        {
            "INSERT INTO dbo.obs_toy (id) VALUES (4);",
            "UPDATE dbo.obs_toy SET qty = 5 WHERE id = 4;",
            "UPDATE dbo.obs_toy SET name = N'top' WHERE id < 0;",
            "DELETE FROM dbo.obs_toy WHERE id = 4;",
            "INSERT INTO dbo.obs_toys (id, name) VALUES (5, N'ball');",
            "UPDATE dbo.obs_toys SET qty = 1;",
            "DELETE FROM dbo.obs_toys;",
            "CREATE TABLE dbo.obs_made (x int NULL);",
        })
        {
            await scratch.ExecuteAsync(statement, token);
        }
    }

    [Fact]
    public async Task Columns_updated_is_varbinary_4000_and_null_outside_a_dml_trigger_even_in_a_procedure_one_runs()
    {
        // In a DML trigger, AFTER or INSTEAD OF, it is a bit for each column of the table, two bytes here, set for the columns the
        // statement names: every column for an insert, those set for an update (one changing no row too), none for a delete,
        // which gives no bytes, never NULL. Outside one it is NULL: in a batch, a procedure, a procedure or dynamic SQL a DML
        // trigger runs, and a DDL trigger.
        await WithFiredTriggersAsync(async (scratch, token) =>
        {
            Assert.Equal("a varbinary(4000) null", await DescribeIn(scratch, "SELECT COLUMNS_UPDATED() AS a", token));
            Assert.Equal(
                "what,cu,bytes,up: after insert,0x07,1,1;procedure from after insert,null,null,null;dynamic sql,null,null,null;"
                + "after update,0x04,1,0;procedure from after update,null,null,null;dynamic sql,null,null,null;"
                + "after no rows,0x02,1,1;procedure from after no rows,null,null,null;dynamic sql,null,null,null;"
                + "after delete,0x,0,0;procedure from after delete,null,null,null;dynamic sql,null,null,null;"
                + "instead of,0x07,1,1;instead of,0x04,1,0;instead of,0x,0,0;ddl,null,null,null;procedure from ddl,null,null,null",
                await InScratch(scratch, "SELECT what, cu, bytes, up FROM dbo.obs_noted ORDER BY n;", token));
            Assert.Equal("v: null", await InScratch(scratch, "SELECT CONVERT(varchar(20), COLUMNS_UPDATED(), 1) AS v;", token));
        });
    }

    [Fact]
    public async Task Eventdata_is_untyped_xml_and_null_outside_a_ddl_trigger_even_in_a_procedure_one_runs()
    {
        // XML of no schema collection, a fragment as any untyped xml may be. A value only in the DDL trigger itself: NULL in a
        // batch, a procedure, a DML trigger of either kind, and a procedure or dynamic SQL either kind of trigger runs.
        await WithFiredTriggersAsync(async (scratch, token) =>
        {
            Assert.Equal(
                "ev: xml,0,null",
                await InScratch(scratch, "SELECT CONCAT(system_type_name, ',', is_xml_document, ',', ISNULL(xml_collection_name, 'null')) AS ev FROM sys.dm_exec_describe_first_result_set(N'SELECT EVENTDATA() AS e', NULL, 0);", token));
            Assert.Equal(
                "what,ev: after insert,null;procedure from after insert,null;dynamic sql,null;after update,null;procedure from after update,null;dynamic sql,null;"
                + "after no rows,null;procedure from after no rows,null;dynamic sql,null;after delete,null;procedure from after delete,null;dynamic sql,null;"
                + "instead of,null;instead of,null;instead of,null;ddl,value;procedure from ddl,null",
                await InScratch(scratch, "SELECT what, ev FROM dbo.obs_noted ORDER BY n;", token));
            Assert.Equal("v: null", await InScratch(scratch, "SELECT IIF(EVENTDATA() IS NULL, 'null', 'value') AS v;", token));
        });
    }

    [Fact]
    public async Task Trigger_nestlevel_is_int_and_null_only_for_a_null_argument_in_and_out_of_a_trigger()
    {
        // With no argument: 0 outside a trigger, the depth inside one and in a procedure or dynamic SQL one runs. With an id, alone
        // or with a type and a category: how deep that trigger is, 0 where it isn't running, and NULL when an argument is NULL. A
        // type that isn't AFTER or IOT, an IOT DDL trigger and two arguments are refused (225).
        await WithFiredTriggersAsync(async (scratch, token) =>
        {
            Assert.Equal(
                "a int null, b int null, c int null",
                await DescribeIn(scratch, "SELECT TRIGGER_NESTLEVEL() AS a, TRIGGER_NESTLEVEL(1) AS b, TRIGGER_NESTLEVEL(1, 'AFTER', 'DML') AS c", token));
            Assert.Equal(
                "what,tn,tn_after,tn_instead,tn_id: after insert,1,1,0,1;procedure from after insert,1,1,0,1;dynamic sql,1,null,null,null;"
                + "after update,1,1,0,1;procedure from after update,1,1,0,1;dynamic sql,1,null,null,null;"
                + "after no rows,1,1,0,1;procedure from after no rows,1,1,0,1;dynamic sql,1,null,null,null;"
                + "after delete,1,1,0,1;procedure from after delete,1,1,0,1;dynamic sql,1,null,null,null;"
                + "instead of,1,0,1,null;instead of,1,0,1,null;instead of,1,0,1,null;ddl,1,1,null,null;procedure from ddl,1,0,0,1",
                await InScratch(scratch, "SELECT what, tn, tn_after, tn_instead, tn_id FROM dbo.obs_noted ORDER BY n;", token));
            Assert.Equal(
                "a,b,c,d,e,f,g: 0,0,0,0,null,null,null",
                await InScratch(scratch, """
                    DECLARE @n int = NULL, @type varchar(10) = 'after', @category varchar(10) = 'dml';
                    SELECT TRIGGER_NESTLEVEL() AS a, TRIGGER_NESTLEVEL(OBJECT_ID(N'dbo.obs_after')) AS b, TRIGGER_NESTLEVEL(OBJECT_ID(N'dbo.obs_after'), 'AFTER', 'DML') AS c,
                           TRIGGER_NESTLEVEL(1, @type, @category) AS d, TRIGGER_NESTLEVEL(@n) AS e, TRIGGER_NESTLEVEL(@n, 'AFTER', 'DML') AS f,
                           TRIGGER_NESTLEVEL(0, NULL, 'DML') AS g;
                    """, token));
            Assert.Equal(
                "225 225 225",
                string.Join(' ', [
                    await Outcome(scratch, "SELECT TRIGGER_NESTLEVEL(1, 'INSTEAD OF', 'DML');", token),
                    await Outcome(scratch, "SELECT TRIGGER_NESTLEVEL(1, 'IOT', 'DDL');", token),
                    await Outcome(scratch, "SELECT TRIGGER_NESTLEVEL(1, 'AFTER');", token),
                ]));
        });
    }

    [Fact]
    public async Task Update_of_a_column_is_refused_outside_a_trigger()
    {
        // In a batch and in a procedure, which is then not created (140): no procedure, function or query holds one. In a trigger
        // it is a condition (Columns_updated_is_varbinary_4000_and_null_outside_a_dml_trigger_even_in_a_procedure_one_runs).
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync(Toys, token);
        foreach (var level in server.Levels(RecentLevels))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            Assert.Equal(
                "140 140 140 ok",
                string.Join(' ', [
                    await Outcome(scratch, "IF UPDATE(name) SELECT 1 AS one;", token),
                    await Outcome(scratch, "CREATE PROCEDURE dbo.obs_updated AS IF UPDATE(name) SELECT 1 AS one;", token),
                    await Outcome(scratch, "CREATE FUNCTION dbo.obs_updated() RETURNS int AS BEGIN RETURN IIF(UPDATE(name), 1, 0); END;", token),
                    await Outcome(scratch, "IF OBJECT_ID(N'dbo.obs_updated') IS NOT NULL THROW 50000, 'made', 1;", token),
                ]));
        }
    }

    [Fact]
    public async Task Ident_seed_and_ident_incr_are_numeric_38_0_and_null_for_a_table_without_an_identity_a_missing_one_or_one_the_caller_cannot_see()
    {
        // A value for a table with an identity of any integer or decimal type, a temporary table, and a view that reads one's
        // identity column; NULL for a table without one, a name that names nothing, a NULL name, and a table the caller has no permission on,
        // which granting SELECT shows. As IDENT_CURRENT (decision 0174).
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync(Toys, token);
        await scratch.ExecuteAsync("""
            CREATE TABLE dbo.obs_big (id bigint IDENTITY(-5, 3) PRIMARY KEY);
            CREATE TABLE dbo.obs_wide (id decimal(30,0) IDENTITY(10000000000000000000000000000, 2) PRIMARY KEY);
            CREATE USER obs_nobody WITHOUT LOGIN;
            """, token);
        await scratch.ExecuteAsync("CREATE VIEW dbo.obs_view AS SELECT id FROM dbo.obs_big;", token);
        foreach (var level in server.Levels(RecentLevels))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            Assert.Equal(
                "a numeric(38,0) null, b numeric(38,0) null",
                await DescribeIn(scratch, "SELECT IDENT_SEED('dbo.obs_big') AS a, IDENT_INCR('dbo.obs_big') AS b", token));
            Assert.Equal(
                "s,i,ws,wi,ts,ti: -5,3,10000000000000000000000000000,2,7,2 | a,b,c,d,e,f,g,h: null,null,-5,3,null,null,null,null"
                + " | hidden_s,hidden_i: null,null | granted_s,granted_i: -5,3",
                await InScratch(scratch, """
                    CREATE TABLE #obs_temp (id int IDENTITY(7, 2));
                    SELECT IDENT_SEED('dbo.obs_big') AS s, IDENT_INCR('dbo.obs_big') AS i, IDENT_SEED('dbo.obs_wide') AS ws, IDENT_INCR('dbo.obs_wide') AS wi,
                           IDENT_SEED('#obs_temp') AS ts, IDENT_INCR('tempdb..#obs_temp') AS ti;
                    DECLARE @n nvarchar(10) = NULL;
                    SELECT IDENT_SEED('dbo.obs_toy') AS a, IDENT_INCR('dbo.obs_toy') AS b, IDENT_SEED('dbo.obs_view') AS c, IDENT_INCR('dbo.obs_view') AS d,
                           IDENT_SEED('dbo.obs_nothing') AS e, IDENT_INCR('dbo.obs_nothing') AS f, IDENT_SEED(@n) AS g, IDENT_INCR(@n) AS h;
                    EXECUTE AS USER = 'obs_nobody';
                    SELECT IDENT_SEED('dbo.obs_big') AS hidden_s, IDENT_INCR('dbo.obs_big') AS hidden_i;
                    REVERT;
                    GRANT SELECT ON dbo.obs_big TO obs_nobody;
                    EXECUTE AS USER = 'obs_nobody';
                    SELECT IDENT_SEED('dbo.obs_big') AS granted_s, IDENT_INCR('dbo.obs_big') AS granted_i;
                    REVERT;
                    REVOKE SELECT ON dbo.obs_big FROM obs_nobody;
                    """, token));
        }
    }

    [Fact]
    public async Task Datefirst_is_a_tinyint_from_1_to_7_never_null_and_set_datefirst_refuses_others()
    {
        // The server describes it as nullable, but each state gives 1 to 7: SET DATEFIRST refuses any other, a NULL variable (2742)
        // and a NULL literal (2743), and SET LANGUAGE sets the language's own. An earlier SET DATEFIRST holds over a later SET
        // LANGUAGE only within the same batch; in a later batch of the same session SET LANGUAGE sets the language's. Neither
        // decides the type. A procedure's, a trigger's and activation's are the
        // session's (The_session_and_server_values_are_never_null_in_a_batch_a_module_a_trigger_dynamic_sql_a_transaction_or_activation).
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        foreach (var level in server.Levels(RecentLevels))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            Assert.Equal("a tinyint null", await DescribeIn(scratch, "SELECT @@DATEFIRST AS a", token));
            Assert.Equal(
                "fresh,german,english,set,kept: 7,1,7,3,3",
                await InScratch(scratch, """
                    DECLARE @fresh tinyint = @@DATEFIRST;
                    SET LANGUAGE Deutsch;
                    DECLARE @german tinyint = @@DATEFIRST;
                    SET LANGUAGE us_english;
                    DECLARE @english tinyint = @@DATEFIRST;
                    SET DATEFIRST 3;
                    DECLARE @set tinyint = @@DATEFIRST;
                    SET LANGUAGE Deutsch;
                    SELECT @fresh AS fresh, @german AS german, @english AS english, @set AS [set], @@DATEFIRST AS kept;
                    """, token));
            Assert.Equal("3 1", await AcrossBatches());
            Assert.Equal(
                "2742 2742 2742 2743",
                string.Join(' ', [
                    await Outcome(scratch, "SET DATEFIRST 0;", token),
                    await Outcome(scratch, "SET DATEFIRST 8;", token),
                    await Outcome(scratch, "DECLARE @n int = NULL; SET DATEFIRST @n;", token),
                    await Outcome(scratch, "SET DATEFIRST NULL;", token),
                ]));
        }

        // SET DATEFIRST 3 in one batch, SET LANGUAGE Deutsch in the next, of one session: @@DATEFIRST after each.
        async Task<string> AcrossBatches()
        {
            await using var session = await scratch.SessionAsync(token);
            var seen = new List<string>();
            foreach (var batch in new[] { "SET DATEFIRST 3; SELECT @@DATEFIRST;", "SET LANGUAGE Deutsch; SELECT @@DATEFIRST;" })
            {
                await using var command = session.Command(batch);
                seen.Add(Convert.ToString(await command.ExecuteScalarAsync(token), CultureInfo.InvariantCulture)!);
            }

            return string.Join(' ', seen);
        }
    }
}
