using System.Text.Json;
using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

// The values a call reads from its session or its server that the session values of FunctionObservationTests.Session.cs leave
// out: the configuration functions (@@SPID, @@PROCID, @@NESTLEVEL, @@VERSION, @@SERVERNAME and the settings), the row versions,
// what the client sent (APP_NAME, HOST_NAME, HOST_ID), the request and transaction ids, CONTEXT_INFO, @@REMSERVER, GETANSINULL,
// and the calls of sql_variant. Each has a type the server fixes, and is nullable unless
// it is never NULL in any state (decision 0146). docs/session-values.md gives the rules these rest on.
public partial class FunctionObservationTests
{
    /// <summary>The values typed never null, each written v when it is a value and N when it is NULL, in this order.</summary>
    private const string NeverNullFlags = """
        CONCAT(IIF(@@SPID IS NULL, 'N', 'v'), IIF(@@PROCID IS NULL, 'N', 'v'), IIF(@@NESTLEVEL IS NULL, 'N', 'v'),
               IIF(@@OPTIONS IS NULL, 'N', 'v'), IIF(@@TEXTSIZE IS NULL, 'N', 'v'), IIF(@@LOCK_TIMEOUT IS NULL, 'N', 'v'),
               IIF(@@MAX_CONNECTIONS IS NULL, 'N', 'v'), IIF(@@MAX_PRECISION IS NULL, 'N', 'v'), IIF(@@LANGID IS NULL, 'N', 'v'),
               IIF(@@DBTS IS NULL, 'N', 'v'), IIF(MIN_ACTIVE_ROWVERSION() IS NULL, 'N', 'v'), IIF(HOST_ID() IS NULL, 'N', 'v'),
               IIF(CURRENT_REQUEST_ID() IS NULL, 'N', 'v'), IIF(APP_NAME() IS NULL, 'N', 'v'), IIF(HOST_NAME() IS NULL, 'N', 'v'),
               IIF(@@VERSION IS NULL, 'N', 'v'), IIF(@@LANGUAGE IS NULL, 'N', 'v'), IIF(CURRENT_TRANSACTION_ID() IS NULL, 'N', 'v'),
               IIF(ORIGINAL_DB_NAME() IS NULL, 'N', 'v'), IIF(@@DATEFIRST IS NULL, 'N', 'v'), IIF(@@FETCH_STATUS IS NULL, 'N', 'v'),
               IIF(@@CURSOR_ROWS IS NULL, 'N', 'v'), IIF(CURSOR_STATUS('global', 'obs_none') IS NULL, 'N', 'v'))
        """;

    private const string EveryValue = "vvvvvvvvvvvvvvvvvvvvvvv";

