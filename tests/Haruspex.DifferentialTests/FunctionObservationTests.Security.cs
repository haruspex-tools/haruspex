namespace Haruspex.DifferentialTests;

// The security functions: the membership and permission checks, USER_ID, PERMISSIONS, PWDENCRYPT, PWDCOMPARE and LOGINPROPERTY.
// Each has a type the server fixes, and is nullable unless it is never NULL in any state (decision 0146). A check's state is what
// its names name when the procedure runs and what the caller may see, which the project doesn't fix, as a catalogue lookup's is
// (decision 0174). Every login, user, role and password here is invented, made by the test and gone with its session; no password
// is printed. docs/built-in-functions.md, "Security functions", gives the rules these rest on.
public partial class FunctionObservationTests
{
    /// <summary>What the checks below find: a table, a role with one member, and a user granted nothing.</summary>
    private static readonly string[] Security =
    [
        "CREATE TABLE dbo.obs_sec (id int NOT NULL, c int NULL);",
        "CREATE ROLE obs_role;",
        "CREATE USER obs_member WITHOUT LOGIN;",
        "ALTER ROLE obs_role ADD MEMBER obs_member;",
        "CREATE USER obs_nobody WITHOUT LOGIN;",
    ];

    [Fact]
    public async Task The_security_functions_are_typed_as_the_server_describes_them_and_loginproperty_is_sql_variant()
    {
        Assert.Equal(
            "a int, b int, c int, d int, e int, f int, g int, h int, i int, j int, k int, l int, m smallint, n smallint, o varbinary(128), "
            + "p int, q int, r sql_variant, s sql_variant",
            await Describe("""
                SELECT IS_MEMBER(N'db_owner') AS a, IS_ROLEMEMBER(N'db_owner') AS b, IS_ROLEMEMBER(N'db_owner', N'dbo') AS c,
                       IS_SRVROLEMEMBER(N'sysadmin') AS d, IS_SRVROLEMEMBER(N'sysadmin', N'sa') AS e, HAS_PERMS_BY_NAME(NULL, NULL, N'VIEW SERVER STATE') AS f,
                       HAS_PERMS_BY_NAME(N'dbo.x', N'OBJECT', N'SELECT', N'c', N'COLUMN') AS g, HAS_DBACCESS(N'master') AS h, PERMISSIONS() AS i,
                       PERMISSIONS(1) AS j, PERMISSIONS(1, N'c') AS k, HAS_PERMS_BY_NAME(N'dbo.x', N'OBJECT', N'SELECT', N'c') AS l, USER_ID() AS m,
                       USER_ID(N'dbo') AS n, PWDENCRYPT(N'x') AS o, PWDCOMPARE(N'x', 0x01) AS p, PWDCOMPARE(N'x', 0x01, 0) AS q,
                       LOGINPROPERTY(N'sa', N'IsLocked') AS r, LOGINPROPERTY(N'sa', N'PasswordHash') AS s
                """));

        // LOGINPROPERTY holds a value whose type depends on the property asked for: no one type is its own.
        Assert.Equal(
            "a,b,c,d: int,datetime,nvarchar,null",
            (await Run([], """
                SELECT SQL_VARIANT_PROPERTY(LOGINPROPERTY(N'sa', N'IsLocked'), 'BaseType') AS a,
                       SQL_VARIANT_PROPERTY(LOGINPROPERTY(N'sa', N'PasswordLastSetTime'), 'BaseType') AS b,
                       SQL_VARIANT_PROPERTY(LOGINPROPERTY(N'sa', N'DefaultDatabase'), 'BaseType') AS c, LOGINPROPERTY(N'obs_nothing', N'IsLocked') AS d;
                """)).ToString());
    }

