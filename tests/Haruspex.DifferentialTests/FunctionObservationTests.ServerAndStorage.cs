using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

// The functions that say what the server has done since it started and where its files stand: the counting global variables,
// PUBLISHINGSERVERNAME, GET_FILESTREAM_TRANSACTION_CONTEXT and fn_virtualfilestats; and which partition a value is in, and the
// pointers of the old text types. docs/session-values.md gives the rules these rest on, and
// so does docs/built-in-functions.md, "The system rowsets" and "Partitions and text pointers".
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

        foreach (var level in server.Levels(160, 170))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            Assert.Equal($"c,n: {Described},0", await Read(scratch, """
                SELECT STRING_AGG(name + ' ' + system_type_name, ',') WITHIN GROUP (ORDER BY column_ordinal) AS c, SUM(CAST(is_nullable AS int)) AS n
                FROM sys.dm_exec_describe_first_result_set(N'SELECT * FROM sys.fn_virtualfilestats(NULL, NULL)', NULL, 0);
                """));
        }

        // And its own definition fills a table that declares each of them NOT NULL, so a row with a NULL would be an error.
        Assert.Contains(
            $"returns @tab table({Described.Replace(",", " NOT NULL,", StringComparison.Ordinal)} NOT NULL)",
            (await Read(scratch, "SELECT REPLACE(REPLACE(REPLACE(OBJECT_DEFINITION(OBJECT_ID(N'sys.fn_virtualfilestats')), NCHAR(13), N''), NCHAR(10), N''), NCHAR(9), N'') AS d;"))
                .Replace(", ", ",", StringComparison.Ordinal),
            StringComparison.OrdinalIgnoreCase);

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
        foreach (var level in server.Levels(100, 110, 120, 130, 140, 150, 160, 170))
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

        Assert.Equal(server.Levels(100, 110, 120, 130, 140, 150, 160, 170).Select(level => $"{level}: ok"), outcomes);
    }

    // ---- $PARTITION, and the text pointers ------------------------------------------------------------------------------

    private static readonly string[] Partitions =
    [
        "CREATE PARTITION FUNCTION obs_left (int) AS RANGE LEFT FOR VALUES (1, 10);",
        "CREATE PARTITION FUNCTION obs_right_null (int) AS RANGE RIGHT FOR VALUES (NULL, 10);",
        "CREATE PARTITION FUNCTION obs_one (datetime2(0)) AS RANGE LEFT FOR VALUES ();",
    ];

    [Fact]
    public async Task Partition_is_an_int_never_null_for_a_null_argument_or_one_that_overflows()
    {
        // An int the server describes as never null. A NULL is in a partition as any value is: the first, or the second where the
        // function's first boundary is NULL and goes to the right. A value too large for the function's type is an error, but with
        // ANSI_WARNINGS and ARITHABORT off it is read as NULL, so it is in the first partition, and the result still isn't NULL.
        Assert.Equal("a int, b int", await Describe("SELECT $PARTITION.obs_left(5) AS a, $PARTITION.obs_one(NULL) AS b", Partitions));
        Assert.Equal(
            "a,b,c,d,e,f,g: 2,3,1,1,2,1,2 | described: 0",
            (await Run(Partitions, """
                DECLARE @none int, @nowhen datetime2(0);
                SELECT $PARTITION.obs_left(5) AS a, $PARTITION.obs_left('11') AS b, $PARTITION.obs_left(NULL) AS c, $PARTITION.obs_left(@none) AS d,
                       $PARTITION.obs_right_null(@none) AS e, $PARTITION.obs_one(@nowhen) AS f, $partition.OBS_LEFT(2) AS g;
                SELECT CAST(is_nullable AS int) AS described FROM sys.dm_exec_describe_first_result_set(N'SELECT $PARTITION.obs_left(NULL) AS a', NULL, 0);
                """)).ToString());
        const string TooLarge = "DECLARE @large bigint = 99999999999; SELECT $PARTITION.obs_left(@large) AS a;";
        Assert.Equal(8115, (await Run(Partitions, TooLarge)).Error);
        Assert.Equal("a: 1", (await Run(Partitions, "SET ANSI_WARNINGS OFF; SET ARITHABORT OFF; " + TooLarge)).ToString());

        // A function that isn't there (208), and two arguments (8144).
        Assert.Equal(208, (await Run([], "SELECT $PARTITION.obs_none(1) AS a;")).Error);
        Assert.Equal(8144, (await Run(Partitions, "SELECT $PARTITION.obs_left(1, 2) AS a;")).Error);
    }

    private const string Pointed = """
        CREATE TABLE dbo.obs_text (id int NOT NULL, t text NULL, n ntext NULL, i image NULL, tn text NOT NULL, v varchar(max) NULL);
        INSERT INTO dbo.obs_text (id, t, n, i, tn, v) VALUES (1, 'a', N'a', 0x01, '', 'a'), (2, NULL, NULL, NULL, 'b', NULL);
        INSERT INTO dbo.obs_text (id, tn) VALUES (3, 'c');
        """;

    [Fact]
    public async Task Textptr_is_a_varbinary_16_null_for_a_value_never_written_and_not_for_one_changed_to_null()
    {
        // Described as nullable. It is NULL for a value that was NULL when its row was inserted, and for a row an outer join makes up.
        // A value updated to NULL keeps its pointer: so a pointer that is not NULL never proves that its column isn't.
        Assert.Equal("a varbinary(16), b varbinary(16)", await Describe("SELECT TEXTPTR(x.t) AS a, TEXTPTR(x.tn) AS b FROM dbo.obs_text AS x", [Pointed]));
        Assert.Equal(
            "id,t,n,i,tn: 1,v,v,v,v;2,N,N,N,v;3,N,N,N,v | id,outer_tn: 1,v;2,v;3,N | value,pointer: N,v | temporary: v | variable: v",
            (await Run([Pointed], """
                SELECT x.id, IIF(TEXTPTR(x.t) IS NULL, 'N', 'v') AS t, IIF(TEXTPTR(x.n) IS NULL, 'N', 'v') AS n, IIF(TEXTPTR(x.i) IS NULL, 'N', 'v') AS i,
                       IIF(TEXTPTR(x.tn) IS NULL, 'N', 'v') AS tn
                FROM dbo.obs_text AS x ORDER BY x.id;
                SELECT x.id, IIF(TEXTPTR(y.tn) IS NULL, 'N', 'v') AS outer_tn FROM dbo.obs_text AS x LEFT JOIN dbo.obs_text AS y ON y.id = x.id + 1 ORDER BY x.id;
                UPDATE dbo.obs_text SET t = NULL WHERE id = 1;
                SELECT IIF(x.t IS NULL, 'N', 'v') AS value, IIF(TEXTPTR(x.t) IS NULL, 'N', 'v') AS pointer FROM dbo.obs_text AS x WHERE x.id = 1;
                CREATE TABLE #obs_text (tn text NOT NULL); INSERT INTO #obs_text VALUES ('a');
                SELECT IIF(TEXTPTR(x.tn) IS NULL, 'N', 'v') AS temporary FROM #obs_text AS x;
                DECLARE @obs_text TABLE (tn text NOT NULL); INSERT INTO @obs_text VALUES ('a');
                SELECT IIF(TEXTPTR(x.tn) IS NULL, 'N', 'v') AS variable FROM @obs_text AS x;
                """)).ToString());

        // Only a table's own text, ntext or image column: not a view's, a derived table's or a CTE's (280), and not a varchar(max) (8116).
        Assert.Equal(280, (await Run([Pointed, "CREATE VIEW dbo.obs_texts AS SELECT tn FROM dbo.obs_text;"], "SELECT TEXTPTR(x.tn) AS a FROM dbo.obs_texts AS x;")).Error);
        Assert.Equal(280, (await Run([Pointed], "SELECT TEXTPTR(x.tn) AS a FROM (SELECT tn FROM dbo.obs_text) AS x;")).Error);
        Assert.Equal(280, (await Run([Pointed], "WITH c AS (SELECT tn FROM dbo.obs_text) SELECT TEXTPTR(x.tn) AS a FROM c AS x;")).Error);
        Assert.Equal(8116, (await Run([Pointed], "SELECT TEXTPTR(x.v) AS a FROM dbo.obs_text AS x;")).Error);
    }

    [Fact]
    public async Task Textptr_of_a_not_null_column_of_a_linked_server_is_null()
    {
        // The test's own server, linked to itself, since a linked server is the whole server's (the shared one is never changed).
        await server.RequireAsync();
        var token = TestContext.Current.CancellationToken;
        await using var own = await RestartedServer.StartAsync(TestContext.Current.SendDiagnosticMessage, token);
        Assert.Equal("pointer: v", await own.ReadAsync(
            """
            CREATE TABLE dbo.obs_far (tn text NOT NULL);
            INSERT INTO dbo.obs_far VALUES ('a');
            DECLARE @password nvarchar(60) = CONVERT(nvarchar(36), NEWID()) + N'Aa1!';
            EXECUTE (N'CREATE LOGIN obs_far WITH PASSWORD = N''' + @password + N''', CHECK_POLICY = OFF; ALTER SERVER ROLE sysadmin ADD MEMBER obs_far;');
            EXECUTE sp_addlinkedserver N'elsewhere', N'', N'MSOLEDBSQL', N'localhost', NULL, N'Encrypt=No;TrustServerCertificate=Yes';
            EXECUTE sp_addlinkedsrvlogin N'elsewhere', N'false', NULL, N'obs_far', @password;
            SELECT IIF(TEXTPTR(x.tn) IS NULL, 'N', 'v') AS pointer FROM dbo.obs_far AS x;
            """,
            token));
        Assert.Equal("pointer: N", await own.ReadAsync("SELECT IIF(TEXTPTR(x.tn) IS NULL, 'N', 'v') AS pointer FROM elsewhere.master.dbo.obs_far AS x;", token));
    }

    [Fact]
    public async Task Textvalid_is_an_int_of_0_or_1_never_null_for_a_null_name_or_pointer()
    {
        // The server describes it as nullable, but it is 0 for a NULL of either, and for a column or a table that isn't there.
        Assert.Equal("a int", await Describe("SELECT TEXTVALID('dbo.obs_text.tn', 0x00) AS a"));
        Assert.Equal(
            "a,b,c,d,e,f,g,h: 1,0,0,0,0,0,0,0 | described: 1",
            (await Run([Pointed], """
                DECLARE @p varbinary(16) = (SELECT TEXTPTR(x.tn) FROM dbo.obs_text AS x WHERE x.id = 1), @none varchar(20), @nothing varbinary(16);
                SELECT TEXTVALID('dbo.obs_text.tn', @p) AS a, TEXTVALID('dbo.obs_text.tn', @nothing) AS b, TEXTVALID(@none, @p) AS c, TEXTVALID(NULL, NULL) AS d,
                       TEXTVALID('dbo.obs_text.gone', @p) AS e, TEXTVALID('dbo.gone.tn', @p) AS f, TEXTVALID('', @p) AS g, TEXTVALID('dbo.obs_text.tn', 0x00) AS h;
                SELECT CAST(is_nullable AS int) AS described FROM sys.dm_exec_describe_first_result_set(N'SELECT TEXTVALID(''dbo.obs_text.tn'', 0x00) AS a', NULL, 0);
                """)).ToString());
        Assert.Equal(174, (await Run([], "SELECT TEXTVALID('dbo.obs_text.tn') AS a;")).Error);
        Assert.Equal(257, (await Run([], "SELECT TEXTVALID('dbo.obs_text.tn', 'x') AS a;")).Error);
    }

    [Fact]
    public async Task Textvalid_takes_a_name_and_a_pointer_of_the_types_that_convert_implicitly()
    {
        // The name converts to varchar and the pointer to varbinary. Through a column of each type: 206 and 260 are the refusals.
        (string Type, int? Name, int? Pointer)[] types =
        [
            ("int", null, null), ("decimal(5,2)", null, null), ("float", null, null), ("varchar(10)", null, 260), ("nvarchar(10)", null, 260), ("datetime", null, 260),
            ("uniqueidentifier", null, null), ("varbinary(10)", null, null), ("rowversion", 206, null), ("xml", 260, 260), ("sql_variant", 260, 260), ("json", 260, 206),
            ("text", null, 206), ("image", 206, null),
        ];
        await server.RequireAsync();
        foreach (var (type, name, pointer) in types.Where(t => t.Type != "json" || server.Has(ServerFeature.JsonType)))
        {
            string[] table = [$"CREATE TABLE dbo.obs_typed (v {type} NULL);"];
            Assert.Equal((type, name, pointer), (type,
                (await Run(table, "SELECT TEXTVALID(x.v, 0x00) AS a FROM dbo.obs_typed AS x;")).Error,
                (await Run(table, "SELECT TEXTVALID('dbo.obs_typed.v', x.v) AS a FROM dbo.obs_typed AS x;")).Error));
        }
    }

    [Fact]
    public async Task Partition_and_the_text_pointers_are_there_at_every_compatibility_level()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync(Pointed, token);
        await scratch.ExecuteAsync(Partitions[0], token);
        var outcomes = new List<string>();
        foreach (var level in server.Levels(100, 110, 120, 130, 140, 150, 160, 170))
        {
            await scratch.ExecuteAsync($"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};", token);
            await scratch.ExecuteAsync(
                "CREATE OR ALTER PROCEDURE dbo.obs_pointers AS SELECT $PARTITION.obs_left(x.id) AS a, TEXTPTR(x.t) AS b, TEXTVALID('dbo.obs_text.t', TEXTPTR(x.t)) AS c FROM dbo.obs_text AS x;", token);
            outcomes.Add($"{level}: {await Outcome(scratch, "EXEC dbo.obs_pointers;", token)}");
        }

        Assert.Equal(server.Levels(100, 110, 120, 130, 140, 150, 160, 170).Select(level => $"{level}: ok"), outcomes);
    }

    // ---- IDENTITY() ---------------------------------------------------------------------------------------------------------

    private static readonly string[] Numbered = ["CREATE TABLE dbo.obs_numbered (a int NULL);", "INSERT INTO dbo.obs_numbered VALUES (5), (NULL);"];

    [Fact]
    public async Task The_identity_function_makes_a_column_of_the_type_it_names_never_null()
    {
        // In SELECT … INTO a temporary table: the column's type, that it is NOT NULL, and that it is an identity.
        (string Written, string Made)[] types =
        [
            ("IDENTITY(int, 1, 1)", "int,10,0"), ("IDENTITY(integer, 1, 1)", "int,10,0"), ("IDENTITY(tinyint, 1, 1)", "tinyint,3,0"), ("IDENTITY(smallint, 5, -1)", "smallint,5,0"),
            ("IDENTITY(bigint)", "bigint,19,0"), ("IDENTITY(decimal(10, 0), 1, 1)", "decimal,10,0"), ("IDENTITY(decimal, 1, 1)", "decimal,18,0"),
            ("IDENTITY(numeric(38), 1, 1)", "numeric,38,0"),
        ];
        foreach (var (written, made) in types)
        {
            Assert.Equal(
                $"type,precision,scale,may_be_null,numbered: {made},0,1 | rows,nulls: 4,0",
                (await Run(Numbered, $"""
                    SELECT {written} AS i, x.a INTO #made FROM dbo.obs_numbered AS x;
                    SELECT TYPE_NAME(c.system_type_id) AS type, c.precision, c.scale, CAST(c.is_nullable AS int) AS may_be_null, CAST(c.is_identity AS int) AS numbered
                    FROM tempdb.sys.columns AS c WHERE c.object_id = OBJECT_ID('tempdb..#made') AND c.name = 'i';
                    INSERT INTO #made (a) VALUES (NULL);
                    INSERT INTO #made VALUES (1);
                    SELECT COUNT(*) AS rows, SUM(IIF(m.i IS NULL, 1, 0)) AS nulls FROM #made AS m;
                    """)).ToString());
        }

        // CREATE TABLE … AS SELECT makes the same column. 2022 doesn't read it.
        Assert.Equal(
            server.Has(ServerFeature.TableAsSelect) ? "type,may_be_null,numbered: int,0,1" : " ! 102",
            (await Run(Numbered, """
                CREATE TABLE #made WITH (DISTRIBUTION = ROUND_ROBIN) AS SELECT IDENTITY(int, 1, 1) AS i, x.a FROM dbo.obs_numbered AS x;
                SELECT TYPE_NAME(c.system_type_id) AS type, CAST(c.is_nullable AS int) AS may_be_null, CAST(c.is_identity AS int) AS numbered
                FROM tempdb.sys.columns AS c WHERE c.object_id = OBJECT_ID('tempdb..#made') AND c.name = 'i';
                """)).ToString());

        // An alias type, which takes no schema here, makes a column of the type underneath it.
        Assert.Equal(
            "type: int",
            (await Run([.. Numbered, "CREATE TYPE dbo.obs_code FROM int NOT NULL;"], """
                SELECT IDENTITY(obs_code, 1, 1) AS i INTO #made FROM dbo.obs_numbered;
                SELECT TYPE_NAME(c.user_type_id) AS type FROM tempdb.sys.columns AS c WHERE c.object_id = OBJECT_ID('tempdb..#made');
                """)).ToString());

        // A NULL is refused where a value may be given, and so is letting the column take one.
        const string Made = "SELECT IDENTITY(int, 1, 1) AS i, x.a INTO #made FROM dbo.obs_numbered AS x; ";
        Assert.Equal(339, (await Run(Numbered, Made + "SET IDENTITY_INSERT #made ON; INSERT INTO #made (i, a) VALUES (NULL, 1);")).Error);
        Assert.Equal(8147, (await Run(Numbered, Made + "ALTER TABLE #made ALTER COLUMN i int NULL;")).Error);
    }

    [Fact]
    public async Task The_identity_function_is_refused_elsewhere_and_of_any_other_type()
    {
        async Task<string> Refused(string select) =>
            (await Run(Numbered, select)).Error?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "ok";

        // Without INTO (177), in a set operation (1057), and within an expression or a derived table, where it is no syntax (102, 156).
        Assert.Equal("177", await Refused("SELECT IDENTITY(int, 1, 1) AS i FROM dbo.obs_numbered;"));
        Assert.Equal("102", await Refused("SELECT IDENTITY(int, 1, 1) + 0 AS i INTO #made FROM dbo.obs_numbered;"));
        Assert.Equal("156", await Refused("SELECT x.i INTO #made FROM (SELECT IDENTITY(int, 1, 1) AS i FROM dbo.obs_numbered) AS x;"));
        Assert.Equal("1057", await Refused("SELECT IDENTITY(int, 1, 1) AS i INTO #made FROM dbo.obs_numbered UNION ALL SELECT 1;"));

        // Of a type an identity column can't have.
        Assert.Equal("2749", await Refused("SELECT IDENTITY(float, 1, 1) AS i INTO #made FROM dbo.obs_numbered;"));
        Assert.Equal("2749", await Refused("SELECT IDENTITY(decimal(10, 2), 1, 1) AS i INTO #made FROM dbo.obs_numbered;"));
    }
}