    [Fact]
    public async Task The_session_and_server_values_are_never_null_in_a_batch_a_module_a_trigger_dynamic_sql_a_transaction_or_activation()
    {
        // These types: varbinary(8), not a rowversion column's binary(8), for @@DBTS and MIN_ACTIVE_ROWVERSION. The server describes
        // the first thirteen as never null, the next six and @@DATEFIRST as nullable, as it does XACT_STATE, and the cursor values as
        // never null; each gave a value in every state
        // below, and in a startup procedure (A_startup_procedure_gets_every_value_and_servername_is_null_on_a_server_with_no_local_name).
        const string Columns = """
            SELECT @@SPID AS a, @@PROCID AS b, @@NESTLEVEL AS c, @@OPTIONS AS d, @@TEXTSIZE AS e, @@LOCK_TIMEOUT AS f,
                   @@MAX_CONNECTIONS AS g, @@MAX_PRECISION AS h, @@LANGID AS i, @@DBTS AS j, MIN_ACTIVE_ROWVERSION() AS k,
                   HOST_ID() AS l, CURRENT_REQUEST_ID() AS m, APP_NAME() AS n, HOST_NAME() AS o, @@VERSION AS p, @@LANGUAGE AS q,
                   CURRENT_TRANSACTION_ID() AS r, ORIGINAL_DB_NAME() AS s, @@DATEFIRST AS t, @@FETCH_STATUS AS u, @@CURSOR_ROWS AS v,
                   CURSOR_STATUS('global', 'obs_none') AS w
            """;
        Assert.Equal(
            "a smallint, b int, c int, d int, e int, f int, g int, h tinyint, i smallint, j varbinary(8), k varbinary(8), l char(10), m int, "
            + "n nvarchar(128), o nvarchar(128), p nvarchar(300), q nvarchar(128), r bigint, s nvarchar(128), t tinyint, u int, v int, w smallint",
            await Describe(Columns));
        Assert.Equal(
            "n: 0,0,0,0,0,0,0,0,0,0,0,0,0,1,1,1,1,1,1,1,0,0,0",
            (await Run([], $"""
                SELECT STRING_AGG(CAST(is_nullable AS varchar(5)), ',') WITHIN GROUP (ORDER BY column_ordinal) AS n
                FROM sys.dm_exec_describe_first_result_set(N'{Columns.Replace("'", "''", StringComparison.Ordinal)}', NULL, 0);
                """)).ToString());

        var token = TestContext.Current.CancellationToken;

        // A database of its own, committed, so that a trigger, a queue's activation and a second session see what was made.
        await using var scratch = await server.ScratchAsync();
        foreach (var batch in new[]
        {
            $"CREATE FUNCTION dbo.obs_scalar() RETURNS varchar(30) AS BEGIN RETURN {NeverNullFlags}; END;",
            $"CREATE FUNCTION dbo.obs_inline() RETURNS TABLE AS RETURN SELECT {NeverNullFlags} AS x;",
            $"CREATE FUNCTION dbo.obs_multi() RETURNS @t TABLE (x varchar(30)) AS BEGIN INSERT INTO @t SELECT {NeverNullFlags}; RETURN; END;",
            "CREATE TABLE dbo.obs_seen (what nvarchar(30) NOT NULL, flags varchar(30) NOT NULL);",
            $"CREATE TRIGGER dbo.obs_noted ON dbo.obs_seen AFTER INSERT AS IF NOT EXISTS (SELECT 1 FROM inserted WHERE what = N'trigger') INSERT INTO dbo.obs_seen SELECT N'trigger', {NeverNullFlags};",
            $"CREATE PROCEDURE dbo.obs_inner AS SELECT {NeverNullFlags} AS inner_procedure;",
            $"""
            CREATE PROCEDURE dbo.obs_outer AS
            BEGIN
                SELECT {NeverNullFlags} AS outer_procedure, dbo.obs_scalar() AS f, (SELECT x FROM dbo.obs_inline()) AS t, (SELECT x FROM dbo.obs_multi()) AS m;
                EXECUTE dbo.obs_inner;
                EXECUTE (N'SELECT {NeverNullFlags.Replace("'", "''", StringComparison.Ordinal)} AS dynamic');
                INSERT INTO dbo.obs_seen VALUES (N'outer', 'x');
            END;
            """,
            "ALTER DATABASE CURRENT SET ENABLE_BROKER WITH ROLLBACK IMMEDIATE;",
            "ALTER DATABASE CURRENT SET ALLOW_SNAPSHOT_ISOLATION ON;",
            $"""
            CREATE PROCEDURE dbo.obs_activated AS
            BEGIN
                DECLARE @h uniqueidentifier;
                RECEIVE TOP (1) @h = conversation_handle FROM dbo.obs_queue;
                IF @h IS NOT NULL
                BEGIN
                    INSERT INTO dbo.obs_seen SELECT N'activation', {NeverNullFlags};
                    END CONVERSATION @h WITH CLEANUP;
                END;
            END;
            """,
            "CREATE QUEUE dbo.obs_queue WITH ACTIVATION (STATUS = ON, PROCEDURE_NAME = dbo.obs_activated, MAX_QUEUE_READERS = 1, EXECUTE AS OWNER);",
            "CREATE SERVICE obs_service ON QUEUE dbo.obs_queue ([DEFAULT]);",
        })
        {
            await scratch.ExecuteAsync(batch, token);
        }

        async Task<string> Read(string batch)
        {
            await using var connection = await scratch.OpenAsync(token);
#pragma warning disable CA2100 // Observation tests' own batches.
            await using var command = new SqlCommand(batch, connection);
#pragma warning restore CA2100
            return (await ObservedCall.Read(command, errorsAsMessages: false, token)).ToString();
        }

        // A value each in a batch, a procedure and the functions it calls, one it calls and the dynamic SQL it runs, and in a
        // trigger; after the session's settings change what most of them hold; and in a transaction of each kind, an explicit one
        // under snapshot isolation and an implicit one, and in a database that is read-only.
        Assert.Equal(
            $"outer_procedure,f,t,m: {EveryValue},{EveryValue},{EveryValue},{EveryValue} | inner_procedure: {EveryValue} | dynamic: {EveryValue} | batch: {EveryValue} | settings: {EveryValue} | snapshot: {EveryValue} | implicit: {EveryValue}",
            await Read($"""
                EXECUTE dbo.obs_outer;
                SELECT {NeverNullFlags} AS batch;
                SET TEXTSIZE 0; SET LOCK_TIMEOUT 5; SET LANGUAGE Deutsch;
                SELECT {NeverNullFlags} AS settings;
                SET TRANSACTION ISOLATION LEVEL SNAPSHOT;
                BEGIN TRANSACTION; SELECT {NeverNullFlags} AS snapshot; COMMIT;
                SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
                SET IMPLICIT_TRANSACTIONS ON;
                SELECT {NeverNullFlags} AS implicit;
                IF @@TRANCOUNT > 0 COMMIT;
                """));
        Assert.Equal($"what,flags: trigger,{EveryValue}", await Read("SELECT what, flags FROM dbo.obs_seen WHERE what = N'trigger';"));

        // In a procedure a queue activates, which runs in a session no client opened.
        await scratch.ExecuteAsync(
            """
            DECLARE @h uniqueidentifier;
            BEGIN DIALOG @h FROM SERVICE obs_service TO SERVICE 'obs_service' ON CONTRACT [DEFAULT] WITH ENCRYPTION = OFF;
            SEND ON CONVERSATION @h;
            """,
            token);
        Assert.Equal($"what,flags: activation,{EveryValue}", await Activated(scratch, token));

        // Last, the database made read-only, which no transaction of it can write to.
        await scratch.ExecuteAsync("ALTER DATABASE CURRENT SET READ_ONLY WITH ROLLBACK IMMEDIATE;", token);
        Assert.Equal($"read_only,f: {EveryValue},{EveryValue}", await Read($"SELECT {NeverNullFlags} AS read_only, dbo.obs_scalar() AS f;"));
    }

