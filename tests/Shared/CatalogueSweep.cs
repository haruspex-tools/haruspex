using System.Globalization;
using System.Text;
using Haruspex.Cli;
using Haruspex.Ir;

namespace Haruspex.TestSupport;

/// <summary>
/// Every built-in type through the operators that type a value: arithmetic, a sign, <c>CAST</c>, <c>ISNULL</c> and the
/// aggregates, over a column of each type and a literal of each kind. Fixtures reach only the entries their procedures use,
/// and a rule broken for another entry reached no fixture (<c>COUNT</c>'s digits, found only in a private corpus); this
/// reaches them all. Two tests share it: <c>CatalogueSweepTests</c> holds what haruspex infers for each expression as a
/// snapshot, so a change to any entry shows, and <c>CatalogueSweepGridTests</c> checks each typed expression against the type
/// SQL Server describes for it, so the snapshot holds only what the server does.
/// </summary>
internal static class CatalogueSweep
{
    /// <summary>A column of each kind of type, with the arguments that reach the rules' edges, and the types nothing models.</summary>
    public static readonly (string Name, string Type)[] Columns =
    [
        ("bt", "bit"), ("ti", "tinyint"), ("si", "smallint"), ("i", "int"), ("bi", "bigint"),
        ("d52", "decimal(5,2)"), ("d380", "decimal(38,0)"), ("d3838", "decimal(38,38)"), ("n102", "numeric(10,2)"),
        ("m", "money"), ("sm", "smallmoney"), ("f", "float"), ("r", "real"), ("f24", "float(24)"), ("f25", "float(25)"),
        ("c3", "char(3)"), ("v10", "varchar(10)"), ("vx", "varchar(max)"), ("nc3", "nchar(3)"), ("nv10", "nvarchar(10)"), ("nvx", "nvarchar(max)"),
        ("dt", "date"), ("tm3", "time(3)"), ("dtm", "datetime"), ("dt23", "datetime2(3)"), ("sdt", "smalldatetime"), ("dto3", "datetimeoffset(3)"),
        ("u", "uniqueidentifier"),
        ("bin4", "binary(4)"), ("vb10", "varbinary(10)"), ("x", "xml"), ("sv", "sql_variant"), ("j", "json"),
    ];

    /// <summary>A literal of each kind: an integer (which counts its own digits), a decimal, strings, a float and money.</summary>
    public static readonly string[] Literals = ["1", "12345", "2.50", "'ab'", "N'ab'", "1e0", "$1"];

    /// <summary>The types a value is converted to by <c>CAST</c>: each column's, and a string or binary type without a length.</summary>
    public static readonly string[] Targets = [.. Columns.Select(c => c.Type), "varchar", "nvarchar", "varbinary"];

    /// <summary>The operators the sweep runs, each a snapshot and a theory case of its own.</summary>
    public static readonly string[] Forms = ["add", "subtract", "multiply", "divide", "modulo", "negate", "cast", "isnull", "aggregate", "function", "window"];

