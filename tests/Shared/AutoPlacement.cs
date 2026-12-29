namespace Haruspex.TestSupport;

/// <summary>
/// Where <c>FOR JSON AUTO</c> places a column that is no bare column, over a query of two tables. The server decides by what the
/// expression simplifies to when the query compiles, so haruspex places one only in a form observed never to become a column.
/// Two tests share these lists: <c>ForJsonObservationTests</c> runs each on the server and <c>ForJsonAutoTests</c> holds
/// haruspex to the same, so a form is kept only while it is observed.
/// </summary>
/// <remarks>In each, <c>A.</c> and <c>B.</c> stand for the two tables, and each is written both ways round.</remarks>
internal static class AutoPlacement
{
    /// <summary>The columns each of the two tables has.</summary>
    public const string Columns =
        "id int NOT NULL, t_id int NULL, k int NOT NULL, n int NULL, nn int NOT NULL, s nvarchar(20) NULL, sn nvarchar(20) NOT NULL, de decimal(9,2) NULL, "
        + "f float NULL, d2 datetime2(3) NULL, dto datetimeoffset(3) NULL, mx nvarchar(max) NULL, vb varbinary(10) NULL, bg bigint NULL, x xml NULL";

    /// <summary>A NULL literal for each column the forms read.</summary>
    private const string Nulls = "NULL AS n, NULL AS nn, NULL AS s, NULL AS sn, NULL AS de, NULL AS f, NULL AS d2, NULL AS bg, NULL AS dto, NULL AS mx, NULL AS vb, NULL AS x";

    /// <summary>A literal of each of the same columns' types.</summary>
    private const string Values = "4 AS n, 4 AS nn, N'b' AS s, N'b' AS sn, 2.00 AS de, 2e0 AS f, CAST('2026-01-02' AS datetime2(3)) AS d2, "
        + "CAST(2 AS bigint) AS bg, CAST('2026-01-02' AS datetimeoffset(3)) AS dto, N'[2]' AS mx, 0x02 AS vb, CAST(N'<a>2</a>' AS xml) AS x";

    /// <summary>
    /// The FROM clauses each form is observed over, with <c>t</c> and <c>u</c> the two tables, and an option after the query. In
    /// those marked constant, <c>t</c>'s columns are literals, which the server may fold through: a NULL literal and a value, in
    /// a derived table, a CTE (whose query's select list replaces <c>SELECT t.id</c>), an <c>APPLY</c> and <c>VALUES</c>.
    /// </summary>
    public static readonly (string Name, string From, string Option, bool Constant)[] Shapes =
    [
        ("join", "FROM dbo.t AS t JOIN dbo.u AS u ON u.t_id = t.id", "", false),
        ("left join", "FROM dbo.t AS t LEFT JOIN dbo.u AS u ON u.t_id = t.id", "", false),
        ("derived", "FROM (SELECT * FROM dbo.t) AS t JOIN (SELECT * FROM dbo.u) AS u ON u.t_id = t.id", "", false),
        ("apply", "FROM dbo.t AS t CROSS APPLY (SELECT TOP (5) * FROM dbo.u AS x WHERE x.t_id = t.id) AS u", "", false),
        ("recompile", "FROM dbo.t AS t JOIN dbo.u AS u ON u.t_id = t.id", " OPTION (RECOMPILE)", false),
        ("where", "FROM dbo.t AS t JOIN dbo.u AS u ON u.t_id = t.id WHERE u.n = 4 AND t.n IS NOT NULL AND t.n = 3 AND u.n IS NOT NULL", "", false),
        ("derived nulls", $"FROM (SELECT id, t_id, k, {Nulls} FROM dbo.t) AS t JOIN dbo.u AS u ON u.t_id = t.id", "", true),
        ("derived values", $"FROM (SELECT id, t_id, k, {Values} FROM dbo.t) AS t JOIN dbo.u AS u ON u.t_id = t.id", "", true),
        ("apply nulls", $"FROM dbo.t AS t0 CROSS APPLY (SELECT t0.id, t0.t_id, t0.k, {Nulls}) AS t JOIN dbo.u AS u ON u.t_id = t.id", "", true),
        ("values nulls", "FROM (VALUES (1, 1, 1, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL, NULL)) AS t (id, t_id, k, n, nn, s, sn, de, f, d2, bg, dto, mx, vb, x) JOIN dbo.u AS u ON u.t_id = t.id", "", true),
        ("cte nulls", $"WITH c AS (SELECT id, t_id, k, {Nulls} FROM dbo.t) SELECT t.id FROM c AS t JOIN dbo.u AS u ON u.t_id = t.id", "", true),
    ];

    /// <summary>The parameters the expressions read.</summary>
    public const string Parameters = "DECLARE @p int = 1, @ps nvarchar(20) = N'a';";