    /// <summary>What the activation procedure noted, once it has run: it runs apart from any session, so it is waited for.</summary>
    private static async Task<string> Activated(ScratchDatabase scratch, CancellationToken token)
    {
        for (var attempt = 0; attempt < 60; attempt++)
        {
            await using var connection = await scratch.OpenAsync(token);
            await using var command = new SqlCommand("SELECT what, flags FROM dbo.obs_seen WHERE what = N'activation';", connection);
            var seen = (await ObservedCall.Read(command, errorsAsMessages: false, token)).ToString();
            if (!seen.EndsWith(": ", StringComparison.Ordinal))
                return seen;
            await Task.Delay(TimeSpan.FromSeconds(1), token);
        }

        return "the activation procedure never ran";
    }

    [Fact]
    public async Task Context_info_is_varbinary_128_and_null_until_set_to_a_value_of_some_bytes()
    {
        Assert.Equal("a varbinary(128)", await Describe("SELECT CONTEXT_INFO() AS a"));

        // NULL before it is set and after SET CONTEXT_INFO 0x; once set, its value padded to 128 bytes, in a procedure it calls
        // too.
        Assert.Equal(
            "before: null | empty: null | after,length: 1,128 | in_procedure: 128",
            (await Run(
                ["CREATE PROCEDURE dbo.obs_context AS SELECT DATALENGTH(CONTEXT_INFO()) AS in_procedure;"],
                """
                SELECT CONTEXT_INFO() AS before;
                SET CONTEXT_INFO 0x;
                SELECT CONTEXT_INFO() AS empty;
                SET CONTEXT_INFO 0x01;
                SELECT IIF(SUBSTRING(CONTEXT_INFO(), 1, 1) = 0x01, 1, 0) AS after, DATALENGTH(CONTEXT_INFO()) AS length;
                EXECUTE dbo.obs_context;
                """)).ToString());
    }

