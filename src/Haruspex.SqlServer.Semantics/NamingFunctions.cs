namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// Which of SQL Server's own functions take an object's name, or SQL, as a string: <c>OBJECT_ID(N'dbo.hive')</c> depends on the table, and nothing but the
/// string says so. Every function haruspex knows of is on one of two lists, and one on neither is taken to be one that does.
/// </summary>
/// <remarks>
/// <see cref="BuiltInFunctions"/> says what haruspex types and isn't every function there is, so it doesn't decide this. A test holds that each function of the
/// catalogue and each that Microsoft's reference lists (<c>tests/coverage/sql-server-2025-functions.txt</c>) is on one of these.
/// </remarks>
public static class NamingFunctions
{
    /// <summary>
    /// Those that take the name of an object, a type, an assembly or a cursor, or SQL, in a string, and which argument it is. <c>fn_cdc_get_min_lsn</c> has none: it takes a capture instance's name, which
    /// the source may not say the table of.
    /// </summary>
    private static readonly Dictionary<string, NamedArgument?> Naming = new(StringComparer.OrdinalIgnoreCase)
    {
        ["OBJECT_ID"] = NamedArgument.Object,
        ["COL_LENGTH"] = NamedArgument.Object,
        ["IDENT_CURRENT"] = NamedArgument.Object,
        ["IDENT_SEED"] = NamedArgument.Object,
        ["IDENT_INCR"] = NamedArgument.Object,
        ["INDEX_COL"] = NamedArgument.Object,
        ["TYPE_ID"] = NamedArgument.Type,
        ["TYPEPROPERTY"] = NamedArgument.Type,
        ["ASSEMBLYPROPERTY"] = NamedArgument.Assembly,
        ["CURSOR_STATUS"] = NamedArgument.Cursor,
        ["HAS_PERMS_BY_NAME"] = NamedArgument.Securable,
        ["fn_my_permissions"] = NamedArgument.Securable,
        ["dm_sql_referenced_entities"] = NamedArgument.Securable,
        ["dm_sql_referencing_entities"] = NamedArgument.Securable,
        ["fn_listextendedproperty"] = NamedArgument.Property,
        ["dm_exec_describe_first_result_set"] = NamedArgument.Text,
        ["fn_cdc_get_min_lsn"] = null,
    };