    /// <summary>Expressions of each form kept: columns of no table, with operands from one table and, where they take two, from both.</summary>
    public static readonly string[] Flat =
    [
        "COALESCE(A.n, B.n)", "COALESCE(A.n, A.n)", "COALESCE(A.n, 0)", "COALESCE(A.n, NULL)", "COALESCE(A.n, NULL, NULL)", "COALESCE(A.n, NULL, B.n)",
        "COALESCE(A.nn, 0)", "COALESCE(A.nn, NULL)", "COALESCE(A.nn, B.n)", "COALESCE(A.nn, A.nn)", "COALESCE(A.n, B.n, A.nn, 0)",
        "COALESCE(A.s, B.s, A.sn, N'x')", "COALESCE((A.n), B.n)", "COALESCE(+A.n, B.n)", "COALESCE(A.n, CAST(NULL AS int))", "COALESCE(A.id, B.n)",
        "-A.n", "-(-A.n)", "~A.n", "~~A.n", "+(-A.n)", "-(+A.n)", "ISNULL(NULL, A.n)", "ISNULL(A.n, NULL)",
        "ISNULL(A.nn, 0)", "ISNULL(A.n, 0)", "ISNULL(A.n, B.n)", "ISNULL(CAST(NULL AS int), A.n)", "CHOOSE(1, A.n)",
        "CHOOSE(1, A.n, B.n)", "CHOOSE(2, B.n, A.n)", "GREATEST(A.n)", "GREATEST(A.n, NULL)", "LEAST(NULL, A.n)", "1",
        "N'x'", "NULL", "0x01", "1.5", "1e0", "@p", "@ps", "@@ROWCOUNT", "GETDATE()", "CURRENT_TIMESTAMP", "NEWID()",
        "CAST(1 AS int)", "IIF(1=1, 1, 0)", "COALESCE(NULL, 1)", "UPPER(N'a')", "DB_NAME()", "A.n + B.n", "A.n - B.n",
        "A.n * B.n", "A.n / B.n", "A.n % B.n", "A.n & B.n", "A.n | B.n", "A.n ^ B.n", "A.s + B.s", "A.n + A.n", "A.n + 0",
        "0 + A.n", "A.n - 0", "A.n * 1", "A.n / 1", "A.n | 0", "A.n & -1", "A.n ^ 0", "A.n + @p - @p", "A.n * @p",
        "A.n + (@p - 1)", "A.n + 0 * B.n", "A.n + NULL", "A.s + N''", "N'' + A.s", "A.s + @ps", "A.mx + N''", "A.vb + 0x",
        "A.f + 0", "A.f * 1", "A.de + 0", "A.de * 1", "A.de * 1.0", "A.bg + 0", "A.bg * 1", "CAST(A.n + B.n AS int)",
        "CAST(A.n + 0 AS int)", "CAST(A.n + A.n AS int)", "CONVERT(int, A.n + 0)", "TRY_CAST(A.n + 0 AS int)",
        "TRY_CONVERT(int, A.n + B.n)", "(A.s + N'') COLLATE database_default", "(A.s + B.s) COLLATE database_default",
        "IIF(1=1, A.n + 0, 0)", "IIF(1=1, A.n + B.n, 0)", "IIF(A.n > 0, 1, 0)", "IIF(A.n > B.n, 1, 0)",
        "CASE WHEN A.n > 0 THEN 1 END", "CASE WHEN A.n > B.n THEN 1 ELSE 2 END", "CASE A.n WHEN B.n THEN N'x' ELSE N'y' END",
        "CASE WHEN 1=1 THEN A.n + 0 END", "CASE WHEN 1=1 THEN -A.n ELSE B.n + 1 END", "COALESCE(NULL, A.n + 0)",
        "COALESCE(A.n + 0, B.n + 0)", "NULLIF(A.n + 0, NULL)", "NULLIF(A.n + B.n, NULL)", "NULLIF(A.n + 0, 1)",
        "NULLIF(1, A.n)", "(SELECT A.n)", "(SELECT (A.n))", "(SELECT A.n + B.n)", "(SELECT TOP 1 A.n)",
        "(SELECT A.n WHERE 1=1)", "(SELECT MAX(v.n) FROM (VALUES (3), (4)) AS v (n) WHERE v.n = A.n)",
        "(SELECT v.n FROM (VALUES (1, 4)) AS v (id, n) WHERE v.id = A.id)", "(SELECT A.n UNION ALL SELECT B.n WHERE 1=0)",
        "(SELECT A.n UNION SELECT A.n)", "(SELECT v.q FROM (SELECT A.n AS q) AS v)",
        "(SELECT v.q FROM (VALUES (A.n)) AS v (q))", "MAX(A.n) OVER ()", "MAX(A.n) OVER (PARTITION BY A.n)",
        "MAX(A.n) OVER (PARTITION BY A.id)", "MAX(A.n) OVER (PARTITION BY B.n)", "SUM(A.n) OVER (PARTITION BY B.n)",
        "FIRST_VALUE(A.n) OVER (ORDER BY A.n)", "FIRST_VALUE(A.n) OVER (PARTITION BY A.id ORDER BY A.id)",
        "FIRST_VALUE(A.n) OVER (ORDER BY B.n ROWS BETWEEN CURRENT ROW AND CURRENT ROW)",
        "MAX(A.n) OVER (ORDER BY B.n ROWS BETWEEN CURRENT ROW AND CURRENT ROW)", "LAG(A.n, 0) OVER (ORDER BY B.n)",
        "LEAD(A.n, 0) OVER (ORDER BY A.n)", "ROW_NUMBER() OVER (ORDER BY A.n)", "CUME_DIST() OVER (ORDER BY A.n)", "PERCENT_RANK() OVER (ORDER BY A.n)", "COUNT(*) OVER ()", "UPPER(A.s)",
        "CONCAT(A.s, B.s)", "CONCAT(A.s, N'')", "ABS(A.n)", "CAST((SELECT A.n) AS int)", "IIF(1=1, (SELECT A.n), 0)",
        "COALESCE(NULL, (SELECT A.n))", "IIF(1=1, MAX(A.n) OVER (), 0)", "CAST(MAX(A.n) OVER () AS int)",
        "CAST(CAST(A.n + 0 AS int) AS int)", "IIF(1=1, CAST(A.n + 0 AS int), 0)", "IIF(1=1, UPPER(A.s), N'')",
        "CAST(UPPER(A.s) AS nvarchar(20))", "UPPER(A.s) COLLATE database_default", "UPPER(CAST(A.s AS nvarchar(20)))",
        "ISNULL(CAST(A.n AS int), 0)", "ISNULL(IIF(1=1, A.n, 0), B.n)", "CAST(A.n AS int) + 0", "-CAST(A.n AS int)",
        "IIF(1=1, A.n, 0) + B.n", "(SELECT CAST(A.n AS int))", "LOWER(A.s)", "LTRIM(A.s)", "LTRIM(A.s, B.s)", "RTRIM(A.s)",
        "RTRIM(A.s, B.s)", "TRIM(A.s)", "TRIM(B.s FROM A.s)", "LEN(A.s)", "DATALENGTH(A.s)", "LEFT(A.s, 20)",
        "LEFT(A.s, B.n)", "LEFT(A.s, A.n)", "RIGHT(A.s, 20)", "RIGHT(A.s, B.n)", "SUBSTRING(A.s, 1, 20)",
        "SUBSTRING(A.s, B.n, 20)", "SUBSTRING(A.s, A.n, A.n)", "REPLACE(A.s, N'', N'')", "REPLACE(A.s, B.s, A.s)",
        "REPLACE(A.s, A.s, A.s)", "STUFF(A.s, 1, 0, N'')", "STUFF(A.s, 1, 0, B.s)", "REPLICATE(A.s, 1)",
        "REPLICATE(A.s, B.n)", "REVERSE(A.s)", "REVERSE(REVERSE(A.s))", "CHARINDEX(A.s, B.s)", "CHARINDEX(A.s, A.s)",
        "PATINDEX(A.s, B.s)", "QUOTENAME(A.s)", "CONCAT(A.s, A.s)", "CONCAT(A.s, NULL)", "CONCAT_WS(N'', A.s, B.s)",
        "CONCAT_WS(N'', A.s, NULL)", "STRING_ESCAPE(A.s, 'json')", "FORMATMESSAGE(N'%s', A.s)", "FORMATMESSAGE(A.s, B.s)",
        "TRANSLATE(A.s, N'a', N'a')", "TRANSLATE(A.s, B.s, B.s)", "UNICODE(A.s)", "ASCII(A.s)", "CHAR(A.n)",
        "SPACE(A.n)", "STR(A.n)", "SIGN(A.n)", "ROUND(A.n, 0)", "ROUND(A.n, B.n)", "ROUND(A.n, A.n)", "FLOOR(A.n)",
        "CEILING(A.n)", "POWER(A.n, 1)", "POWER(A.n, B.n)", "SQRT(A.f)", "SQUARE(A.f)", "EXP(A.f)", "LOG(A.f)",
        "DATEADD(day, 0, A.d2)", "DATEADD(day, B.n, A.d2)", "DATEADD(day, A.n, A.d2)", "DATEDIFF(day, A.d2, B.d2)",
        "DATEDIFF(day, A.d2, A.d2)", "DATEDIFF_BIG(day, A.d2, B.d2)", "DATEPART(year, A.d2)", "DATENAME(month, A.d2)",
        "YEAR(A.d2)", "MONTH(A.d2)", "DAY(A.d2)", "EOMONTH(A.d2)", "EOMONTH(A.d2, B.n)", "DATEFROMPARTS(A.n, B.n, 1)",
        "DATETRUNC(millisecond, A.d2)", "DATETRUNC(day, A.d2)", "SWITCHOFFSET(A.d2, 0)", "TODATETIMEOFFSET(A.d2, 0)",
        "A.d2 AT TIME ZONE 'UTC'", "ISDATE(A.s)", "ISJSON(A.mx)", "JSON_VALUE(A.mx, '$.a')", "JSON_QUERY(A.mx)",
        "JSON_QUERY(A.mx, '$')", "JSON_OBJECT('a': A.n)", "JSON_OBJECT('a': A.n, 'b': B.n)", "JSON_ARRAY(A.n, B.n)",
        "HASHBYTES('SHA2_256', A.s)", "COMPRESS(A.s)", "GREATEST(A.n, B.n)", "GREATEST(A.n, A.n)", "LEAST(A.n, B.n)",
        "LEAST(A.n, A.n)", "LEAST(A.n)", "CHOOSE(@p, A.n, B.n)", "CHOOSE(1, A.n, A.n)", "ISNULL(A.n, A.n)",
        "ISNULL(A.s, N'')", "ISNULL(A.sn, N'')", "ISNULL(B.n, A.n)", "PARSENAME(A.s, 1)", "SOUNDEX(A.s)",
        "DIFFERENCE(A.s, B.s)", "REGEXP_REPLACE(A.s, N'z', N'z')", "REGEXP_SUBSTR(A.s, B.s)", "REGEXP_COUNT(A.s, B.s)",
        "(SELECT A.s) COLLATE database_default", "N'x' COLLATE database_default", "@ps COLLATE database_default",
        "DATETIMEFROMPARTS(2026, 1, 1, 0, 0, 0, A.n)", "SMALLDATETIMEFROMPARTS(2026, 1, 1, 0, A.n)",
        "DATETIME2FROMPARTS(2026, 1, 1, 0, 0, 0, A.n, 3)", "TIMEFROMPARTS(0, 0, A.n, B.n, 3)",
        "DATETIMEOFFSETFROMPARTS(2026, 1, 1, 0, 0, 0, A.n, 0, 0, 3)", "DATE_BUCKET(day, A.n, B.d2)",
        "DATE_BUCKET(day, 1, A.d2)", "SWITCHOFFSET(A.dto, 0)", "SWITCHOFFSET(A.dto, '+00:00')", "TODATETIMEOFFSET(A.dto, 0)",
        "A.dto AT TIME ZONE 'UTC'", "GETUTCDATE()", "SYSDATETIME()", "SYSUTCDATETIME()", "SYSDATETIMEOFFSET()",
        "CONCAT_WS(N',', A.s, A.s)", "LOG10(A.f)", "SIN(A.f)", "COS(A.f)", "TAN(A.f)", "COT(A.f)", "ASIN(A.f / 9)",
        "ACOS(A.f / 9)", "ATAN(A.f)", "ATN2(A.f, B.f)", "DEGREES(A.f)", "RADIANS(A.f)", "PI()", "DB_NAME(A.n)",
        "ROWCOUNT_BIG()", "@@TRANCOUNT", "@@ERROR", "@@IDENTITY", "XACT_STATE()", "SCOPE_IDENTITY()", "ERROR_MESSAGE()",
        "ERROR_NUMBER()", "ERROR_SEVERITY()", "ERROR_STATE()", "ERROR_LINE()", "ERROR_PROCEDURE()", "USER_NAME(A.n)",
        "REGEXP_INSTR(A.s, B.s)", "DECOMPRESS(COMPRESS(A.s))", "HASHBYTES(A.s, B.s)", "RANK() OVER (ORDER BY A.n)",
        "DENSE_RANK() OVER (ORDER BY A.n)", "NTILE(1) OVER (ORDER BY A.n)", "COUNT(A.n) OVER ()", "COUNT_BIG(A.n) OVER ()",
        "AVG(A.n) OVER (PARTITION BY A.n)", "STDEV(A.n) OVER ()", "STDEVP(A.n) OVER ()", "VAR(A.n) OVER ()",
        "VARP(A.n) OVER ()", "MIN(A.n) OVER (PARTITION BY A.id)", "LAST_VALUE(A.n) OVER (ORDER BY A.n)",
        "LEAD(A.n, 0, B.n) OVER (ORDER BY B.n)", "PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY A.n) OVER ()",
        "PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY A.n) OVER (PARTITION BY A.id)", "PRODUCT(A.n) OVER ()",
        "CASE WHEN A.n > 0 THEN N'x' ELSE N'y' END", "CASE A.n WHEN 1 THEN A.n + 1 ELSE B.n + 1 END",
        "TRY_CAST(UPPER(A.s) AS nvarchar(20))", "A.x.value('(/a)[1]', 'int')", "A.x.query('/a')", "A.x.query('.')",
        "A.x.exist('/a')", "A.dto AT TIME ZONE IIF(B.n > 0, 'UTC', 'UTC')", "CAST(A.x.query('.') AS xml)",
        "IIF(1=1, A.x.query('.'), NULL)", "IDENT_CURRENT(A.s)", "A.n << 0", "A.n >> 0",
        "FORMAT(A.n, N'0')", "PARSE(CAST(A.n AS varchar(11)) AS int)", "TRY_PARSE(A.s AS int)", "RAND()", "RAND(A.n)", "CHECKSUM(A.n, B.n)", "BINARY_CHECKSUM(A.n, B.n)", "ISNUMERIC(A.s)",
        "JSON_PATH_EXISTS(A.mx, N'$[0]')", "JSON_MODIFY(JSON_QUERY(A.mx), N'$[0]', B.n)", "UNISTR(A.s)",
        "EDIT_DISTANCE(A.s COLLATE Latin1_General_100_CI_AS, B.s)", "EDIT_DISTANCE_SIMILARITY(A.s COLLATE Latin1_General_100_CI_AS, B.s)",
        "JARO_WINKLER_DISTANCE(A.s COLLATE Latin1_General_100_CI_AS, B.s)", "JARO_WINKLER_SIMILARITY(A.s COLLATE Latin1_General_100_CI_AS, B.s)",
        "@@SPID", "@@PROCID", "@@NESTLEVEL", "@@OPTIONS", "@@TEXTSIZE", "@@LOCK_TIMEOUT", "@@MAX_CONNECTIONS", "@@MAX_PRECISION",
        "@@LANGID", "@@DBTS", "MIN_ACTIVE_ROWVERSION()", "HOST_ID()", "CURRENT_REQUEST_ID()", "CONTEXT_INFO()", "@@REMSERVER",
        "GETANSINULL()", "GETANSINULL(A.s)", "SESSION_CONTEXT(A.s)", "CONNECTIONPROPERTY('net_transport')", "SESSIONPROPERTY('ANSI_NULLS')",
        "APP_NAME()", "HOST_NAME()", "@@VERSION", "@@LANGUAGE", "CURRENT_TRANSACTION_ID()", "@@SERVERNAME", "@@SERVICENAME",
        "@@CONNECTIONS", "@@CPU_BUSY", "@@IDLE", "@@IO_BUSY", "@@PACK_RECEIVED", "@@PACK_SENT", "@@PACKET_ERRORS", "@@TOTAL_ERRORS",
        "@@TOTAL_READ", "@@TOTAL_WRITE", "@@TIMETICKS", "PUBLISHINGSERVERNAME()", "TEXTVALID(A.s, A.vb)",
        "CURRENT_USER", "SESSION_USER", "SYSTEM_USER", "USER", "SUSER_ID()", "SUSER_SID()", "SUSER_NAME()", "SUSER_SNAME()", "ORIGINAL_LOGIN()",
        "OBJECT_ID(A.s)", "OBJECT_NAME(A.n)", "OBJECT_SCHEMA_NAME(A.n, B.n)", "SCHEMA_ID(A.s)", "SCHEMA_NAME(A.n)", "DB_ID(A.s)",
        "ORIGINAL_DB_NAME()", "TYPE_ID(A.s)", "TYPE_NAME(A.n)", "COL_NAME(A.n, B.n)", "COL_LENGTH(A.s, B.s)", "INDEX_COL(A.s, A.n, B.n)",
        "DATABASE_PRINCIPAL_ID(A.s)", "OBJECT_DEFINITION(A.n)", "STATS_DATE(A.n, B.n)", "FILE_ID(A.s)", "FILE_IDEX(A.s)",
        "FILE_NAME(A.n)", "FILEGROUP_ID(A.s)", "FILEGROUP_NAME(A.n)", "FILEPROPERTY(A.s, B.s)", "FILEGROUPPROPERTY(A.s, B.s)",
        "APPLOCK_MODE('public', N'x', 'Session')", "APPLOCK_TEST('public', N'x', 'Shared', 'Session')", "OBJECTPROPERTY(A.n, 'IsTable')",
        "COLUMNPROPERTY(A.n, B.s, 'AllowsNull')", "TYPEPROPERTY(A.s, 'Precision')", "INDEXPROPERTY(A.n, B.s, 'IsUnique')",
        "INDEXKEY_PROPERTY(A.n, B.n, 1, 'ColumnId')", "FULLTEXTCATALOGPROPERTY(A.s, 'ItemCount')",
        "FULLTEXTSERVICEPROPERTY('IsFullTextInstalled')", "OBJECTPROPERTYEX(A.n, 'IsTable')", "DATABASEPROPERTYEX(A.s, 'Status')",
        "SERVERPROPERTY('Edition')", "ASSEMBLYPROPERTY(A.s, 'CLRName')",
        "IS_MEMBER(A.s)", "IS_ROLEMEMBER(A.s, B.s)", "IS_SRVROLEMEMBER(A.s)", "HAS_PERMS_BY_NAME(A.s, 'OBJECT', 'SELECT')",
        "HAS_DBACCESS(A.s)", "PERMISSIONS(A.n)", "PERMISSIONS()", "USER_ID(A.s)", "USER_ID()", "PWDENCRYPT(A.s)",
        "PWDCOMPARE(A.s, 0x0200)", "LOGINPROPERTY(A.s, 'IsLocked')",
        "KEY_ID(A.s)", "KEY_GUID(A.s)", "KEY_NAME(A.vb)", "CERT_ID(A.s)", "ASYMKEY_ID(A.s)", "CERTPROPERTY(A.n, 'Subject')",
        "ASYMKEYPROPERTY(A.n, 'sid')", "SYMKEYPROPERTY(A.n, 'sid')", "CERTENCODED(A.n)", "CERTPRIVATEKEY(A.n, A.s)",
        "ENCRYPTBYKEY(KEY_GUID(A.s), B.s)", "DECRYPTBYKEY(A.vb)", "ENCRYPTBYPASSPHRASE(A.s, B.s)", "DECRYPTBYPASSPHRASE(A.s, B.vb)",
        "ENCRYPTBYASYMKEY(A.n, B.s)", "DECRYPTBYASYMKEY(A.n, B.vb)", "ENCRYPTBYCERT(A.n, B.s)", "DECRYPTBYCERT(A.n, B.vb)",
        "DECRYPTBYKEYAUTOCERT(A.n, NULL, B.vb)", "DECRYPTBYKEYAUTOASYMKEY(A.n, NULL, B.vb)", "SIGNBYCERT(A.n, B.s)", "SIGNBYASYMKEY(A.n, B.s)",
        "VERIFYSIGNEDBYCERT(A.n, B.s, A.vb)", "VERIFYSIGNEDBYASYMKEY(A.n, B.s, A.vb)", "IS_OBJECTSIGNED('OBJECT', A.n, 'certificate', A.vb)",
        "CRYPT_GEN_RANDOM(A.n)",
        "VECTOR_DISTANCE('cosine', CAST(A.mx AS vector(1)), CAST(B.mx AS vector(1)))", "VECTOR_NORM(CAST(A.mx AS vector(1)), 'norm2')",
        "VECTOR_NORMALIZE(CAST(A.mx AS vector(1)), 'norminf')", "VECTORPROPERTY(CAST(A.mx AS vector(1)), 'Dimensions')",
        "OBJECT_ID_FROM_NODE_ID(A.s)", "OBJECT_ID_FROM_EDGE_ID(A.s)", "GRAPH_ID_FROM_NODE_ID(A.s)", "GRAPH_ID_FROM_EDGE_ID(A.s)",
        "NODE_ID_FROM_PARTS(A.n, B.n)", "EDGE_ID_FROM_PARTS(A.n, B.n)",
        "NCHAR(A.n)", "@@FETCH_STATUS", "@@CURSOR_ROWS", "CURSOR_STATUS('global', N'c')", "@@DATEFIRST", "COLUMNS_UPDATED()", "EVENTDATA()",
        "TRIGGER_NESTLEVEL()", "TRIGGER_NESTLEVEL(A.n)", "IDENT_SEED(A.s)", "IDENT_INCR(A.s)", "SQL_VARIANT_PROPERTY(A.n, 'BaseType')",
        "LEFT_SHIFT(A.n, 1)", "LEFT_SHIFT(A.n, B.n)", "RIGHT_SHIFT(A.n, 0)", "BIT_COUNT(A.n)", "GET_BIT(A.n, 1)", "SET_BIT(A.n, 1)", "SET_BIT(A.n, 1, 0)",
        "BASE64_ENCODE(CAST(A.vb AS varbinary(10)))", "BASE64_DECODE(BASE64_ENCODE(CAST(A.vb AS varbinary(10))))", "TERTIARY_WEIGHTS(CAST(A.s AS varchar(20)))",
        "COLLATIONPROPERTY(A.s, 'CodePage')", "JSON_CONTAINS(CAST(A.mx AS json), 1, N'$[0]')", "CURRENT_DATE", "CURRENT_TIMEZONE()", "CURRENT_TIMEZONE_ID()",
    ];

