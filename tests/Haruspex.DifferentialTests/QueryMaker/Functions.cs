namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>
/// The built-in functions the generator calls, by the family each gives. Written by hand from Microsoft's reference, never from
/// haruspex's catalogue of functions, so that a function the catalogue has wrong is still called rightly.
/// <c>Every_function_the_coverage_page_says_is_modelled_is_called_or_excused</c> holds the list to the page.
/// </summary>
/// <remarks>
/// <para>
/// A template's holes are arguments, each an expression of a family: <c>{I}</c> a whole number, <c>{D}</c> decimal, <c>{F}</c>
/// float, <c>{M}</c> money, <c>{B}</c> bit, <c>{S}</c> a string, <c>{T}</c> a date, <c>{U}</c> datetime2, <c>{O}</c>
/// datetimeoffset, <c>{H}</c> time, <c>{G}</c> a uniqueidentifier, <c>{X}</c> binary, <c>{J}</c> JSON,
/// <c>{K}</c> JSON as text, never the json type, which most functions refuse (8116), <c>{V}</c> any with a date,
/// <c>{N}</c> any number, <c>{A}</c> any but JSON, and <c>{=}</c> the family the template gives.
/// </para>
/// <para>
/// An argument a value could make fail (LOG of 0, a month of 13) is kept inside its range by what is around the hole, since a
/// call that fails is not checked.
/// </para>
/// </remarks>
internal static class Functions
{
    private static readonly Dictionary<Family, string[]> ByFamily = new()
    {
        [Family.Int] =
        [
            "ASCII({S})", "UNICODE({S})", "PATINDEX(N'%a%', {S})", "DIFFERENCE({S}, {S})", "ISNUMERIC({S})", "ISNUMERIC({N})", "LEN({X})",
            "DATALENGTH({J})", "ISNUMERIC({K})", "CHECKSUM({K})", "BINARY_CHECKSUM({K}, {I})", "LEN({K})", "CHARINDEX(N'a', {K})", "DATALENGTH({A})", "CHECKSUM({A}, {A})", "BINARY_CHECKSUM({A})", "ISDATE(CONVERT(nvarchar(40), {T}, 23))", "ISDATE({S})",
            "DATEPART(weekday, {V})", "DATEPART(iso_week, {V})", "DATEPART(nanosecond, {U})", "DATEPART(hour, {H})", "DATEPART(tzoffset, {O})", "DATEDIFF(month, {V}, {V})",
            "DATEDIFF_BIG(second, {U}, {U})", "TRY_CAST({S} AS int)", "TRY_CAST({D} AS tinyint)", "TRY_CONVERT(bigint, {S})", "TRY_CONVERT(smallint, {F})", "TRY_PARSE({S} AS int)", "PARSE(N'12' AS int)",
            "BIT_COUNT(CAST({I} AS bigint))", "LEFT_SHIFT(CAST({I} AS bigint), 3)", "RIGHT_SHIFT(CAST({I} AS bigint), {I} % 70)", "SET_BIT(CAST({I} AS bigint), 5)", "SET_BIT(CAST({I} AS bigint), 5, 0)", "~CAST({I} AS bigint)",
            "CEILING({I})", "FLOOR({I})", "ROUND({I} % 1000, -1)", "SIGN({I})", "POWER(CAST({I} % 10 AS int), 2)",
            "REGEXP_COUNT({S}, N'a')", "REGEXP_INSTR({S}, N'[a-z]')", "CAST(COLLATIONPROPERTY(N'Latin1_General_CI_AS', N'CodePage') AS int)",
            "COL_LENGTH(N'qm.p0001', {S})", "OBJECTPROPERTY(@@PROCID, N'IsProcedure')", "CAST(OBJECTPROPERTYEX(@@PROCID, N'IsProcedure') AS int)", "COLUMNPROPERTY(@@PROCID, {S}, N'Precision')", "TYPEPROPERTY(N'int', N'Precision')",
            "OBJECT_ID({S})", "TYPE_ID({S})", "SCHEMA_ID({S})", "SCHEMA_ID()", "DB_ID()", "DB_ID({S})", "USER_ID()", "SUSER_ID()", "FILE_ID({S})", "FILE_IDEX({S})", "FILEGROUP_ID({S})",
            "INDEXPROPERTY(@@PROCID, {S}, N'IsUnique')", "INDEXKEY_PROPERTY(@@PROCID, 1, 1, N'ColumnId')", "FILEGROUPPROPERTY(N'PRIMARY', N'IsDefault')", "FILEPROPERTY({S}, N'SpaceUsed')", "CAST(ASSEMBLYPROPERTY({S}, N'PublicKey') AS int)",
            "IS_MEMBER({S})", "IS_ROLEMEMBER({S})", "IS_SRVROLEMEMBER(N'sysadmin')", "HAS_DBACCESS({S})", "HAS_PERMS_BY_NAME(NULL, NULL, N'VIEW ANY DATABASE')", "PWDCOMPARE({S}, {X})",
            "ERROR_NUMBER()", "ERROR_LINE()", "ERROR_SEVERITY()", "ERROR_STATE()", "XACT_STATE()", "ROWCOUNT_BIG()", "GETANSINULL()", "CURRENT_REQUEST_ID()", "CURRENT_TRANSACTION_ID()", "TRIGGER_NESTLEVEL()",
            "CURSOR_STATUS(N'local', N'none')", "IDENT_SEED({S})", "IDENT_INCR({S})", "IDENT_CURRENT({S})", "SCOPE_IDENTITY()", "@@IDENTITY", "@@ERROR", "@@ROWCOUNT", "@@TRANCOUNT", "@@NESTLEVEL", "@@PROCID", "@@SPID", "@@CURSOR_ROWS", "@@FETCH_STATUS",
            "@@DATEFIRST", "@@LANGID", "@@LOCK_TIMEOUT", "@@MAX_CONNECTIONS", "@@MAX_PRECISION", "@@OPTIONS", "@@TEXTSIZE",
            "@@CONNECTIONS", "@@CPU_BUSY", "@@IDLE", "@@IO_BUSY", "@@PACK_RECEIVED", "@@PACK_SENT", "@@PACKET_ERRORS", "@@TIMETICKS", "@@TOTAL_ERRORS", "@@TOTAL_READ", "@@TOTAL_WRITE",
            "CAST(SESSIONPROPERTY(N'ANSI_NULLS') AS int)", "CAST(DATABASEPROPERTYEX(DB_NAME(), N'Version') AS int)", "CERT_ID({S})", "KEY_ID({S})", "ASYMKEY_ID({S})", "IS_OBJECTSIGNED(N'OBJECT', @@PROCID, N'certificate', CAST({X} AS varbinary(32)))",
            "PERMISSIONS()", "APPLOCK_TEST(N'public', CONCAT(N'a', LEFT({S}, 40)), N'Shared', N'Session')", "FULLTEXTSERVICEPROPERTY(N'IsFulltextInstalled')", "FULLTEXTCATALOGPROPERTY({S}, N'ItemCount')",
        ],
        [Family.Decimal] =
        [
            "SIGN({D})", "CEILING({D})", "FLOOR({D})", "ROUND({D}, 1)", "ROUND({D}, 1, 1)", "TRY_CAST({S} AS decimal(9, 2))", "TRY_CAST({D} AS decimal(5, 1))", "TRY_CONVERT(numeric(5, 4), {F})", "CAST({I} AS numeric(38, 2))",
            "({D} % NULLIF({D}, 0))", "({I} * {D})", "POWER(SIGN({D}), 3)", "TRY_PARSE({S} AS decimal(9, 2))", "DEGREES(SIGN({D}))", "RADIANS(SIGN({D}))",
        ],
        [Family.Float] =
        [
            "SIN({F})", "COS({F})", "TAN({F})", "ASIN(SIGN({F}))", "ACOS(SIGN({N}))", "ATAN({F})", "ATN2({F}, 1e0)", "COT(1e0 + ABS(SIGN({F})))", "DEGREES(SIGN({F}))", "RADIANS({F})", "EXP(-ABS({F}))", "LOG(ABS({F}) + 1)", "LOG(ABS({I}) + 1, 2)",
            "LOG10(ABS({F}) + 1)", "POWER(SIGN({F}), 2)", "SQUARE(SIGN({N}))", "SQRT(ABS({N}))", "PI()", "RAND({I} % 100)", "RAND()", "SIGN({F})", "CEILING({F})", "FLOOR({F})", "ROUND({F}, 2)", "TRY_CAST({S} AS float)", "TRY_CONVERT(real, {F})", "TRY_CAST({S} AS real)",
        ],
        [Family.Money] = ["SIGN({M})", "CEILING({M})", "FLOOR({M})", "ROUND({M}, 2)", "TRY_CAST({S} AS money)", "TRY_CAST({M} AS smallmoney)", "TRY_CONVERT(money, {D})", "({M} / NULLIF({M}, 0))"],
        [Family.Bit] =
        [
            "TRY_CAST({S} AS bit)", "GET_BIT(CAST({I} AS bigint), 3)", "CAST({N} AS bit)", "~{B}", "({B} & {B})", "({B} | {B})", "({B} ^ {B})", "CAST(ISNUMERIC({S}) AS bit)",
        ],
        [Family.String] =
        [
            "BASE64_ENCODE({X})", "BASE64_ENCODE({X}, 1)", "CHAR(ABS({I} % 256))", "CHAR({I})", "NCHAR(ABS({I} % 5000))", "CONCAT_WS(N'-', {A}, {A}, {A})", "CONCAT_WS({S}, {S}, {A})", "CONCAT({S}, {K})", "FORMAT({I}, N'N0')", "FORMAT({D}, N'0.00')", "FORMAT({T}, N'yyyy-MM')",
            "REPLICATE({S}, 3)", "REPLICATE({S}, {I} % 5)", "SOUNDEX({S})", "SPACE({I} % 9)", "STR({F}, 12, 2)", "STR({F})", "STRING_ESCAPE({S}, 'json')", "STUFF({S}, 2, 1, {S})", "STUFF({S}, {I} % 5, 1, N'zz')", "TRANSLATE({S}, N'ab', N'xy')", "UNISTR(N'a\\00e9')",
            "LTRIM({S}, N'a')", "RTRIM({S}, N'x')", "TRIM(N'x' FROM {S})", "TRIM(LEADING N'x' FROM {S})", "SUBSTRING({S}, {I} % 5, 4)", "LEFT({S}, ABS({I} % 9))", "NULLIF(RIGHT({S}, 2), N'')", "REPLACE({S}, {S}, {S})", "QUOTENAME({S}, '(')", "UPPER({A})",
            "DATENAME(month, {V})", "DATENAME(weekday, {V})", "REGEXP_REPLACE({S}, N'a', N'bb')", "REGEXP_SUBSTR({S}, N'[a-z]+')", "CONVERT(nvarchar(30), {V}, 126)", "CONVERT(varchar(20), {X}, 2)", "CONVERT(char(8), {T}, 112)", "TRY_CAST({A} AS nvarchar(40))", "TRY_CONVERT(varchar(3), {I})", "CAST({G} AS char(36))",
            "FORMATMESSAGE(N'%i and %s', 1, N'a')", "PARSENAME({S}, 1)", "DB_NAME()", "DB_NAME({I} % 5)", "SCHEMA_NAME()", "SCHEMA_NAME({I})", "OBJECT_NAME(@@PROCID)", "OBJECT_SCHEMA_NAME(@@PROCID)", "OBJECT_DEFINITION(@@PROCID)", "TYPE_NAME({I} % 200)", "COL_NAME(@@PROCID, 1)", "INDEX_COL(N'qm.p0001', 1, 1)",
            "FILE_NAME(1)", "FILEGROUP_NAME(1)", "USER_NAME()", "SUSER_NAME({I} % 5)", "SUSER_SNAME(0x01)", "CURRENT_USER", "SESSION_USER", "USER", "APP_NAME()", "ORIGINAL_DB_NAME()", "ERROR_MESSAGE()", "ERROR_PROCEDURE()", "CURRENT_TIMEZONE()", "CURRENT_TIMEZONE_ID()", "APPLOCK_MODE(N'public', CONCAT(N'a', LEFT({S}, 40)), N'Session')",
            "@@LANGUAGE", "@@SERVICENAME", "KEY_NAME(CAST({X} AS varbinary(16)))", "CAST(SERVERPROPERTY(N'ProductLevel') AS nvarchar(40))", "CAST(CONNECTIONPROPERTY(N'net_transport') AS nvarchar(40))", "CAST(SESSION_CONTEXT(N'none') AS nvarchar(40))", "CAST(LOGINPROPERTY({S}, N'DefaultDatabase') AS nvarchar(128))",
            "UPPER({K})", "REPLACE({K}, N'a', N'b')", "LEFT(CAST({J} AS nvarchar(max)), 5)",
        ],
        [Family.Date] = ["CURRENT_DATE", "DATEFROMPARTS(2000 + {I} % 50, 1 + ABS({I} % 12), 1 + ABS({I} % 28))", "TRY_CAST({S} AS date)", "DATETRUNC(month, {T})", "DATE_BUCKET(day, 1, {T})", "EOMONTH({T}, -1 * SIGN(YEAR({T}) - 1))", "TRY_CONVERT(date, {U})", "TRY_PARSE({S} AS date)"],
        [Family.DateTime2] =
        [
            "SYSDATETIME()", "SYSUTCDATETIME()", "GETDATE()", "GETUTCDATE()", "CURRENT_TIMESTAMP", "DATETIME2FROMPARTS(2000 + {I} % 50, 2, 3, 4, 5, 6, 7, 3)", "DATETIMEFROMPARTS(2000 + {I} % 50, 2, 3, 4, 5, 6, 7)", "SMALLDATETIMEFROMPARTS(2000 + {I} % 50, 2, 3, 4, 5)",
            "DATETRUNC(hour, {U})", "DATE_BUCKET(hour, 6, {U})", "TRY_CAST({S} AS datetime2(3))", "TRY_CONVERT(datetime, {S})", "TRY_CAST({U} AS datetime)", "TRY_CAST({U} AS smalldatetime)", "STATS_DATE(@@PROCID, 1)",
        ],
        [Family.DateTimeOffset] = ["SYSDATETIMEOFFSET()", "DATETIMEOFFSETFROMPARTS(2000 + {I} % 50, 2, 3, 4, 5, 6, 7, 5, 30, 3)", "({U} AT TIME ZONE N'UTC')", "DATETRUNC(day, {O})", "TRY_CAST({S} AS datetimeoffset(3))"],
        [Family.Time] = ["TIMEFROMPARTS(ABS({I} % 24), ABS({I} % 60), 5, 6, 3)", "DATETRUNC(minute, {H})", "TRY_CAST({S} AS time(3))", "CAST({H} AS time(1))"],
        [Family.Guid] = ["NEWID()", "TRY_CAST({S} AS uniqueidentifier)", "CAST(CAST({G} AS binary(16)) AS uniqueidentifier)", "KEY_GUID({S})"],
        [Family.Binary] =
        [
            "COMPRESS({S})", "DECOMPRESS(COMPRESS({S}))", "BASE64_DECODE(BASE64_ENCODE({X}))", "CRYPT_GEN_RANDOM(4)", "HASHBYTES('MD5', {S})", "HASHBYTES('SHA2_512', {X})", "HASHBYTES('SHA1', {K})", "CONTEXT_INFO()", "TRY_CONVERT(varbinary(8), {S})", "CONVERT(varbinary(8), {I})", "CONVERT(binary(3), {S})", "MIN_ACTIVE_ROWVERSION()",
            "CAST({G} AS binary(16))", "SUSER_SID()", "ENCRYPTBYPASSPHRASE(N'invented', {S})", "DECRYPTBYPASSPHRASE(N'invented', {X})", "PWDENCRYPT(N'invented')", "ENCRYPTBYKEY(KEY_GUID({S}), {S})", "DECRYPTBYKEY({X})", "@@DBTS", "CERTENCODED(1)",
            "ENCRYPTBYCERT(1, {S})", "DECRYPTBYCERT(1, {X})", "ENCRYPTBYASYMKEY(1, {S})", "DECRYPTBYASYMKEY(1, {X})",
        ],
    };

