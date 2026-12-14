using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

// The functions that say what the server has done since it started and where its files stand: the counting global variables,
// PUBLISHINGSERVERNAME, GET_FILESTREAM_TRANSACTION_CONTEXT and fn_virtualfilestats. Inference's README.md, "Session values" and
// "The system rowsets", gives the rules these rest on.
public partial class FunctionObservationTests
{
    private const string ServerCounters = """
        @@CONNECTIONS AS a, @@CPU_BUSY AS b, @@IDLE AS c, @@IO_BUSY AS d, @@PACK_RECEIVED AS e, @@PACK_SENT AS f,
        @@PACKET_ERRORS AS g, @@TOTAL_ERRORS AS h, @@TOTAL_READ AS i, @@TOTAL_WRITE AS j, @@TIMETICKS AS k
        """;

    /// <summary>The counters, each written v when it is a value and N when it is NULL, in the order of <see cref="ServerCounters"/>.</summary>
    private const string CounterFlags = """
        CONCAT(IIF(@@CONNECTIONS IS NULL, 'N', 'v'), IIF(@@CPU_BUSY IS NULL, 'N', 'v'), IIF(@@IDLE IS NULL, 'N', 'v'),
               IIF(@@IO_BUSY IS NULL, 'N', 'v'), IIF(@@PACK_RECEIVED IS NULL, 'N', 'v'), IIF(@@PACK_SENT IS NULL, 'N', 'v'),
               IIF(@@PACKET_ERRORS IS NULL, 'N', 'v'), IIF(@@TOTAL_ERRORS IS NULL, 'N', 'v'), IIF(@@TOTAL_READ IS NULL, 'N', 'v'),
               IIF(@@TOTAL_WRITE IS NULL, 'N', 'v'), IIF(@@TIMETICKS IS NULL, 'N', 'v'))
        """;

    private const string EveryCounter = "vvvvvvvvvvv";

    [Fact]
    public async Task The_servers_counters_are_int_with_a_value_wherever_they_are_read_and_past_an_int_were_not_observed()
    {
        // The server describes each as never null, and each had a value in every state below, and in a startup procedure
        // (A_startup_procedure_gets_every_value_and_servername_is_null_on_a_server_with_no_local_name). But ten of them count up from
        // the server's start, and no server here has counted past an int. Microsoft's reference (read on 14 Dec 2026) says of
        // @@CPU_BUSY and @@IO_BUSY that they overflow after about 49 days of the processors' time, with a warning: so what a counter
        // gives then is not known, and each is typed as one that may be NULL. @@TIMETICKS, the microseconds in a tick, counts nothing.
        Assert.Equal(
            "a int, b int, c int, d int, e int, f int, g int, h int, i int, j int, k int",
            await Describe("SELECT " + ServerCounters));
        Assert.Equal(
            "n: 0,0,0,0,0,0,0,0,0,0,0",
            (await Run([], $"""
                SELECT STRING_AGG(CAST(is_nullable AS varchar(5)), ',') WITHIN GROUP (ORDER BY column_ordinal) AS n
                FROM sys.dm_exec_describe_first_result_set(N'SELECT {ServerCounters}', NULL, 0);
                """)).ToString());

        string[] setup =
        [
            "CREATE USER obs_counts_nobody WITHOUT LOGIN;",
            $"CREATE FUNCTION dbo.obs_counts() RETURNS varchar(20) AS BEGIN RETURN {CounterFlags}; END;",
            "GRANT EXECUTE ON dbo.obs_counts TO obs_counts_nobody;",
            "CREATE TABLE dbo.obs_counted (flags varchar(20) NOT NULL);",
            $"CREATE TRIGGER dbo.obs_counting ON dbo.obs_counted INSTEAD OF INSERT AS INSERT INTO dbo.obs_counted SELECT {CounterFlags};",
            $"CREATE PROCEDURE dbo.obs_count AS SELECT {CounterFlags} AS procedure_flags;",
        ];
        Assert.Equal(
            $"batch,f: {EveryCounter},{EveryCounter} | procedure_flags: {EveryCounter} | trigger_flags: {EveryCounter} | nobody,f: {EveryCounter},{EveryCounter} | ticking: 1",
            (await Run(setup, $"""
                SELECT {CounterFlags} AS batch, dbo.obs_counts() AS f;
                EXECUTE dbo.obs_count;
                INSERT INTO dbo.obs_counted VALUES ('x');
                SELECT flags AS trigger_flags FROM dbo.obs_counted;
                EXECUTE AS USER = 'obs_counts_nobody';
                SELECT {CounterFlags} AS nobody, dbo.obs_counts() AS f;
                REVERT;
                SELECT IIF(@@TIMETICKS > 0, 1, 0) AS ticking;
                """)).ToString());
    }