    /// <summary>
    /// <c>COALESCE</c> whose first argument is a column that may be a NULL literal, of a derived table, a CTE, <c>VALUES</c> or an
    /// <c>APPLY</c>: the server drops it and nests the next argument as that column.
    /// </summary>
    public static readonly string[] CoalesceOverAConstant = ["COALESCE(A.n, B.n)", "COALESCE(A.n, NULL, B.n)", "COALESCE(A.n, NULL, NULL, B.n)", "COALESCE((A.n), B.n)", "COALESCE(+A.n, B.n)"];

    /// <summary>Aggregates, over a grouped query.</summary>
    public static readonly string[] FlatGrouped =
    [
        "MAX(A.n)", "MIN(A.n)", "SUM(A.n)", "AVG(A.n)", "COUNT(A.n)", "COUNT(*)", "COUNT_BIG(*)", "MAX(DISTINCT A.n)", "MIN(DISTINCT A.n)",
        "SUM(DISTINCT A.n)", "STRING_AGG(A.s, N',')", "MAX(A.n + B.n)", "MAX(A.n + A.n)", "SUM(A.n * B.n)", "(MAX(A.n))", "+MAX(A.n)",
        "CAST(MAX(A.n) AS int)", "IIF(1=1, MAX(A.n), 0)", "ISNULL(MAX(A.n), 0)", "MAX(A.s)", "MAX(A.s) COLLATE database_default",
        "STDEV(A.n)", "STDEVP(A.n)", "VAR(A.n)", "VARP(A.n)", "GROUPING(A.n)", "GROUPING_ID(A.n)", "GROUPING_ID(A.n, B.n)", "CHECKSUM_AGG(A.n)",
        "APPROX_COUNT_DISTINCT(A.n)", "MAX(CAST(A.n AS int))", "MAX(MAX(A.n)) OVER ()", "JSON_ARRAYAGG(A.n)", "JSON_OBJECTAGG(A.s: A.n)",
        "PRODUCT(A.n)", "APPROX_PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY A.n)", "APPROX_PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY A.n)",
    ];

