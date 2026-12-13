using System.Text.Json;
using System.Text.Json.Nodes;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

// The catalogue functions: the lookups of an object, a schema, a database, a type, a column, an index, a file or a filegroup by
// name or id, OBJECT_DEFINITION, STATS_DATE, the application locks and the property functions. Each has a type the server fixes,
// and is nullable unless it is never NULL in any state (decision 0146); a lookup's state is what its name or id names when the
// procedure runs and what the caller may see, which the project doesn't fix. Inference's README.md, "Catalogue functions", gives
// the rules these rest on.
public partial class FunctionObservationTests
{
    /// <summary>What the lookups below find: a table with an index, a procedure, an encrypted one, an alias type, a user granted nothing.</summary>
    private static readonly string[] Catalogue =
    [
        """
        CREATE TABLE dbo.obs_cat (id int NOT NULL PRIMARY KEY, n nvarchar(20) NULL, v varchar(max) NULL, b varbinary(10) NULL,
            d decimal(9,2) NULL, x xml NULL, c char(3) NULL, nc nchar(3) NULL, f float NULL, dt datetime2(3) NULL, u uniqueidentifier NULL);
        """,
        "CREATE INDEX obs_cat_n ON dbo.obs_cat (n);",
        "CREATE PROCEDURE dbo.obs_cat_p AS SELECT 1 AS one;",
        "CREATE PROCEDURE dbo.obs_cat_hidden WITH ENCRYPTION AS SELECT 1 AS one;",
        "CREATE TYPE dbo.obs_code FROM varchar(5) NOT NULL;",
        "CREATE USER obs_nobody WITHOUT LOGIN;",
    ];

    [Fact]
    public async Task The_catalogue_functions_are_typed_as_the_server_describes_them_and_four_property_functions_are_sql_variant()
    {
        Assert.Equal(
            "a int, b int, c nvarchar(128), d nvarchar(128), e nvarchar(128), f nvarchar(128), g int, h int, i nvarchar(128), j nvarchar(128), "
            + "k smallint, l smallint, m nvarchar(128), n int, o nvarchar(128), p nvarchar(128), q smallint, r nvarchar(128), s int, t int, "
            + "u nvarchar(max), v datetime, w smallint, x int, y nvarchar(128), z smallint, za nvarchar(128), zb int, zc int, zd nvarchar(32), ze int, "
            + "zf int, zg int, zh int, zi int, zj int, zk int, zl int, zm sql_variant, zn sql_variant, zo sql_variant, zp sql_variant",
            await Describe("""
                SELECT OBJECT_ID(N'dbo.obs_cat') AS a, OBJECT_ID(N'dbo.obs_cat', N'U') AS b, OBJECT_NAME(1) AS c, OBJECT_NAME(1, 1) AS d,
                       OBJECT_SCHEMA_NAME(1) AS e, OBJECT_SCHEMA_NAME(1, 1) AS f, SCHEMA_ID() AS g, SCHEMA_ID(N'dbo') AS h, SCHEMA_NAME() AS i,
                       SCHEMA_NAME(1) AS j, DB_ID() AS k, DB_ID(N'master') AS l, ORIGINAL_DB_NAME() AS m, TYPE_ID(N'int') AS n, TYPE_NAME(56) AS o,
                       COL_NAME(1, 1) AS p, COL_LENGTH(N'dbo.obs_cat', N'id') AS q, INDEX_COL(N'dbo.obs_cat', 1, 1) AS r,
                       DATABASE_PRINCIPAL_ID() AS s, DATABASE_PRINCIPAL_ID(N'dbo') AS t, OBJECT_DEFINITION(1) AS u, STATS_DATE(1, 1) AS v,
                       FILE_ID(N'x') AS w, FILE_IDEX(N'x') AS x, FILE_NAME(1) AS y, FILEGROUP_ID(N'PRIMARY') AS z, FILEGROUP_NAME(1) AS za,
                       FILEPROPERTY(N'x', N'IsLogFile') AS zb, FILEGROUPPROPERTY(N'PRIMARY', N'IsDefault') AS zc,
                       APPLOCK_MODE(N'public', N'r', N'Session') AS zd, APPLOCK_TEST(N'public', N'r', N'Shared', N'Session') AS ze,
                       OBJECTPROPERTY(1, N'IsTable') AS zf, COLUMNPROPERTY(1, N'id', N'AllowsNull') AS zg, TYPEPROPERTY(N'int', N'Precision') AS zh,
                       INDEXPROPERTY(1, N'ix', N'IsUnique') AS zi, INDEXKEY_PROPERTY(1, 1, 1, N'ColumnId') AS zj,
                       FULLTEXTCATALOGPROPERTY(N'x', N'ItemCount') AS zk, FULLTEXTSERVICEPROPERTY(N'IsFullTextInstalled') AS zl,
                       OBJECTPROPERTYEX(1, N'IsTable') AS zm, DATABASEPROPERTYEX(N'master', N'Status') AS zn, SERVERPROPERTY(N'Edition') AS zo,
                       ASSEMBLYPROPERTY(N'x', N'CLRName') AS zp
                """));

        // The server describes APPLOCK_TEST alone as never null; every other as nullable.
        Assert.Equal(
            "a int not null, b nvarchar(32) null, c smallint null",
            await FirstResultSet.DescribeNullability(server, "SELECT APPLOCK_TEST(N'public', N'r', N'Shared', N'Session') AS a, APPLOCK_MODE(N'public', N'r', N'Session') AS b, DB_ID() AS c"));

        // The four of sql_variant hold a value whose type depends on the property asked for: no one type is theirs.
        Assert.Equal(
            "a,b,c,d,e,f,g,h: nvarchar,int,nvarchar,int,char,int,int,null",
            (await Run(Catalogue, """
                SELECT SQL_VARIANT_PROPERTY(SERVERPROPERTY(N'Edition'), 'BaseType') AS a, SQL_VARIANT_PROPERTY(SERVERPROPERTY(N'EngineEdition'), 'BaseType') AS b,
                       SQL_VARIANT_PROPERTY(DATABASEPROPERTYEX(DB_NAME(), N'Status'), 'BaseType') AS c,
                       SQL_VARIANT_PROPERTY(DATABASEPROPERTYEX(DB_NAME(), N'IsAutoShrink'), 'BaseType') AS d,
                       SQL_VARIANT_PROPERTY(OBJECTPROPERTYEX(OBJECT_ID(N'dbo.obs_cat'), N'BaseType'), 'BaseType') AS e,
                       SQL_VARIANT_PROPERTY(OBJECTPROPERTYEX(OBJECT_ID(N'dbo.obs_cat'), N'IsTable'), 'BaseType') AS f,
                       SQL_VARIANT_PROPERTY(ASSEMBLYPROPERTY(N'Microsoft.SqlServer.Types', N'VersionMajor'), 'BaseType') AS g,
                       SERVERPROPERTY(N'obs_no_such_property') AS h;
                """)).ToString());
    }