    /// <summary>
    /// A call of each built-in function inference reads, with <c>{0}</c> where each operand goes in turn; a call without it is
    /// read once. Each function's other arguments are ordinary ones, so the operand's type is what varies.
    /// </summary>
    public static readonly string[] Functions =
    [
        "DATEDIFF(day, {0}, dt)", "DATEDIFF_BIG(day, {0}, dt)", "DATEADD(day, 1, {0})", "DATEADD(day, {0}, dt)", "DATEPART(year, {0})",
        "YEAR({0})", "MONTH({0})", "DAY({0})", "DATENAME(month, {0})", "EOMONTH({0})", "EOMONTH(dt, {0})",
        "DATEFROMPARTS({0}, 1, 1)", "DATETIMEFROMPARTS({0}, 1, 1, 0, 0, 0, 0)", "SMALLDATETIMEFROMPARTS({0}, 1, 1, 0, 0)",
        "DATETIME2FROMPARTS({0}, 1, 1, 0, 0, 0, 0, 3)", "TIMEFROMPARTS({0}, 0, 0, 0, 3)", "DATETIMEOFFSETFROMPARTS({0}, 1, 1, 0, 0, 0, 0, 0, 0, 3)",
        "DATETRUNC(month, {0})", "DATE_BUCKET(week, 2, {0})", "DATE_BUCKET(day, {0}, dt)", "SWITCHOFFSET({0}, '+01:00')",
        "SWITCHOFFSET(dto3, {0})", "TODATETIMEOFFSET({0}, '-05:00')", "{0} AT TIME ZONE 'UTC'", "dt23 AT TIME ZONE {0}", "ISDATE({0})",
        "GETDATE()", "GETUTCDATE()", "SYSDATETIME()", "SYSUTCDATETIME()", "SYSDATETIMEOFFSET()", "CURRENT_TIMESTAMP",
        "LTRIM({0})", "RTRIM({0})", "TRIM({0})", "LTRIM({0}, 'x')", "RTRIM({0}, N'x')", "TRIM('x' FROM {0})", "UPPER({0})", "LOWER({0})",
        "SUBSTRING({0}, 1, 2)", "LEFT({0}, 2)", "RIGHT({0}, 2)", "LEN({0})", "DATALENGTH({0})", "REPLACE({0}, 'a', 'b')",
        "STRING_ESCAPE({0}, 'json')", "FORMATMESSAGE({0}, 1)", "JSON_VALUE({0}, '$.a')", "JSON_QUERY({0})",
        "ROUND({0}, 1)", "ROUND({0}, 0, 1)", "FLOOR({0})", "CEILING({0})", "ABS({0})", "SIGN({0})", "POWER({0}, 2)", "SQUARE({0})",
        "SQRT({0})", "EXP({0})", "LOG({0})", "LOG({0}, 2)", "LOG10({0})",
        "SIN({0})", "COS({0})", "TAN({0})", "COT({0})", "ASIN({0})", "ACOS({0})", "ATAN({0})", "ATN2({0}, 1)", "DEGREES({0})",
        "RADIANS({0})", "PI()", "GREATEST({0}, {0})", "LEAST({0}, 1)", "GREATEST({0}, v10)", "ISJSON({0})", "NEWID()",
        "ASCII({0})", "UNICODE({0})", "CHAR({0})", "CHARINDEX('a', {0})", "CHARINDEX({0}, 'abc', 2)", "PATINDEX('%a%', {0})",
        "REPLICATE({0}, 3)", "REPLICATE('ab', {0})", "SPACE({0})", "REVERSE({0})", "STUFF({0}, 1, 1, 'x')", "STUFF('abc', 2, 1, {0})",
        "STUFF({0}, 2, 5, N'xyz')", "STUFF({0}, id, 1, 'x')", "QUOTENAME({0})", "QUOTENAME({0}, '`')", "CHARINDEX('a', 'abc', {0})", "SUBSTRING('abc', {0}, 1)", "SUBSTRING('abc', 1, {0})",
        "LEFT('abc', {0})", "RIGHT('abc', {0})", "STR({0})", "STR({0}, 5, 2)", "TRANSLATE({0}, 'a', 'b')",
        "SOUNDEX({0})", "DIFFERENCE({0}, 'a')",
        "PARSENAME({0}, 1)", "PARSENAME('a.b', {0})", "DB_NAME()", "DB_NAME({0})",
        "@@ROWCOUNT", "ROWCOUNT_BIG()", "@@TRANCOUNT", "XACT_STATE()", "@@ERROR", "SCOPE_IDENTITY()", "@@IDENTITY", "ERROR_MESSAGE()", "ERROR_NUMBER()",
        "ERROR_SEVERITY()", "ERROR_STATE()", "ERROR_LINE()", "ERROR_PROCEDURE()", "IDENT_CURRENT({0})", "USER_NAME({0})",
        "@@SPID", "@@PROCID", "@@NESTLEVEL", "@@OPTIONS", "@@TEXTSIZE", "@@LOCK_TIMEOUT", "@@MAX_CONNECTIONS", "@@MAX_PRECISION", "@@LANGID",
        "@@DBTS", "MIN_ACTIVE_ROWVERSION()", "HOST_ID()", "CURRENT_REQUEST_ID()", "CONTEXT_INFO()", "@@REMSERVER", "GETANSINULL()",
        "GETANSINULL({0})", "SESSION_CONTEXT({0})", "CONNECTIONPROPERTY({0})", "SESSIONPROPERTY({0})", "NEWSEQUENTIALID()",
        "NCHAR({0})", "@@FETCH_STATUS", "@@CURSOR_ROWS", "CURSOR_STATUS('global', 'c')", "@@DATEFIRST", "COLUMNS_UPDATED()", "EVENTDATA()",
        "TRIGGER_NESTLEVEL()", "TRIGGER_NESTLEVEL({0})", "IDENT_SEED({0})", "IDENT_INCR({0})", "SQL_VARIANT_PROPERTY({0}, 'BaseType')",
        "APP_NAME()", "HOST_NAME()", "@@VERSION", "@@LANGUAGE", "CURRENT_TRANSACTION_ID()", "@@SERVERNAME", "@@SERVICENAME",
        "@@CONNECTIONS", "@@CPU_BUSY", "@@IDLE", "@@IO_BUSY", "@@PACK_RECEIVED", "@@PACK_SENT", "@@PACKET_ERRORS", "@@TOTAL_ERRORS",
        "@@TOTAL_READ", "@@TOTAL_WRITE", "@@TIMETICKS", "PUBLISHINGSERVERNAME()", "GET_FILESTREAM_TRANSACTION_CONTEXT()", "TEXTVALID({0}, 0x00)", "TEXTVALID('dbo.g.i', {0})",
        "CURRENT_USER", "SESSION_USER", "SYSTEM_USER", "USER", "SUSER_ID()", "SUSER_SID()", "SUSER_NAME()", "SUSER_SNAME()", "ORIGINAL_LOGIN()",
        "OBJECT_ID({0})", "OBJECT_ID('dbo.g', {0})", "OBJECT_NAME({0})", "OBJECT_NAME(1, {0})", "OBJECT_SCHEMA_NAME({0})", "SCHEMA_ID()",
        "SCHEMA_ID({0})", "SCHEMA_NAME()", "SCHEMA_NAME({0})", "DB_ID()", "DB_ID({0})", "ORIGINAL_DB_NAME()", "TYPE_ID({0})",
        "TYPE_NAME({0})", "COL_NAME({0}, 1)", "COL_NAME(1, {0})", "COL_LENGTH({0}, 'id')", "COL_LENGTH('dbo.g', {0})",
        "INDEX_COL('dbo.g', {0}, 1)", "DATABASE_PRINCIPAL_ID()", "DATABASE_PRINCIPAL_ID({0})", "OBJECT_DEFINITION({0})",
        "STATS_DATE({0}, 1)", "FILE_ID({0})", "FILE_IDEX({0})", "FILE_NAME({0})", "FILEGROUP_ID({0})", "FILEGROUP_NAME({0})",
        "FILEPROPERTY({0}, 'IsLogFile')", "FILEGROUPPROPERTY('PRIMARY', {0})", "APPLOCK_MODE('public', {0}, 'Session')",
        "APPLOCK_TEST('public', {0}, 'Shared', 'Session')", "OBJECTPROPERTY({0}, 'IsTable')", "OBJECTPROPERTYEX({0}, 'IsTable')",
        "COLUMNPROPERTY({0}, 'id', 'AllowsNull')", "TYPEPROPERTY({0}, 'Precision')", "INDEXPROPERTY({0}, 'ix', 'IsUnique')",
        "INDEXKEY_PROPERTY(1, 1, {0}, 'ColumnId')", "DATABASEPROPERTYEX({0}, 'Status')", "SERVERPROPERTY({0})",
        "ASSEMBLYPROPERTY({0}, 'CLRName')", "FULLTEXTCATALOGPROPERTY({0}, 'ItemCount')", "FULLTEXTSERVICEPROPERTY({0})",
        "IS_MEMBER({0})", "IS_ROLEMEMBER({0})", "IS_ROLEMEMBER('db_owner', {0})", "IS_SRVROLEMEMBER({0})", "IS_SRVROLEMEMBER('sysadmin', {0})",
        "HAS_PERMS_BY_NAME({0}, 'OBJECT', 'SELECT')", "HAS_PERMS_BY_NAME('dbo.g', 'OBJECT', {0})", "HAS_DBACCESS({0})", "PERMISSIONS()",
        "PERMISSIONS({0})", "PERMISSIONS(1, {0})", "USER_ID()", "USER_ID({0})", "PWDENCRYPT({0})", "PWDCOMPARE({0}, 0x0200)",
        "PWDCOMPARE('x', {0})", "PWDCOMPARE('x', 0x0200, {0})", "LOGINPROPERTY({0}, 'IsLocked')",
        "KEY_ID({0})", "KEY_GUID({0})", "KEY_NAME({0})", "CERT_ID({0})", "ASYMKEY_ID({0})", "CERTPROPERTY({0}, 'Subject')", "ASYMKEYPROPERTY({0}, 'sid')",
        "SYMKEYPROPERTY({0}, 'sid')", "CERTENCODED({0})", "CERTPRIVATEKEY({0}, N'p')", "CERTPRIVATEKEY(1, {0})", "ENCRYPTBYKEY({0}, 'x')", "ENCRYPTBYKEY(NEWID(), {0})",
        "ENCRYPTBYKEY(NEWID(), 'x', 1, {0})", "DECRYPTBYKEY({0})", "DECRYPTBYKEY(0x01, {0}, 'a')", "ENCRYPTBYPASSPHRASE({0}, 'x')", "ENCRYPTBYPASSPHRASE(N'p', {0})",
        "DECRYPTBYPASSPHRASE(N'p', {0})", "ENCRYPTBYASYMKEY({0}, 'x')", "ENCRYPTBYASYMKEY(1, {0})", "DECRYPTBYASYMKEY(1, {0})", "DECRYPTBYASYMKEY(1, 0x01, {0})",
        "ENCRYPTBYCERT({0}, 'x')", "ENCRYPTBYCERT(1, {0})", "DECRYPTBYCERT({0}, 0x01)", "DECRYPTBYCERT(1, {0})", "DECRYPTBYKEYAUTOCERT({0}, NULL, 0x01)",
        "DECRYPTBYKEYAUTOCERT(1, {0}, 0x01)", "DECRYPTBYKEYAUTOCERT(1, NULL, {0})", "DECRYPTBYKEYAUTOASYMKEY(1, NULL, {0})", "SIGNBYCERT({0}, 'x')", "SIGNBYCERT(1, {0})",
        "SIGNBYCERT(1, 'x', {0})", "SIGNBYASYMKEY(1, {0})", "VERIFYSIGNEDBYCERT({0}, 'x', 0x01)", "VERIFYSIGNEDBYCERT(1, {0}, 0x01)", "VERIFYSIGNEDBYCERT(1, 'x', {0})",
        "VERIFYSIGNEDBYASYMKEY(1, 'x', {0})", "IS_OBJECTSIGNED({0}, 1, 'certificate', 0x01)", "IS_OBJECTSIGNED('OBJECT', {0}, 'certificate', 0x01)",
        "IS_OBJECTSIGNED('OBJECT', 1, 'certificate', {0})", "CRYPT_GEN_RANDOM({0})", "CRYPT_GEN_RANDOM(4)", "CRYPT_GEN_RANDOM(4, {0})",
        "HASHBYTES('SHA2_256', {0})", "HASHBYTES({0}, 'a')", "COMPRESS({0})", "DECOMPRESS({0})",
        "REGEXP_REPLACE({0}, 'a', 'bb')", "REGEXP_REPLACE('abc', 'b', 'x', {0})", "REGEXP_SUBSTR({0}, '.')", "REGEXP_SUBSTR('abc', {0})",
        "REGEXP_INSTR({0}, 'a')", "REGEXP_INSTR('abc', 'b', 1, 1, {0})", "REGEXP_COUNT({0}, '.')", "REGEXP_COUNT('abc', 'b', {0})",
        "PARSE({0} AS int)", "TRY_PARSE({0} AS decimal(9,2) USING 'en-GB')", "TRY_PARSE('1' AS int USING {0})", .. Targets.Select(t => $"PARSE(v10 AS {t})"),
        "FORMAT({0}, 'N')", "FORMAT(dt, {0})", "RAND()", "RAND({0})", "CHECKSUM({0})", "CHECKSUM({0}, id)", "BINARY_CHECKSUM({0})", "ISNUMERIC({0})",
        "JSON_PATH_EXISTS({0}, '$.a')", "JSON_PATH_EXISTS(v10, {0})", "JSON_MODIFY({0}, '$.a', 1)", "JSON_MODIFY(N'{}', '$.a', {0})",
        "UNISTR({0} COLLATE Latin1_General_100_CI_AS_SC_UTF8)",
        "EDIT_DISTANCE({0} COLLATE Latin1_General_100_CI_AS, 'ab')", "EDIT_DISTANCE(v10 COLLATE Latin1_General_100_CI_AS, 'ab', {0})",
        "EDIT_DISTANCE_SIMILARITY({0} COLLATE Latin1_General_100_CI_AS, N'ab')", "JARO_WINKLER_DISTANCE({0} COLLATE Latin1_General_100_CI_AS, 'ab')",
        "JARO_WINKLER_SIMILARITY(nv10 COLLATE Latin1_General_100_CI_AS, {0})",
        "VECTOR_DISTANCE({0}, CAST('[1,2,3]' AS vector(3)), CAST('[1,2,3]' AS vector(3)))", "VECTOR_DISTANCE('cosine', {0}, CAST('[1,2,3]' AS vector(3)))",
        "VECTOR_NORM(CAST('[1,2,3]' AS vector(3)), {0})", "VECTOR_NORMALIZE({0}, 'norm2')", "VECTORPROPERTY({0}, 'Dimensions')",
        "OBJECT_ID_FROM_NODE_ID({0})", "OBJECT_ID_FROM_EDGE_ID({0})", "GRAPH_ID_FROM_NODE_ID({0})", "GRAPH_ID_FROM_EDGE_ID({0})",
        "NODE_ID_FROM_PARTS({0}, 1)", "EDGE_ID_FROM_PARTS(1, {0})",
        "LEFT_SHIFT({0}, 1)", "RIGHT_SHIFT({0}, 1)", "RIGHT_SHIFT(i, {0})", "BIT_COUNT({0})", "GET_BIT({0}, 1)", "GET_BIT(bin4, {0})", "SET_BIT({0}, 1)", "SET_BIT(i, 1, {0})",
        "BASE64_ENCODE({0})", "BASE64_ENCODE(bin4, {0})", "BASE64_DECODE({0})", "TERTIARY_WEIGHTS({0})", "COLLATIONPROPERTY({0}, 'CodePage')",
        "JSON_CONTAINS({0}, 1, '$.a')", "JSON_CONTAINS(j, {0}, '$.b')", "JSON_CONTAINS(j, 1, {0})", "JSON_CONTAINS(j, 1, '$.c', {0})",
        "CURRENT_DATE", "CURRENT_TIMEZONE()", "CURRENT_TIMEZONE_ID()",
        "CONCAT({0}, 'x')", "CONCAT_WS(',', {0}, 'x')", "CHOOSE(id, {0}, {0})", "IIF(id > 1, {0}, {0})", "NULLIF({0}, {0})",
        "COALESCE({0}, NULL)", "TRY_CAST({0} AS int)", "CONVERT(varchar(30), {0}, 1)", "TRY_CONVERT(int, {0})", "CONVERT(varchar(30), {0}, CAST(NULL AS int))",
        "JSON_OBJECT('k': {0})", "JSON_ARRAY({0})",
        "STRING_AGG({0}, ',')", "JSON_ARRAYAGG({0})", "JSON_OBJECTAGG('k': {0})", "CHECKSUM_AGG({0})", "APPROX_COUNT_DISTINCT({0})",
        "PRODUCT({0})", "APPROX_PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY {0})", "APPROX_PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY {0})",
    ];

