namespace Haruspex.SqlServer.Semantics;

/// <summary>The built-in scalar functions, one value per row from their arguments, in the catalogue (<see cref="BuiltInFunctions"/>).</summary>
public static class ScalarFunctions
{
    /// <summary><c>DATEDIFF</c>.</summary>
    public static readonly BuiltInFunction DateDiff = new("datediff", FunctionForm.Scalar);

    /// <summary><c>DATEDIFF_BIG</c>.</summary>
    public static readonly BuiltInFunction DateDiffBig = new("datediff_big", FunctionForm.Scalar);

    /// <summary><c>DATEADD</c>.</summary>
    public static readonly BuiltInFunction DateAdd = new("dateadd", FunctionForm.Scalar);

    /// <summary><c>DATEPART</c>.</summary>
    public static readonly BuiltInFunction DatePart = new("datepart", FunctionForm.Scalar);

    /// <summary><c>YEAR</c>.</summary>
    public static readonly BuiltInFunction Year = new("year", FunctionForm.Scalar);

    /// <summary><c>MONTH</c>.</summary>
    public static readonly BuiltInFunction Month = new("month", FunctionForm.Scalar);

    /// <summary><c>DAY</c>.</summary>
    public static readonly BuiltInFunction Day = new("day", FunctionForm.Scalar);

    /// <summary><c>DATENAME</c>.</summary>
    public static readonly BuiltInFunction DateName = new("datename", FunctionForm.Scalar);

    /// <summary><c>EOMONTH</c>.</summary>
    public static readonly BuiltInFunction EndOfMonth = new("eomonth", FunctionForm.Scalar);

    /// <summary><c>DATEFROMPARTS</c>.</summary>
    public static readonly BuiltInFunction DateFromParts = new("datefromparts", FunctionForm.Scalar);

    /// <summary><c>DATETIMEFROMPARTS</c>.</summary>
    public static readonly BuiltInFunction DateTimeFromParts = new("datetimefromparts", FunctionForm.Scalar);

    /// <summary><c>SMALLDATETIMEFROMPARTS</c>.</summary>
    public static readonly BuiltInFunction SmallDateTimeFromParts = new("smalldatetimefromparts", FunctionForm.Scalar);

    /// <summary><c>DATETIME2FROMPARTS</c>.</summary>
    public static readonly BuiltInFunction DateTime2FromParts = new("datetime2fromparts", FunctionForm.Scalar);

    /// <summary><c>TIMEFROMPARTS</c>.</summary>
    public static readonly BuiltInFunction TimeFromParts = new("timefromparts", FunctionForm.Scalar);

    /// <summary><c>DATETIMEOFFSETFROMPARTS</c>.</summary>
    public static readonly BuiltInFunction DateTimeOffsetFromParts = new("datetimeoffsetfromparts", FunctionForm.Scalar);

    /// <summary><c>DATETRUNC</c>.</summary>
    public static readonly BuiltInFunction DateTruncate = new("datetrunc", FunctionForm.Scalar);

    /// <summary><c>DATE_BUCKET</c>.</summary>
    public static readonly BuiltInFunction DateBucket = new("date_bucket", FunctionForm.Scalar);

    /// <summary><c>SWITCHOFFSET</c>.</summary>
    public static readonly BuiltInFunction SwitchOffset = new("switchoffset", FunctionForm.Scalar);

    /// <summary><c>TODATETIMEOFFSET</c>.</summary>
    public static readonly BuiltInFunction ToDateTimeOffset = new("todatetimeoffset", FunctionForm.Scalar);

    /// <summary>
    /// <c>AT TIME ZONE</c>, which T-SQL writes as an operator after its date (<c>d AT TIME ZONE 'UTC'</c>) and ScriptDom parses as a
    /// call of its own; its name is as T-SQL writes it, so no call by name can mean it.
    /// </summary>
    public static readonly BuiltInFunction AtTimeZone = new("at time zone", FunctionForm.Scalar);

    /// <summary><c>ISDATE</c>.</summary>
    public static readonly BuiltInFunction IsDate = new("isdate", FunctionForm.Scalar);

    /// <summary><c>GETDATE</c>.</summary>
    public static readonly BuiltInFunction GetDate = new("getdate", FunctionForm.Scalar);

    /// <summary><c>GETUTCDATE</c>.</summary>
    public static readonly BuiltInFunction GetUtcDate = new("getutcdate", FunctionForm.Scalar);

    /// <summary><c>SYSDATETIME</c>.</summary>
    public static readonly BuiltInFunction SysDateTime = new("sysdatetime", FunctionForm.Scalar);

    /// <summary><c>SYSUTCDATETIME</c>.</summary>
    public static readonly BuiltInFunction SysUtcDateTime = new("sysutcdatetime", FunctionForm.Scalar);

    /// <summary><c>SYSDATETIMEOFFSET</c>.</summary>
    public static readonly BuiltInFunction SysDateTimeOffset = new("sysdatetimeoffset", FunctionForm.Scalar);

    /// <summary><c>CURRENT_TIMESTAMP</c>.</summary>
    public static readonly BuiltInFunction CurrentTimestamp = new("current_timestamp", FunctionForm.Scalar);

    /// <summary><c>LTRIM</c>.</summary>
    public static readonly BuiltInFunction LTrim = new("ltrim", FunctionForm.Scalar);

    /// <summary><c>RTRIM</c>.</summary>
    public static readonly BuiltInFunction RTrim = new("rtrim", FunctionForm.Scalar);

    /// <summary><c>TRIM</c>.</summary>
    public static readonly BuiltInFunction Trim = new("trim", FunctionForm.Scalar);

    /// <summary><c>UPPER</c>.</summary>
    public static readonly BuiltInFunction Upper = new("upper", FunctionForm.Scalar);

    /// <summary><c>LOWER</c>.</summary>
    public static readonly BuiltInFunction Lower = new("lower", FunctionForm.Scalar);

    /// <summary><c>SUBSTRING</c>.</summary>
    public static readonly BuiltInFunction Substring = new("substring", FunctionForm.Scalar);

    /// <summary><c>LEFT</c>.</summary>
    public static readonly BuiltInFunction Left = new("left", FunctionForm.Scalar);

    /// <summary><c>RIGHT</c>.</summary>
    public static readonly BuiltInFunction Right = new("right", FunctionForm.Scalar);

    /// <summary><c>LEN</c>.</summary>
    public static readonly BuiltInFunction Len = new("len", FunctionForm.Scalar);

    /// <summary><c>DATALENGTH</c>.</summary>
    public static readonly BuiltInFunction DataLength = new("datalength", FunctionForm.Scalar);

    /// <summary><c>REPLACE</c>.</summary>
    public static readonly BuiltInFunction Replace = new("replace", FunctionForm.Scalar);

    /// <summary><c>STRING_ESCAPE</c>.</summary>
    public static readonly BuiltInFunction StringEscape = new("string_escape", FunctionForm.Scalar);

    /// <summary><c>FORMATMESSAGE</c>.</summary>
    public static readonly BuiltInFunction FormatMessage = new("formatmessage", FunctionForm.Scalar);

