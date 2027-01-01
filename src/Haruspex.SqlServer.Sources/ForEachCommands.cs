using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// The commands a call of <c>sp_MSforeachtable</c> or <c>sp_MSforeachdb</c> runs, for every table of the database or in every database of the server, when
/// they are written as literals (observed: Sp_msforeachtable_runs_each_of_its_commands). Neither procedure is documented, and both are in every
/// SQL Server; a script that loads data uses the first to turn every constraint off.
/// </summary>
/// <remarks>
/// <para>
/// The replacement character, <c>?</c> unless <c>@replacechar</c> gives another, stands for a table's name with its schema, or for a database's name. It is replaced
/// here by a name that may be any table's (<see cref="WrittenName.AnyTable"/>), or by one database's, which counts as this one, as any database a statement names does.
/// </para>
/// <para>
/// A command that isn't a literal isn't read, as no SQL built at run time is. One that doesn't parse once its character is replaced is read for its words alone (<see cref="ModuleTransactions.Said"/>).
/// The server passes over an <c>@command3</c> given without an <c>@command2</c> (observed, as above). It is read here, which only claims less.
/// </para>
/// </remarks>
internal static class ForEachCommands
{
    private static readonly string[] OfTables = ["@command1", "@replacechar", "@command2", "@command3", "@whereand", "@precommand", "@postcommand"];
    private static readonly string[] OfDatabases = ["@command1", "@replacechar", "@command2", "@command3", "@precommand", "@postcommand"];

    /// <summary>The text of each command <paramref name="statement"/> runs, with its character replaced, whether or not it parses; none for any other statement.</summary>
    /// <param name="statement">The statement.</param>
    public static IEnumerable<string> Of(TSqlStatement statement)
    {
        if (LiteralDynamicSql.Run(statement) is not ExecutableProcedureReference { ProcedureReference.ProcedureReference.Name.BaseIdentifier.Value: { } called } call)
            return [];
        var ofTables = SystemNames.May(called, "sp_MSforeachtable");
        if (!ofTables && !SystemNames.May(called, "sp_MSforeachdb"))
            return [];

        var given = Given(call.Parameters, ofTables ? OfTables : OfDatabases);
        // One that isn't known leaves a command that names its tables itself to be read, as DEFAULT does every command.
        var character = LiteralDynamicSql.TextOf(given.GetValueOrDefault("@replacechar")) is { Length: > 0 } written ? written[..1] : "?";
        return given.Where(g => g.Key is not ("@replacechar" or "@whereand")).Select(g => LiteralDynamicSql.TextOf(g.Value)).OfType<string>()
            .Select(c => c.Replace(character, ofTables ? WrittenName.AnyTable : "each_database", StringComparison.Ordinal));
    }

    /// <summary>The arguments by the parameter each is for, given in the procedure's order or by name.</summary>
    private static Dictionary<string, ScalarExpression> Given(IList<ExecuteParameter> arguments, string[] parameters)
    {
        var given = new Dictionary<string, ScalarExpression>(StringComparer.Ordinal);
        for (var i = 0; i < arguments.Count; i++)
        {
            var named = arguments[i].Variable?.Name;
            if ((named is null ? parameters.ElementAtOrDefault(i) : parameters.FirstOrDefault(p => SystemNames.May(named, p))) is { } name)
                given[name] = arguments[i].ParameterValue;
        }

        return given;
    }
}