    /// <summary>Expressions the server simplifies to a column, which it then places in that column's object.</summary>
    public static readonly string[] BecomesTheColumn =
    [
        "A.s COLLATE database_default", "(A.s COLLATE database_default)", "+(A.s COLLATE database_default)", "CAST(A.n AS int)", "(CAST(A.n AS int))",
        "+CAST(A.n AS int)", "CAST((A.n) AS int)", "CAST(+A.n AS int)", "CAST(CAST(A.n AS int) AS int)", "CAST(A.s AS nvarchar(20))",
        "CAST(A.s AS nvarchar(20)) COLLATE database_default", "CONVERT(int, A.n)", "TRY_CAST(A.n AS int)", "TRY_CONVERT(int, A.n)",
        "IIF(1=1, A.n, 0)", "IIF(1=0, B.n, A.n)", "IIF(1=1, CAST(A.n AS int), 0)", "CASE WHEN 1=1 THEN A.n END", "CASE WHEN 1=1 THEN A.n ELSE 0 END",
        "CASE WHEN 1=0 THEN 0 ELSE A.n END", "CASE 1 WHEN 1 THEN A.n END", "IIF(1=0, B.n + 0, A.n)", "NULLIF(A.n, NULL)", "COALESCE(NULL, A.n)",
        "COALESCE(NULL, NULL, A.n)", "COALESCE(CAST(NULL AS int), A.n)", "COALESCE(NULLIF(1, 1), A.n)", "COALESCE(IIF(1=1, NULL, 1), A.n)",
        "CASE WHEN A.n = NULL THEN 0 ELSE A.n END", "CASE WHEN 1=1 OR A.n > 0 THEN A.n END", "CASE WHEN A.n IN (NULL) THEN 0 ELSE A.n END",
        "CASE A.n WHEN NULL THEN 0 ELSE A.n END", "NULLIF(A.n, CAST(NULL AS int))",
    ];

