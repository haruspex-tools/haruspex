using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

// The security rowset functions, sys.fn_my_permissions, sys.fn_builtin_permissions and sys.fn_get_audit_file: their columns, when
// those hold NULL, the names they are called by and the levels that have them. Every user, function and audit here is invented,
// made by the test and gone with it. docs/built-in-functions.md, "The system rowsets", gives the rules these rest on.
public partial class FunctionObservationTests
{
    /// <summary>The permission rowsets' columns as the server describes them: name, type, collation and whether it may be NULL.</summary>
    private const string PermissionColumns =
        "SELECT name + ' ' + system_type_name + ' ' + collation_name + IIF(is_nullable = 1, ' null', ' not null') AS c "
        + "FROM sys.dm_exec_describe_first_result_set(@q, NULL, 0) ORDER BY column_ordinal;";

    [Fact]
    public async Task The_permission_rowsets_have_fixed_columns_whatever_the_level_or_the_databases_collation()
    {
        // The same at 160 and 170, and in a database of another collation and code page: each column keeps its own collation.
        // The server describes every column as nullable; the rows never hold NULL (the tests below).
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Cyrillic_General_CI_AS");
        var described = new List<string>();
        foreach (var level in server.Levels(160, 170))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            await using var connection = await scratch.OpenAsync(token);
            foreach (var query in new[] { "SELECT * FROM sys.fn_my_permissions(NULL, N'DATABASE')", "SELECT * FROM sys.fn_builtin_permissions(DEFAULT)" })
            {
                await using var command = new SqlCommand(PermissionColumns, connection);
                command.Parameters.AddWithValue("@q", query);
                described.Add($"{level}: {(await ObservedCall.Read(command, errorsAsMessages: false, token)).Sets[0]["c: ".Length..]}");
            }
        }

