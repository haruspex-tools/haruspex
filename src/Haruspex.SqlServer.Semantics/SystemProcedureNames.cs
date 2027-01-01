using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// What the arguments of SQL Server's own procedures name: <c>EXEC sp_recompile N'dbo.hive'</c> depends on the table, and nothing but the string says so. Any procedure that isn't listed may act on
/// anything.
/// </summary>
/// <remarks>
/// <see cref="SystemProcedures"/> says what a call returns. Each parameter's place is as the server lists it (observed: Each_listed_system_procedure_has_the_parameters_it_is_read_by). Why:
/// docs/decisions/0307-sql-in-a-string-is-read-where-it-is-run.md.
/// </remarks>
internal static class SystemProcedureNames
{
    private static readonly string[] Property = ["@level0type", "@level0name", "@level1type", "@level1name", "@level2type", "@level2name"];

    private static readonly Dictionary<string, ListedProcedure> Listed = new(StringComparer.OrdinalIgnoreCase)
    {
        ["sp_addextendedproperty"] = new(ArgumentNames.Property, ["@name", "@value", .. Property]),
        ["sp_updateextendedproperty"] = new(ArgumentNames.Property, ["@name", "@value", .. Property]),
        ["sp_dropextendedproperty"] = new(ArgumentNames.Property, ["@name", .. Property]),
        ["sp_recompile"] = new(ArgumentNames.Names, ["@objname"]) { RaisesEvent = false },
        ["sp_refreshview"] = new(ArgumentNames.Names, ["@viewname"]) { RaisesEvent = false },
        ["sp_refreshsqlmodule"] = new(ArgumentNames.NamesModule, ["@name", "@namespace"]) { RaisesEvent = false },
        ["sp_help"] = new(ArgumentNames.NamesObjectOrType, ["@objname"]) { RaisesEvent = false },
        ["sp_helptext"] = new(ArgumentNames.Names, ["@objname", "@columnname"]) { RaisesEvent = false },
        ["sp_depends"] = new(ArgumentNames.Names, ["@objname"]) { RaisesEvent = false },
        ["sp_spaceused"] = new(ArgumentNames.Names, ["@objname", "@updateusage", "@mode", "@oneresultset", "@include_total_xtp_storage"]) { RaisesEvent = false },
        ["sp_columns"] = new(ArgumentNames.Columns, ["@table_name", "@table_owner", "@table_qualifier", "@column_name", "@ODBCVer"]) { RaisesEvent = false },
        ["sp_rename"] = new(ArgumentNames.Renames, ["@objname", "@newname", "@objtype"]),
        ["sp_changeobjectowner"] = new(ArgumentNames.Renames, ["@objname", "@newowner"]),
        ["sp_settriggerorder"] = new(ArgumentNames.Trigger, ["@triggername", "@order", "@stmttype", "@namespace"]),
        ["sp_bindefault"] = new(ArgumentNames.Binds, ["@defname", "@objname", "@futureonly"]),
        ["sp_bindrule"] = new(ArgumentNames.Binds, ["@rulename", "@objname", "@futureonly"]),
        ["sp_unbindefault"] = new(ArgumentNames.Unbinds, ["@objname", "@futureonly"]),
        ["sp_unbindrule"] = new(ArgumentNames.Unbinds, ["@objname", "@futureonly"]),
        ["sp_tableoption"] = new(ArgumentNames.Changes, ["@TableNamePattern", "@OptionName", "@OptionValue"]),
        ["sp_procoption"] = new(ArgumentNames.Changes, ["@ProcName", "@OptionName", "@OptionValue"]),
        ["sp_addtype"] = new(ArgumentNames.MakesType, ["@typename", "@phystype", "@nulltype", "@owner"]),
        ["sp_droptype"] = new(ArgumentNames.DropsType, ["@typename"]),
        ["sp_getapplock"] = Nothing,
        ["sp_releaseapplock"] = Nothing,
        ["sp_xml_preparedocument"] = Nothing,
        ["sp_xml_removedocument"] = Nothing,
        ["sp_set_session_context"] = Nothing,
        ["sp_who"] = Nothing,
        ["sp_lock"] = Nothing,
        ["xp_logevent"] = Nothing,
    };

    private static ListedProcedure Nothing => new(ArgumentNames.None, []) { RaisesEvent = false };

    /// <summary>Every procedure listed, for a test to hold against the server.</summary>
    internal static IReadOnlyDictionary<string, ListedProcedure> All => Listed;

    /// <summary>The entry of a procedure; null for one that isn't listed.</summary>
    /// <param name="name">Its name, without a schema. A name that only some collation takes for one listed isn't one.</param>
    public static ListedProcedure? Find(string name) => Listed.GetValueOrDefault(name);

    /// <summary>
    /// Whether a statement calls a listed procedure that raises a DDL event, or may (observed for each but <c>sp_changeobjectowner</c> and <c>sp_procoption</c>). <see cref="DdlEvents"/> has none
    /// of their events, so which triggers it fires isn't known. What any other procedure of the server's does is in doubt already.
    /// </summary>
    /// <param name="statement">The statement.</param>
    public static bool MayRaiseEvent(TSqlStatement statement) =>
        Renaming.Called(statement) is var (called, _) && Listed.Any(l => l.Value.RaisesEvent && SystemNames.May(called.BaseIdentifier.Value, l.Key));
}