    /// <summary>
    /// Those that take neither. An object's <c>id</c> is no name: the call that gives it, such as <c>OBJECT_ID</c>, is what takes one.
    /// </summary>
    private static readonly HashSet<string> Others = new(StringComparer.OrdinalIgnoreCase)
    {
        // The functions of Microsoft's reference.
        "ABS", "ACOS", "AI_GENERATE_CHUNKS", "AI_GENERATE_EMBEDDINGS", "APPLOCK_MODE", "APPLOCK_TEST", "APPROX_COUNT_DISTINCT", "APPROX_PERCENTILE_CONT",
        "APPROX_PERCENTILE_DISC", "APP_NAME", "ASCII", "ASIN", "ASYMKEYPROPERTY", "ASYMKEY_ID", "ATAN", "ATN2", "AVG", "BASE64_DECODE", "BASE64_ENCODE",
        "BINARY_CHECKSUM", "BIT_COUNT", "CAST", "CEILING", "CERTENCODED", "CERTPRIVATEKEY", "CERTPROPERTY", "CERT_ID", "CHAR", "CHARINDEX", "CHECKSUM",
        "CHECKSUM_AGG", "CHOOSE", "COALESCE", "COLLATIONPROPERTY", "COLUMNPROPERTY", "COLUMNS_UPDATED", "COL_NAME", "COMPRESS", "CONCAT", "CONCAT_WS",
        "CONNECTIONPROPERTY", "CONTEXT_INFO", "CONVERT", "COS", "COT", "COUNT", "COUNT_BIG", "CRYPT_GEN_RANDOM", "CUME_DIST", "CURRENT_DATE",
        "CURRENT_REQUEST_ID", "CURRENT_TIMESTAMP", "CURRENT_TIMEZONE", "CURRENT_TIMEZONE_ID", "CURRENT_TRANSACTION_ID", "CURRENT_USER", "DATABASEPROPERTYEX",
        "DATABASE_PRINCIPAL_ID", "DATALENGTH", "DATEADD", "DATEDIFF", "DATEDIFF_BIG", "DATEFROMPARTS", "DATENAME", "DATEPART", "DATETIME2FROMPARTS",
        "DATETIMEFROMPARTS", "DATETIMEOFFSETFROMPARTS", "DATETRUNC", "DATE_BUCKET", "DAY", "DB_ID", "DB_NAME", "DECOMPRESS", "DECRYPTBYASYMKEY",
        "DECRYPTBYCERT", "DECRYPTBYKEY", "DECRYPTBYKEYAUTOASYMKEY", "DECRYPTBYKEYAUTOCERT", "DECRYPTBYPASSPHRASE", "DEGREES", "DENSE_RANK", "DIFFERENCE",
        "EDGE_ID_FROM_PARTS", "EDIT_DISTANCE", "EDIT_DISTANCE_SIMILARITY", "ENCRYPTBYASYMKEY", "ENCRYPTBYCERT", "ENCRYPTBYKEY", "ENCRYPTBYPASSPHRASE",
        "EOMONTH", "ERROR_LINE", "ERROR_MESSAGE", "ERROR_NUMBER", "ERROR_PROCEDURE", "ERROR_SEVERITY", "ERROR_STATE", "EVENTDATA", "EXP", "FILEGROUPPROPERTY",
        "FILEGROUP_ID", "FILEGROUP_NAME", "FILEPROPERTY", "FILE_ID", "FILE_IDEX", "FILE_NAME", "FIRST_VALUE", "FLOOR", "fn_builtin_permissions",
        "fn_get_audit_file", "fn_virtualfilestats", "FORMAT", "FORMATMESSAGE", "FULLTEXTCATALOGPROPERTY", "FULLTEXTSERVICEPROPERTY", "GENERATE_SERIES",
        "GETANSINULL", "GETDATE", "GETUTCDATE", "GET_BIT", "GET_FILESTREAM_TRANSACTION_CONTEXT", "GRAPH_ID_FROM_EDGE_ID", "GRAPH_ID_FROM_NODE_ID", "GREATEST",
        "GROUPING", "GROUPING_ID", "HASHBYTES", "HAS_DBACCESS", "HOST_ID", "HOST_NAME", "IDENTITY", "IIF", "INDEXKEY_PROPERTY", "INDEXPROPERTY", "ISDATE",
        "ISJSON", "ISNULL", "ISNUMERIC", "IS_MEMBER", "IS_OBJECTSIGNED", "IS_ROLEMEMBER", "IS_SRVROLEMEMBER", "JARO_WINKLER_DISTANCE",
        "JARO_WINKLER_SIMILARITY", "JSON_ARRAY", "JSON_ARRAYAGG", "JSON_CONTAINS", "JSON_MODIFY", "JSON_OBJECT", "JSON_OBJECTAGG", "JSON_PATH_EXISTS",
        "JSON_QUERY", "JSON_VALUE", "KEY_GUID", "KEY_ID", "KEY_NAME", "LAG", "LAST_VALUE", "LEAD", "LEAST", "LEFT", "LEFT_SHIFT", "LEN", "LOG", "LOG10",
        "LOGINPROPERTY", "LOWER", "LTRIM", "MAX", "MIN", "MIN_ACTIVE_ROWVERSION", "MONTH", "NCHAR", "NEWID", "NEWSEQUENTIALID", "NODE_ID_FROM_PARTS", "NTILE",
        "NULLIF", "OBJECTPROPERTY", "OBJECTPROPERTYEX", "OBJECT_DEFINITION", "OBJECT_ID_FROM_EDGE_ID", "OBJECT_ID_FROM_NODE_ID", "OBJECT_NAME",
        "OBJECT_SCHEMA_NAME", "OPENJSON", "ORIGINAL_DB_NAME", "ORIGINAL_LOGIN", "PARSE", "PARSENAME", "PATINDEX", "PERCENTILE_CONT", "PERCENTILE_DISC",
        "PERCENT_RANK", "PERMISSIONS", "PI", "POWER", "PRODUCT", "PUBLISHINGSERVERNAME", "PWDCOMPARE", "PWDENCRYPT", "QUOTENAME", "RADIANS", "RAND", "RANK",
        "REGEXP_COUNT", "REGEXP_INSTR", "REGEXP_LIKE", "REGEXP_MATCHES", "REGEXP_REPLACE", "REGEXP_SPLIT_TO_TABLE", "REGEXP_SUBSTR", "REPLACE", "REPLICATE",
        "REVERSE", "RIGHT", "RIGHT_SHIFT", "ROUND", "ROWCOUNT_BIG", "ROW_NUMBER", "RTRIM", "SCHEMA_ID", "SCHEMA_NAME", "SCOPE_IDENTITY", "SERVERPROPERTY",
        "SESSIONPROPERTY", "SESSION_CONTEXT", "SESSION_USER", "SET_BIT", "SIGN", "SIGNBYASYMKEY", "SIGNBYCERT", "SIN", "SMALLDATETIMEFROMPARTS", "SOUNDEX",
        "SPACE", "SQL_VARIANT_PROPERTY", "SQRT", "SQUARE", "STATS_DATE", "STDEV", "STDEVP", "STR", "STRING_AGG", "STRING_ESCAPE", "STRING_SPLIT", "STUFF",
        "SUBSTRING", "SUM", "SUSER_ID", "SUSER_NAME", "SUSER_SID", "SUSER_SNAME", "SWITCHOFFSET", "SYMKEYPROPERTY", "SYSDATETIME", "SYSDATETIMEOFFSET",
        "SYSTEM_USER", "SYSUTCDATETIME", "TAN", "TERTIARY_WEIGHTS", "TEXTPTR", "TEXTVALID", "TIMEFROMPARTS", "TODATETIMEOFFSET", "TRANSLATE",
        "TRIGGER_NESTLEVEL", "TRIM", "TRY_CAST", "TRY_CONVERT", "TRY_PARSE", "TYPE_NAME", "UNICODE", "UNISTR", "UPPER", "USER", "USER_ID", "USER_NAME", "VAR",
        "VARP", "VECTORPROPERTY", "VECTOR_DISTANCE", "VECTOR_NORM", "VECTOR_NORMALIZE", "VERIFYSIGNEDBYASYMKEY", "VERIFYSIGNEDBYCERT", "XACT_STATE", "YEAR",

        // The server's views and functions that take a handle, an id, a file or a value.
        // cspell:disable (the server's names)
        "dm_exec_sql_text", "dm_exec_query_plan", "dm_exec_text_query_plan", "dm_exec_query_plan_stats", "dm_exec_query_statistics_xml",
        "dm_exec_plan_attributes", "dm_exec_input_buffer", "dm_exec_cursors", "dm_exec_xml_handles", "dm_db_index_physical_stats",
        "dm_db_index_operational_stats", "dm_db_page_info", "dm_db_database_page_allocations", "dm_db_stats_properties", "dm_db_incremental_stats_properties",
        "dm_db_stats_histogram", "dm_db_missing_index_columns", "dm_io_virtual_file_stats", "dm_os_volume_stats", "dm_logpool_stats", "dm_db_log_info",
        "dm_db_log_stats", "dm_hadr_automatic_seeding", "fn_helpcollations", "fn_trace_gettable", "fn_trace_geteventinfo", "fn_trace_getfilterinfo",
        "fn_trace_getinfo", "fn_xe_file_target_read_file", "fn_dblog", "fn_dump_dblog", "fn_PhysLocCracker", "fn_PhysLocFormatter", "fn_varbintohexstr",
        "fn_varbintohexsubstring", "fn_hadr_backup_is_preferred_replica", "fn_hadr_is_primary_replica", "fn_cdc_get_max_lsn", "fn_cdc_map_time_to_lsn",
        "fn_cdc_map_lsn_to_time", "fn_cdc_increment_lsn", "fn_cdc_decrement_lsn", "fn_servershareddrives", "fn_virtualservernodes",
        "fn_check_object_signatures",

        // cspell:enable
    };

    /// <summary>Whether a call of <paramref name="function"/> may name an object in a string: it is known to, or it isn't known at all.</summary>
    /// <param name="function">The function's name, without a schema.</param>
    public static bool MayName(string function)
    {
        ArgumentNullException.ThrowIfNull(function);
        return Naming.ContainsKey(function) || !Others.Contains(function);
    }

    /// <summary>What the arguments of <paramref name="function"/> name; null for one that isn't known to name anything, or whose names can't be read.</summary>
    /// <param name="function">The function's name, without a schema.</param>
    internal static NamedArgument? ArgumentOf(string function) => Naming.GetValueOrDefault(function);

    /// <summary>Whether <paramref name="function"/> is on one of the two lists.</summary>
    /// <param name="function">The function's name, without a schema.</param>
    internal static bool IsListed(string function) => Naming.ContainsKey(function) || Others.Contains(function);
}