        const string Mine = "entity_name nvarchar(128) Latin1_General_CI_AI null;subentity_name nvarchar(128) Latin1_General_CI_AI null;"
            + "permission_name nvarchar(60) Latin1_General_CI_AI null";
        const string Builtin = "class_desc nvarchar(60) Latin1_General_CI_AS_KS_WS null;permission_name nvarchar(60) Latin1_General_CI_AS_KS_WS null;"
            + "type varchar(4) Latin1_General_CI_AS_KS_WS null;covering_permission_name nvarchar(60) Latin1_General_CI_AS_KS_WS null;"
            + "parent_class_desc nvarchar(60) Latin1_General_CI_AS_KS_WS null;parent_covering_permission_name nvarchar(60) Latin1_General_CI_AS_KS_WS null";
        Assert.Equal([$"160: {Mine}", $"160: {Builtin}", $"170: {Mine}", $"170: {Builtin}"], described);
    }

    /// <summary>A table with two columns and a user granted nothing, for the permission rowsets to look at.</summary>
    private static readonly string[] Permissions =
    [
        "CREATE TABLE dbo.obs_perm (a int NULL, b nvarchar(10) NULL);",
        "CREATE USER obs_rowsets_nobody WITHOUT LOGIN;",
    ];

    [Fact]
    public async Task Fn_my_permissions_is_never_null_for_any_class_securable_or_caller()
    {
        // Each call: whether it gives rows, and how many NULLs its rows hold in any column. A securable that resolves to nothing,
        // a NULL one where the class needs a name, a name longer than any (300 characters) and a class the server doesn't know
        // give no rows and no error; a NULL, DEFAULT or empty class is the server's; the class is read in any case but not
        // trimmed. No row holds NULL: "none" is '' (subentity_name, for a permission on the whole securable), and entity_name is
        // 'database', 'server' or the securable as written. The same as a user granted nothing, who sees fewer rows.
        string[] calls =
        [
            "NULL, N'SERVER'", "N'x', N'SERVER'", "NULL, N'DATABASE'", "N'obs_none', N'DATABASE'", "N'dbo.obs_perm', N'OBJECT'",
            "N'[DBO].[OBS_PERM]', N'OBJECT'", "N'obs_perm', N'object'", "N'dbo.obs_none', N'OBJECT'", "NULL, N'OBJECT'", "@long, N'OBJECT'",
            "N'dbo', N'SCHEMA'", "N'dbo', N' SCHEMA '", "N'dbo', N'USER'", "N'public', N'ROLE'", "N'int', N'TYPE'", "N'sa', N'LOGIN'",
            "N'sysadmin', N'SERVER ROLE'", "N'TSQL Default TCP', N'ENDPOINT'", "NULL, NULL", "DEFAULT, DEFAULT", "NULL, N''", "NULL, N'NOPE'",
            "@name, @class",
        ];
        var counted = string.Join(" UNION ALL ", calls.Select((c, i) =>
            $"SELECT {i} AS i, IIF(COUNT(*) > 0, 'rows', 'none') AS r, SUM(IIF(p.entity_name IS NULL OR p.subentity_name IS NULL OR p.permission_name IS NULL, 1, 0)) AS n FROM sys.fn_my_permissions({c}) AS p"));
        var outcome = await Run(Permissions, $"""
            DECLARE @long nvarchar(max) = REPLICATE(CONVERT(nvarchar(max), N'x'), 300), @name sysname = N'dbo.obs_perm', @class nvarchar(60) = N'OBJECT';
            SELECT x.i, x.r, ISNULL(x.n, 0) AS n FROM ({counted}) AS x ORDER BY x.i;
            SELECT COUNT(*) AS n, SUM(IIF(p.subentity_name = N'', 1, 0)) AS whole FROM sys.fn_my_permissions(N'dbo.obs_perm', N'OBJECT') AS p;
            SELECT DISTINCT p.entity_name FROM sys.fn_my_permissions(N'[DBO].[OBS_PERM]', N'OBJECT') AS p;
            SELECT DISTINCT p.subentity_name FROM sys.fn_my_permissions(N'dbo.obs_perm', N'OBJECT') AS p WHERE p.subentity_name <> N'' ORDER BY p.subentity_name;
            EXECUTE AS USER = 'obs_rowsets_nobody';
            SELECT x.i, x.r, ISNULL(x.n, 0) AS n FROM ({counted}) AS x ORDER BY x.i;
            REVERT;
            """);

        static string Expected(params int[] none) =>
            "i,r,n: " + string.Join(";", Enumerable.Range(0, 23).Select(i => $"{i},{(none.Contains(i) ? "none" : "rows")},0"));
        Assert.Null(outcome.Error);
        Assert.Equal(Expected(1, 7, 8, 9, 11, 21), outcome.Sets[0]);
        Assert.StartsWith("n,whole: ", outcome.Sets[1], StringComparison.Ordinal);
        Assert.Equal("entity_name: [DBO].[OBS_PERM]", outcome.Sets[2]);
        Assert.Equal("subentity_name: a;b", outcome.Sets[3]);

        // To the user granted nothing: the database's own few permissions, and nothing on anything else.
        Assert.Equal(Expected([.. Enumerable.Range(0, 23).Where(i => i is not (2 or 3))]), outcome.Sets[4]);
    }

    [Fact]
    public async Task Fn_builtin_permissions_is_never_null_for_any_class()
    {
        // Every class's permissions, and every one at once for NULL, DEFAULT and ''; a class it doesn't know gives no rows, and
        // the class is read in any case. No row holds NULL: "none" is '' in the last three columns. type is always 4 bytes,
        // padded with spaces. The same to a user granted nothing.
        var outcome = await Run(Permissions, """
            SELECT COUNT(*) AS n, SUM(IIF(c.class_desc IS NULL OR p.class_desc IS NULL OR p.permission_name IS NULL OR p.type IS NULL OR p.covering_permission_name IS NULL
                                          OR p.parent_class_desc IS NULL OR p.parent_covering_permission_name IS NULL, 1, 0)) AS nulls,
                   MIN(DATALENGTH(p.type)) AS shortest, MAX(DATALENGTH(p.type)) AS longest, SUM(IIF(p.parent_class_desc = N'', 1, 0)) AS empty
            FROM (SELECT DISTINCT class_desc FROM sys.fn_builtin_permissions(DEFAULT)) AS c CROSS APPLY sys.fn_builtin_permissions(c.class_desc) AS p;
            SELECT (SELECT COUNT(*) FROM sys.fn_builtin_permissions(DEFAULT)) - (SELECT COUNT(*) FROM sys.fn_builtin_permissions(NULL)) AS a,
                   (SELECT COUNT(*) FROM sys.fn_builtin_permissions(DEFAULT)) - (SELECT COUNT(*) FROM sys.fn_builtin_permissions(N'')) AS b,
                   (SELECT COUNT(*) FROM sys.fn_builtin_permissions(N'NOPE')) AS c,
                   (SELECT COUNT(*) FROM sys.fn_builtin_permissions(N'schema')) - (SELECT COUNT(*) FROM sys.fn_builtin_permissions(N'SCHEMA')) AS d,
                   (SELECT COUNT(*) FROM sys.fn_builtin_permissions(DEFAULT) AS p WHERE p.class_desc IS NULL OR p.permission_name IS NULL OR p.type IS NULL
                       OR p.covering_permission_name IS NULL OR p.parent_class_desc IS NULL OR p.parent_covering_permission_name IS NULL) AS e;
            EXECUTE AS USER = 'obs_rowsets_nobody';
            SELECT (SELECT COUNT(*) FROM sys.fn_builtin_permissions(DEFAULT) AS p WHERE p.class_desc IS NULL OR p.permission_name IS NULL OR p.type IS NULL
                       OR p.covering_permission_name IS NULL OR p.parent_class_desc IS NULL OR p.parent_covering_permission_name IS NULL) AS e,
                   IIF((SELECT COUNT(*) FROM sys.fn_builtin_permissions(DEFAULT)) > 0, 'rows', 'none') AS r;
            REVERT;
            """);

        Assert.Null(outcome.Error);
        var all = outcome.Sets[0]["n,nulls,shortest,longest,empty: ".Length..].Split(',');
        Assert.True(int.Parse(all[0], System.Globalization.CultureInfo.InvariantCulture) > 0);
        Assert.Equal(["0", "4", "4"], all[1..4]);
        Assert.True(int.Parse(all[4], System.Globalization.CultureInfo.InvariantCulture) > 0);
        Assert.Equal("a,b,c,d,e: 0,0,0,0,0", outcome.Sets[1]);
        Assert.Equal("e,r: 0,rows", outcome.Sets[2]);
    }

    [Fact]
    public async Task A_bare_fn_name_is_the_system_rowset_whatever_the_project_defines()
    {
        // A procedure in a schema of its own calls each without a schema, where dbo and its own schema both have a function of
        // that name: the server's own is called, each time. Named with dbo, the project's is.
        string[] setup =
        [
            .. Permissions,
            "CREATE SCHEMA obs_own;",
            "CREATE FUNCTION dbo.fn_my_permissions (@a sysname, @b nvarchar(60)) RETURNS TABLE AS RETURN SELECT 1 AS dbo_mine;",
            "CREATE FUNCTION obs_own.fn_my_permissions (@a sysname, @b nvarchar(60)) RETURNS TABLE AS RETURN SELECT 1 AS own_mine;",
            "CREATE FUNCTION dbo.fn_builtin_permissions (@a nvarchar(60)) RETURNS TABLE AS RETURN SELECT 1 AS dbo_builtin;",
            "CREATE FUNCTION obs_own.fn_builtin_permissions (@a nvarchar(60)) RETURNS TABLE AS RETURN SELECT 1 AS own_builtin;",
            "CREATE FUNCTION dbo.fn_get_audit_file (@a nvarchar(260), @b nvarchar(260), @c bigint) RETURNS TABLE AS RETURN SELECT 1 AS dbo_audit;",
            "CREATE FUNCTION obs_own.fn_get_audit_file (@a nvarchar(260), @b nvarchar(260), @c bigint) RETURNS TABLE AS RETURN SELECT 1 AS own_audit;",
            """
            CREATE PROCEDURE obs_own.obs_bare AS
            DECLARE @none nvarchar(260) = CONVERT(nvarchar(260), SERVERPROPERTY('InstanceDefaultDataPath')) + N'obs_no_audit_*.sqlaudit';
            SELECT TOP (0) * FROM fn_my_permissions(NULL, N'DATABASE');
            SELECT TOP (0) * FROM fn_builtin_permissions(DEFAULT);
            SELECT TOP (0) event_time, sequence_number FROM fn_get_audit_file(@none, DEFAULT, DEFAULT);
            SELECT * FROM dbo.fn_my_permissions(NULL, N'DATABASE');
            SELECT * FROM dbo.fn_builtin_permissions(DEFAULT);
            """,
        ];
        Assert.Equal(
            "entity_name,subentity_name,permission_name:  | class_desc,permission_name,type,covering_permission_name,parent_class_desc,parent_covering_permission_name:  | "
            + "event_time,sequence_number:  | dbo_mine: 1 | dbo_builtin: 1",
            (await Run(setup, "EXEC obs_own.obs_bare;")).ToString());
    }

    [Fact]
    public async Task The_security_rowsets_are_there_at_every_compatibility_level_and_the_colon_form_at_none()
    {
        // Each form a procedure may hold, created and run at each level from 100: with sys. and without. The old ::fn_ form,
        // which ScriptDom reads, is refused at every level (195), when the procedure is created.
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        var outcomes = new List<string>();
        foreach (var level in server.Levels(100, 110, 120, 130, 140, 150, 160, 170))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            await scratch.ExecuteAsync(
                """
                CREATE OR ALTER PROCEDURE dbo.obs_rowsets AS
                DECLARE @none nvarchar(260) = CONVERT(nvarchar(260), SERVERPROPERTY('InstanceDefaultDataPath')) + N'obs_no_audit_*.sqlaudit';
                SELECT COUNT(*) AS n FROM sys.fn_my_permissions(NULL, N'DATABASE');
                SELECT COUNT(*) AS n FROM fn_my_permissions(NULL, NULL);
                SELECT COUNT(*) AS n FROM sys.fn_builtin_permissions(DEFAULT);
                SELECT COUNT(*) AS n FROM fn_builtin_permissions(NULL);
                SELECT COUNT(*) AS n FROM sys.fn_get_audit_file(@none, DEFAULT, DEFAULT);
                SELECT COUNT(*) AS n FROM fn_get_audit_file(@none, NULL, NULL);
                """,
                token);
            outcomes.Add($"{level}: {await Outcome(scratch, "EXEC dbo.obs_rowsets;", token)} "
                + $"{await Outcome(scratch, "CREATE OR ALTER PROCEDURE dbo.obs_colons AS SELECT COUNT(*) AS n FROM ::fn_my_permissions(NULL, N'DATABASE');", token)} "
                + $"{await Outcome(scratch, "CREATE OR ALTER PROCEDURE dbo.obs_colons AS SELECT COUNT(*) AS n FROM ::fn_builtin_permissions(DEFAULT);", token)}");
        }

        Assert.Equal(["100: ok 195 195", "110: ok 195 195", "120: ok 195 195", "130: ok 195 195", "140: ok 195 195", "150: ok 195 195", "160: ok 195 195", "170: ok 195 195"], outcomes);
    }

    [Fact]
    public async Task Fn_get_audit_file_gives_the_columns_of_the_servers_version_whatever_the_level()
    {
        // This server describes 49 columns, the same at 160 and 170, 23 of them never null. Microsoft's reference (read on 10 Dec
        // 2026) marks columns added in 2012, 2016 and 2017, and nine as Azure SQL Database's or Managed Instance's alone, which
        // this server gives too; and it gives some a type this server doesn't: file_name varchar(260) there, nvarchar(260) here;
        // server_principal_name sysname there, nvarchar(4000) here. So what a call gives depends on the server, which a project
        // doesn't record; that can't be observed on one server, and is why the rowset is left unknown. An audit written to a file
        // here (invented, dropped with its files whatever happens) is read back: a column the server describes as nullable holds
        // NULL, and "none" in the others is ''. A pattern that matches no file in a folder gives no rows; one whose folder is
        // missing, or NULL, is an error (33224). sys.fn_get_audit_file_v2, which the reference's list leaves out, is here too, and isn't
        // on 2022.
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        var audit = "obs_audit_" + Guid.NewGuid().ToString("N")[..12];
        const string Folder = "CONVERT(nvarchar(260), SERVERPROPERTY('InstanceDefaultDataPath'))";
        var pattern = $"{Folder} + N'{audit}_*.sqlaudit'";
        try
        {
            var described = new List<string>();
            foreach (var level in server.Levels(160, 170))
            {
                await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
                await using var connection = await scratch.OpenAsync(token);
                await using var describe = new SqlCommand(
                    """
                    SELECT COUNT(*) AS n, SUM(IIF(is_nullable = 0, 1, 0)) AS never,
                           STRING_AGG(CONVERT(nvarchar(max), name + ' ' + system_type_name), ', ') WITHIN GROUP (ORDER BY column_ordinal) AS columns
                    FROM sys.dm_exec_describe_first_result_set(N'SELECT * FROM sys.fn_get_audit_file(N''x'', DEFAULT, DEFAULT)', NULL, 0);
                    """,
                    connection);
                described.Add((await ObservedCall.Read(describe, errorsAsMessages: false, token)).Sets[0]);
            }

            Assert.All(described, d => Assert.Equal(described[0], d));
            Assert.Equal(server.Version == ServerVersion.V2022 ? "v1,v2: v,null" : "v1,v2: v,v", (await Run([], "SELECT IIF(OBJECT_ID(N'sys.fn_get_audit_file') IS NULL, 'null', 'v') AS v1, IIF(OBJECT_ID(N'sys.fn_get_audit_file_v2') IS NULL, 'null', 'v') AS v2;")).ToString());
            Assert.StartsWith("n,never,columns: 49,23,event_time datetime2(7), sequence_number int, action_id varchar(4), succeeded bit, ", described[0], StringComparison.Ordinal);
            Assert.Contains(", server_principal_name nvarchar(4000), ", described[0], StringComparison.Ordinal);
            Assert.Contains(", file_name nvarchar(260), ", described[0], StringComparison.Ordinal);

            await scratch.ExecuteAsync(
                $"""
                USE master;
                DECLARE @create nvarchar(max) = N'CREATE SERVER AUDIT {audit} TO FILE (FILEPATH = ' + QUOTENAME({Folder}, '''') + N', MAXSIZE = 2 MB);';
                EXEC (@create);
                ALTER SERVER AUDIT {audit} WITH (STATE = ON);
                """,
                token);
            await scratch.ExecuteAsync("CREATE TABLE dbo.obs_audited (a int NULL);", token);
            await scratch.ExecuteAsync(
                $"""
                CREATE DATABASE AUDIT SPECIFICATION obs_audited_spec FOR SERVER AUDIT {audit}
                    ADD (SELECT ON OBJECT::dbo.obs_audited BY public), ADD (USER_DEFINED_AUDIT_GROUP) WITH (STATE = ON);
                """,
                token);
            await scratch.ExecuteAsync("SELECT a FROM dbo.obs_audited; EXEC sys.sp_audit_write @user_defined_event_id = 27, @succeeded = 1, @user_defined_information = N'an invented note';", token);

            // Stopping the audit writes what it holds to its file. A server audit is made and changed only in master.
            await scratch.ExecuteAsync($"USE master; ALTER SERVER AUDIT {audit} WITH (STATE = OFF);", token);
            await using (var connection = await scratch.OpenAsync(token))
            {
#pragma warning disable CA2100 // The test's own batch, with the audit's name it made.
                await using var read = new SqlCommand(
                    $"""
                    DECLARE @files nvarchar(260) = {pattern};
                    SELECT a.action_id, a.class_type, a.statement, a.user_defined_information, IIF(a.target_server_principal_sid IS NULL, 'null', 'v') AS sid,
                           IIF(a.object_name IS NULL, 'null', '[' + a.object_name + ']') AS object_name
                    FROM sys.fn_get_audit_file(@files, DEFAULT, DEFAULT) AS a WHERE a.action_id IN ('SL', 'UDAU') ORDER BY a.event_time, a.sequence_number;
                    """,
                    connection);
#pragma warning restore CA2100
                Assert.Equal(
                    "action_id,class_type,statement,user_defined_information,sid,object_name: SL  ,U ,SELECT a FROM dbo.obs_audited,,null,[obs_audited];"
                    + "UDAU,DB,EXEC sys.sp_audit_write @user_defined_event_id = 27, @succeeded = 1, @user_defined_information = N'an invented note',an invented note,null,[" + (await DatabaseName(scratch, token)) + "]",
                    (await ObservedCall.Read(read, errorsAsMessages: false, token)).ToString());
            }

            Assert.Equal("ok", await Outcome(scratch, $"DECLARE @files nvarchar(260) = {Folder} + N'obs_no_audit_*.sqlaudit'; SELECT * FROM sys.fn_get_audit_file(@files, DEFAULT, DEFAULT);", token));
            Assert.Equal("33224", await Outcome(scratch, "SELECT * FROM sys.fn_get_audit_file(N'/obs_no_folder/obs_none_*.sqlaudit', DEFAULT, DEFAULT);", token));
            Assert.Equal("33224", await Outcome(scratch, "SELECT * FROM sys.fn_get_audit_file(NULL, NULL, NULL);", token));
        }
        finally
        {
            await scratch.ExecuteAsync(
                $"""
                IF EXISTS (SELECT 1 FROM sys.database_audit_specifications WHERE name = N'obs_audited_spec')
                BEGIN
                    ALTER DATABASE AUDIT SPECIFICATION obs_audited_spec WITH (STATE = OFF);
                    DROP DATABASE AUDIT SPECIFICATION obs_audited_spec;
                END;
                USE master;
                IF EXISTS (SELECT 1 FROM sys.server_audits WHERE name = N'{audit}')
                BEGIN
                    ALTER SERVER AUDIT {audit} WITH (STATE = OFF);
                    DROP SERVER AUDIT {audit};
                END;
                DECLARE @files nvarchar(260) = {pattern};
                EXEC master.sys.xp_delete_files @files;
                """,
                CancellationToken.None);
        }
    }

    /// <summary>The name of a database of a test's own.</summary>
    private static async Task<string> DatabaseName(ScratchDatabase scratch, CancellationToken token)
    {
        await using var connection = await scratch.OpenAsync(token);
        return connection.Database;
    }
}