    [Fact]
    public async Task Remserver_is_nvarchar_128_and_null_without_a_remote_caller()
    {
        Assert.Equal("a nvarchar(128)", await Describe("SELECT @@REMSERVER AS a"));
        Assert.Equal(
            "batch: null | in_procedure: null",
            (await Run(["CREATE PROCEDURE dbo.obs_remote AS SELECT @@REMSERVER AS in_procedure;"], "SELECT @@REMSERVER AS batch; EXECUTE dbo.obs_remote;")).ToString());
    }

    [Fact]
    public async Task Getansinull_is_a_smallint_of_0_or_1_and_null_only_for_a_database_it_cannot_find()
    {
        Assert.Equal("a smallint, b smallint", await Describe("SELECT GETANSINULL() AS a, GETANSINULL('master') AS b"));

        // 1 or 0 as the session's options for a new column's nullability say; of a named database, NULL when no database has
        // the name (an integer is read as a name), and a NULL or empty name is the current database.
        Assert.Equal(
            "a,b,c,d,e,f: 1,1,null,null,1,1 | default_off: 0 | default_not_on: 0",
            (await Run([], """
                DECLARE @none sysname = NULL;
                SELECT GETANSINULL() AS a, GETANSINULL('master') AS b, GETANSINULL('obs_no_such_database') AS c, GETANSINULL(1) AS d,
                       GETANSINULL(@none) AS e, GETANSINULL('') AS f;
                SET ANSI_NULL_DFLT_OFF ON;
                SELECT GETANSINULL() AS default_off;
                SET ANSI_NULL_DFLT_OFF OFF;
                SET ANSI_NULL_DFLT_ON OFF;
                SELECT GETANSINULL() AS default_not_on;
                """)).ToString());
    }

    [Fact]
    public async Task Session_context_connectionproperty_and_sessionproperty_are_sql_variant()
    {
        Assert.Equal(
            "a sql_variant, b sql_variant, c sql_variant, d sql_variant",
            await Describe("SELECT SESSION_CONTEXT(N'obs_key') AS a, CONNECTIONPROPERTY('net_transport') AS b, SESSIONPROPERTY('ANSI_NULLS') AS c, SQL_VARIANT_PROPERTY(1, 'BaseType') AS d"));

        // SQL_VARIANT_PROPERTY's own value is of a type its property decides: a name, a number, a collation, or NULL for a property
        // it doesn't know and one the value has none of.
        Assert.Equal(
            "a,b,c,d,e: int,4,SQL_Latin1_General_CP1_CI_AS,null,null",
            (await Run([], """
                SELECT CAST(SQL_VARIANT_PROPERTY(CAST(1 AS sql_variant), 'BaseType') AS nvarchar(20)) AS a,
                       CAST(SQL_VARIANT_PROPERTY(CAST(1 AS sql_variant), 'MaxLength') AS nvarchar(20)) AS b,
                       CAST(SQL_VARIANT_PROPERTY(CAST(N'x' COLLATE SQL_Latin1_General_CP1_CI_AS AS sql_variant), 'Collation') AS nvarchar(60)) AS c,
                       SQL_VARIANT_PROPERTY(CAST(1 AS sql_variant), 'Collation') AS d, SQL_VARIANT_PROPERTY(CAST(1 AS sql_variant), 'obs_none') AS e;
                """)).ToString());

        // Each value of its own base type, as set or as the property is; NULL for a key never set or a property it doesn't know.
        Assert.Equal(
            "a,b,c,d,e,f: int,nvarchar,int,null,null,null",
            (await Run([], """
                EXECUTE sp_set_session_context N'obs_key', 5;
                SELECT SQL_VARIANT_PROPERTY(SESSION_CONTEXT(N'obs_key'), 'BaseType') AS a,
                       SQL_VARIANT_PROPERTY(CONNECTIONPROPERTY('net_transport'), 'BaseType') AS b,
                       SQL_VARIANT_PROPERTY(SESSIONPROPERTY('ANSI_NULLS'), 'BaseType') AS c,
                       SESSION_CONTEXT(N'obs_never_set') AS d, CONNECTIONPROPERTY('obs_none') AS e, SESSIONPROPERTY('obs_none') AS f;
                """)).ToString());
    }