    /// <summary><c>CONCAT</c>.</summary>
    public static readonly BuiltInFunction Concat = new("concat", FunctionForm.Scalar);

    /// <summary><c>CONCAT_WS</c>.</summary>
    public static readonly BuiltInFunction ConcatWithSeparator = new("concat_ws", FunctionForm.Scalar);

    /// <summary><c>ASCII</c>.</summary>
    public static readonly BuiltInFunction Ascii = new("ascii", FunctionForm.Scalar);

    /// <summary><c>UNICODE</c>.</summary>
    public static readonly BuiltInFunction Unicode = new("unicode", FunctionForm.Scalar);

    /// <summary><c>CHAR</c>: named for what it gives, a character of a code, since <c>Char</c> is a type's name (CA1720).</summary>
    public static readonly BuiltInFunction CharOf = new("char", FunctionForm.Scalar);

    /// <summary><c>CHARINDEX</c>.</summary>
    public static readonly BuiltInFunction CharIndex = new("charindex", FunctionForm.Scalar);

    /// <summary><c>PATINDEX</c>.</summary>
    public static readonly BuiltInFunction PatIndex = new("patindex", FunctionForm.Scalar);

    /// <summary><c>REPLICATE</c>.</summary>
    public static readonly BuiltInFunction Replicate = new("replicate", FunctionForm.Scalar);

    /// <summary><c>SPACE</c>.</summary>
    public static readonly BuiltInFunction Space = new("space", FunctionForm.Scalar);

    /// <summary><c>REVERSE</c>.</summary>
    public static readonly BuiltInFunction Reverse = new("reverse", FunctionForm.Scalar);

    /// <summary><c>STUFF</c>.</summary>
    public static readonly BuiltInFunction Stuff = new("stuff", FunctionForm.Scalar);

    /// <summary><c>QUOTENAME</c>.</summary>
    public static readonly BuiltInFunction QuoteName = new("quotename", FunctionForm.Scalar);

    /// <summary><c>STR</c>.</summary>
    public static readonly BuiltInFunction Str = new("str", FunctionForm.Scalar);

    /// <summary><c>TRANSLATE</c>.</summary>
    public static readonly BuiltInFunction Translate = new("translate", FunctionForm.Scalar);

    /// <summary><c>SOUNDEX</c>.</summary>
    public static readonly BuiltInFunction Soundex = new("soundex", FunctionForm.Scalar);

    /// <summary><c>DIFFERENCE</c>.</summary>
    public static readonly BuiltInFunction Difference = new("difference", FunctionForm.Scalar);

    /// <summary><c>ROUND</c>.</summary>
    public static readonly BuiltInFunction Round = new("round", FunctionForm.Scalar);

    /// <summary><c>FLOOR</c>.</summary>
    public static readonly BuiltInFunction Floor = new("floor", FunctionForm.Scalar);

    /// <summary><c>CEILING</c>.</summary>
    public static readonly BuiltInFunction Ceiling = new("ceiling", FunctionForm.Scalar);

    /// <summary><c>ABS</c>.</summary>
    public static readonly BuiltInFunction Abs = new("abs", FunctionForm.Scalar);

    /// <summary><c>SIGN</c>.</summary>
    public static readonly BuiltInFunction Sign = new("sign", FunctionForm.Scalar);

    /// <summary><c>POWER</c>.</summary>
    public static readonly BuiltInFunction Power = new("power", FunctionForm.Scalar);

    /// <summary><c>SQUARE</c>.</summary>
    public static readonly BuiltInFunction Square = new("square", FunctionForm.Scalar);

    /// <summary><c>SQRT</c>.</summary>
    public static readonly BuiltInFunction Sqrt = new("sqrt", FunctionForm.Scalar);

    /// <summary><c>EXP</c>.</summary>
    public static readonly BuiltInFunction Exp = new("exp", FunctionForm.Scalar);

    /// <summary><c>LOG</c>.</summary>
    public static readonly BuiltInFunction Log = new("log", FunctionForm.Scalar);

    /// <summary><c>LOG10</c>.</summary>
    public static readonly BuiltInFunction Log10 = new("log10", FunctionForm.Scalar);

    /// <summary><c>SIN</c>.</summary>
    public static readonly BuiltInFunction Sin = new("sin", FunctionForm.Scalar);

    /// <summary><c>COS</c>.</summary>
    public static readonly BuiltInFunction Cos = new("cos", FunctionForm.Scalar);

    /// <summary><c>TAN</c>.</summary>
    public static readonly BuiltInFunction Tan = new("tan", FunctionForm.Scalar);

    /// <summary><c>COT</c>.</summary>
    public static readonly BuiltInFunction Cot = new("cot", FunctionForm.Scalar);

    /// <summary><c>ASIN</c>.</summary>
    public static readonly BuiltInFunction Asin = new("asin", FunctionForm.Scalar);

    /// <summary><c>ACOS</c>.</summary>
    public static readonly BuiltInFunction Acos = new("acos", FunctionForm.Scalar);

    /// <summary><c>ATAN</c>.</summary>
    public static readonly BuiltInFunction Atan = new("atan", FunctionForm.Scalar);

    /// <summary><c>ATN2</c>.</summary>
    public static readonly BuiltInFunction Atn2 = new("atn2", FunctionForm.Scalar);

    /// <summary><c>DEGREES</c>.</summary>
    public static readonly BuiltInFunction Degrees = new("degrees", FunctionForm.Scalar);

    /// <summary><c>RADIANS</c>.</summary>
    public static readonly BuiltInFunction Radians = new("radians", FunctionForm.Scalar);

    /// <summary><c>PI</c>.</summary>
    public static readonly BuiltInFunction Pi = new("pi", FunctionForm.Scalar);

    /// <summary><c>CAST</c>.</summary>
    public static readonly BuiltInFunction Cast = new("cast", FunctionForm.Scalar);

    /// <summary><c>CONVERT</c>.</summary>
    public static readonly BuiltInFunction Convert = new("convert", FunctionForm.Scalar);

    /// <summary><c>TRY_CAST</c>.</summary>
    public static readonly BuiltInFunction TryCast = new("try_cast", FunctionForm.Scalar);

    /// <summary><c>TRY_CONVERT</c>.</summary>
    public static readonly BuiltInFunction TryConvert = new("try_convert", FunctionForm.Scalar);

    /// <summary><c>ISNULL</c>.</summary>
    public static readonly BuiltInFunction IsNull = new("isnull", FunctionForm.Scalar);

    /// <summary><c>COALESCE</c>.</summary>
    public static readonly BuiltInFunction Coalesce = new("coalesce", FunctionForm.Scalar);

    /// <summary><c>NULLIF</c>.</summary>
    public static readonly BuiltInFunction NullIf = new("nullif", FunctionForm.Scalar);

    /// <summary><c>IIF</c>.</summary>
    public static readonly BuiltInFunction Iif = new("iif", FunctionForm.Scalar);

    /// <summary><c>CHOOSE</c>.</summary>
    public static readonly BuiltInFunction Choose = new("choose", FunctionForm.Scalar);