    /// <summary>A call of each window function inference reads, with <c>{0}</c> where each operand goes in turn.</summary>
    public static readonly string[] Windows =
    [
        "ROW_NUMBER() OVER (ORDER BY id)", "RANK() OVER (ORDER BY id)", "DENSE_RANK() OVER (ORDER BY id)", "NTILE(2) OVER (ORDER BY id)",
        "CUME_DIST() OVER (ORDER BY id)", "PERCENT_RANK() OVER (ORDER BY id)",
        "COUNT({0}) OVER ()", "COUNT_BIG({0}) OVER ()", "SUM({0}) OVER ()", "AVG({0}) OVER (ORDER BY id ROWS BETWEEN 2 PRECEDING AND 1 PRECEDING)",
        "STDEV({0}) OVER ()", "STDEVP({0}) OVER ()", "VAR({0}) OVER ()", "VARP({0}) OVER ()", "MIN({0}) OVER ()",
        "MAX({0}) OVER (PARTITION BY id)", "FIRST_VALUE({0}) OVER (ORDER BY id)", "LAST_VALUE({0}) OVER (ORDER BY id)",
        "LAG({0}) OVER (ORDER BY id)", "LEAD({0}, 1, {0}) OVER (ORDER BY id)",
        "PERCENTILE_CONT(0.5) WITHIN GROUP (ORDER BY {0}) OVER ()", "PERCENTILE_DISC(0.5) WITHIN GROUP (ORDER BY {0}) OVER ()",
        "PRODUCT({0}) OVER (ORDER BY id ROWS BETWEEN 2 PRECEDING AND 1 PRECEDING)",
    ];