    /// <summary>Expressions of a form that has both outcomes, or is not kept, which the server writes as columns of no table.</summary>
    public static readonly string[] FlatButNotKept =
    [
        "A.s COLLATE Latin1_General_BIN", "CAST(A.n AS bigint)", "CAST(A.s AS nvarchar(30))", "IIF(@p=1, A.n, 0)", "IIF(@p=1, A.n, B.n)",
        "CASE WHEN A.n > 0 THEN A.n END", "COALESCE(@p, A.n)", "COALESCE(1, A.n)", "COALESCE(CAST(A.n AS int), B.n)", "NULLIF(A.n, B.n)", "NULLIF(A.n, @p)", "CASE WHEN 1=1 THEN NULL ELSE A.n END",
    ];

    // ---- SELECT … INTO and IDENTITY ---------------------------------------------------------------------------------

    /// <summary>
    /// Of <see cref="BecomesTheColumn"/>, the forms that <c>SELECT … INTO</c> copies no IDENTITY through when written over
    /// <c>t</c>'s identity column (<see cref="OverIdentity"/>): a conversion to the column's own type. The rules agree: a
    /// conversion becomes the column only when the column may be null, as <c>A.n</c> may be and a NOT NULL identity column of
    /// one table can't. Over one an outer join may make null, they copy it (<see cref="NullableIdentityShapes"/>). haruspex
    /// keeps neither form, so over an identity column never null it claims less.
    /// </summary>
    public static readonly string[] BecomesTheColumnButCopiesNoIdentity =
    [
        "CAST(A.n AS int)", "(CAST(A.n AS int))", "+CAST(A.n AS int)", "CAST((A.n) AS int)", "CAST(+A.n AS int)", "CAST(CAST(A.n AS int) AS int)",
        "CONVERT(int, A.n)", "TRY_CAST(A.n AS int)", "TRY_CONVERT(int, A.n)", "IIF(1=1, CAST(A.n AS int), 0)",
    ];