    /// <summary><c>GREATEST</c>.</summary>
    public static readonly BuiltInFunction Greatest = new("greatest", FunctionForm.Scalar);

    /// <summary><c>LEAST</c>.</summary>
    public static readonly BuiltInFunction Least = new("least", FunctionForm.Scalar);

    /// <summary><c>JSON_VALUE</c>.</summary>
    public static readonly BuiltInFunction JsonValue = new("json_value", FunctionForm.Scalar);

    /// <summary><c>JSON_QUERY</c>.</summary>
    public static readonly BuiltInFunction JsonQuery = new("json_query", FunctionForm.Scalar);

    /// <summary><c>JSON_OBJECT</c>.</summary>
    public static readonly BuiltInFunction JsonObject = new("json_object", FunctionForm.Scalar);

    /// <summary><c>JSON_ARRAY</c>.</summary>
    public static readonly BuiltInFunction JsonArray = new("json_array", FunctionForm.Scalar);

    /// <summary><c>ISJSON</c>.</summary>
    public static readonly BuiltInFunction IsJson = new("isjson", FunctionForm.Scalar, keywordArgument: 1);

    /// <summary><c>NEWID</c>.</summary>
    public static readonly BuiltInFunction NewId = new("newid", FunctionForm.Scalar);

    /// <summary><c>HASHBYTES</c>.</summary>
    public static readonly BuiltInFunction HashBytes = new("hashbytes", FunctionForm.Scalar);

    /// <summary><c>COMPRESS</c>.</summary>
    public static readonly BuiltInFunction Compress = new("compress", FunctionForm.Scalar);

    /// <summary><c>DECOMPRESS</c>.</summary>
    public static readonly BuiltInFunction Decompress = new("decompress", FunctionForm.Scalar);

    /// <summary><c>PARSENAME</c>.</summary>
    public static readonly BuiltInFunction ParseName = new("parsename", FunctionForm.Scalar);

    /// <summary><c>DB_NAME</c>.</summary>
    public static readonly BuiltInFunction DbName = new("db_name", FunctionForm.Scalar);

    /// <summary><c>@@ROWCOUNT</c>, a global variable, which ScriptDom parses as a node of its own.</summary>
    public static readonly BuiltInFunction RowCount = new("@@rowcount", FunctionForm.Scalar);

    /// <summary><c>ROWCOUNT_BIG</c>.</summary>
    public static readonly BuiltInFunction RowCountBig = new("rowcount_big", FunctionForm.Scalar);

    /// <summary><c>@@TRANCOUNT</c>.</summary>
    public static readonly BuiltInFunction TranCount = new("@@trancount", FunctionForm.Scalar);

    /// <summary><c>XACT_STATE</c>.</summary>
    public static readonly BuiltInFunction TransactionState = new("xact_state", FunctionForm.Scalar);

    /// <summary><c>@@ERROR</c>.</summary>
    public static readonly BuiltInFunction Error = new("@@error", FunctionForm.Scalar);

    /// <summary><c>SCOPE_IDENTITY</c>.</summary>
    public static readonly BuiltInFunction ScopeIdentity = new("scope_identity", FunctionForm.Scalar);

    /// <summary><c>@@IDENTITY</c>.</summary>
    public static readonly BuiltInFunction Identity = new("@@identity", FunctionForm.Scalar);

    /// <summary><c>ERROR_MESSAGE</c>.</summary>
    public static readonly BuiltInFunction ErrorMessage = new("error_message", FunctionForm.Scalar);

    /// <summary><c>ERROR_NUMBER</c>.</summary>
    public static readonly BuiltInFunction ErrorNumber = new("error_number", FunctionForm.Scalar);

    /// <summary><c>ERROR_SEVERITY</c>.</summary>
    public static readonly BuiltInFunction ErrorSeverity = new("error_severity", FunctionForm.Scalar);

    /// <summary><c>ERROR_STATE</c>.</summary>
    public static readonly BuiltInFunction ErrorState = new("error_state", FunctionForm.Scalar);

    /// <summary><c>ERROR_LINE</c>.</summary>
    public static readonly BuiltInFunction ErrorLine = new("error_line", FunctionForm.Scalar);

    /// <summary><c>ERROR_PROCEDURE</c>.</summary>
    public static readonly BuiltInFunction ErrorProcedure = new("error_procedure", FunctionForm.Scalar);

    /// <summary><c>IDENT_CURRENT</c>.</summary>
    public static readonly BuiltInFunction IdentCurrent = new("ident_current", FunctionForm.Scalar);

    /// <summary><c>USER_NAME</c>.</summary>
    public static readonly BuiltInFunction UserName = new("user_name", FunctionForm.Scalar);

    /// <summary><c>NEXT VALUE FOR</c>, which ScriptDom parses as a node of its own.</summary>
    public static readonly BuiltInFunction NextValueFor = new("next value for", FunctionForm.Scalar);

    /// <summary><c>@@SPID</c>.</summary>
    public static readonly BuiltInFunction Spid = new("@@spid", FunctionForm.Scalar);

    /// <summary><c>@@PROCID</c>.</summary>
    public static readonly BuiltInFunction ProcId = new("@@procid", FunctionForm.Scalar);

    /// <summary><c>@@NESTLEVEL</c>.</summary>
    public static readonly BuiltInFunction NestLevel = new("@@nestlevel", FunctionForm.Scalar);

    /// <summary><c>@@OPTIONS</c>.</summary>
    public static readonly BuiltInFunction Options = new("@@options", FunctionForm.Scalar);

    /// <summary><c>@@TEXTSIZE</c>.</summary>
    public static readonly BuiltInFunction TextSize = new("@@textsize", FunctionForm.Scalar);

    /// <summary><c>@@LOCK_TIMEOUT</c>.</summary>
    public static readonly BuiltInFunction LockTimeout = new("@@lock_timeout", FunctionForm.Scalar);

    /// <summary><c>@@MAX_CONNECTIONS</c>.</summary>
    public static readonly BuiltInFunction MaxConnections = new("@@max_connections", FunctionForm.Scalar);

    /// <summary><c>@@MAX_PRECISION</c>.</summary>
    public static readonly BuiltInFunction MaxPrecision = new("@@max_precision", FunctionForm.Scalar);

    /// <summary><c>@@LANGID</c>.</summary>
    public static readonly BuiltInFunction LangId = new("@@langid", FunctionForm.Scalar);

    /// <summary><c>@@DBTS</c>.</summary>
    public static readonly BuiltInFunction Dbts = new("@@dbts", FunctionForm.Scalar);

    /// <summary><c>@@REMSERVER</c>.</summary>
    public static readonly BuiltInFunction RemServer = new("@@remserver", FunctionForm.Scalar);

    /// <summary><c>MIN_ACTIVE_ROWVERSION</c>.</summary>
    public static readonly BuiltInFunction MinActiveRowversion = new("min_active_rowversion", FunctionForm.Scalar);

    /// <summary><c>HOST_ID</c>.</summary>
    public static readonly BuiltInFunction HostId = new("host_id", FunctionForm.Scalar);

    /// <summary><c>CURRENT_REQUEST_ID</c>.</summary>
    public static readonly BuiltInFunction CurrentRequestId = new("current_request_id", FunctionForm.Scalar);

