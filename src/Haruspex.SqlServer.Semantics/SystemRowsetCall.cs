using Haruspex.Collections;
using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// A call in FROM of one of the server's own table functions, <c>sys.fn_my_permissions(NULL, N'DATABASE') AS p</c>,
/// <c>sys.fn_builtin_permissions(DEFAULT)</c>, <c>sys.fn_get_audit_file(@files, DEFAULT, DEFAULT)</c> or
/// <c>sys.fn_virtualfilestats(DB_ID(), NULL)</c>, with <c>sys.</c> or without a schema. Without one it is still the server's own, whatever function of that name the project defines in
/// <c>dbo</c> or the caller's schema (observed: A_bare_fn_name_is_the_system_rowset_whatever_the_project_defines,
/// Fn_virtualfilestats_is_the_servers_own_without_a_schema_and_is_there_at_every_compatibility_level). Each has fixed columns but
/// <c>fn_get_audit_file</c>, whose columns depend on the server's version, so they are not listed.
/// </summary>
/// <param name="Syntax">The call.</param>
/// <param name="Arguments">The scope its arguments are read in.</param>
/// <param name="Function">Which of the four it calls.</param>
public sealed record SystemRowsetCall(SchemaObjectFunctionTableReference Syntax, QueryScope Arguments, BuiltInFunction Function)
    : RelationSymbol(Syntax?.Alias?.Value ?? Syntax?.SchemaObject.BaseIdentifier.Value ?? "", ColumnsOf(Function))
{
    /// <summary>
    /// The system rowset a name in FROM calls: <c>sys.</c> and one of the four, or one of the four alone; null for any
    /// other, a name with a database or server among them, which is not modelled. Where the collation isn't known, <c>SYS.</c> counts as well, though a
    /// project may have such a schema where case tells names apart (<see cref="IsSurelySystems"/>).
    /// </summary>
    /// <param name="name">The name.</param>
    /// <param name="names">How the database compares names.</param>
    public static BuiltInFunction? Called(SchemaObjectName name, NameComparison names)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(names);
        var system = name.ServerIdentifier is null && name.DatabaseIdentifier is null
            && (name.SchemaIdentifier is null || names.Compare("sys", name.SchemaIdentifier.Value) != NameMatch.Different);
        return system && BuiltInFunctions.Named(name.BaseIdentifier.Value, FunctionForm.Rowset) is { } function && names.May(function.Name, name.BaseIdentifier.Value)
            && (function == RowsetFunctions.FnMyPermissions || function == RowsetFunctions.FnBuiltinPermissions || function == RowsetFunctions.FnGetAuditFile
                || function == RowsetFunctions.FnVirtualFileStats)
            ? function
            : null;
    }

    /// <summary>
    /// Whether a name <see cref="Called"/> takes for a system rowset's is surely one: its own name surely is, and it has no schema, or surely the system's.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <param name="names">How the database compares names.</param>
    public static bool IsSurelySystems(SchemaObjectName name, NameComparison names)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(names);
        return BuiltInFunctions.Named(name.BaseIdentifier.Value, FunctionForm.Rowset) is { } function && names.Is(function.Name, name.BaseIdentifier.Value)
            && (name.SchemaIdentifier is not { Value: var schema } || SystemViews.IsSystemSchema(schema, names));
    }

    private static EquatableArray<string>? ColumnsOf(BuiltInFunction? function) =>
        function == RowsetFunctions.FnMyPermissions ? ["entity_name", "subentity_name", "permission_name"]
        : function == RowsetFunctions.FnBuiltinPermissions ? ["class_desc", "permission_name", "type", "covering_permission_name", "parent_class_desc", "parent_covering_permission_name"]
        : function == RowsetFunctions.FnVirtualFileStats ?
            [
                "DbId", "FileId", "TimeStamp", "NumberReads", "BytesRead", "IoStallReadMS", "NumberWrites", "BytesWritten", "IoStallWriteMS",
                "IoStallMS", "BytesOnDisk", "FileHandle",
            ]
        : null;
}