    /// <summary>FROM clauses in which <c>t</c>'s identity column may be null, where a conversion to its own type copies it.</summary>
    public static readonly string[] NullableIdentityShapes =
    [
        "FROM (VALUES (1)) AS v (q) LEFT JOIN dbo.t AS t ON t.id = v.q",
        "FROM (VALUES (1)) AS v (q) OUTER APPLY (SELECT t0.id, t0.n FROM dbo.t AS t0) AS t",
    ];

    /// <summary>The columns of the one table a form over an identity column reads, <c>t</c>: <c>id</c> is the identity column.</summary>
    public const string IdentityColumns = "id int IDENTITY(1, 1) NOT NULL PRIMARY KEY, n int NULL, k int NOT NULL";

    /// <summary>
    /// A form of the lists above written over <c>t</c>'s identity column: <c>A</c>'s <c>int</c> columns become <c>t.id</c> and
    /// <c>B.n</c> becomes <c>t.n</c>. Null for a form that reads any other column, which an identity column can't be.
    /// </summary>
    public static string? OverIdentity(string expression) =>
        System.Text.RegularExpressions.Regex.Matches(expression, @"\b[AB]\.\w+").Any(m => m.Value is not ("A.n" or "A.nn" or "A.id" or "B.n"))
            ? null
            : System.Text.RegularExpressions.Regex.Replace(expression, @"\bA\.(n|nn|id)\b", "t.id").Replace("B.n", "t.n", StringComparison.Ordinal);

