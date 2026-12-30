using Haruspex.Ir;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// The system rowsets, sys.fn_my_permissions, sys.fn_builtin_permissions, sys.fn_get_audit_file and sys.fn_virtualfilestats, in FROM.
// docs/built-in-functions.md ("The system rowsets") gives the rules and the observations they rest on
// (FunctionObservationTests.SecurityRowsets.cs, FunctionObservationTests.ServerAndStorage.cs).
internal sealed partial class Typer
{
    /// <summary>
    /// A system rowset in FROM, a join or APPLY. The two permission rowsets give fixed columns, each never null: the server
    /// describes each as nullable, but no row holds NULL for any class, securable or caller, "none" being <c>''</c> (observed:
    /// Fn_my_permissions_is_never_null_for_any_class_securable_or_caller, Fn_builtin_permissions_is_never_null_for_any_class,
    /// The_permission_rowsets_have_fixed_columns_whatever_the_level_or_the_databases_collation). What the arguments hold changes
    /// which rows come, never the columns, and one the server can't read is an error, which describes nothing; so they are read
    /// only for what they make unknown. <c>fn_get_audit_file</c> is unknown: its columns and their types depend on the server's
    /// version, which a project doesn't record (Fn_get_audit_file_gives_the_columns_of_the_servers_version_whatever_the_level). <c>fn_virtualfilestats</c> gives
    /// its twelve fixed columns, which the server describes as never null and none was in any row
    /// (Fn_virtualfilestats_gives_twelve_columns_never_null_for_every_kind_of_file_it_has_a_row_for).
    /// </summary>
    /// <param name="symbol">The call, bound.</param>
    /// <param name="scope">The scope its arguments are read in.</param>
    private LocalRelationValues SystemRowset(SystemRowsetCall symbol, ReadScope scope)
    {
        var call = symbol.Syntax;
        var at = At(call);
        var name = "sys." + symbol.Function.Name;
        LocalRelationValues Fails(string detail) => LocalRelationValues.Unknown(Unsupported(IrUnknownReason.UnsupportedSource, $"{Text(call)}: {detail}", at));

        if (symbol.Function == RowsetFunctions.FnGetAuditFile)
            return Fails($"the columns of {name} and their types depend on the version of SQL Server, which the project doesn't record.");
        if (call.Columns.Count > 0)
            return Fails("a table-valued function cannot have a column alias (317).");
        var arity = symbol.Function == RowsetFunctions.FnBuiltinPermissions ? 1 : 2;
        if (call.Parameters.Count != arity)
            return Fails($"{name} takes {(arity == 2 ? "two arguments" : "one argument")}.");

        var (_, unknown) = Arguments(call.Parameters.Where(p => Strip(p) is not DefaultLiteral), scope);
        if (unknown is not null)
            return LocalRelationValues.Unknown((UnknownShape)unknown.Shape);

        if (symbol.Function == RowsetFunctions.FnVirtualFileStats)
        {
            var id = Typed(ScalarType.Of(BuiltInType.SmallInt), [], call);
            var count = Typed(ScalarType.Of(BuiltInType.BigInt), [], call);
            var handle = Typed(new ScalarType(BuiltInType.VarBinary, 8), [], call);
            return new LocalRelationValues(symbol.Columns, [id, id, .. Enumerable.Repeat(count, 9), handle], null);
        }

        var sysname = Typed(new ScalarType(BuiltInType.NVarChar, 128), [], call);
        var permission = Typed(new ScalarType(BuiltInType.NVarChar, 60), [], call);
        return symbol.Function == RowsetFunctions.FnMyPermissions
            ? new LocalRelationValues(symbol.Columns, [sysname, sysname, permission], null)
            : new LocalRelationValues(symbol.Columns, [permission, permission, Typed(new ScalarType(BuiltInType.VarChar, 4), [], call), permission, permission, permission], null);
    }
}