    /// <summary>Columns and literals, as operands.</summary>
    public static IEnumerable<string> Operands => [.. Columns.Select(c => c.Name), .. Literals];

    /// <summary>The table every expression reads, with a column of each type, never null.</summary>
    public static string Table => TableOf(_ => true);

    /// <summary><see cref="Table"/> without the columns whose type is not one <paramref name="has"/> says a server has.</summary>
    /// <param name="has">Whether the server has a type.</param>
    public static string TableOf(Func<string, bool> has) =>
        $"CREATE TABLE dbo.g (id int NOT NULL PRIMARY KEY, {string.Join(", ", Columns.Where(c => has(c.Type)).Select(c => $"{c.Name} {c.Type} NOT NULL"))});";

    /// <summary>
    /// Each column type's values at its edges, as SQL literals: its least and greatest, and 0 and 1 where it holds them, the
    /// empty and the longest string, the first and last instant. The rows of the edge table (<see cref="EdgeRows"/>) mix them.
    /// </summary>
    public static IReadOnlyList<string> Edges(string type) => type switch
    {
        "bit" => ["0", "1"],
        "tinyint" => ["0", "255", "1"],
        "smallint" => ["-32768", "32767", "0", "1"],
        "int" => ["-2147483648", "2147483647", "0", "1"],
        "bigint" => ["-9223372036854775808", "9223372036854775807", "0", "1"],
        "decimal(5,2)" => ["-999.99", "999.99", "0", "1"],
        "decimal(38,0)" => ["-" + new string('9', 38), new string('9', 38), "0", "1"],
        "decimal(38,38)" => ["-0." + new string('9', 38), "0." + new string('9', 38), "0"],
        "numeric(10,2)" => ["-99999999.99", "99999999.99", "0", "1"],
        "money" => ["-922337203685477.5808", "922337203685477.5807", "0", "1"],
        "smallmoney" => ["-214748.3648", "214748.3647", "0", "1"],
        "float" or "float(25)" => ["-1.79E+308", "1.79E+308", "0", "1"],
        "real" or "float(24)" => ["-3.40E+38", "3.40E+38", "0", "1"],
        "char(3)" => ["''", "'abc'", "'1'"],
        "varchar(10)" => ["''", "'abcdefghij'", "'1'"],
        "varchar(max)" => ["''", "REPLICATE(CAST('x' AS varchar(max)), 9000)", "'1'"],
        "nchar(3)" => ["N''", "N'abc'", "N'1'"],
        "nvarchar(10)" => ["N''", "N'abcdefghij'", "N'1'"],
        "nvarchar(max)" => ["N''", "REPLICATE(CAST(N'x' AS nvarchar(max)), 9000)", "N'1'"],
        "date" => ["'0001-01-01'", "'9999-12-31'"],
        "time(3)" => ["'00:00:00'", "'23:59:59.999'"],
        "datetime" => ["'1753-01-01'", "'9999-12-31 23:59:59.997'"],
        "datetime2(3)" => ["'0001-01-01'", "'9999-12-31 23:59:59.999'"],
        "smalldatetime" => ["'1900-01-01'", "'2079-06-06 23:59'"],
        "datetimeoffset(3)" => ["'0001-01-01 00:00:00 -14:00'", "'9999-12-31 23:59:59.999 +14:00'"],
        "uniqueidentifier" => ["'00000000-0000-0000-0000-000000000000'", "'FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF'"],
        "binary(4)" => ["0x00000000", "0xFFFFFFFF"],
        "varbinary(10)" => ["0x", "0xFFFFFFFFFFFFFFFFFFFF"],
        "xml" => ["'<a/>'"],
        "sql_variant" => ["1", "'x'"],
        "json" => ["'{}'", "'[1]'"],
        _ => throw new ArgumentOutOfRangeException(nameof(type), type, "No edges for this type."),
    };