    [Fact]
    public async Task Newsequentialid_is_refused_outside_a_columns_default()
    {
        Assert.Equal(" ! 302", (await Run([], "EXECUTE (N'CREATE PROCEDURE dbo.obs_sequential AS SELECT NEWSEQUENTIALID() AS g;');")).ToString());
        Assert.Equal(
            "n: 1",
            (await Run(["CREATE TABLE dbo.obs_keyed (g uniqueidentifier NOT NULL DEFAULT NEWSEQUENTIALID(), n int NOT NULL);"], "INSERT INTO dbo.obs_keyed (n) VALUES (1); SELECT COUNT(g) AS n FROM dbo.obs_keyed;")).ToString());
    }

    [Fact]
    public async Task The_servers_time_zone_is_nvarchar_128_and_no_null_was_seen_on_linux()
    {
        Assert.Equal("a nvarchar(128), b nvarchar(128)", await Describe("SELECT CURRENT_TIMEZONE() AS a, CURRENT_TIMEZONE_ID() AS b"));

        // The server describes both as nullable and takes them from its host, which here runs Linux. Each had a value; on Windows, where
        // a zone can be missing or a host's own, none was observed, so this says nothing of one there.
        Assert.Equal(
            "a,b: 1,1",
            (await Run([], "SELECT IIF(CURRENT_TIMEZONE() IS NULL, 0, 1) AS a, IIF(CURRENT_TIMEZONE_ID() IS NULL, 0, 1) AS b;")).ToString());
        Assert.Equal("a: Linux", (await Run([], "SELECT host_platform AS a FROM sys.dm_os_host_info;")).ToString());
    }