    [Fact]
    public async Task The_security_functions_are_there_at_every_compatibility_level()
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
                CREATE OR ALTER PROCEDURE dbo.obs_every_check AS
                SELECT IS_MEMBER(N'db_owner') AS a, IS_ROLEMEMBER(N'db_owner') AS b, IS_ROLEMEMBER(N'db_owner', N'dbo') AS c,
                       IS_SRVROLEMEMBER(N'sysadmin') AS d, IS_SRVROLEMEMBER(N'sysadmin', N'sa') AS e, HAS_PERMS_BY_NAME(NULL, NULL, N'VIEW SERVER STATE') AS f,
                       HAS_PERMS_BY_NAME(N'dbo.x', N'OBJECT', N'SELECT', N'c') AS g, HAS_PERMS_BY_NAME(N'dbo.x', N'OBJECT', N'SELECT', N'c', N'COLUMN') AS h,
                       HAS_DBACCESS(N'master') AS i, PERMISSIONS() AS j, PERMISSIONS(1) AS k, PERMISSIONS(1, N'c') AS l, USER_ID() AS m, USER_ID(N'dbo') AS n,
                       PWDENCRYPT(N'x') AS o, PWDCOMPARE(N'x', 0x01) AS p, PWDCOMPARE(N'x', 0x01, 0) AS q, LOGINPROPERTY(N'sa', N'IsLocked') AS r;
                """,
                token);
            await scratch.ExecuteAsync("EXECUTE dbo.obs_every_check;", token);
            accepted.Add(level.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        Assert.Equal(string.Join(' ', server.Levels(100, 110, 120, 130, 140, 150, 160, 170)), string.Join(' ', accepted));
    }

    [Fact]
    public async Task A_membership_or_permission_check_is_null_for_a_name_that_resolves_to_nothing_and_for_a_null_argument()
    {
        // NULL for a role, group, login, user or database that names nothing, a server role named where a database role is read
        // and the other way round, and a NULL name.
        Assert.Equal(
            "a,b,c,d,e,f,g,h,i,j,k,l,m,n,o,p: null,null,null,null,null,null,null,null,null,null,null,null,null,null,null,null",
            (await Run(Security, """
                DECLARE @n nvarchar(10) = NULL;
                SELECT IS_MEMBER(N'obs_nothing') AS a, IS_MEMBER(@n) AS b, IS_ROLEMEMBER(N'obs_nothing') AS c, IS_ROLEMEMBER(@n) AS d,
                       IS_ROLEMEMBER(N'obs_role', N'obs_nothing') AS e, IS_ROLEMEMBER(N'obs_role', @n) AS f, IS_ROLEMEMBER(N'sysadmin') AS g,
                       IS_SRVROLEMEMBER(N'obs_nothing') AS h, IS_SRVROLEMEMBER(@n) AS i, IS_SRVROLEMEMBER(N'sysadmin', N'obs_nothing') AS j,
                       IS_SRVROLEMEMBER(N'sysadmin', @n) AS k, IS_SRVROLEMEMBER(N'db_owner') AS l, HAS_DBACCESS(N'obs_nothing') AS m,
                       HAS_DBACCESS(@n) AS n, USER_ID(N'obs_nothing') AS o, USER_ID(@n) AS p;
                """)).ToString());

        // HAS_PERMS_BY_NAME: NULL for a permission or class that isn't one, a permission of another class, a column without its
        // class, and a NULL securable, class or permission where one is read. A securable, a schema or a column that names nothing
        // gives 0; a NULL securable of the database is the current one.
        Assert.Equal(
            "a,b,c,d,e,f,g,h,i,j,k,l: null,null,null,0,null,null,null,null,null,0,0,1",
            (await Run(Security, """
                DECLARE @n nvarchar(10) = NULL;
                SELECT HAS_PERMS_BY_NAME(N'dbo.obs_sec', N'OBJECT', N'NOT A PERMISSION') AS a, HAS_PERMS_BY_NAME(N'dbo.obs_sec', N'NO SUCH CLASS', N'SELECT') AS b,
                       HAS_PERMS_BY_NAME(N'dbo.obs_sec', N'OBJECT', N'BACKUP DATABASE') AS c,
                       HAS_PERMS_BY_NAME(N'dbo.obs_sec', N'OBJECT', N'SELECT', N'obs_nothing', N'COLUMN') AS d,
                       HAS_PERMS_BY_NAME(N'dbo.obs_sec', N'OBJECT', N'SELECT', N'c') AS e, HAS_PERMS_BY_NAME(N'dbo.obs_sec', N'OBJECT', N'SELECT', N'c', @n) AS f,
                       HAS_PERMS_BY_NAME(@n, N'OBJECT', N'SELECT') AS g, HAS_PERMS_BY_NAME(N'dbo.obs_sec', @n, N'SELECT') AS h,
                       HAS_PERMS_BY_NAME(N'dbo.obs_sec', N'OBJECT', @n) AS i, HAS_PERMS_BY_NAME(N'dbo.obs_nothing', N'OBJECT', N'SELECT') AS j,
                       HAS_PERMS_BY_NAME(N'obs_nothing', N'SCHEMA', N'SELECT') AS k, HAS_PERMS_BY_NAME(@n, N'DATABASE', N'SELECT') AS l;
                """)).ToString());

        // PERMISSIONS: NULL for an id or a column that names nothing, and a NULL one.
        Assert.Equal(
            "a,b,c,d,e: null,null,null,null,null",
            (await Run(Security, """
                DECLARE @n nvarchar(10) = NULL, @i int = NULL, @t int = OBJECT_ID(N'dbo.obs_sec');
                SELECT PERMISSIONS(-5) AS a, PERMISSIONS(@i) AS b, PERMISSIONS(@t, N'obs_nothing') AS c, PERMISSIONS(@t, @n) AS d, PERMISSIONS(-5, N'c') AS e;
                """)).ToString());

        // And each gives a value for what it can find.
        Assert.Equal(
            "a,b,c,d,e,f,g,h,i,j,k,l,m,n: 1,0,1,1,1,0,1,1,v,v,v,v,v,v",
            (await Run(Security, """
                DECLARE @t int = OBJECT_ID(N'dbo.obs_sec');
                SELECT IS_MEMBER(N'db_owner') AS a, IS_MEMBER(N'obs_role') AS b, IS_ROLEMEMBER(N'obs_role', N'obs_member') AS c,
                       IS_SRVROLEMEMBER(N'sysadmin', N'sa') AS d, HAS_DBACCESS(N'master') AS e, HAS_PERMS_BY_NAME(N'obs_nothing', N'DATABASE', N'CONNECT') AS f,
                       HAS_PERMS_BY_NAME(N'dbo.obs_sec', N'OBJECT', N'SELECT', N'c', N'COLUMN') AS g, HAS_PERMS_BY_NAME(NULL, NULL, N'VIEW SERVER STATE') AS h,
                       IIF(USER_ID(N'obs_member') IS NULL, 'null', 'v') AS i, IIF(USER_ID(N'obs_role') IS NULL, 'null', 'v') AS j,
                       IIF(PERMISSIONS(@t) IS NULL, 'null', 'v') AS k, IIF(PERMISSIONS(@t, N'c') IS NULL, 'null', 'v') AS l,
                       IIF(PERMISSIONS() IS NULL, 'null', 'v') AS m, IIF(USER_ID() IS NULL, 'null', 'v') AS n;
                """)).ToString());
    }

    [Fact]
    public async Task A_bare_null_where_a_lookup_or_a_check_reads_a_name_is_a_null_name()
    {
        // Every lookup and check takes NULL written bare where it reads a name, and reads it as a NULL name: NULL, but for the
        // server's and the current database's permissions, which a NULL securable of those classes asks for.
        Assert.Equal(
            "a,b,c,d,e,f,g,h,i,j,k,l,m,n,o,p,q,r,s,t,u,v,w,x,y,z,za,zb,zc,zd: "
            + "null,null,null,null,null,null,null,null,null,null,null,null,null,null,null,null,null,null,null,null,null,null,null,null,null,null,1,1,null,null",
            (await Run(Security, """
                SELECT OBJECT_ID(NULL) AS a, OBJECT_ID(N'dbo.obs_sec', NULL) AS b, SCHEMA_ID(NULL) AS c, DB_ID(NULL) AS d, TYPE_ID(NULL) AS e,
                       COL_LENGTH(NULL, N'id') AS f, COL_LENGTH(N'dbo.obs_sec', NULL) AS g, INDEX_COL(NULL, 1, 1) AS h, DATABASE_PRINCIPAL_ID(NULL) AS i,
                       FILE_ID(NULL) AS j, FILE_IDEX(NULL) AS k, FILEGROUP_ID(NULL) AS l, FILEPROPERTY(NULL, N'IsLogFile') AS m,
                       FILEGROUPPROPERTY(N'PRIMARY', NULL) AS n, OBJECTPROPERTY(1, NULL) AS o, COLUMNPROPERTY(1, NULL, N'AllowsNull') AS p,
                       TYPEPROPERTY(NULL, N'Precision') AS q, INDEXPROPERTY(1, NULL, N'IsUnique') AS r, INDEXKEY_PROPERTY(1, 1, 1, NULL) AS s,
                       IS_MEMBER(NULL) AS t, IS_ROLEMEMBER(NULL) AS u, IS_ROLEMEMBER(N'db_owner', NULL) AS v, IS_SRVROLEMEMBER(NULL) AS w,
                       IS_SRVROLEMEMBER(N'sysadmin', NULL) AS x, HAS_DBACCESS(NULL) AS y, USER_ID(NULL) AS z,
                       HAS_PERMS_BY_NAME(NULL, NULL, N'VIEW SERVER STATE') AS za, HAS_PERMS_BY_NAME(NULL, N'DATABASE', N'SELECT') AS zb,
                       HAS_PERMS_BY_NAME(N'dbo.obs_sec', N'OBJECT', NULL) AS zc, PERMISSIONS(1, NULL) AS zd;
                """)).ToString());
    }

    [Fact]
    public async Task A_membership_or_permission_check_is_null_for_what_the_caller_cannot_see()
    {
        // To a user granted nothing, another principal's membership of a role is hidden, and IS_ROLEMEMBER gives NULL for it; the
        // other checks give 0 or a value for what is hidden.
        Assert.Equal(
            "a,b,c,d,e,f,g,h,i,j,k,l: null,0,0,0,0,0,0,1,v,v,v,v",
            (await Run(Security, """
                DECLARE @t int = OBJECT_ID(N'dbo.obs_sec');
                EXECUTE AS USER = 'obs_nobody';
                SELECT IS_ROLEMEMBER(N'obs_role', N'obs_member') AS a, IS_ROLEMEMBER(N'db_owner', N'obs_member') AS b, IS_MEMBER(N'obs_role') AS c,
                       IS_ROLEMEMBER(N'obs_role') AS d, IS_SRVROLEMEMBER(N'sysadmin') AS e, PERMISSIONS(@t) AS f,
                       HAS_PERMS_BY_NAME(N'dbo.obs_sec', N'OBJECT', N'SELECT') AS g, IS_ROLEMEMBER(N'db_owner', N'dbo') AS h,
                       IIF(USER_ID(N'obs_member') IS NULL, 'null', 'v') AS i, IIF(HAS_DBACCESS(N'master') IS NULL, 'null', 'v') AS j,
                       IIF(PERMISSIONS() IS NULL, 'null', 'v') AS k, IIF(USER_ID() IS NULL, 'null', 'v') AS l;
                REVERT;
                """)).ToString());

        // The same through a login made here and given no permission: the role's membership stays hidden, and a server role's
        // member is shown.
        var login = "obs_visitor_" + Guid.NewGuid().ToString("N")[..12];
        var password = "Aa1!" + Guid.NewGuid().ToString("N");
        Assert.Equal(
            "a,b,c,d,e,f,g: null,1,0,0,0,v,v",
            (await Run([.. Security, $"CREATE LOGIN {login} WITH PASSWORD = N'{password}', CHECK_POLICY = OFF;", $"CREATE USER {login} FOR LOGIN {login};"], $"""
                DECLARE @t int = OBJECT_ID(N'dbo.obs_sec');
                EXECUTE AS LOGIN = '{login}';
                SELECT IS_ROLEMEMBER(N'obs_role', N'obs_member') AS a, IS_SRVROLEMEMBER(N'sysadmin', N'sa') AS b, IS_SRVROLEMEMBER(N'sysadmin') AS c,
                       HAS_DBACCESS(N'model') AS d, PERMISSIONS(@t) AS e, IIF(PERMISSIONS() IS NULL, 'null', 'v') AS f, IIF(USER_ID() IS NULL, 'null', 'v') AS g;
                REVERT;
                """)).ToString());
    }

    [Fact]
    public async Task Pwdencrypt_is_varbinary_128_and_null_only_for_a_null_password()
    {
        // The password is made on the server and never leaves it. Its hash is 70 bytes on this server; an empty password has one too.
        // One longer than 128 characters is an error, not NULL.
        Assert.Equal(
            "a,b,c,d: 70,null,70,70",
            (await Run([], """
                DECLARE @p nvarchar(40) = CONVERT(nvarchar(36), NEWID()), @v varchar(40) = CONVERT(varchar(36), NEWID()), @n nvarchar(10) = NULL;
                SELECT DATALENGTH(PWDENCRYPT(@p)) AS a, IIF(PWDENCRYPT(@n) IS NULL, 'null', 'v') AS b, DATALENGTH(PWDENCRYPT(N'')) AS c,
                       DATALENGTH(PWDENCRYPT(@v)) AS d;
                """)).ToString());
        Assert.Equal(6607, (await Run([], "DECLARE @l nvarchar(max) = REPLICATE(CONVERT(nvarchar(max), N'k'), 129); SELECT DATALENGTH(PWDENCRYPT(@l)) AS v;")).Error);
        Assert.Equal(6607, (await Run([], "SET ANSI_WARNINGS OFF; DECLARE @l nvarchar(max) = REPLICATE(CONVERT(nvarchar(max), N'k'), 129); SELECT DATALENGTH(PWDENCRYPT(@l)) AS v;")).Error);
    }

    [Fact]
    public async Task Pwdcompare_is_int_and_null_only_for_a_null_password_or_hash()
    {
        // The password is made on the server and never leaves it. 1 for its hash; 0 for another password, a hash that is no hash,
        // an empty one and one of zeros; NULL for a NULL password or hash. A version, NULL or not, or one that overflows under the
        // caller's options, doesn't change it.
        Assert.Equal(
            "a,b,c,d,e,f,g,h,i,j,k,l,m: 1,0,null,null,0,0,0,1,1,1,1,1,0",
            (await Run([], """
                DECLARE @p nvarchar(40) = CONVERT(nvarchar(36), NEWID()), @n nvarchar(10) = NULL, @nb varbinary(10) = NULL;
                DECLARE @h varbinary(128) = PWDENCRYPT(@p), @i int = NULL;
                SELECT PWDCOMPARE(@p, @h) AS a, PWDCOMPARE(@p + N'x', @h) AS b, PWDCOMPARE(@n, @h) AS c, PWDCOMPARE(@p, @nb) AS d,
                       PWDCOMPARE(@p, 0x01) AS e, PWDCOMPARE(@p, 0x) AS f, PWDCOMPARE(@p, CONVERT(varbinary(128), REPLICATE(0x00, 70))) AS g,
                       PWDCOMPARE(@p, @h, 0) AS h, PWDCOMPARE(@p, @h, 1) AS i, PWDCOMPARE(@p, @h, @i) AS j, PWDCOMPARE(@p, @h, 99) AS k,
                       PWDCOMPARE(N'', PWDENCRYPT(N'')) AS l, PWDCOMPARE(@p, 0x0200) AS m;
                """)).ToString());
        Assert.Equal(
            "a: 1",
            (await Run([], """
                SET ANSI_WARNINGS OFF; SET ARITHABORT OFF;
                DECLARE @p nvarchar(40) = CONVERT(nvarchar(36), NEWID()), @b bigint = 3000000000;
                SELECT PWDCOMPARE(@p, PWDENCRYPT(@p), @b) AS a;
                """)).ToString());
        Assert.Equal(8115, (await Run([], "DECLARE @b bigint = 3000000000; SELECT PWDCOMPARE(N'x', 0x0200, @b) AS v;")).Error);
    }
}