    [Fact]
    public async Task Publishingservername_is_nvarchar_128_the_servers_own_name_outside_replication()
    {
        // The server describes it as nullable, and it is NULL where @@SERVERNAME is, on a server with no local name
        // (A_startup_procedure_gets_every_value_and_servername_is_null_on_a_server_with_no_local_name). No replication was observed.
        Assert.Equal("a nvarchar(128)", await Describe("SELECT PUBLISHINGSERVERNAME() AS a"));
        Assert.Equal(
            "f: named | nobody: named | described: 1",
            (await Run(
                ["CREATE USER obs_publish_nobody WITHOUT LOGIN;", "CREATE FUNCTION dbo.obs_publisher() RETURNS nvarchar(128) AS BEGIN RETURN PUBLISHINGSERVERNAME(); END;"],
                """
                SELECT IIF(dbo.obs_publisher() = @@SERVERNAME, 'named', 'another') AS f;
                EXECUTE AS USER = 'obs_publish_nobody';
                SELECT IIF(PUBLISHINGSERVERNAME() = @@SERVERNAME, 'named', 'another') AS nobody;
                REVERT;
                SELECT CAST(is_nullable AS int) AS described FROM sys.dm_exec_describe_first_result_set(N'SELECT PUBLISHINGSERVERNAME() AS a', NULL, 0);
                """)).ToString());
        Assert.Equal(174, (await Run([], "SELECT PUBLISHINGSERVERNAME(1) AS a;")).Error);
    }

    [Fact]
    public async Task Get_filestream_transaction_context_is_refused_where_filestream_is_off_as_it_is_on_linux()
    {
        // Described as a varbinary(128), but a call is refused (5592), in a transaction too, where FILESTREAM isn't on. FILESTREAM
        // doesn't run on Linux, so what it gives, and when it is NULL, was not observed.
        Assert.Equal("a varbinary(128)", await Describe("SELECT GET_FILESTREAM_TRANSACTION_CONTEXT() AS a"));
        Assert.Equal("level: 0", (await Run([], "SELECT CAST(SERVERPROPERTY('FilestreamEffectiveLevel') AS int) AS level;")).ToString());
        Assert.Equal(5592, (await Run([], "SELECT GET_FILESTREAM_TRANSACTION_CONTEXT() AS a;")).Error);
        Assert.Equal(5592, (await Run([], "BEGIN TRANSACTION; SELECT GET_FILESTREAM_TRANSACTION_CONTEXT() AS a; COMMIT;")).Error);
    }

    /// <summary>How many rows of <c>fn_virtualfilestats</c> there are, and how many NULLs they hold in any column.</summary>
    private const string FileRows = """
        SELECT COUNT(*) AS rows, ISNULL(SUM(IIF(v.DbId IS NULL OR v.FileId IS NULL OR v.[TimeStamp] IS NULL OR v.NumberReads IS NULL OR v.BytesRead IS NULL
                   OR v.IoStallReadMS IS NULL OR v.NumberWrites IS NULL OR v.BytesWritten IS NULL OR v.IoStallWriteMS IS NULL
                   OR v.IoStallMS IS NULL OR v.BytesOnDisk IS NULL OR v.FileHandle IS NULL, 1, 0)), 0) AS nulls
        """;

