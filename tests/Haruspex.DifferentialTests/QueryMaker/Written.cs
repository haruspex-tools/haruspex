namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>
/// What the maker writes: the kinds of statement, clause and expression, the functions, and the types of a column or value by where they
/// stand. <see cref="Generator.Procedure"/> holds each procedure to it, with its schema, and <see cref="Batch"/> each smaller case the
/// shrinker tries, before a server is sent either. A form added to the maker is added here.
/// </summary>
/// <remarks>A statement is held by the place it stands in too: a schema's script, a procedure, a procedure that one calls, or a string that one runs.</remarks>
internal static partial class Written
{
    // ScriptDom's names for the parts of a script.
    private static readonly HashSet<string> Kinds = new(StringComparer.Ordinal)
    {
        "AssignmentSetClause", "AtTimeZoneCall", "BinaryExpression", "BinaryLiteral", "BinaryQueryExpression", "BooleanBinaryExpression",
        "BooleanComparisonExpression", "BooleanIsNullExpression", "BooleanNotExpression", "BooleanParenthesisExpression",
        "BooleanTernaryExpression", "BrowseForClause", "CastCall", "CheckConstraintDefinition", "CoalesceExpression", "ColumnDefinition",
        "ColumnDefinitionBase", "ColumnReferenceExpression", "ColumnWithSortOrder", "CommonTableExpression", "CompositeGroupingSpecification",
        "ConvertCall", "CubeGroupingSpecification", "DeclareTableVariableBody", "DeclareVariableElement", "DefaultConstraintDefinition",
        "DeleteMergeAction", "DeleteSpecification", "DistinctPredicate", "ExecutableProcedureReference", "ExecutableStringList",
        "ExecuteInsertSource", "ExecuteParameter", "ExecuteSpecification", "ExistsPredicate", "ExpressionGroupingSpecification",
        "ExpressionWithSortOrder", "ForeignKeyConstraintDefinition", "FromClause", "FunctionCall", "GlobalFunctionTableReference",
        "GlobalVariableExpression", "GrandTotalGroupingSpecification", "GroupByClause", "GroupingSetsGroupingSpecification", "HavingClause",
        "IIfCall", "Identifier", "IdentifierLiteral", "IdentifierOrValueExpression", "IdentityOptions", "InPredicate", "InlineDerivedTable",
        "InlineResultSetDefinition", "InsertMergeAction", "InsertSpecification", "IntegerLiteral", "JoinParenthesisTableReference",
        "JsonForClause", "JsonForClauseOption", "JsonKeyValue", "LeftFunctionCall", "LikePredicate", "MaxLiteral", "MergeActionClause",
        "MergeSpecification", "MoneyLiteral", "MultiPartIdentifier", "NamedTableReference", "NullIfExpression", "NullLiteral",
        "NullableConstraintDefinition", "NumericLiteral", "OffsetClause", "OpenJsonTableReference", "OrderByClause", "OutputClause", "OverClause",
        "ParameterlessCall", "ParenthesisExpression", "ParseCall", "PivotedTableReference", "ProcedureParameter", "ProcedureReference",
        "ProcedureReferenceName", "QualifiedJoin", "QueryDerivedTable", "QueryParenthesisExpression", "QuerySpecification", "RealLiteral",
        "RegexpLikePredicate", "ResultColumnDefinition", "ResultSetsExecuteOption", "RightFunctionCall", "RollupGroupingSpecification",
        "RowValue", "ScalarSubquery", "SchemaDeclarationItemOpenjson", "SchemaObjectName", "SearchedCaseExpression", "SearchedWhenClause",
        "SelectInsertSource", "SelectScalarExpression", "SelectStarExpression", "SimpleCaseExpression", "SimpleWhenClause",
        "SqlDataTypeReference", "StatementList", "StringLiteral", "SubqueryComparisonPredicate", "TSqlBatch", "TSqlScript", "TableDefinition",
        "TopRowFilter", "TryCastCall", "TryConvertCall", "TryParseCall", "UnaryExpression", "UniqueConstraintDefinition",
        "UnpivotedTableReference", "UnqualifiedJoin", "UpdateMergeAction", "UpdateSpecification", "ValuesInsertSource", "VariableReference",
        "VariableTableReference", "WhereClause", "WindowDelimiter", "WindowFrameClause", "WithCtesAndXmlNamespaces", "WithinGroupClause",
        "XmlForClause", "XmlForClauseOption", "XmlNamespaces", "XmlNamespacesAliasElement",
    };

    private static readonly HashSet<string> InSchema = new(StringComparer.Ordinal)
    {
        "AlterTableAddTableElementStatement", "AlterTableConstraintModificationStatement", "CreateIndexStatement", "CreateProcedureStatement",
        "CreateSchemaStatement", "CreateTableStatement",
    };

    private static readonly HashSet<string> InProcedure = new(StringComparer.Ordinal)
    {
        "BeginEndBlockStatement", "CreateTableStatement", "DeclareTableVariableStatement", "DeclareVariableStatement", "DeleteStatement", "ExecuteStatement",
        "IfStatement", "InsertStatement", "MergeStatement", "PredicateSetStatement", "ReturnStatement", "SelectStatement", "UpdateStatement",
    };