    /// <summary><c>APP_NAME</c>.</summary>
    public static readonly BuiltInFunction AppName = new("app_name", FunctionForm.Scalar);

    /// <summary><c>HOST_NAME</c>.</summary>
    public static readonly BuiltInFunction HostName = new("host_name", FunctionForm.Scalar);

    /// <summary><c>CURRENT_TRANSACTION_ID</c>.</summary>
    public static readonly BuiltInFunction CurrentTransactionId = new("current_transaction_id", FunctionForm.Scalar);

    /// <summary><c>@@VERSION</c>.</summary>
    public static readonly BuiltInFunction Version = new("@@version", FunctionForm.Scalar);

    /// <summary><c>@@LANGUAGE</c>.</summary>
    public static readonly BuiltInFunction Language = new("@@language", FunctionForm.Scalar);

    /// <summary><c>@@SERVERNAME</c>.</summary>
    public static readonly BuiltInFunction ServerName = new("@@servername", FunctionForm.Scalar);

    /// <summary><c>@@SERVICENAME</c>.</summary>
    public static readonly BuiltInFunction ServiceName = new("@@servicename", FunctionForm.Scalar);

    /// <summary><c>@@CONNECTIONS</c>.</summary>
    public static readonly BuiltInFunction Connections = new("@@connections", FunctionForm.Scalar);

    /// <summary><c>@@CPU_BUSY</c>.</summary>
    public static readonly BuiltInFunction CpuBusy = new("@@cpu_busy", FunctionForm.Scalar);

    /// <summary><c>@@IDLE</c>.</summary>
    public static readonly BuiltInFunction Idle = new("@@idle", FunctionForm.Scalar);

    /// <summary><c>@@IO_BUSY</c>.</summary>
    public static readonly BuiltInFunction IoBusy = new("@@io_busy", FunctionForm.Scalar);

    /// <summary><c>@@PACK_RECEIVED</c>.</summary>
    public static readonly BuiltInFunction PackReceived = new("@@pack_received", FunctionForm.Scalar);

    /// <summary><c>@@PACK_SENT</c>.</summary>
    public static readonly BuiltInFunction PackSent = new("@@pack_sent", FunctionForm.Scalar);

    /// <summary><c>@@PACKET_ERRORS</c>.</summary>
    public static readonly BuiltInFunction PacketErrors = new("@@packet_errors", FunctionForm.Scalar);

    /// <summary><c>@@TOTAL_ERRORS</c>.</summary>
    public static readonly BuiltInFunction TotalErrors = new("@@total_errors", FunctionForm.Scalar);

    /// <summary><c>@@TOTAL_READ</c>.</summary>
    public static readonly BuiltInFunction TotalRead = new("@@total_read", FunctionForm.Scalar);

    /// <summary><c>@@TOTAL_WRITE</c>.</summary>
    public static readonly BuiltInFunction TotalWrite = new("@@total_write", FunctionForm.Scalar);

    /// <summary><c>@@TIMETICKS</c>.</summary>
    public static readonly BuiltInFunction TimeTicks = new("@@timeticks", FunctionForm.Scalar);

    /// <summary><c>PUBLISHINGSERVERNAME</c>.</summary>
    public static readonly BuiltInFunction PublishingServerName = new("publishingservername", FunctionForm.Scalar);

    /// <summary><c>GET_FILESTREAM_TRANSACTION_CONTEXT</c>.</summary>
    public static readonly BuiltInFunction GetFilestreamTransactionContext = new("get_filestream_transaction_context", FunctionForm.Scalar);

    /// <summary><c>$PARTITION.f</c>, which ScriptDom parses as a node of its own.</summary>
    public static readonly BuiltInFunction Partition = new("$partition", FunctionForm.Scalar);

    /// <summary><c>IDENTITY(type, seed, increment)</c>, which makes a column in <c>SELECT … INTO</c>; a node of its own.</summary>
    public static readonly BuiltInFunction IdentityColumn = new("identity", FunctionForm.Scalar);

    /// <summary><c>TEXTPTR</c>.</summary>
    public static readonly BuiltInFunction TextPtr = new("textptr", FunctionForm.Scalar);

    /// <summary><c>TEXTVALID</c>.</summary>
    public static readonly BuiltInFunction TextValid = new("textvalid", FunctionForm.Scalar);

    /// <summary><c>CURRENT_USER</c>, which ScriptDom parses as a node of its own.</summary>
    public static readonly BuiltInFunction CurrentUser = new("current_user", FunctionForm.Scalar);

    /// <summary><c>SESSION_USER</c>, which ScriptDom parses as a node of its own.</summary>
    public static readonly BuiltInFunction SessionUser = new("session_user", FunctionForm.Scalar);

    /// <summary><c>SYSTEM_USER</c>, which ScriptDom parses as a node of its own.</summary>
    public static readonly BuiltInFunction SystemUser = new("system_user", FunctionForm.Scalar);

    /// <summary><c>USER</c>, which ScriptDom parses as a node of its own.</summary>
    public static readonly BuiltInFunction User = new("user", FunctionForm.Scalar);

    /// <summary><c>SUSER_ID</c>.</summary>
    public static readonly BuiltInFunction SuserId = new("suser_id", FunctionForm.Scalar);

    /// <summary><c>SUSER_SID</c>.</summary>
    public static readonly BuiltInFunction SuserSid = new("suser_sid", FunctionForm.Scalar);

    /// <summary><c>SUSER_NAME</c>.</summary>
    public static readonly BuiltInFunction SuserName = new("suser_name", FunctionForm.Scalar);

    /// <summary><c>SUSER_SNAME</c>.</summary>
    public static readonly BuiltInFunction SuserSname = new("suser_sname", FunctionForm.Scalar);

    /// <summary><c>ORIGINAL_LOGIN</c>.</summary>
    public static readonly BuiltInFunction OriginalLogin = new("original_login", FunctionForm.Scalar);

    /// <summary><c>CONTEXT_INFO</c>.</summary>
    public static readonly BuiltInFunction ContextInfo = new("context_info", FunctionForm.Scalar);

    /// <summary><c>GETANSINULL</c>.</summary>
    public static readonly BuiltInFunction GetAnsiNull = new("getansinull", FunctionForm.Scalar);

    /// <summary><c>SESSION_CONTEXT</c>, whose result is <c>sql_variant</c>.</summary>
    public static readonly BuiltInFunction SessionContext = new("session_context", FunctionForm.Scalar);

    /// <summary><c>CONNECTIONPROPERTY</c>, whose result is <c>sql_variant</c>.</summary>
    public static readonly BuiltInFunction ConnectionProperty = new("connectionproperty", FunctionForm.Scalar);

    /// <summary><c>SESSIONPROPERTY</c>, whose result is <c>sql_variant</c>.</summary>
    public static readonly BuiltInFunction SessionProperty = new("sessionproperty", FunctionForm.Scalar);

    /// <summary><c>NEWSEQUENTIALID</c>, which the server takes only in a column's default.</summary>
    public static readonly BuiltInFunction NewSequentialId = new("newsequentialid", FunctionForm.Scalar);