    // For any family that can be compared.
    private static readonly string[] Any =
        ["GREATEST({=}, {=})", "LEAST({=}, {=}, {=})", "CHOOSE(1 + ABS(CAST({I} % 4 AS int)), {=}, {=}, {=})"];

    /// <summary>
    /// The functions of the coverage page the generator doesn't call, with why. One that is called may not be here, so an excuse
    /// goes when its reason does.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Excused { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["AI_GENERATE_CHUNKS"] = "needs a preview feature or an external model",
        ["AI_GENERATE_EMBEDDINGS"] = "needs an external model",
        ["EDIT_DISTANCE"] = "a preview feature, off in a new database",
        ["EDIT_DISTANCE_SIMILARITY"] = "a preview feature, off in a new database",
        ["JARO_WINKLER_DISTANCE"] = "a preview feature, off in a new database",
        ["JARO_WINKLER_SIMILARITY"] = "a preview feature, off in a new database",
        ["JSON_CONTAINS"] = "a preview feature",
        ["JSON_MODIFY"] = "not written by the maker",
        ["VECTOR_DISTANCE"] = "the vector type has no family here",
        ["VECTOR_NORM"] = "the vector type has no family here",
        ["VECTOR_NORMALIZE"] = "the vector type has no family here",
        ["VECTORPROPERTY"] = "the vector type has no family here",
        ["EDGE_ID_FROM_PARTS"] = "needs a graph table",
        ["GRAPH_ID_FROM_EDGE_ID"] = "needs a graph table",
        ["GRAPH_ID_FROM_NODE_ID"] = "needs a graph table",
        ["NODE_ID_FROM_PARTS"] = "needs a graph table",
        ["OBJECT_ID_FROM_EDGE_ID"] = "needs a graph table",
        ["OBJECT_ID_FROM_NODE_ID"] = "needs a graph table",
        ["HOST_NAME"] = "names a machine, which a finding would print",
        ["HOST_ID"] = "names a process of a machine, which a finding would print",
        ["@@SERVERNAME"] = "names a machine, which a finding would print",
        ["@@REMSERVER"] = "names a machine, which a finding would print",
        ["PUBLISHINGSERVERNAME"] = "names a machine, which a finding would print",
        ["ORIGINAL_LOGIN"] = "names a login, which a finding would print",
        ["SYSTEM_USER"] = "names a login, which a finding would print",
        ["@@VERSION"] = "names the server's build and system, which a finding would print",
        ["NEWSEQUENTIALID"] = "only in a DEFAULT",
        ["IDENTITY"] = "only in SELECT INTO",
        ["NEXT VALUE FOR"] = "needs a sequence, which a call's rollback doesn't put back",
        ["$PARTITION"] = "needs a partition function",
        ["COLUMNS_UPDATED"] = "only in a trigger",
        ["EVENTDATA"] = "only in a trigger",
        ["UPDATE"] = "only in a trigger, as a function",
        ["TEXTPTR"] = "reads text and image columns, which have no family here",
        ["TEXTVALID"] = "reads text and image columns, which have no family here",
        ["TERTIARY_WEIGHTS"] = "needs a column of a SQL collation with tertiary weights",
        ["CERTPRIVATEKEY"] = "needs a key of the database's own",
        ["CERTPROPERTY"] = "needs a certificate",
        ["ASYMKEYPROPERTY"] = "needs a key of the database's own",
        ["SYMKEYPROPERTY"] = "needs a key of the database's own",
        ["DECRYPTBYKEYAUTOASYMKEY"] = "needs a key of the database's own",
        ["DECRYPTBYKEYAUTOCERT"] = "needs a key of the database's own",
        ["SIGNBYASYMKEY"] = "needs a key of the database's own",
        ["SIGNBYCERT"] = "needs a key of the database's own",
        ["VERIFYSIGNEDBYASYMKEY"] = "needs a key of the database's own",
        ["VERIFYSIGNEDBYCERT"] = "needs a key of the database's own",
        ["GET_FILESTREAM_TRANSACTION_CONTEXT"] = "needs FILESTREAM turned on for the server (5592)",
        ["OPENXML"] = "needs a document prepared by a system procedure",
        ["sys.fn_builtin_permissions"] = "reads the server's own state",
        ["sys.fn_get_audit_file"] = "reads the server's own files",
        ["sys.fn_my_permissions"] = "reads the server's own state",
        ["fn_virtualfilestats"] = "reads the server's own state",
        ["GROUPING"] = "written with subtotals, by Generator.Shapes.cs",
        ["GROUPING_ID"] = "written with subtotals, by Generator.Shapes.cs",
    };

    /// <summary>The calls that give a value of the family.</summary>
    public static IReadOnlyList<string> For(Family family) =>
        family is Family.Json ? [] : family is Family.Bit ? ByFamily[family] : [.. ByFamily[family], .. Any];

    /// <summary>The families a template's hole takes.</summary>
    public static IReadOnlyList<Family> Holes(char hole, Family gives) => hole switch
    {
        'I' => [Family.Int],
        'D' => [Family.Decimal],
        'F' => [Family.Float],
        'M' => [Family.Money],
        'B' => [Family.Bit],
        'S' => [Family.String],
        'T' => [Family.Date],
        'U' => [Family.DateTime2],
        'O' => [Family.DateTimeOffset],
        'H' => [Family.Time],
        'G' => [Family.Guid],
        'X' => [Family.Binary],
        'J' or 'K' => [Family.Json],
        'V' => [Family.Date, Family.DateTime2, Family.DateTimeOffset],
        'N' => [Family.Int, Family.Decimal, Family.Float, Family.Money],
        'A' => [.. Families.All.Where(f => f != Family.Json)],
        '=' => [gives],
        _ => throw new ArgumentOutOfRangeException(nameof(hole), hole, "No family has this letter."),
    };
}