    /// <summary>
    /// The edge table's rows, as <c>INSERT</c> statements: one of every column's first edge, one of every column's second, then
    /// rows mixing them so that each value meets the others' least and greatest.
    /// </summary>
    public static IReadOnlyList<string> EdgeRows() => EdgeRowsOf(_ => true);

    /// <summary><see cref="EdgeRows"/> of <see cref="TableOf"/>, each value where it is in the whole.</summary>
    /// <param name="has">Whether the server has a type.</param>
    public static IReadOnlyList<string> EdgeRowsOf(Func<string, bool> has)
    {
        const int Rows = 24;
        static string ValueOf(int row, int column)
        {
            var edges = Edges(Columns[column].Type);
            var index = row < 2 ? row : ((row * (column + 1)) + column) % edges.Count;
            return edges[Math.Min(index, edges.Count - 1)];
        }

        return [.. Enumerable.Range(0, Rows).Select(r =>
            $"INSERT INTO dbo.g VALUES ({r.ToString(CultureInfo.InvariantCulture)}, {string.Join(", ", Enumerable.Range(0, Columns.Length).Where(c => has(Columns[c].Type)).Select(c => ValueOf(r, c)))});")];
    }

    /// <summary>The expressions of one form, in a stable order.</summary>
    public static IReadOnlyList<string> Expressions(string form) => form switch
    {
        "add" => Pairs("+"),
        "subtract" => Pairs("-"),
        "multiply" => Pairs("*"),
        "divide" => Pairs("/"),
        "modulo" => Pairs("%"),
        "negate" => [.. Operands.Select(o => $"-{o}")],
        "cast" => [.. Operands.SelectMany(o => Targets.Select(t => $"CAST({o} AS {t})"))],
        "isnull" => [.. Operands.SelectMany(a => Operands.Select(b => $"ISNULL({a}, {b})"))],
        "aggregate" => Aggregates(),
        "function" => Calls(Functions),
        "window" => Calls(Windows),
        _ => throw new ArgumentOutOfRangeException(nameof(form), form, "Not a form of the sweep."),
    };

