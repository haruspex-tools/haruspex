using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

// The values a call reads from its session or its server that the session values of FunctionObservationTests.Session.cs leave
// out: the configuration functions (@@SPID, @@PROCID, @@NESTLEVEL and the settings), the row versions, HOST_ID, CURRENT_REQUEST_ID,
// CONTEXT_INFO, @@REMSERVER, GETANSINULL, and the calls of sql_variant. Each has a type the server fixes, and is nullable unless
// it is never NULL in any state (decision 0146). Inference's README.md, "Session values", gives the rules these rest on.
public partial class FunctionObservationTests
{
    /// <summary>The values typed never null, each written v when it is a value and N when it is NULL, in this order.</summary>
    private const string NeverNullFlags = """
        CONCAT(IIF(@@SPID IS NULL, 'N', 'v'), IIF(@@PROCID IS NULL, 'N', 'v'), IIF(@@NESTLEVEL IS NULL, 'N', 'v'),
               IIF(@@OPTIONS IS NULL, 'N', 'v'), IIF(@@TEXTSIZE IS NULL, 'N', 'v'), IIF(@@LOCK_TIMEOUT IS NULL, 'N', 'v'),
               IIF(@@MAX_CONNECTIONS IS NULL, 'N', 'v'), IIF(@@MAX_PRECISION IS NULL, 'N', 'v'), IIF(@@LANGID IS NULL, 'N', 'v'),
               IIF(@@DBTS IS NULL, 'N', 'v'), IIF(MIN_ACTIVE_ROWVERSION() IS NULL, 'N', 'v'), IIF(HOST_ID() IS NULL, 'N', 'v'),
               IIF(CURRENT_REQUEST_ID() IS NULL, 'N', 'v'))
        """;

    private const string EveryValue = "vvvvvvvvvvvvv";

    [Fact]
    public async Task The_session_and_server_values_are_never_null_in_a_batch_a_module_a_trigger_dynamic_sql_activation_or_at_startup()
    {
        // The server describes each as never null, and as these types: varbinary(8), not a rowversion column's binary(8), for
        // @@DBTS and MIN_ACTIVE_ROWVERSION.
        Assert.Equal(
            "a smallint, b int, c int, d int, e int, f int, g int, h tinyint, i smallint, j varbinary(8), k varbinary(8), l char(10), m int",
            await Describe("""
                SELECT @@SPID AS a, @@PROCID AS b, @@NESTLEVEL AS c, @@OPTIONS AS d, @@TEXTSIZE AS e, @@LOCK_TIMEOUT AS f,
                       @@MAX_CONNECTIONS AS g, @@MAX_PRECISION AS h, @@LANGID AS i, @@DBTS AS j, MIN_ACTIVE_ROWVERSION() AS k,
                       HOST_ID() AS l, CURRENT_REQUEST_ID() AS m
                """));
        Assert.Equal(
            "n: 0,0,0,0,0,0,0,0,0,0,0,0,0",
            (await Run([], """
                SELECT STRING_AGG(CAST(is_nullable AS varchar(5)), ',') WITHIN GROUP (ORDER BY column_ordinal) AS n
                FROM sys.dm_exec_describe_first_result_set(N'SELECT @@SPID AS a, @@PROCID AS b, @@NESTLEVEL AS c, @@OPTIONS AS d,
                    @@TEXTSIZE AS e, @@LOCK_TIMEOUT AS f, @@MAX_CONNECTIONS AS g, @@MAX_PRECISION AS h, @@LANGID AS i, @@DBTS AS j,
                    MIN_ACTIVE_ROWVERSION() AS k, HOST_ID() AS l, CURRENT_REQUEST_ID() AS m', NULL, 0);
                """)).ToString());

        var token = TestContext.Current.CancellationToken;

        // A database of its own, committed, so that a trigger, a queue's activation and a second session see what was made.
        await using var scratch = await server.ScratchAsync();
        foreach (var batch in new[]
        {
            $"CREATE FUNCTION dbo.obs_scalar() RETURNS varchar(20) AS BEGIN RETURN {NeverNullFlags}; END;",
            $"CREATE FUNCTION dbo.obs_inline() RETURNS TABLE AS RETURN SELECT {NeverNullFlags} AS x;",
            $"CREATE FUNCTION dbo.obs_multi() RETURNS @t TABLE (x varchar(20)) AS BEGIN INSERT INTO @t SELECT {NeverNullFlags}; RETURN; END;",
            "CREATE TABLE dbo.obs_seen (what nvarchar(20) NOT NULL, flags varchar(20) NOT NULL);",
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
        // trigger; and after the session's settings change what most of them hold.
        Assert.Equal(
            $"outer_procedure,f,t,m: {EveryValue},{EveryValue},{EveryValue},{EveryValue} | inner_procedure: {EveryValue} | dynamic: {EveryValue} | batch: {EveryValue} | settings: {EveryValue}",
            await Read($"""
                EXECUTE dbo.obs_outer;
                SELECT {NeverNullFlags} AS batch;
                SET TEXTSIZE 0; SET LOCK_TIMEOUT 5; SET LANGUAGE Deutsch;
                SELECT {NeverNullFlags} AS settings;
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
            "a sql_variant, b sql_variant, c sql_variant",
            await Describe("SELECT SESSION_CONTEXT(N'obs_key') AS a, CONNECTIONPROPERTY('net_transport') AS b, SESSIONPROPERTY('ANSI_NULLS') AS c"));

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
    public async Task The_session_and_server_functions_are_there_at_every_compatibility_level()
    {
        // Each form a procedure may hold, created and run at each level from 100.
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        var accepted = new List<string>();
        foreach (var level in new[] { 100, 110, 120, 130, 140, 150, 160, 170 })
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
                       @@MAX_PRECISION AS x, @@DBTS AS y, @@REMSERVER AS z, @@PROCID AS za;
                """,
                token);
            await scratch.ExecuteAsync("EXECUTE dbo.obs_every;", token);
            accepted.Add(level.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        Assert.Equal("100 110 120 130 140 150 160 170", string.Join(' ', accepted));
    }
}