    /// <summary><c>NCHAR</c>: named for what it gives, a character of a code, as <see cref="CharOf"/> is.</summary>
    public static readonly BuiltInFunction NcharOf = new("nchar", FunctionForm.Scalar);

    /// <summary><c>@@FETCH_STATUS</c>.</summary>
    public static readonly BuiltInFunction FetchStatus = new("@@fetch_status", FunctionForm.Scalar);

    /// <summary><c>@@CURSOR_ROWS</c>.</summary>
    public static readonly BuiltInFunction CursorRows = new("@@cursor_rows", FunctionForm.Scalar);

    /// <summary><c>CURSOR_STATUS</c>.</summary>
    public static readonly BuiltInFunction CursorStatus = new("cursor_status", FunctionForm.Scalar);

    /// <summary><c>@@DATEFIRST</c>.</summary>
    public static readonly BuiltInFunction DateFirst = new("@@datefirst", FunctionForm.Scalar);

    /// <summary><c>UPDATE(column)</c>, the trigger function, which the server takes only in a trigger.</summary>
    public static readonly BuiltInFunction Updated = new("update", FunctionForm.Scalar);

    /// <summary><c>COLUMNS_UPDATED</c>.</summary>
    public static readonly BuiltInFunction ColumnsUpdated = new("columns_updated", FunctionForm.Scalar);

    /// <summary><c>EVENTDATA</c>.</summary>
    public static readonly BuiltInFunction EventData = new("eventdata", FunctionForm.Scalar);

    /// <summary><c>TRIGGER_NESTLEVEL</c>.</summary>
    public static readonly BuiltInFunction TriggerNestLevel = new("trigger_nestlevel", FunctionForm.Scalar);

    /// <summary><c>IDENT_SEED</c>.</summary>
    public static readonly BuiltInFunction IdentSeed = new("ident_seed", FunctionForm.Scalar);

    /// <summary><c>IDENT_INCR</c>.</summary>
    public static readonly BuiltInFunction IdentIncr = new("ident_incr", FunctionForm.Scalar);

    /// <summary><c>SQL_VARIANT_PROPERTY</c>, whose result is <c>sql_variant</c>.</summary>
    public static readonly BuiltInFunction SqlVariantProperty = new("sql_variant_property", FunctionForm.Scalar);

    /// <summary><c>OBJECT_ID</c>.</summary>
    public static readonly BuiltInFunction ObjectId = new("object_id", FunctionForm.Scalar);

    /// <summary><c>OBJECT_NAME</c>.</summary>
    public static readonly BuiltInFunction ObjectName = new("object_name", FunctionForm.Scalar);

    /// <summary><c>OBJECT_SCHEMA_NAME</c>.</summary>
    public static readonly BuiltInFunction ObjectSchemaName = new("object_schema_name", FunctionForm.Scalar);

    /// <summary><c>SCHEMA_ID</c>.</summary>
    public static readonly BuiltInFunction SchemaId = new("schema_id", FunctionForm.Scalar);

    /// <summary><c>SCHEMA_NAME</c>.</summary>
    public static readonly BuiltInFunction SchemaName = new("schema_name", FunctionForm.Scalar);

    /// <summary><c>DB_ID</c>.</summary>
    public static readonly BuiltInFunction DbId = new("db_id", FunctionForm.Scalar);

    /// <summary><c>ORIGINAL_DB_NAME</c>.</summary>
    public static readonly BuiltInFunction OriginalDbName = new("original_db_name", FunctionForm.Scalar);

    /// <summary><c>TYPE_ID</c>.</summary>
    public static readonly BuiltInFunction TypeId = new("type_id", FunctionForm.Scalar);

    /// <summary><c>TYPE_NAME</c>.</summary>
    public static readonly BuiltInFunction TypeName = new("type_name", FunctionForm.Scalar);

    /// <summary><c>COL_NAME</c>.</summary>
    public static readonly BuiltInFunction ColName = new("col_name", FunctionForm.Scalar);

    /// <summary><c>COL_LENGTH</c>.</summary>
    public static readonly BuiltInFunction ColLength = new("col_length", FunctionForm.Scalar);

    /// <summary><c>INDEX_COL</c>.</summary>
    public static readonly BuiltInFunction IndexCol = new("index_col", FunctionForm.Scalar);

    /// <summary><c>DATABASE_PRINCIPAL_ID</c>.</summary>
    public static readonly BuiltInFunction DatabasePrincipalId = new("database_principal_id", FunctionForm.Scalar);

    /// <summary><c>OBJECT_DEFINITION</c>.</summary>
    public static readonly BuiltInFunction ObjectDefinition = new("object_definition", FunctionForm.Scalar);

    /// <summary><c>STATS_DATE</c>.</summary>
    public static readonly BuiltInFunction StatsDate = new("stats_date", FunctionForm.Scalar);

    /// <summary><c>FILE_ID</c>.</summary>
    public static readonly BuiltInFunction FileId = new("file_id", FunctionForm.Scalar);

    /// <summary><c>FILE_IDEX</c>.</summary>
    public static readonly BuiltInFunction FileIdExtended = new("file_idex", FunctionForm.Scalar);

    /// <summary><c>FILE_NAME</c>.</summary>
    public static readonly BuiltInFunction FileName = new("file_name", FunctionForm.Scalar);

    /// <summary><c>FILEGROUP_ID</c>.</summary>
    public static readonly BuiltInFunction FileGroupId = new("filegroup_id", FunctionForm.Scalar);

    /// <summary><c>FILEGROUP_NAME</c>.</summary>
    public static readonly BuiltInFunction FileGroupName = new("filegroup_name", FunctionForm.Scalar);

    /// <summary><c>FILEPROPERTY</c>.</summary>
    public static readonly BuiltInFunction FileProperty = new("fileproperty", FunctionForm.Scalar);

    /// <summary><c>FILEGROUPPROPERTY</c>.</summary>
    public static readonly BuiltInFunction FileGroupProperty = new("filegroupproperty", FunctionForm.Scalar);

    /// <summary><c>APPLOCK_MODE</c>.</summary>
    public static readonly BuiltInFunction AppLockMode = new("applock_mode", FunctionForm.Scalar);

    /// <summary><c>APPLOCK_TEST</c>.</summary>
    public static readonly BuiltInFunction AppLockTest = new("applock_test", FunctionForm.Scalar);

    /// <summary><c>OBJECTPROPERTY</c>.</summary>
    public static readonly BuiltInFunction ObjectProperty = new("objectproperty", FunctionForm.Scalar);

    /// <summary><c>OBJECTPROPERTYEX</c>, whose result is <c>sql_variant</c>.</summary>
    public static readonly BuiltInFunction ObjectPropertyExtended = new("objectpropertyex", FunctionForm.Scalar);

    /// <summary><c>COLUMNPROPERTY</c>.</summary>
    public static readonly BuiltInFunction ColumnProperty = new("columnproperty", FunctionForm.Scalar);

    /// <summary><c>TYPEPROPERTY</c>.</summary>
    public static readonly BuiltInFunction TypeProperty = new("typeproperty", FunctionForm.Scalar);

