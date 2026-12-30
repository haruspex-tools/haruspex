namespace Haruspex.SqlServer.Semantics;

/// <summary>The built-in functions that give rows, read in <c>FROM</c>, in the catalogue (<see cref="BuiltInFunctions"/>).</summary>
public static class RowsetFunctions
{
    /// <summary><c>GENERATE_SERIES</c>.</summary>
    public static readonly BuiltInFunction GenerateSeries = new("generate_series", FunctionForm.Rowset);

    /// <summary><c>OPENJSON</c>.</summary>
    public static readonly BuiltInFunction OpenJson = new("openjson", FunctionForm.Rowset);

    /// <summary><c>OPENXML</c>.</summary>
    public static readonly BuiltInFunction OpenXml = new("openxml", FunctionForm.Rowset);

    /// <summary><c>STRING_SPLIT</c>.</summary>
    public static readonly BuiltInFunction StringSplit = new("string_split", FunctionForm.Rowset);

    /// <summary><c>REGEXP_MATCHES</c>.</summary>
    public static readonly BuiltInFunction RegexpMatches = new("regexp_matches", FunctionForm.Rowset);

    /// <summary><c>REGEXP_SPLIT_TO_TABLE</c>.</summary>
    public static readonly BuiltInFunction RegexpSplitToTable = new("regexp_split_to_table", FunctionForm.Rowset);

    /// <summary><c>AI_GENERATE_CHUNKS</c>, which ScriptDom parses as syntax of its own.</summary>
    public static readonly BuiltInFunction AiGenerateChunks = new("ai_generate_chunks", FunctionForm.Rowset);

    /// <summary><c>sys.fn_my_permissions</c>, called with <c>sys.</c> or without a schema (<see cref="SystemRowsetCall"/>).</summary>
    public static readonly BuiltInFunction FnMyPermissions = new("fn_my_permissions", FunctionForm.Rowset);

    /// <summary><c>sys.fn_builtin_permissions</c>, called with <c>sys.</c> or without a schema (<see cref="SystemRowsetCall"/>).</summary>
    public static readonly BuiltInFunction FnBuiltinPermissions = new("fn_builtin_permissions", FunctionForm.Rowset);

    /// <summary><c>sys.fn_get_audit_file</c>, called with <c>sys.</c> or without a schema (<see cref="SystemRowsetCall"/>).</summary>
    public static readonly BuiltInFunction FnGetAuditFile = new("fn_get_audit_file", FunctionForm.Rowset);

    /// <summary><c>sys.fn_virtualfilestats</c>, called with <c>sys.</c> or without a schema (<see cref="SystemRowsetCall"/>).</summary>
    public static readonly BuiltInFunction FnVirtualFileStats = new("fn_virtualfilestats", FunctionForm.Rowset);

    /// <summary>
    /// The lowest compatibility level that finds <paramref name="function"/>; a lower one takes its name for an object that isn't there (208). Null for one that every level finds, or that isn't a rowset function
    /// (observed: <c>What_refuses_a_statement_that_reads_a_rowset_function_the_level_has_is_said</c>).
    /// </summary>
    /// <param name="function">A built-in function.</param>
    public static int? LevelOf(BuiltInFunction function) => function == StringSplit || function == OpenJson ? 130
        : function == GenerateSeries ? 160
        : function == RegexpMatches || function == RegexpSplitToTable ? 170
        : null;

    /// <summary>Every one, in the order above.</summary>
    public static IReadOnlyList<BuiltInFunction> All { get; } =
        [GenerateSeries, OpenJson, OpenXml, StringSplit, RegexpMatches, RegexpSplitToTable, AiGenerateChunks, FnMyPermissions, FnBuiltinPermissions, FnGetAuditFile, FnVirtualFileStats];
}