    [Fact]
    public async Task The_catalogue_functions_are_there_at_every_compatibility_level()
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
                CREATE OR ALTER PROCEDURE dbo.obs_every_lookup AS
                SELECT OBJECT_ID(N'dbo.x') AS a, OBJECT_ID(N'dbo.x', N'U') AS b, OBJECT_NAME(1) AS c, OBJECT_NAME(1, 1) AS d,
                       OBJECT_SCHEMA_NAME(1) AS e, OBJECT_SCHEMA_NAME(1, 1) AS f, SCHEMA_ID() AS g, SCHEMA_ID(N'dbo') AS h, SCHEMA_NAME() AS i,
                       SCHEMA_NAME(1) AS j, DB_ID() AS k, DB_ID(N'master') AS l, ORIGINAL_DB_NAME() AS m, TYPE_ID(N'int') AS n, TYPE_NAME(56) AS o,
                       COL_NAME(1, 1) AS p, COL_LENGTH(N'dbo.x', N'id') AS q, INDEX_COL(N'dbo.x', 1, 1) AS r, DATABASE_PRINCIPAL_ID() AS s,
                       DATABASE_PRINCIPAL_ID(N'dbo') AS t, OBJECT_DEFINITION(1) AS u, STATS_DATE(1, 1) AS v, FILE_ID(N'x') AS w, FILE_IDEX(N'x') AS x,
                       FILE_NAME(1) AS y, FILEGROUP_ID(N'PRIMARY') AS z, FILEGROUP_NAME(1) AS za, FILEPROPERTY(N'x', N'IsLogFile') AS zb,
                       FILEGROUPPROPERTY(N'PRIMARY', N'IsDefault') AS zc, APPLOCK_MODE(N'public', N'r', N'Session') AS zd,
                       APPLOCK_TEST(N'public', N'r', N'Shared', N'Session') AS ze, OBJECTPROPERTY(1, N'IsTable') AS zf,
                       COLUMNPROPERTY(1, N'id', N'AllowsNull') AS zg, TYPEPROPERTY(N'int', N'Precision') AS zh, INDEXPROPERTY(1, N'ix', N'IsUnique') AS zi,
                       INDEXKEY_PROPERTY(1, 1, 1, N'ColumnId') AS zj, FULLTEXTCATALOGPROPERTY(N'x', N'ItemCount') AS zk,
                       FULLTEXTSERVICEPROPERTY(N'IsFullTextInstalled') AS zl, OBJECTPROPERTYEX(1, N'IsTable') AS zm,
                       DATABASEPROPERTYEX(N'master', N'Status') AS zn, SERVERPROPERTY(N'Edition') AS zo, ASSEMBLYPROPERTY(N'x', N'CLRName') AS zp;
                """,
                token);
            await scratch.ExecuteAsync("EXECUTE dbo.obs_every_lookup;", token);
            accepted.Add(level.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        Assert.Equal("100 110 120 130 140 150 160 170", string.Join(' ', accepted));
    }

    [Fact]
    public async Task A_lookup_by_name_or_id_is_null_for_one_that_names_nothing_and_for_a_null_argument()
    {
        // OBJECT_ID: NULL for a name that names nothing, a name of more parts than it reads, an object of another type than the
        // one asked for or an unknown type, and a NULL name or type. A temporary table is found through tempdb, not by its name
        // alone; brackets and quotes are read as a name's own; a name in another database is found.
        Assert.Equal(
            "a,b,c,d,e,f,g,h,i,j,k,l,m: null,null,null,null,null,null,null,v,v,v,v,null,v",
            (await Run(Catalogue, """
                CREATE TABLE #obs_temp (i int);
                DECLARE @n nvarchar(10) = NULL;
                SELECT OBJECT_ID(N'dbo.obs_nothing') AS a, OBJECT_ID(N'a.b.c.d.e') AS b, OBJECT_ID(N'dbo.obs_cat', N'P') AS c,
                       OBJECT_ID(N'dbo.obs_cat', N'ZZ') AS d, OBJECT_ID(@n) AS e, OBJECT_ID(N'dbo.obs_cat', @n) AS f, OBJECT_ID(N'') AS g,
                       IIF(OBJECT_ID(N'tempdb..#obs_temp') IS NULL, 'null', 'v') AS h, IIF(OBJECT_ID(N'[dbo].[obs_cat]') IS NULL, 'null', 'v') AS i,
                       IIF(OBJECT_ID(N'"dbo"."obs_cat"') IS NULL, 'null', 'v') AS j, IIF(OBJECT_ID(N'master.dbo.spt_values') IS NULL, 'null', 'v') AS k,
                       OBJECT_ID(N'#obs_temp') AS l, IIF(OBJECT_ID(N'dbo.obs_cat', N'U') IS NULL, 'null', 'v') AS m;
                """)).ToString());

        // The others: NULL for an id or a name that names nothing, and for a NULL argument.
        Assert.Equal(
            "a,b,c,d,e,f,g,h,i,j,k,l,m,n,o,p,q,r,s,t,u,v,w,x,y,z: null,null,null,null,null,null,null,null,null,null,null,null,null,null,null,null,null,null,null,null,null,null,null,null,null,null",
            (await Run(Catalogue, """
                DECLARE @n nvarchar(10) = NULL, @i int = NULL, @t int = OBJECT_ID(N'dbo.obs_cat');
                SELECT OBJECT_NAME(-5) AS a, OBJECT_NAME(@i) AS b, OBJECT_NAME(@t, 32767) AS c, OBJECT_NAME(@t, @i) AS d, OBJECT_SCHEMA_NAME(-5) AS e,
                       SCHEMA_ID(N'obs_nothing') AS f, SCHEMA_NAME(-1) AS g, SCHEMA_ID(@n) AS h, SCHEMA_NAME(@i) AS i, DB_ID(N'obs_nothing') AS j,
                       DB_ID(@n) AS k, TYPE_ID(N'obs_nothing') AS l, TYPE_NAME(-1) AS m, COL_NAME(@t, 99) AS n, COL_NAME(-1, 1) AS o,
                       COL_LENGTH(N'dbo.obs_cat', N'obs_nothing') AS p, COL_LENGTH(N'dbo.obs_nothing', N'id') AS q, INDEX_COL(N'dbo.obs_cat', 9, 1) AS r,
                       DATABASE_PRINCIPAL_ID(N'obs_nothing') AS s, DATABASE_PRINCIPAL_ID(@n) AS t, OBJECT_DEFINITION(-1) AS u,
                       FILE_ID(N'obs_nothing') AS v, FILE_IDEX(N'obs_nothing') AS w, FILE_NAME(99) AS x, FILEGROUP_ID(N'obs_nothing') AS y,
                       FILEGROUP_NAME(99) AS z;
                """)).ToString());

        // And each gives a value for what it can find.
        Assert.Equal(
            "a,b,c,d,e,f,g,h,i,j: obs_cat,dbo,dbo,obs_code,n,PRIMARY,1,1,v,id",
            (await Run(Catalogue, """
                DECLARE @t int = OBJECT_ID(N'dbo.obs_cat');
                SELECT OBJECT_NAME(@t) AS a, OBJECT_SCHEMA_NAME(@t, DB_ID()) AS b, SCHEMA_NAME(SCHEMA_ID(N'dbo')) AS c,
                       TYPE_NAME(TYPE_ID(N'dbo.obs_code')) AS d, INDEX_COL(N'dbo.obs_cat', 2, 1) AS e, FILEGROUP_NAME(FILEGROUP_ID(N'PRIMARY')) AS f,
                       FILE_ID(FILE_NAME(1)) AS g, FILE_IDEX(FILE_NAME(1)) AS h, IIF(DB_ID(DB_NAME()) = DB_ID(), 'v', 'null') AS i, COL_NAME(@t, 1) AS j;
                """)).ToString());
    }

    [Fact]
    public async Task A_lookup_is_null_for_an_object_the_caller_cannot_see()
    {
        // To a user granted nothing, the database's objects and what they hold are hidden, and so are model and msdb; its
        // schemas, its files and filegroups, the current database and the user itself are not.
        Assert.Equal(
            "a,b,c,d,e,f,g,h,i,j,k,l,m,n,o,oa,p,q,r,s,t,u: null,null,null,null,null,null,null,null,null,null,null,null,null,null,null,null,v,v,v,v,v,v",
            (await Run(Catalogue, """
                DECLARE @t int = OBJECT_ID(N'dbo.obs_cat'), @p int = OBJECT_ID(N'dbo.obs_cat_p'), @ty int = TYPE_ID(N'dbo.obs_code');
                EXECUTE AS USER = 'obs_nobody';
                SELECT OBJECT_ID(N'dbo.obs_cat') AS a, OBJECT_NAME(@t) AS b, OBJECT_SCHEMA_NAME(@t) AS c, COL_NAME(@t, 1) AS d,
                       COL_LENGTH(N'dbo.obs_cat', N'id') AS e, INDEX_COL(N'dbo.obs_cat', 2, 1) AS f, OBJECT_DEFINITION(@p) AS g, STATS_DATE(@t, 1) AS h,
                       OBJECTPROPERTY(@t, N'IsTable') AS i, COLUMNPROPERTY(@t, N'id', N'AllowsNull') AS j, INDEXPROPERTY(@t, N'obs_cat_n', N'IsUnique') AS k,
                       INDEXKEY_PROPERTY(@t, 2, 1, N'ColumnId') AS l, TYPE_ID(N'dbo.obs_code') AS m, TYPEPROPERTY(N'dbo.obs_code', N'Precision') AS n,
                       DB_ID(N'model') AS o, TYPE_NAME(@ty) AS oa,
                       IIF(SCHEMA_NAME(SCHEMA_ID(N'dbo')) IS NULL, 'null', 'v') AS p, IIF(DB_ID() IS NULL, 'null', 'v') AS q,
                       IIF(FILE_NAME(1) IS NULL, 'null', 'v') AS r, IIF(FILEGROUP_NAME(1) IS NULL, 'null', 'v') AS s,
                       IIF(DATABASE_PRINCIPAL_ID() IS NULL, 'null', 'v') AS t, IIF(TYPE_ID(N'int') IS NULL, 'null', 'v') AS u;
                REVERT;
                """)).ToString());
    }

    [Fact]
    public async Task A_lookup_is_null_for_an_object_hidden_from_an_invented_login_through_execute_as()
    {
        // The same through a login made here and given no permission (made and dropped in the rolled-back session): its user sees
        // the current database and its schemas, but none of its objects.
        var login = "obs_visitor_" + Guid.NewGuid().ToString("N")[..12];
        var password = "Aa1!" + Guid.NewGuid().ToString("N");
        Assert.Equal(
            "a,b,c,d,e,f,g: null,null,null,null,null,v,dbo",
            (await Run([.. Catalogue, $"CREATE LOGIN {login} WITH PASSWORD = N'{password}', CHECK_POLICY = OFF;", $"CREATE USER {login} FOR LOGIN {login};"], $"""
                DECLARE @t int = OBJECT_ID(N'dbo.obs_cat'), @p int = OBJECT_ID(N'dbo.obs_cat_p');
                EXECUTE AS LOGIN = '{login}';
                SELECT OBJECT_ID(N'dbo.obs_cat') AS a, OBJECT_NAME(@t) AS b, COL_LENGTH(N'dbo.obs_cat', N'id') AS c, OBJECT_DEFINITION(@p) AS d,
                       OBJECTPROPERTY(@t, N'IsTable') AS e, IIF(DB_ID() IS NULL, 'null', 'v') AS f, SCHEMA_NAME() AS g;
                REVERT;
                """)).ToString());
    }

    [Fact]
    public async Task Original_db_name_is_the_database_a_login_named_or_empty_and_never_null()
    {
        // A client that names no database opens its login's default, and ORIGINAL_DB_NAME() is the empty string, not NULL; one
        // that names a database gets that one's name. A login whose default database was dropped can't open a session without naming one
        // (4064), and naming one gets that name. The login is made in Node with the database left out of it, as the session
        // functions' observation leaves out the client's names (tests/emit-check/src/login.mjs).
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        var here = await NameOf(scratch, token);
        var login = "obs_drifter_" + Guid.NewGuid().ToString("N")[..12];
        var password = "Aa1!" + Guid.NewGuid().ToString("N");
        // Dropped part way through; disposing it again at the end finds nothing to drop.
        await using var gone = await server.ScratchAsync();
        try
        {
            await scratch.ExecuteAsync($"CREATE LOGIN {login} WITH PASSWORD = N'{password}', DEFAULT_DATABASE = [{await NameOf(gone, token)}], CHECK_POLICY = OFF; CREATE USER {login} FOR LOGIN {login};", token);
            await gone.ExecuteAsync($"CREATE USER {login} FOR LOGIN {login};", token);
            // SqlClient names the database it is given; the sessions after it are the script's, which runs the same call.
            Assert.Equal($"v: {here}", await InScratch(scratch, "SELECT ORIGINAL_DB_NAME() AS v;", token));
            Assert.Equal("empty", await OriginalDbName(scratch, null, "db"));
            Assert.Equal(here, await OriginalDbName(scratch, null, "none"));
            Assert.Equal("empty", await OriginalDbName(scratch, (login, password), "db"));
            Assert.Equal(here, await OriginalDbName(scratch, (login, password), "none"));

            await gone.DisposeAsync();
            Assert.StartsWith("error: ", await OriginalDbName(scratch, (login, password), "db"), StringComparison.Ordinal);
            Assert.Equal(here, await OriginalDbName(scratch, (login, password), "none"));
        }
        finally
        {
            await scratch.ExecuteAsync($"IF USER_ID(N'{login}') IS NOT NULL DROP USER {login}; IF SUSER_ID(N'{login}') IS NOT NULL DROP LOGIN {login};", token);
        }
    }

    /// <summary>The name of a database of a test's own.</summary>
    private static async Task<string> NameOf(ScratchDatabase scratch, CancellationToken token)
    {
        await using var connection = await scratch.OpenAsync(token);
        return connection.Database;
    }

    /// <summary>
    /// What <c>ORIGINAL_DB_NAME()</c> gives a session whose login leaves out <paramref name="leftOut"/> (as the login script reads
    /// it), as <paramref name="as"/> or as the fixture's login: the name, <c>empty</c>, <c>null</c>, or the error that refused it.
    /// </summary>
    private static async Task<string> OriginalDbName(ScratchDatabase scratch, (string User, string Password)? @as, string leftOut)
    {
        EmitCheckPackage.RequireNode(RepositoryPaths.EmitCheck, "the login was not made");
        EmitCheckPackage.EnsureInstalled(RepositoryPaths.EmitCheck);
        var config = JsonNode.Parse(scratch.DriverConfig)!.AsObject();
        if (@as is var (user, password))
        {
            config["user"] = user;
            config["password"] = password;
        }

        var folder = Path.Combine(RepositoryPaths.EmitCheck, "accept", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            Assert.True(
                EmitCheckPackage.TryRun(
                    "node",
                    [Path.Combine("src", "login.mjs"), folder, leftOut],
                    RepositoryPaths.EmitCheck,
                    new Dictionary<string, string> { ["HARUSPEX_DRIVER_CONFIG"] = config.ToJsonString() },
                    out var output,
                    out var why),
                $"The login script failed ({why}):\n{output}");
            using var observed = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(folder, "login.json"), TestContext.Current.CancellationToken));
            var row = observed.RootElement;
            if (row.TryGetProperty("error", out var error))
                return "error: " + error.GetString();
            var original = row.GetProperty("original");
            return original.ValueKind == JsonValueKind.Null ? "null" : original.GetString() is { Length: > 0 } name ? name : "empty";
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task An_id_given_to_a_lookup_is_converted_to_int_or_smallint_and_may_overflow()
    {
        // Every id is converted to int, but a filegroup's id and an index key's position, which are converted to smallint: a wider
        // one may overflow, an error by default and NULL under the caller's options. A narrower one is read as it is.
        foreach (var call in new[]
        {
            "OBJECT_NAME(@b)", "OBJECT_NAME(1, @b)", "OBJECT_SCHEMA_NAME(@b)", "OBJECT_SCHEMA_NAME(1, @b)", "SCHEMA_NAME(@b)", "TYPE_NAME(@b)",
            "COL_NAME(@b, 1)", "COL_NAME(1, @b)", "INDEX_COL(N'dbo.x', @b, 1)", "INDEX_COL(N'dbo.x', 1, @b)", "OBJECT_DEFINITION(@b)",
            "STATS_DATE(@b, 1)", "STATS_DATE(1, @b)", "FILE_NAME(@b)", "OBJECTPROPERTY(@b, N'IsTable')", "COLUMNPROPERTY(@b, N'id', N'AllowsNull')",
            "INDEXPROPERTY(@b, N'ix', N'IsUnique')", "INDEXKEY_PROPERTY(@b, 1, 1, N'ColumnId')", "INDEXKEY_PROPERTY(1, @b, 1, N'ColumnId')",
            "PERMISSIONS(@b)", "PERMISSIONS(@b, N'c')",
        })
        {
            Assert.Equal((call, 8115), (call, (await Run([], $"DECLARE @b bigint = 3000000000; SELECT {call} AS v;")).Error));
        }

        Assert.Equal(220, (await Run([], "DECLARE @i int = 40000; SELECT FILEGROUP_NAME(@i) AS v;")).Error);
        Assert.Equal(220, (await Run([], "DECLARE @i int = 40000; SELECT INDEXKEY_PROPERTY(1, 1, @i, N'ColumnId') AS v;")).Error);
        Assert.Equal(
            "a,b,c,d,e: null,null,null,null,null",
            (await Run([], """
                SET ANSI_WARNINGS OFF; SET ARITHABORT OFF;
                DECLARE @i int = 40000, @b bigint = 3000000000;
                SELECT FILEGROUP_NAME(@i) AS a, OBJECT_NAME(@b) AS b, INDEXKEY_PROPERTY(1, 1, @i, N'ColumnId') AS c, COL_NAME(@b, 1) AS d, PERMISSIONS(@b) AS e;
                """)).ToString());
        Assert.Equal(
            "a,b: v,PRIMARY",
            (await Run([], "DECLARE @s smallint = 1, @t tinyint = 1; SELECT IIF(FILE_NAME(@s) IS NULL, 'null', 'v') AS a, FILEGROUP_NAME(@t) AS b;")).ToString());
    }

    [Fact]
    public async Task Col_length_is_a_smallint_of_a_columns_bytes_and_minus_1_for_max_and_xml()
    {
        Assert.Equal(
            "a,b,c,d,e,f,g,h,i,j,k,l: 4,40,-1,10,5,-1,3,6,8,7,16,4",
            (await Run(Catalogue, """
                CREATE TABLE #obs_temp (i int);
                SELECT COL_LENGTH(N'dbo.obs_cat', N'id') AS a, COL_LENGTH(N'dbo.obs_cat', N'n') AS b, COL_LENGTH(N'dbo.obs_cat', N'v') AS c,
                       COL_LENGTH(N'dbo.obs_cat', N'b') AS d, COL_LENGTH(N'dbo.obs_cat', N'd') AS e, COL_LENGTH(N'dbo.obs_cat', N'x') AS f,
                       COL_LENGTH(N'dbo.obs_cat', N'c') AS g, COL_LENGTH(N'dbo.obs_cat', N'nc') AS h, COL_LENGTH(N'dbo.obs_cat', N'f') AS i,
                       COL_LENGTH(N'dbo.obs_cat', N'dt') AS j, COL_LENGTH(N'dbo.obs_cat', N'u') AS k, COL_LENGTH(N'tempdb..#obs_temp', N'i') AS l;
                """)).ToString());
    }

    [Fact]
    public async Task Object_definition_is_nvarchar_max_and_null_for_a_table_an_encrypted_module_or_one_the_caller_cannot_see()
    {
        Assert.Equal(
            "a,b,c: v,null,null",
            (await Run(Catalogue, """
                SELECT IIF(OBJECT_DEFINITION(OBJECT_ID(N'dbo.obs_cat_p')) LIKE N'%obs_cat_p%', 'v', 'null') AS a,
                       OBJECT_DEFINITION(OBJECT_ID(N'dbo.obs_cat')) AS b, OBJECT_DEFINITION(OBJECT_ID(N'dbo.obs_cat_hidden')) AS c;
                """)).ToString());
    }

    [Fact]
    public async Task Stats_date_is_datetime_and_null_for_statistics_never_updated()
    {
        // The index's statistics on an empty table were never updated; once rows are there and they are, they have a date.
        Assert.Equal(
            "a,b: null,null | c: v",
            (await Run(Catalogue, """
                DECLARE @t int = OBJECT_ID(N'dbo.obs_cat');
                SELECT STATS_DATE(@t, 2) AS a, STATS_DATE(@t, 99) AS b;
                INSERT INTO dbo.obs_cat (id, n) VALUES (1, N'a');
                UPDATE STATISTICS dbo.obs_cat obs_cat_n;
                SELECT IIF(STATS_DATE(@t, 2) IS NULL, 'null', 'v') AS c;
                """)).ToString());
    }

    [Fact]
    public async Task Applock_mode_and_applock_test_are_never_null_and_an_error_for_an_argument_they_cannot_use()
    {
        // A value with no lock held and with one, owned by the session or by a transaction.
        Assert.Equal(
            "a,b: NoLock,1 | c,d: Update,1 | e,f: NoLock,1",
            (await Run([], """
                SELECT APPLOCK_MODE(N'public', N'obs_r', N'Session') AS a, APPLOCK_TEST(N'public', N'obs_r', N'Exclusive', N'Session') AS b;
                DECLARE @r int;
                EXECUTE @r = sp_getapplock @Resource = N'obs_r', @LockMode = N'Update', @LockOwner = N'Session';
                SELECT APPLOCK_MODE(N'public', N'obs_r', N'Session') AS c, APPLOCK_TEST(N'public', N'obs_r', N'Exclusive', N'Session') AS d;
                EXECUTE sp_releaseapplock @Resource = N'obs_r', @LockOwner = N'Session';
                SELECT APPLOCK_MODE(N'public', N'obs_r', N'Transaction') AS e, APPLOCK_TEST(N'public', N'obs_r', N'Shared', N'Transaction') AS f;
                """)).ToString());

        // Never NULL: a NULL argument, a principal that isn't one or that the caller isn't a member of, a mode or an owner it
        // doesn't know, and a transaction's lock outside one, are each an error.
        Assert.Equal(1230, (await Run([], "DECLARE @n nvarchar(10) = NULL; SELECT APPLOCK_MODE(@n, N'r', N'Session') AS v;")).Error);
        Assert.Equal(1225, (await Run([], "DECLARE @n nvarchar(10) = NULL; SELECT APPLOCK_MODE(N'public', @n, N'Session') AS v;")).Error);
        Assert.Equal(1225, (await Run([], "DECLARE @n nvarchar(10) = NULL; SELECT APPLOCK_TEST(N'public', N'r', @n, N'Session') AS v;")).Error);
        Assert.Equal(1230, (await Run([], "DECLARE @n nvarchar(10) = NULL; SELECT APPLOCK_TEST(@n, N'r', N'Shared', N'Session') AS v;")).Error);
        Assert.Equal(1202, (await Run([], "SELECT APPLOCK_MODE(N'obs_nothing', N'r', N'Session') AS v;")).Error);
        Assert.Equal(
            "v:  | e: 1202",
            (await Run(Catalogue, """
                EXECUTE AS USER = 'obs_nobody';
                BEGIN TRY SELECT APPLOCK_MODE(N'dbo', N'r', N'Session') AS v; END TRY BEGIN CATCH SELECT ERROR_NUMBER() AS e; END CATCH;
                REVERT;
                """)).ToString());
        Assert.Equal(1226, (await Run([], "SELECT APPLOCK_MODE(N'public', N'r', N'obs_nothing') AS v;")).Error);
        Assert.Equal(1225, (await Run([], "SELECT APPLOCK_TEST(N'public', N'r', N'obs_nothing', N'Session') AS v;")).Error);

        // Outside a transaction, a session's lock is read as within one, and a transaction's is an error.
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        Assert.Equal("ok", await Outcome(scratch, "IF APPLOCK_MODE(N'public', N'r', N'Session') <> N'NoLock' OR APPLOCK_TEST(N'public', N'r', N'Shared', N'Session') <> 1 THROW 50000, N'unexpected', 1;", token));
        Assert.Equal("3918", await Outcome(scratch, "SELECT APPLOCK_MODE(N'public', N'r', N'Transaction') AS v;", token));
        Assert.Equal("3918", await Outcome(scratch, "SELECT APPLOCK_TEST(N'public', N'r', N'Shared', N'Transaction') AS v;", token));
    }

    [Fact]
    public async Task The_property_functions_of_int_are_null_for_a_property_they_do_not_know_or_that_does_not_apply()
    {
        Assert.Equal(
            "a,b,c,d,e,f,g: 1,0,null,null,null,null,null | h,i,j,k,l: 0,null,null,20,null | m,n,o,p,q: 10,null,null,0,8000 | "
            + "r,s,t,u,v,w: 0,null,null,2,null,null | x,y,z,za,zb,zc: 0,1,0,null,null,null | zd,ze,zf,zg,zh: 0,0,1,null,null",
            (await Run(Catalogue, """
                DECLARE @n nvarchar(10) = NULL, @t int = OBJECT_ID(N'dbo.obs_cat'), @p int = OBJECT_ID(N'dbo.obs_cat_p'), @f sysname = FILE_NAME(1);
                SELECT OBJECTPROPERTY(@t, N'IsTable') AS a, OBJECTPROPERTY(@t, N'IsProcedure') AS b, OBJECTPROPERTY(@t, N'obs_nothing') AS c,
                       OBJECTPROPERTY(@t, N'ExecIsAnsiNullsOn') AS d, OBJECTPROPERTY(-1, N'IsTable') AS e, OBJECTPROPERTY(@p, N'TableHasIdentity') AS f,
                       OBJECTPROPERTY(@t, @n) AS g;
                SELECT COLUMNPROPERTY(@t, N'id', N'AllowsNull') AS h, COLUMNPROPERTY(@t, N'id', N'obs_nothing') AS i,
                       COLUMNPROPERTY(@t, N'obs_nothing', N'AllowsNull') AS j, COLUMNPROPERTY(@t, N'n', N'Precision') AS k,
                       COLUMNPROPERTY(@p, N'one', N'AllowsNull') AS l;
                SELECT TYPEPROPERTY(N'int', N'Precision') AS m, TYPEPROPERTY(N'int', N'obs_nothing') AS n, TYPEPROPERTY(N'obs_nothing', N'Precision') AS o,
                       TYPEPROPERTY(N'dbo.obs_code', N'AllowsNull') AS p, TYPEPROPERTY(N'varchar', N'Precision') AS q;
                SELECT INDEXPROPERTY(@t, N'obs_cat_n', N'IsUnique') AS r, INDEXPROPERTY(@t, N'obs_cat_n', N'obs_nothing') AS s,
                       INDEXPROPERTY(@t, N'obs_nothing', N'IsUnique') AS t, INDEXKEY_PROPERTY(@t, 2, 1, N'ColumnId') AS u,
                       INDEXKEY_PROPERTY(@t, 2, 9, N'ColumnId') AS v, INDEXKEY_PROPERTY(@t, 2, 1, N'obs_nothing') AS w;
                SELECT FILEPROPERTY(@f, N'IsReadOnly') AS x, FILEPROPERTY(@f, N'IsPrimaryFile') AS y, FILEPROPERTY(@f, N'IsLogFile') AS z,
                       FILEPROPERTY(@f, N'obs_nothing') AS za, FILEPROPERTY(N'obs_nothing', N'IsLogFile') AS zb, FILEPROPERTY(@f, @n) AS zc;
                SELECT FILEGROUPPROPERTY(N'PRIMARY', N'IsReadOnly') AS zd, FILEGROUPPROPERTY(N'PRIMARY', N'IsUserDefinedFG') AS ze,
                       FILEGROUPPROPERTY(N'PRIMARY', N'IsDefault') AS zf, FILEGROUPPROPERTY(N'PRIMARY', N'obs_nothing') AS zg,
                       FILEGROUPPROPERTY(N'obs_nothing', N'IsDefault') AS zh;
                """)).ToString());
    }

    [Fact]
    public async Task Schema_id_and_schema_name_without_an_argument_are_null_for_a_user_whose_default_schema_does_not_exist()
    {
        // The caller's default schema: dbo's for a user given none, and NULL for one whose default names no schema. DB_ID() is
        // the current database's to both.
        Assert.Equal(
            "a,b,c: v,dbo,v | d,e,f: null,null,v",
            (await Run(["CREATE USER obs_nobody WITHOUT LOGIN;", "CREATE USER obs_homeless WITHOUT LOGIN WITH DEFAULT_SCHEMA = obs_nothing;"], """
                EXECUTE AS USER = 'obs_nobody';
                SELECT IIF(SCHEMA_ID() IS NULL, 'null', 'v') AS a, SCHEMA_NAME() AS b, IIF(DB_ID() IS NULL, 'null', 'v') AS c;
                REVERT;
                EXECUTE AS USER = 'obs_homeless';
                SELECT SCHEMA_ID() AS d, SCHEMA_NAME() AS e, IIF(DB_ID() IS NULL, 'null', 'v') AS f;
                REVERT;
                """)).ToString());
    }
}