    /// <summary><c>INDEXPROPERTY</c>.</summary>
    public static readonly BuiltInFunction IndexProperty = new("indexproperty", FunctionForm.Scalar);

    /// <summary><c>INDEXKEY_PROPERTY</c>.</summary>
    public static readonly BuiltInFunction IndexKeyProperty = new("indexkey_property", FunctionForm.Scalar);

    /// <summary><c>DATABASEPROPERTYEX</c>, whose result is <c>sql_variant</c>.</summary>
    public static readonly BuiltInFunction DatabasePropertyExtended = new("databasepropertyex", FunctionForm.Scalar);

    /// <summary><c>SERVERPROPERTY</c>, whose result is <c>sql_variant</c>.</summary>
    public static readonly BuiltInFunction ServerProperty = new("serverproperty", FunctionForm.Scalar);

    /// <summary><c>ASSEMBLYPROPERTY</c>, whose result is <c>sql_variant</c>.</summary>
    public static readonly BuiltInFunction AssemblyProperty = new("assemblyproperty", FunctionForm.Scalar);

    /// <summary><c>FULLTEXTCATALOGPROPERTY</c>.</summary>
    public static readonly BuiltInFunction FullTextCatalogProperty = new("fulltextcatalogproperty", FunctionForm.Scalar);

    /// <summary><c>FULLTEXTSERVICEPROPERTY</c>.</summary>
    public static readonly BuiltInFunction FullTextServiceProperty = new("fulltextserviceproperty", FunctionForm.Scalar);

    /// <summary><c>IS_MEMBER</c>.</summary>
    public static readonly BuiltInFunction IsMember = new("is_member", FunctionForm.Scalar);

    /// <summary><c>IS_ROLEMEMBER</c>.</summary>
    public static readonly BuiltInFunction IsRoleMember = new("is_rolemember", FunctionForm.Scalar);

    /// <summary><c>IS_SRVROLEMEMBER</c>.</summary>
    public static readonly BuiltInFunction IsSrvRoleMember = new("is_srvrolemember", FunctionForm.Scalar);

    /// <summary><c>HAS_PERMS_BY_NAME</c>.</summary>
    public static readonly BuiltInFunction HasPermsByName = new("has_perms_by_name", FunctionForm.Scalar);

    /// <summary><c>HAS_DBACCESS</c>.</summary>
    public static readonly BuiltInFunction HasDbAccess = new("has_dbaccess", FunctionForm.Scalar);

    /// <summary><c>PERMISSIONS</c>.</summary>
    public static readonly BuiltInFunction Permissions = new("permissions", FunctionForm.Scalar);

    /// <summary><c>USER_ID</c>.</summary>
    public static readonly BuiltInFunction UserId = new("user_id", FunctionForm.Scalar);

    /// <summary><c>PWDENCRYPT</c>.</summary>
    public static readonly BuiltInFunction PwdEncrypt = new("pwdencrypt", FunctionForm.Scalar);

    /// <summary><c>PWDCOMPARE</c>.</summary>
    public static readonly BuiltInFunction PwdCompare = new("pwdcompare", FunctionForm.Scalar);

    /// <summary><c>LOGINPROPERTY</c>.</summary>
    public static readonly BuiltInFunction LoginProperty = new("loginproperty", FunctionForm.Scalar);

    /// <summary><c>KEY_ID</c>.</summary>
    public static readonly BuiltInFunction KeyId = new("key_id", FunctionForm.Scalar);

    /// <summary><c>KEY_GUID</c>.</summary>
    public static readonly BuiltInFunction KeyGuid = new("key_guid", FunctionForm.Scalar);

    /// <summary><c>KEY_NAME</c>.</summary>
    public static readonly BuiltInFunction KeyName = new("key_name", FunctionForm.Scalar);

    /// <summary><c>CERT_ID</c>.</summary>
    public static readonly BuiltInFunction CertId = new("cert_id", FunctionForm.Scalar);

    /// <summary><c>ASYMKEY_ID</c>.</summary>
    public static readonly BuiltInFunction AsymmetricKeyId = new("asymkey_id", FunctionForm.Scalar);

    /// <summary><c>CERTPROPERTY</c>.</summary>
    public static readonly BuiltInFunction CertProperty = new("certproperty", FunctionForm.Scalar);

    /// <summary><c>ASYMKEYPROPERTY</c>.</summary>
    public static readonly BuiltInFunction AsymmetricKeyProperty = new("asymkeyproperty", FunctionForm.Scalar);

    /// <summary><c>SYMKEYPROPERTY</c>.</summary>
    public static readonly BuiltInFunction SymmetricKeyProperty = new("symkeyproperty", FunctionForm.Scalar);

    /// <summary><c>CERTENCODED</c>.</summary>
    public static readonly BuiltInFunction CertEncoded = new("certencoded", FunctionForm.Scalar);

    /// <summary><c>CERTPRIVATEKEY</c>.</summary>
    public static readonly BuiltInFunction CertPrivateKey = new("certprivatekey", FunctionForm.Scalar);

    /// <summary><c>ENCRYPTBYKEY</c>.</summary>
    public static readonly BuiltInFunction EncryptByKey = new("encryptbykey", FunctionForm.Scalar);

    /// <summary><c>DECRYPTBYKEY</c>.</summary>
    public static readonly BuiltInFunction DecryptByKey = new("decryptbykey", FunctionForm.Scalar);

    /// <summary><c>ENCRYPTBYPASSPHRASE</c>.</summary>
    public static readonly BuiltInFunction EncryptByPassPhrase = new("encryptbypassphrase", FunctionForm.Scalar);

    /// <summary><c>DECRYPTBYPASSPHRASE</c>.</summary>
    public static readonly BuiltInFunction DecryptByPassPhrase = new("decryptbypassphrase", FunctionForm.Scalar);

    /// <summary><c>ENCRYPTBYASYMKEY</c>.</summary>
    public static readonly BuiltInFunction EncryptByAsymmetricKey = new("encryptbyasymkey", FunctionForm.Scalar);

    /// <summary><c>DECRYPTBYASYMKEY</c>.</summary>
    public static readonly BuiltInFunction DecryptByAsymmetricKey = new("decryptbyasymkey", FunctionForm.Scalar);

    /// <summary><c>ENCRYPTBYCERT</c>.</summary>
    public static readonly BuiltInFunction EncryptByCert = new("encryptbycert", FunctionForm.Scalar);

    /// <summary><c>DECRYPTBYCERT</c>.</summary>
    public static readonly BuiltInFunction DecryptByCert = new("decryptbycert", FunctionForm.Scalar);

    /// <summary><c>DECRYPTBYKEYAUTOCERT</c>.</summary>
    public static readonly BuiltInFunction DecryptByKeyAutoCert = new("decryptbykeyautocert", FunctionForm.Scalar);

    /// <summary><c>DECRYPTBYKEYAUTOASYMKEY</c>.</summary>
    public static readonly BuiltInFunction DecryptByKeyAutoAsymmetricKey = new("decryptbykeyautoasymkey", FunctionForm.Scalar);