    private static List<string> Calls(string[] templates) =>
        [.. templates.SelectMany(t => t.Contains("{0}", StringComparison.Ordinal) ? Operands.Select(o => t.Replace("{0}", o, StringComparison.Ordinal)) : [t])];

    private static List<string> Pairs(string op) => [.. Operands.SelectMany(a => Operands.Select(b => $"{a} {op} {b}"))];

    /// <summary>
    /// Each aggregate over each column, and the counts beside every operand under every operator: an aggregate's result is a
    /// value like any other, and the digits it counts beside a decimal are its own rule. A column beside an aggregate is read
    /// through <c>MIN</c>, which keeps its type, since a query without GROUP BY can't read a column bare.
    /// </summary>
    private static List<string> Aggregates()
    {
        string[] functions = ["COUNT", "COUNT_BIG", "SUM", "AVG", "MIN", "MAX", "STDEV", "STDEVP", "VAR", "VARP"];
        var all = Columns.SelectMany(c => functions.Select(f => $"{f}({c.Name})")).ToList();
        var beside = Columns.Select(c => $"MIN({c.Name})").Concat(Literals).ToList();
        foreach (var count in new[] { "COUNT(*)", "COUNT_BIG(*)" })
        {
            foreach (var op in new[] { "+", "-", "*", "/", "%" })
                all.AddRange(beside.SelectMany(o => new[] { $"{count} {op} {o}", $"{o} {op} {count}" }));
        }

        return all;
    }