    [Fact]
    public async Task Fn_virtualfilestats_gives_twelve_columns_never_null_for_every_kind_of_file_it_has_a_row_for()
    {
        // The same twelve at 160 and 170, each described as never null.
        const string Described = "DbId smallint,FileId smallint,TimeStamp bigint,NumberReads bigint,BytesRead bigint,IoStallReadMS bigint,"
            + "NumberWrites bigint,BytesWritten bigint,IoStallWriteMS bigint,IoStallMS bigint,BytesOnDisk bigint,FileHandle varbinary(8)";
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await using var source = await server.ScratchAsync();
        async Task<string> Read(ScratchDatabase database, string batch)
        {
            await using var connection = await database.OpenAsync(token);
#pragma warning disable CA2100 // Observation tests' own batches.
            await using var command = new Microsoft.Data.SqlClient.SqlCommand(batch, connection);
#pragma warning restore CA2100
            return (await ObservedCall.Read(command, errorsAsMessages: false, token)).ToString();
        }

        foreach (var level in new[] { 160, 170 })
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            Assert.Equal($"c,n: {Described},0", await Read(scratch, """
                SELECT STRING_AGG(name + ' ' + system_type_name, ',') WITHIN GROUP (ORDER BY column_ordinal) AS c, SUM(CAST(is_nullable AS int)) AS n
                FROM sys.dm_exec_describe_first_result_set(N'SELECT * FROM sys.fn_virtualfilestats(NULL, NULL)', NULL, 0);
                """));
        }

        // Every kind of file a server on Linux can hold: two data files in two filegroups, two log files, and the container a
        // memory-optimised filegroup keeps its files in, which the server calls FILESTREAM, with a table of it filled. The container
        // has no row. A FILESTREAM filegroup proper needs Windows, and was not observed.
        await scratch.ExecuteAsync(
            """
            DECLARE @path nvarchar(400) = CONVERT(nvarchar(260), SERVERPROPERTY('InstanceDefaultDataPath')) + DB_NAME();
            EXECUTE (N'ALTER DATABASE CURRENT ADD FILEGROUP more;
                ALTER DATABASE CURRENT ADD FILE (NAME = obs_more, FILENAME = N''' + @path + N'_more.ndf'') TO FILEGROUP more;
                ALTER DATABASE CURRENT ADD LOG FILE (NAME = obs_log, FILENAME = N''' + @path + N'_more.ldf'');
                ALTER DATABASE CURRENT ADD FILEGROUP memory CONTAINS MEMORY_OPTIMIZED_DATA;
                ALTER DATABASE CURRENT ADD FILE (NAME = obs_memory, FILENAME = N''' + @path + N'_memory'') TO FILEGROUP memory;');
            """,
            token);
        await scratch.ExecuteAsync("CREATE TABLE dbo.obs_kept (id int NOT NULL PRIMARY KEY NONCLUSTERED) WITH (MEMORY_OPTIMIZED = ON);", token);
        await scratch.ExecuteAsync("INSERT INTO dbo.obs_kept VALUES (1); CHECKPOINT;", token);
        Assert.Equal(
            "type_desc,files,rows: FILESTREAM,1,0;LOG,2,2;ROWS,2,2",
            await Read(scratch, """
                SELECT f.type_desc, COUNT(*) AS files, COUNT(v.FileId) AS rows
                FROM sys.database_files AS f LEFT JOIN sys.fn_virtualfilestats(DB_ID(), NULL) AS v ON v.FileId = f.file_id
                GROUP BY f.type_desc ORDER BY f.type_desc;
                """));
        Assert.Equal("rows,nulls: 4,0", await Read(scratch, FileRows + " FROM sys.fn_virtualfilestats(DB_ID(), NULL) AS v;"));

        // A database snapshot's sparse file, before anything is written to it.
        await source.ExecuteAsync(
            """
            DECLARE @create nvarchar(max) = N'CREATE DATABASE ' + QUOTENAME(DB_NAME() + N'_snap') + N' ON (NAME = '
                + (SELECT QUOTENAME(name) + N', FILENAME = N''' + physical_name FROM sys.database_files WHERE type = 0) + N'.snap'') AS SNAPSHOT OF ' + QUOTENAME(DB_NAME()) + N';';
            EXECUTE (@create);
            """,
            token);
        try
        {
            Assert.Equal("rows,nulls: 1,0", await Read(source, FileRows + " FROM sys.fn_virtualfilestats(DB_ID(DB_NAME() + N'_snap'), NULL) AS v;"));
        }
        finally
        {
            await source.ExecuteAsync("DECLARE @drop nvarchar(max) = N'DROP DATABASE ' + QUOTENAME(DB_NAME() + N'_snap') + N';'; EXECUTE (@drop);", CancellationToken.None);
        }