    /// <summary><c>SIGNBYCERT</c>.</summary>
    public static readonly BuiltInFunction SignByCert = new("signbycert", FunctionForm.Scalar);

    /// <summary><c>SIGNBYASYMKEY</c>.</summary>
    public static readonly BuiltInFunction SignByAsymmetricKey = new("signbyasymkey", FunctionForm.Scalar);

    /// <summary><c>VERIFYSIGNEDBYCERT</c>.</summary>
    public static readonly BuiltInFunction VerifySignedByCert = new("verifysignedbycert", FunctionForm.Scalar);

    /// <summary><c>VERIFYSIGNEDBYASYMKEY</c>.</summary>
    public static readonly BuiltInFunction VerifySignedByAsymmetricKey = new("verifysignedbyasymkey", FunctionForm.Scalar);

    /// <summary><c>IS_OBJECTSIGNED</c>.</summary>
    public static readonly BuiltInFunction IsObjectSigned = new("is_objectsigned", FunctionForm.Scalar);

    /// <summary><c>CRYPT_GEN_RANDOM</c>.</summary>
    public static readonly BuiltInFunction CryptGenRandom = new("crypt_gen_random", FunctionForm.Scalar);

    /// <summary><c>REGEXP_REPLACE</c>.</summary>
    public static readonly BuiltInFunction RegexpReplace = new("regexp_replace", FunctionForm.Scalar);

    /// <summary><c>REGEXP_SUBSTR</c>.</summary>
    public static readonly BuiltInFunction RegexpSubstr = new("regexp_substr", FunctionForm.Scalar);

    /// <summary><c>REGEXP_INSTR</c>.</summary>
    public static readonly BuiltInFunction RegexpInstr = new("regexp_instr", FunctionForm.Scalar);

    /// <summary><c>REGEXP_COUNT</c>.</summary>
    public static readonly BuiltInFunction RegexpCount = new("regexp_count", FunctionForm.Scalar);

    /// <summary><c>FORMAT</c>.</summary>
    public static readonly BuiltInFunction Format = new("format", FunctionForm.Scalar);

    /// <summary><c>PARSE</c>.</summary>
    public static readonly BuiltInFunction Parse = new("parse", FunctionForm.Scalar);

    /// <summary><c>TRY_PARSE</c>.</summary>
    public static readonly BuiltInFunction TryParse = new("try_parse", FunctionForm.Scalar);

    /// <summary><c>RAND</c>.</summary>
    public static readonly BuiltInFunction Rand = new("rand", FunctionForm.Scalar);

    /// <summary><c>CHECKSUM</c>.</summary>
    public static readonly BuiltInFunction Checksum = new("checksum", FunctionForm.Scalar);

    /// <summary><c>BINARY_CHECKSUM</c>.</summary>
    public static readonly BuiltInFunction BinaryChecksum = new("binary_checksum", FunctionForm.Scalar);

    /// <summary><c>ISNUMERIC</c>.</summary>
    public static readonly BuiltInFunction IsNumeric = new("isnumeric", FunctionForm.Scalar);

    /// <summary><c>JSON_PATH_EXISTS</c>.</summary>
    public static readonly BuiltInFunction JsonPathExists = new("json_path_exists", FunctionForm.Scalar);

    /// <summary><c>JSON_MODIFY</c>.</summary>
    public static readonly BuiltInFunction JsonModify = new("json_modify", FunctionForm.Scalar);

    /// <summary><c>UNISTR</c>.</summary>
    public static readonly BuiltInFunction Unistr = new("unistr", FunctionForm.Scalar);

    /// <summary><c>EDIT_DISTANCE</c>.</summary>
    public static readonly BuiltInFunction EditDistance = new("edit_distance", FunctionForm.Scalar);

    /// <summary><c>EDIT_DISTANCE_SIMILARITY</c>.</summary>
    public static readonly BuiltInFunction EditDistanceSimilarity = new("edit_distance_similarity", FunctionForm.Scalar);

    /// <summary><c>JARO_WINKLER_DISTANCE</c>.</summary>
    public static readonly BuiltInFunction JaroWinklerDistance = new("jaro_winkler_distance", FunctionForm.Scalar);

    /// <summary><c>JARO_WINKLER_SIMILARITY</c>.</summary>
    public static readonly BuiltInFunction JaroWinklerSimilarity = new("jaro_winkler_similarity", FunctionForm.Scalar);

    /// <summary><c>VECTOR_DISTANCE</c>.</summary>
    public static readonly BuiltInFunction VectorDistance = new("vector_distance", FunctionForm.Scalar);

    /// <summary><c>VECTOR_NORM</c>.</summary>
    public static readonly BuiltInFunction VectorNorm = new("vector_norm", FunctionForm.Scalar);

    /// <summary><c>VECTOR_NORMALIZE</c>.</summary>
    public static readonly BuiltInFunction VectorNormalize = new("vector_normalize", FunctionForm.Scalar);

    /// <summary><c>VECTORPROPERTY</c>.</summary>
    public static readonly BuiltInFunction VectorProperty = new("vectorproperty", FunctionForm.Scalar);

    /// <summary><c>AI_GENERATE_EMBEDDINGS</c>, which ScriptDom parses as syntax of its own.</summary>
    public static readonly BuiltInFunction AiGenerateEmbeddings = new("ai_generate_embeddings", FunctionForm.Scalar);

    /// <summary><c>OBJECT_ID_FROM_NODE_ID</c>.</summary>
    public static readonly BuiltInFunction ObjectIdFromNodeId = new("object_id_from_node_id", FunctionForm.Scalar);

    /// <summary><c>OBJECT_ID_FROM_EDGE_ID</c>.</summary>
    public static readonly BuiltInFunction ObjectIdFromEdgeId = new("object_id_from_edge_id", FunctionForm.Scalar);

    /// <summary><c>GRAPH_ID_FROM_NODE_ID</c>.</summary>
    public static readonly BuiltInFunction GraphIdFromNodeId = new("graph_id_from_node_id", FunctionForm.Scalar);

    /// <summary><c>GRAPH_ID_FROM_EDGE_ID</c>.</summary>
    public static readonly BuiltInFunction GraphIdFromEdgeId = new("graph_id_from_edge_id", FunctionForm.Scalar);

    /// <summary><c>NODE_ID_FROM_PARTS</c>.</summary>
    public static readonly BuiltInFunction NodeIdFromParts = new("node_id_from_parts", FunctionForm.Scalar);

    /// <summary><c>EDGE_ID_FROM_PARTS</c>.</summary>
    public static readonly BuiltInFunction EdgeIdFromParts = new("edge_id_from_parts", FunctionForm.Scalar);

    /// <summary><c>LEFT_SHIFT</c>.</summary>
    public static readonly BuiltInFunction LeftShift = new("left_shift", FunctionForm.Scalar);

    /// <summary><c>RIGHT_SHIFT</c>.</summary>
    public static readonly BuiltInFunction RightShift = new("right_shift", FunctionForm.Scalar);

    /// <summary><c>BIT_COUNT</c>.</summary>
    public static readonly BuiltInFunction BitCount = new("bit_count", FunctionForm.Scalar);