    /// <summary>What haruspex infers for one expression: its SQL type, or null with the unknown's reason and detail.</summary>
    /// <param name="Expression">The expression, as written in the query.</param>
    /// <param name="Field">The field, when the result is typed.</param>
    /// <param name="Unknown">The unknown, when it is not.</param>
    public sealed record Outcome(string Expression, IrField? Field, IrUnknown? Unknown)
    {
        /// <summary>The SQL type haruspex gives it, or null when it is unknown.</summary>
        public string? Sql => Field?.Type is IrScalar { Sql: var sql } ? sql : null;

        /// <summary>
        /// One line: the expression, then its type, the reasons it may be null and the facets of its type; or <c>unknown</c>, the
        /// reason and the detail.
        /// </summary>
        public override string ToString()
        {
            if (Field?.Type is not IrScalar scalar)
                return $"{Expression} -> unknown {(Unknown is null ? "(no unknown recorded)" : $"{IrWireNames.Of(Unknown.Reason)}: {Unknown.Detail}")}";
            var line = new StringBuilder($"{Expression} -> {scalar.Sql ?? "(no sql)"} {IrWireNames.Of(scalar.Kind)}");
            if (scalar.Format is { } format)
                line.Append(CultureInfo.InvariantCulture, $"/{IrWireNames.Of(format)}");
            if (Field.NullableBecause.Count > 0)
                line.Append(" null:").AppendJoin(',', Field.NullableBecause.Select(r => IrWireNames.Of(r.Rule)));
            if (scalar.Facets is { } facets)
                line.Append(' ').Append(Facets(facets));
            return line.ToString();
        }