        // Every file of the server at once, the system databases' and tempdb's among them.
        Assert.Equal("nulls,many: 0,1", await Read(scratch, $"SELECT x.nulls, IIF(x.rows > 10, 1, 0) AS many FROM ({FileRows} FROM sys.fn_virtualfilestats(NULL, NULL) AS v) AS x;"));

        // A database or a file there isn't gives no row, and neither does an offline database.
        Assert.Equal("rows,nulls: 0,0", await Read(scratch, FileRows + " FROM sys.fn_virtualfilestats(32000, NULL) AS v;"));
        Assert.Equal("rows,nulls: 0,0", await Read(scratch, FileRows + " FROM sys.fn_virtualfilestats(DB_ID(), 99) AS v;"));

        // A login made here and given no permission is refused (297), and so is a user impersonated in its database, for going beyond
        // it (15562).
        const string Count = "SELECT COUNT(*) AS n FROM sys.fn_virtualfilestats(NULL, NULL);";
        var login = "obs_files_" + Guid.NewGuid().ToString("N")[..12];
        var password = "Aa1!" + Guid.NewGuid().ToString("N");
        Assert.Equal(297, (await Run(
            [$"CREATE LOGIN {login} WITH PASSWORD = N'{password}', CHECK_POLICY = OFF;", $"CREATE USER {login} FOR LOGIN {login};"],
            $"EXECUTE AS LOGIN = '{login}'; {Count}")).Error);
        Assert.Equal(15562, (await Run(["CREATE USER obs_files_nobody WITHOUT LOGIN;"], $"EXECUTE AS USER = 'obs_files_nobody'; {Count}")).Error);
    }

    [Fact]
    public async Task Fn_virtualfilestats_is_the_servers_own_without_a_schema_and_is_there_at_every_compatibility_level()
    {
        // Without a schema it is the server's, though dbo has a function of that name; named with dbo, the project's is called.
        Assert.Equal(
            "DbId: 1 | mine: 1",
            (await Run(
                ["CREATE FUNCTION dbo.fn_virtualfilestats (@a int, @b int) RETURNS TABLE AS RETURN SELECT 1 AS mine;"],
                "SELECT DbId FROM fn_virtualfilestats(1, 1); SELECT * FROM dbo.fn_virtualfilestats(1, 1);")).ToString());

        // It takes two arguments, of which either may be DEFAULT.
        Assert.Equal(313, (await Run([], "SELECT COUNT(*) AS n FROM sys.fn_virtualfilestats(1);")).Error);
        Assert.Equal(8144, (await Run([], "SELECT COUNT(*) AS n FROM sys.fn_virtualfilestats(1, 1, 1);")).Error);

        // Each form at each level from 100: the old :: form too, which the security rowsets lack.
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        var outcomes = new List<string>();
        foreach (var level in new[] { 100, 110, 120, 130, 140, 150, 160, 170 })
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            await scratch.ExecuteAsync(
                """
                CREATE OR ALTER PROCEDURE dbo.obs_files AS
                SELECT COUNT(*) AS n FROM sys.fn_virtualfilestats(NULL, NULL);
                SELECT COUNT(*) AS n FROM fn_virtualfilestats(DEFAULT, DEFAULT);
                SELECT COUNT(*) AS n FROM ::fn_virtualfilestats(1, 1);
                """,
                token);
            outcomes.Add($"{level}: {await Outcome(scratch, "EXEC dbo.obs_files;", token)}");
        }

        Assert.Equal(["100: ok", "110: ok", "120: ok", "130: ok", "140: ok", "150: ok", "160: ok", "170: ok"], outcomes);
    }
}