    [Fact]
    public async Task The_session_and_server_functions_are_there_at_every_compatibility_level()
    {
        // Each form a procedure may hold, created and run at each level from 100.
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        var accepted = new List<string>();
        foreach (var level in server.Levels(100, 110, 120, 130, 140, 150, 160, 170))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            await scratch.ExecuteAsync(
                """
                CREATE OR ALTER PROCEDURE dbo.obs_every AS
                SELECT APP_NAME() AS a, HOST_NAME() AS b, HOST_ID() AS c, CONTEXT_INFO() AS d, SESSION_CONTEXT(N'k') AS e,
                       CONNECTIONPROPERTY('net_transport') AS f, SESSIONPROPERTY('ANSI_NULLS') AS g, CURRENT_REQUEST_ID() AS h,
                       CURRENT_TRANSACTION_ID() AS i, MIN_ACTIVE_ROWVERSION() AS j, GETANSINULL() AS k, GETANSINULL('master') AS l,
                       @@SPID AS m, @@SERVERNAME AS n, @@SERVICENAME AS o, @@VERSION AS p, @@LANGUAGE AS q, @@LANGID AS r,
                       @@NESTLEVEL AS s, @@OPTIONS AS t, @@TEXTSIZE AS u, @@LOCK_TIMEOUT AS v, @@MAX_CONNECTIONS AS w,
                       @@MAX_PRECISION AS x, @@DBTS AS y, @@REMSERVER AS z, @@PROCID AS za, CURRENT_TIMEZONE() AS zb,
                       CURRENT_TIMEZONE_ID() AS zc;
                """,
                token);
            Assert.Equal(server.Has(ServerFeature.CurrentDate) ? "ok" : "156", await Outcome(scratch, "CREATE OR ALTER PROCEDURE dbo.obs_today AS SELECT CURRENT_DATE AS zd;", token));
            await scratch.ExecuteAsync("EXECUTE dbo.obs_every;", token);
            accepted.Add(level.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        Assert.Equal(string.Join(' ', server.Levels(100, 110, 120, 130, 140, 150, 160, 170)), string.Join(' ', accepted));
    }

    [Fact]
    public async Task App_name_and_host_name_are_nvarchar_128_and_empty_not_null_for_a_client_that_sends_neither()
    {
        Assert.Equal("a nvarchar(128), b nvarchar(128)", await Describe("SELECT APP_NAME() AS a, HOST_NAME() AS b"));

        // SqlClient always sends both names, so the login is made in Node, by tedious with its login changed to leave each out
        // (tests/emit-check/src/login.mjs). A name left out is the empty string, not NULL; HOST_ID() is the process id sent.
        await using var scratch = await server.ScratchAsync();
        Assert.Equal("app named, host named, process 1", await LoggedIn(scratch, "none"));
        Assert.Equal("app empty, host named, process 1", await LoggedIn(scratch, "app"));
        Assert.Equal("app named, host empty, process 1", await LoggedIn(scratch, "host"));
        Assert.Equal("app empty, host empty, process 0", await LoggedIn(scratch, "app,host,pid"));
    }

    /// <summary>
    /// What a session whose login leaves out <paramref name="leftOut"/> gets: each name as null, empty (no bytes) or named, and
    /// <c>HOST_ID()</c> as the process 0 or 1 for any other.
    /// </summary>
    private static async Task<string> LoggedIn(ScratchDatabase scratch, string leftOut)
    {
        EmitCheckPackage.RequireNode(RepositoryPaths.EmitCheck, "the login was not made");
        EmitCheckPackage.EnsureInstalled(RepositoryPaths.EmitCheck);
        var folder = Path.Combine(RepositoryPaths.EmitCheck, "accept", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            Assert.True(
                EmitCheckPackage.TryRun(
                    "node",
                    [Path.Combine("src", "login.mjs"), folder, leftOut],
                    RepositoryPaths.EmitCheck,
                    new Dictionary<string, string> { ["HARUSPEX_DRIVER_CONFIG"] = scratch.DriverConfig },
                    out var output,
                    out var why),
                $"The login script failed ({why}):\n{output}");
            using var observed = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(folder, "login.json"), TestContext.Current.CancellationToken));
            var row = observed.RootElement;
            if (row.TryGetProperty("error", out var error))
                return "error: " + error.GetString();
            string Name(string name, string length) => row.GetProperty(name).ValueKind == JsonValueKind.Null
                ? $"{name} null"
                : row.GetProperty(length).GetInt32() == 0 ? $"{name} empty" : $"{name} named";
            var process = row.GetProperty("hostId").ValueKind == JsonValueKind.Null ? "null" : row.GetProperty("hostId").GetString()!.Trim() == "0" ? "0" : "1";
            return $"{Name("app", "appLength")}, {Name("host", "hostLength")}, process {process}";
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task A_startup_procedure_gets_every_value_and_servername_is_null_on_a_server_with_no_local_name()
    {
        // Both need the server restarted, so this starts one of its own (RestartedServer), removed after. A startup procedure runs
        // in a session no client opened; @@SERVERNAME reads the local server's row, which sp_dropserver removes from the next start on,
        // and so does PUBLISHINGSERVERNAME().
        await server.RequireAsync();
        var token = TestContext.Current.CancellationToken;
        await using var own = await RestartedServer.StartAsync(TestContext.Current.SendDiagnosticMessage, token);
        Task<string> Read(string batch) => own.ReadAsync(batch, token);

        // Each value the startup procedure reads is kept as it is, and @@SERVICENAME beside them (not typed: a named instance's
        // needs Windows).
        Assert.Equal("named: 1", await Read("""
            CREATE TABLE dbo.obs_started (
                s_spid smallint NULL, s_procid int NULL, s_nestlevel int NULL, s_options int NULL, s_textsize int NULL, s_lock_timeout int NULL,
                s_max_connections int NULL, s_max_precision tinyint NULL, s_langid smallint NULL, s_dbts varbinary(8) NULL,
                s_min_active_rowversion varbinary(8) NULL, s_host_id char(10) NULL, s_current_request_id int NULL, s_app_name nvarchar(128) NULL,
                s_host_name nvarchar(128) NULL, s_version nvarchar(300) NULL, s_language nvarchar(128) NULL, s_current_transaction_id bigint NULL,
                s_original_db_name nvarchar(128) NULL, s_datefirst tinyint NULL, s_fetch_status int NULL, s_cursor_rows int NULL,
                s_cursor_status smallint NULL, service_name nvarchar(128) NULL, counters varchar(20) NULL);
            EXECUTE (N'CREATE PROCEDURE dbo.obs_startup AS
                INSERT INTO dbo.obs_started
                SELECT @@SPID, @@PROCID, @@NESTLEVEL, @@OPTIONS, @@TEXTSIZE, @@LOCK_TIMEOUT, @@MAX_CONNECTIONS, @@MAX_PRECISION, @@LANGID,
                       @@DBTS, MIN_ACTIVE_ROWVERSION(), HOST_ID(), CURRENT_REQUEST_ID(), APP_NAME(), HOST_NAME(), @@VERSION, @@LANGUAGE,
                       CURRENT_TRANSACTION_ID(), ORIGINAL_DB_NAME(), @@DATEFIRST, @@FETCH_STATUS, @@CURSOR_ROWS,
                       CURSOR_STATUS(''global'', ''obs_none''), @@SERVICENAME,
                       CONCAT(IIF(@@CONNECTIONS IS NULL, ''N'', ''v''), IIF(@@CPU_BUSY IS NULL, ''N'', ''v''), IIF(@@IDLE IS NULL, ''N'', ''v''),
                              IIF(@@IO_BUSY IS NULL, ''N'', ''v''), IIF(@@PACK_RECEIVED IS NULL, ''N'', ''v''), IIF(@@PACK_SENT IS NULL, ''N'', ''v''),
                              IIF(@@PACKET_ERRORS IS NULL, ''N'', ''v''), IIF(@@TOTAL_ERRORS IS NULL, ''N'', ''v''), IIF(@@TOTAL_READ IS NULL, ''N'', ''v''),
                              IIF(@@TOTAL_WRITE IS NULL, ''N'', ''v''), IIF(@@TIMETICKS IS NULL, ''N'', ''v''));');
            EXECUTE sp_procoption N'dbo.obs_startup', 'startup', 'on';
            SELECT IIF(@@SERVERNAME IS NULL, 0, 1) AS named;
            DECLARE @name sysname = @@SERVERNAME;
            EXECUTE sp_dropserver @name;
            """));

        await own.RestartAsync(token);

        // The startup procedure runs once the server is up, apart from any session, so it is waited for. Each value is there; the
        // names a client would send are empty, as no client opened the session, and so is the database it would name.
        const string Started = """
            SELECT CONCAT(IIF(s_spid IS NULL, 'N', 'v'), IIF(s_procid IS NULL, 'N', 'v'), IIF(s_nestlevel IS NULL, 'N', 'v'),
                   IIF(s_options IS NULL, 'N', 'v'), IIF(s_textsize IS NULL, 'N', 'v'), IIF(s_lock_timeout IS NULL, 'N', 'v'),
                   IIF(s_max_connections IS NULL, 'N', 'v'), IIF(s_max_precision IS NULL, 'N', 'v'), IIF(s_langid IS NULL, 'N', 'v'),
                   IIF(s_dbts IS NULL, 'N', 'v'), IIF(s_min_active_rowversion IS NULL, 'N', 'v'), IIF(s_host_id IS NULL, 'N', 'v'),
                   IIF(s_current_request_id IS NULL, 'N', 'v'), IIF(s_app_name IS NULL, 'N', 'v'), IIF(s_host_name IS NULL, 'N', 'v'),
                   IIF(s_version IS NULL, 'N', 'v'), IIF(s_language IS NULL, 'N', 'v'), IIF(s_current_transaction_id IS NULL, 'N', 'v'),
                   IIF(s_original_db_name IS NULL, 'N', 'v'), IIF(s_datefirst IS NULL, 'N', 'v'), IIF(s_fetch_status IS NULL, 'N', 'v'),
                   IIF(s_cursor_rows IS NULL, 'N', 'v'), IIF(s_cursor_status IS NULL, 'N', 'v')) AS flags,
                   DATALENGTH(s_app_name) AS app_name, DATALENGTH(s_host_name) AS host_name, DATALENGTH(s_original_db_name) AS original_db_name, service_name, counters
            FROM dbo.obs_started;
            """;
        var started = "";
        for (var attempt = 0; attempt < 60 && !started.Contains(EveryValue, StringComparison.Ordinal); attempt++)
        {
            started = await Read(Started);
            if (!started.Contains(EveryValue, StringComparison.Ordinal))
                await Task.Delay(TimeSpan.FromSeconds(1), token);
        }

        Assert.Equal($"flags,app_name,host_name,original_db_name,service_name,counters: {EveryValue},0,0,0,MSSQLSERVER,{EveryCounter}", started);
        Assert.Equal("servername,publisher,row: null,null,0", await Read("SELECT @@SERVERNAME AS servername, PUBLISHINGSERVERNAME() AS publisher, (SELECT COUNT(*) FROM sys.servers WHERE server_id = 0) AS row;"));
    }

    [Fact]
    public async Task The_login_functions_are_nvarchar_int_or_varbinary_and_null_for_a_user_without_a_login_or_a_login_that_is_missing()
    {
        // Observed on Linux only, so none is typed (decision 0173): a login known only through a Windows group, the state most
        // likely to give NULL, can't be made here. ORIGINAL_LOGIN() is nvarchar(4000), the others their names' and ids' types.
        Assert.Equal(
            "a nvarchar(128), b nvarchar(128), c nvarchar(128), d nvarchar(128), e int, f varbinary(85), g nvarchar(128), h nvarchar(128), i nvarchar(4000)",
            await Describe("SELECT CURRENT_USER AS a, SESSION_USER AS b, SYSTEM_USER AS c, USER AS d, SUSER_ID() AS e, SUSER_SID() AS f, SUSER_NAME() AS g, SUSER_SNAME() AS h, ORIGINAL_LOGIN() AS i"));

        // As a user without a login, SUSER_ID() is NULL, and SUSER_NAME(), SUSER_SNAME() and SYSTEM_USER are the user's SID as
        // text; ORIGINAL_LOGIN() is still the login that connected. Each form given a login or an id that names none is NULL.
        Assert.Equal(
            "e,f,g,h,i,c,a: null,1,S-1-9-3,S-1-9-3,1,S-1-9-3,obs_no_login | a,b,c,d,e,f: null,null,null,null,null,null",
            (await Run(["CREATE USER obs_no_login WITHOUT LOGIN;"], """
                EXECUTE AS USER = 'obs_no_login';
                SELECT SUSER_ID() AS e, IIF(SUSER_SID() IS NULL, 0, 1) AS f, LEFT(SUSER_NAME(), 7) AS g, LEFT(SUSER_SNAME(), 7) AS h,
                       IIF(ORIGINAL_LOGIN() IS NULL, 0, 1) AS i, LEFT(SYSTEM_USER, 7) AS c, CURRENT_USER AS a;
                REVERT;
                DECLARE @none sysname = NULL;
                SELECT SUSER_ID(N'obs_no_such_login') AS a, SUSER_SID(N'obs_no_such_login') AS b, SUSER_NAME(99999) AS c,
                       SUSER_SNAME(0x0102) AS d, SUSER_ID(@none) AS e, SUSER_SNAME(NULL) AS f;
                """)).ToString());
    }
}