        private static string Facets(IrFacets f)
        {
            var parts = new List<string>();
            if (f.Length is { } l)
                parts.Add($"length{(l.IsFixed ? "=" : "<=")}{l.Value.ToString(CultureInfo.InvariantCulture)}");
            if (f.Digits is { } d)
                parts.Add($"digits={d.Precision.ToString(CultureInfo.InvariantCulture)},{d.Scale.ToString(CultureInfo.InvariantCulture)}");
            if (f.Min is { } min)
                parts.Add($"{(min.Inclusive ? "[" : "(")}{min.Value}");
            if (f.Max is { } max)
                parts.Add($"{max.Value}{(max.Inclusive ? "]" : ")")}");
            return "{" + string.Join(" ", parts) + "}";
        }
    }

    /// <summary>
    /// Infers each expression of a form as a procedure of its own over <see cref="Table"/>, so that one unknown can't hide
    /// another, and gives the outcomes in the order of <see cref="Expressions"/>. <paramref name="collation"/> is the database's,
    /// declared as a config file declares it, or null to declare none.
    /// </summary>
    public static IReadOnlyList<Outcome> Infer(string form, string? collation = null)
    {
        var expressions = Expressions(form);
        using var dir = new TempDirectory();
        dir.File("tables.sql", Table);
        for (var n = 0; n < expressions.Count; n++)
            dir.File($"p{n.ToString(CultureInfo.InvariantCulture)}.sql", $"CREATE PROCEDURE dbo.p{n.ToString(CultureInfo.InvariantCulture)} AS\n{Query(expressions[n])};\n");

        var project = SqlProject.Load(dir.Path, collation);
        if (project.Diagnostics.Count > 0)
            throw new InvalidOperationException(string.Join("\n", project.Diagnostics));
        var document = project.Infer(project.Procedures).Expected();
        // Procedures are named p0, p1, … after their expression's position, and the IR's name ends with the number.
        var byNumber = document.Objects.ToDictionary(o => int.Parse(string.Concat(o.Name.Reverse().TakeWhile(char.IsAsciiDigit).Reverse()), CultureInfo.InvariantCulture));
        if (byNumber.Count != expressions.Count)
            throw new InvalidOperationException($"{byNumber.Count} procedures inferred for {expressions.Count} expressions.");
        return [.. expressions.Select((e, n) => OutcomeOf(document, byNumber[n], e))];
    }

    /// <summary>The query that reads an expression: over the table, so that the server can't fold it to a constant.</summary>
    public static string Query(string expression) => $"SELECT {expression} AS e FROM dbo.g";

    private static Outcome OutcomeOf(IrDocument document, IrObject procedure, string expression)
    {
        if (procedure.Results is [{ Type: IrArray { Items: IrRef row } }] && document.Types[row.Name].Fields is [{ Type: IrScalar } field])
            return new Outcome(expression, field, null);
        return new Outcome(expression, null, document.Unknowns.FirstOrDefault(u => u.Object == procedure.Id));
    }
}