    /// <summary>Each list's forms over <c>t</c>'s identity column (<see cref="OverIdentity"/>), with the list's name. Each is given once, though several of a list's may become one.</summary>
    public static IEnumerable<(string List, string Form)> FormsOverIdentity() =>
        new[] { (nameof(Flat), Flat), (nameof(FlatGrouped), FlatGrouped), (nameof(BecomesTheColumn), BecomesTheColumn), (nameof(FlatButNotKept), FlatButNotKept) }
            .SelectMany(l => l.Item2.Select(OverIdentity).OfType<string>().Distinct(StringComparer.Ordinal).Select(f => (l.Item1, f)));

    /// <summary>Forms of no kept kind that read columns of <c>t</c> other than its identity column, which they can only become.</summary>
    public static readonly string[] OverOtherColumns = ["IIF(1=1, t.n, 0)", "CAST(t.n AS int)", "NULLIF(t.k, NULL)", "CASE WHEN 1=1 THEN t.n END", "+t.n", "COALESCE(NULL, t.k)"];

    /// <summary>A <c>GROUP BY</c> for the forms of <see cref="FlatGrouped"/> over <c>t</c>.</summary>
    public const string IdentityGroupBy = " GROUP BY t.id, t.n, t.k";

    /// <summary>
    /// The <c>FROM</c> clauses a column read unchanged from <c>t</c>'s identity column was observed in, and whether
    /// <c>SELECT … INTO</c> copies the IDENTITY property there. <c>p</c> has no identity column; <c>v</c> is a view of <c>t</c>.
    /// haruspex claims a copy only through one table named in <c>FROM</c>, and claims none of the others either way.
    /// </summary>
    public static readonly (string Name, string From, bool Copies, bool OneTable)[] IdentityShapes =
    [
        ("one table", "FROM dbo.t AS t", true, true),
        ("where", "FROM dbo.t AS t WHERE t.id = 1 AND t.n > 0", true, true),
        ("exists", "FROM dbo.t AS t WHERE EXISTS (SELECT 1 FROM dbo.p AS p WHERE p.t_id = t.id)", true, true),
        ("group by", "FROM dbo.t AS t GROUP BY t.id, t.k HAVING COUNT(*) > 0", true, true),
        ("order by", "FROM dbo.t AS t ORDER BY t.k", true, true),
        ("recompile", "FROM dbo.t AS t OPTION (RECOMPILE)", true, true),
        ("join", "FROM dbo.t AS t JOIN dbo.p AS p ON p.t_id = t.id", false, false),
        ("left join", "FROM dbo.t AS t LEFT JOIN dbo.p AS p ON p.t_id = t.id", false, false),
        ("right join", "FROM dbo.p AS p RIGHT JOIN dbo.t AS t ON p.t_id = t.id", false, false),
        ("comma", "FROM dbo.t AS t, dbo.p AS p", false, false),
        ("outer apply", "FROM dbo.t AS t OUTER APPLY (SELECT p.m FROM dbo.p AS p WHERE p.t_id = t.id) AS o", false, false),
        ("cross apply", "FROM dbo.t AS t CROSS APPLY (SELECT 1 AS z) AS o", true, false),
        ("cross join of one row", "FROM dbo.t AS t CROSS JOIN (SELECT 1 AS z) AS o", true, false),
        ("derived", "FROM (SELECT t0.id, t0.n, t0.k FROM dbo.t AS t0) AS t", true, false),
        ("derived star", "FROM (SELECT * FROM dbo.t) AS t", true, false),
        ("cte", "FROM c AS t", true, false),
        ("view", "FROM dbo.v AS t", true, false),
    ];