    /// <summary><c>GET_BIT</c>.</summary>
    public static readonly BuiltInFunction GetBit = new("get_bit", FunctionForm.Scalar);

    /// <summary><c>SET_BIT</c>.</summary>
    public static readonly BuiltInFunction SetBit = new("set_bit", FunctionForm.Scalar);

    /// <summary><c>COLLATIONPROPERTY</c>.</summary>
    public static readonly BuiltInFunction CollationProperty = new("collationproperty", FunctionForm.Scalar);

    /// <summary><c>TERTIARY_WEIGHTS</c>.</summary>
    public static readonly BuiltInFunction TertiaryWeights = new("tertiary_weights", FunctionForm.Scalar);

    /// <summary><c>BASE64_ENCODE</c>.</summary>
    public static readonly BuiltInFunction Base64Encode = new("base64_encode", FunctionForm.Scalar);

    /// <summary><c>BASE64_DECODE</c>.</summary>
    public static readonly BuiltInFunction Base64Decode = new("base64_decode", FunctionForm.Scalar);

    /// <summary><c>CURRENT_DATE</c>, a call without parentheses.</summary>
    public static readonly BuiltInFunction CurrentDate = new("current_date", FunctionForm.Scalar);

    /// <summary><c>CURRENT_TIMEZONE</c>.</summary>
    public static readonly BuiltInFunction CurrentTimeZone = new("current_timezone", FunctionForm.Scalar);

    /// <summary><c>CURRENT_TIMEZONE_ID</c>.</summary>
    public static readonly BuiltInFunction CurrentTimeZoneId = new("current_timezone_id", FunctionForm.Scalar);

    /// <summary><c>JSON_CONTAINS</c>.</summary>
    public static readonly BuiltInFunction JsonContains = new("json_contains", FunctionForm.Scalar);

    /// <summary><c>REGEXP_LIKE</c>, a condition, which is never a value.</summary>
    public static readonly BuiltInFunction RegexpLike = new("regexp_like", FunctionForm.Scalar);

    /// <summary>Every one, in the order above.</summary>
    public static IReadOnlyList<BuiltInFunction> All { get; } = [DateDiff, DateDiffBig, DateAdd, DatePart, Year, Month, Day, DateName, EndOfMonth, DateFromParts, DateTimeFromParts, SmallDateTimeFromParts, DateTime2FromParts, TimeFromParts, DateTimeOffsetFromParts, DateTruncate, DateBucket, SwitchOffset, ToDateTimeOffset, AtTimeZone, IsDate, GetDate, GetUtcDate, SysDateTime, SysUtcDateTime, SysDateTimeOffset, CurrentTimestamp, LTrim, RTrim, Trim, Upper, Lower, Substring, Left, Right, Len, DataLength, Replace, StringEscape, FormatMessage, Concat, ConcatWithSeparator, Ascii, Unicode, CharOf, CharIndex, PatIndex, Replicate, Space, Reverse, Stuff, QuoteName, Str, Translate, Soundex, Difference, Round, Floor, Ceiling, Abs, Sign, Power, Square, Sqrt, Exp, Log, Log10, Sin, Cos, Tan, Cot, Asin, Acos, Atan, Atn2, Degrees, Radians, Pi, Cast, Convert, TryCast, TryConvert, IsNull, Coalesce, NullIf, Iif, Choose, Greatest, Least, JsonValue, JsonQuery, JsonObject, JsonArray, IsJson, NewId, HashBytes, Compress, Decompress, ParseName, DbName, RowCount, RowCountBig, TranCount, TransactionState, Error, ScopeIdentity, Identity, ErrorMessage, ErrorNumber, ErrorSeverity, ErrorState, ErrorLine, ErrorProcedure, IdentCurrent, UserName, NextValueFor, Spid, ProcId, NestLevel, Options, TextSize, LockTimeout, MaxConnections, MaxPrecision, LangId, Dbts, RemServer, MinActiveRowversion, HostId, CurrentRequestId, AppName, HostName, CurrentTransactionId, Version, Language, ServerName, ServiceName, Connections, CpuBusy, Idle, IoBusy, PackReceived, PackSent, PacketErrors, TotalErrors, TotalRead, TotalWrite, TimeTicks, PublishingServerName, GetFilestreamTransactionContext, Partition, IdentityColumn, TextPtr, TextValid, CurrentUser, SessionUser, SystemUser, User, SuserId, SuserSid, SuserName, SuserSname, OriginalLogin, ContextInfo, GetAnsiNull, SessionContext, ConnectionProperty, SessionProperty, NewSequentialId, NcharOf, FetchStatus, CursorRows, CursorStatus, DateFirst, Updated, ColumnsUpdated, EventData, TriggerNestLevel, IdentSeed, IdentIncr, SqlVariantProperty, ObjectId, ObjectName, ObjectSchemaName, SchemaId, SchemaName, DbId, OriginalDbName, TypeId, TypeName, ColName, ColLength, IndexCol, DatabasePrincipalId, ObjectDefinition, StatsDate, FileId, FileIdExtended, FileName, FileGroupId, FileGroupName, FileProperty, FileGroupProperty, AppLockMode, AppLockTest, ObjectProperty, ObjectPropertyExtended, ColumnProperty, TypeProperty, IndexProperty, IndexKeyProperty, DatabasePropertyExtended, ServerProperty, AssemblyProperty, FullTextCatalogProperty, FullTextServiceProperty, IsMember, IsRoleMember, IsSrvRoleMember, HasPermsByName, HasDbAccess, Permissions, UserId, PwdEncrypt, PwdCompare, LoginProperty, KeyId, KeyGuid, KeyName, CertId, AsymmetricKeyId, CertProperty, AsymmetricKeyProperty, SymmetricKeyProperty, CertEncoded, CertPrivateKey, EncryptByKey, DecryptByKey, EncryptByPassPhrase, DecryptByPassPhrase, EncryptByAsymmetricKey, DecryptByAsymmetricKey, EncryptByCert, DecryptByCert, DecryptByKeyAutoCert, DecryptByKeyAutoAsymmetricKey, SignByCert, SignByAsymmetricKey, VerifySignedByCert, VerifySignedByAsymmetricKey, IsObjectSigned, CryptGenRandom, RegexpReplace, RegexpSubstr, RegexpInstr, RegexpCount, Format, Parse, TryParse, Rand, Checksum, BinaryChecksum, IsNumeric, JsonPathExists, JsonModify, Unistr, EditDistance, EditDistanceSimilarity, JaroWinklerDistance, JaroWinklerSimilarity, VectorDistance, VectorNorm, VectorNormalize, VectorProperty, AiGenerateEmbeddings, ObjectIdFromNodeId, ObjectIdFromEdgeId, GraphIdFromNodeId, GraphIdFromEdgeId, NodeIdFromParts, EdgeIdFromParts, LeftShift, RightShift, BitCount, GetBit, SetBit, CollationProperty, TertiaryWeights, Base64Encode, Base64Decode, CurrentDate, CurrentTimeZone, CurrentTimeZoneId, JsonContains, RegexpLike];
}