    private static readonly HashSet<string> InCalled = new(StringComparer.Ordinal) { "BeginEndBlockStatement", "IfStatement", "PredicateSetStatement", "SelectStatement" };

    private static readonly HashSet<string> InString = new(StringComparer.Ordinal) { "SelectStatement" };

    private static readonly HashSet<string> CalledFunctions = new(StringComparer.OrdinalIgnoreCase)
    {
        "ABS", "ACOS", "APPLOCK_MODE", "APPLOCK_TEST", "APPROX_PERCENTILE_CONT", "APPROX_PERCENTILE_DISC", "APP_NAME", "ASCII", "ASIN",
        "ASSEMBLYPROPERTY", "ASYMKEY_ID", "ATAN", "ATN2", "AVG", "BASE64_DECODE", "BASE64_ENCODE", "BINARY_CHECKSUM", "BIT_COUNT", "CEILING",
        "CERTENCODED", "CERT_ID", "CHAR", "CHARINDEX", "CHECKSUM", "CHECKSUM_AGG", "CHOOSE", "COLLATIONPROPERTY", "COLUMNPROPERTY", "COL_LENGTH",
        "COL_NAME", "COMPRESS", "CONCAT", "CONCAT_WS", "CONNECTIONPROPERTY", "CONTEXT_INFO", "COS", "COT", "COUNT", "COUNT_BIG",
        "CRYPT_GEN_RANDOM", "CUME_DIST", "CURRENT_REQUEST_ID", "CURRENT_TIMEZONE", "CURRENT_TIMEZONE_ID", "CURRENT_TRANSACTION_ID",
        "CURSOR_STATUS", "DATABASEPROPERTYEX", "DATABASE_PRINCIPAL_ID", "DATALENGTH", "DATEADD", "DATEDIFF", "DATEDIFF_BIG", "DATEFROMPARTS",
        "DATENAME", "DATEPART", "DATETIME2FROMPARTS", "DATETIMEFROMPARTS", "DATETIMEOFFSETFROMPARTS", "DATETRUNC", "DATE_BUCKET", "DAY", "DB_ID",
        "DB_NAME", "DECOMPRESS", "DECRYPTBYASYMKEY", "DECRYPTBYCERT", "DECRYPTBYKEY", "DECRYPTBYPASSPHRASE", "DEGREES", "DENSE_RANK",
        "DIFFERENCE", "ENCRYPTBYASYMKEY", "ENCRYPTBYCERT", "ENCRYPTBYKEY", "ENCRYPTBYPASSPHRASE", "EOMONTH", "ERROR_LINE", "ERROR_MESSAGE",
        "ERROR_NUMBER", "ERROR_PROCEDURE", "ERROR_SEVERITY", "ERROR_STATE", "EXP", "FILEGROUPPROPERTY", "FILEGROUP_ID", "FILEGROUP_NAME",
        "FILEPROPERTY", "FILE_ID", "FILE_IDEX", "FILE_NAME", "FIRST_VALUE", "FLOOR", "FORMAT", "FORMATMESSAGE", "FULLTEXTCATALOGPROPERTY",
        "FULLTEXTSERVICEPROPERTY", "GETANSINULL", "GETDATE", "GETUTCDATE", "GET_BIT", "GREATEST", "GROUPING", "GROUPING_ID", "HASHBYTES",
        "HAS_DBACCESS", "HAS_PERMS_BY_NAME", "IDENT_CURRENT", "IDENT_INCR", "IDENT_SEED", "INDEXKEY_PROPERTY", "INDEXPROPERTY", "INDEX_COL",
        "ISDATE", "ISJSON", "ISNULL", "ISNUMERIC", "IS_MEMBER", "IS_OBJECTSIGNED", "IS_ROLEMEMBER", "IS_SRVROLEMEMBER", "JSON_ARRAY",
        "JSON_ARRAYAGG", "JSON_OBJECT", "JSON_OBJECTAGG", "JSON_PATH_EXISTS", "JSON_QUERY", "JSON_VALUE", "KEY_GUID", "KEY_ID", "KEY_NAME", "LAG",
        "LAST_VALUE", "LEAD", "LEAST", "LEFT_SHIFT", "LEN", "LOG", "LOG10", "LOGINPROPERTY", "LOWER", "LTRIM", "MAX", "MIN",
        "MIN_ACTIVE_ROWVERSION", "MONTH", "NCHAR", "NEWID", "NTILE", "OBJECTPROPERTY", "OBJECTPROPERTYEX", "OBJECT_DEFINITION", "OBJECT_ID",
        "OBJECT_NAME", "OBJECT_SCHEMA_NAME", "ORIGINAL_DB_NAME", "PARSENAME", "PATINDEX", "PERCENTILE_CONT", "PERCENTILE_DISC", "PERCENT_RANK",
        "PERMISSIONS", "PI", "POWER", "PRODUCT", "PWDCOMPARE", "PWDENCRYPT", "QUOTENAME", "RADIANS", "RAND", "RANK", "REGEXP_COUNT",
        "REGEXP_INSTR", "REGEXP_REPLACE", "REGEXP_SUBSTR", "REPLACE", "REPLICATE", "REVERSE", "RIGHT_SHIFT", "ROUND", "ROWCOUNT_BIG",
        "ROW_NUMBER", "RTRIM", "SCHEMA_ID", "SCHEMA_NAME", "SCOPE_IDENTITY", "SERVERPROPERTY", "SESSIONPROPERTY", "SESSION_CONTEXT", "SET_BIT",
        "SIGN", "SIN", "SMALLDATETIMEFROMPARTS", "SOUNDEX", "SPACE", "SQL_VARIANT_PROPERTY", "SQRT", "SQUARE", "STATS_DATE", "STDEV", "STDEVP",
        "STR", "STRING_AGG", "STRING_ESCAPE", "STUFF", "SUBSTRING", "SUM", "SUSER_ID", "SUSER_NAME", "SUSER_SID", "SUSER_SNAME", "SWITCHOFFSET",
        "SYSDATETIME", "SYSDATETIMEOFFSET", "SYSUTCDATETIME", "TAN", "TIMEFROMPARTS", "TODATETIMEOFFSET", "TRANSLATE", "TRIGGER_NESTLEVEL",
        "TRIM", "TYPEPROPERTY", "TYPE_ID", "TYPE_NAME", "UNICODE", "UNISTR", "UPPER", "USER_ID", "USER_NAME", "VAR", "VARP", "XACT_STATE", "YEAR",
    };