    /// <summary>
    /// Select lists with <c>IDENTITY(…)</c> beside another column, over <c>t</c>, and the error that refuses each, 0 for none: a
    /// column that inherits the property (8108) or a second <c>IDENTITY(…)</c> (8109).
    /// </summary>
    public static readonly (string List, int Refused)[] IdentityBeside =
    [
        ("IDENTITY(int, 1, 1) AS a, t.id", 8108), ("IDENTITY(int, 1, 1) AS a, +t.id AS b", 8108), ("IDENTITY(int, 1, 1) AS a, IIF(1=1, t.id, 0) AS b", 8108),
        ("IDENTITY(int, 1, 1) AS a, IDENTITY(int, 1, 1) AS b", 8109), ("IDENTITY(int, 1, 1) AS a, CAST(t.id AS int) AS b", 0), ("IDENTITY(int, 1, 1) AS a, t.id + 0 AS b", 0),
    ];

    /// <summary>The <c>WITH</c> the shape named <c>cte</c> reads.</summary>
    public const string IdentityCte = "WITH c AS (SELECT t0.id, t0.n, t0.k FROM dbo.t AS t0) ";

    /// <summary>
    /// Select lists that list <c>t</c>'s identity column more than once, with the columns <c>SELECT … INTO</c> makes identity
    /// columns: a second listing that becomes the column copies the property to neither, and one that stays an expression
    /// leaves the first copying it. haruspex claims a copy only where no other column may become the same column.
    /// </summary>
    public static readonly (string List, string Identities, bool Claimed)[] ListedTwice =
    [
        ("t.id, t.id AS b", "", false), ("t.id, +t.id AS b", "", false), ("t.id, (t.id) AS b", "", false), ("t.id, $IDENTITY AS b", "", false),
        ("t.id, IIF(1=1, t.id, 0) AS b", "", false), ("t.id, NULLIF(t.id, NULL) AS b", "", false), ("+t.id AS a, NULLIF(t.id, NULL) AS b", "", false),
        ("*, t.id AS b", "", false), ("t.id, CAST(t.id AS int) AS b", "id", false),
        ("t.id, t.id + 0 AS b", "id", true), ("t.id, (SELECT t.id) AS b", "id", true), ("t.id, t.k + t.id AS b", "id", true),
        ("t.id, MAX(t.id) OVER () AS b", "id", true), ("t.id + 0 AS a, t.id", "id", true), ("t.*, t.k AS b", "id", true),
    ];
}