    private static readonly HashSet<string> Rowsets = new(StringComparer.OrdinalIgnoreCase) { "GENERATE_SERIES", "REGEXP_MATCHES", "REGEXP_SPLIT_TO_TABLE", "STRING_SPLIT" };

    private static readonly HashSet<string> Globals = new(StringComparer.OrdinalIgnoreCase)
    {
        "@@CONNECTIONS", "@@CPU_BUSY", "@@CURSOR_ROWS", "@@DATEFIRST", "@@DBTS", "@@ERROR", "@@FETCH_STATUS", "@@IDENTITY", "@@IDLE", "@@IO_BUSY",
        "@@LANGID", "@@LANGUAGE", "@@LOCK_TIMEOUT", "@@MAX_CONNECTIONS", "@@MAX_PRECISION", "@@NESTLEVEL", "@@OPTIONS", "@@PACKET_ERRORS",
        "@@PACK_RECEIVED", "@@PACK_SENT", "@@PROCID", "@@ROWCOUNT", "@@SERVICENAME", "@@SPID", "@@TEXTSIZE", "@@TIMETICKS", "@@TOTAL_ERRORS",
        "@@TOTAL_READ", "@@TOTAL_WRITE", "@@TRANCOUNT",
    };

    private static readonly HashSet<string> CastTo = new(StringComparer.OrdinalIgnoreCase)
    {
        "bigint", "binary", "bit", "char", "date", "datetime", "datetime2", "datetimeoffset", "decimal", "float", "int", "json", "money", "nchar",
        "numeric", "nvarchar", "real", "smalldatetime", "smallint", "smallmoney", "time", "tinyint", "uniqueidentifier", "varbinary", "varchar",
    };

    // What a JSON constructor RETURNING a type gives.
    private static readonly HashSet<string> Returned = new(StringComparer.OrdinalIgnoreCase) { "json" };

    private static readonly HashSet<string> OfParameter = new(StringComparer.OrdinalIgnoreCase)
    {
        "bigint", "bit", "date", "datetime2", "decimal", "float", "int", "nvarchar", "smallint", "uniqueidentifier", "varchar",
    };

    private static readonly HashSet<string> OfVariable = new(StringComparer.OrdinalIgnoreCase)
    {
        "bit", "date", "datetime2", "datetimeoffset", "decimal", "float", "int", "money", "nvarchar", "smallint", "time", "uniqueidentifier",
        "varbinary",
    };

    private static readonly HashSet<string> OfColumn = new(StringComparer.OrdinalIgnoreCase)
    {
        "bigint", "binary", "bit", "char", "date", "datetime", "datetime2", "datetimeoffset", "decimal", "float", "int", "json", "money", "nchar",
        "numeric", "nvarchar", "real", "smalldatetime", "smallint", "smallmoney", "time", "tinyint", "uniqueidentifier", "varbinary", "varchar",
    };

    private static readonly HashSet<string> OfOpenJson = new(StringComparer.OrdinalIgnoreCase) { "float", "int", "nvarchar" };

    // The types of WITH RESULT SETS, NULL and NOT NULL: a number or a date may be either.
    private static readonly HashSet<string> OfResultNull = new(StringComparer.OrdinalIgnoreCase)
    {
        "bigint", "bit", "date", "datetime2", "datetimeoffset", "decimal", "float", "json", "money", "nvarchar", "time", "uniqueidentifier",
        "varbinary",
    };

    private static readonly HashSet<string> OfResultNotNull = new(StringComparer.OrdinalIgnoreCase) { "bigint", "decimal", "float", "money", "date", "datetime2", "datetimeoffset" };
}
