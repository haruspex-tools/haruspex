using System.Text.RegularExpressions;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// What a table's name as a script writes it may mean. One that holds a SQLCMD variable nothing sets (<c>[$(Schema)].stock</c>) may be any
/// name that the rest of what is written allows, since the deployment gives the value.
/// </summary>
/// <remarks>
/// The rest of the name narrows it: <c>[$(Schema)].stock</c> may be a table called <c>stock</c> in any schema, and <c>dbo.[$(Prefix)_stock]</c> one of
/// <c>dbo</c>'s whose name ends in <c>_stock</c>. That takes a value to be part of one name, as the brackets around it say. A table the scripts define
/// through a variable may in turn be any that its own name allows, so either side's variable counts.
/// </remarks>
internal static class WrittenName
{
    /// <summary>A name that may be any table's: what stands for each table in a command that is run for every one (<see cref="ForEachCommands"/>).</summary>
    public const string AnyTable = "[$(EachTable)].[$(EachTable)]";

    /// <summary>What stands for the schema of a name written without one, which may be the caller's.</summary>
    public const string AnySchema = "$(EachSchema)";

    /// <summary>Whether a part of the name holds a variable.</summary>
    /// <param name="name">The name.</param>
    public static bool HoldsVariable(ObjectName name) => SqlcmdVariableReference.IsIn(name.Schema) || SqlcmdVariableReference.IsIn(name.Name);

    /// <summary>
    /// Whether a statement may be about a table: the one it names, or, when its name has no schema, any table of that name, since SQL Server looks in the
    /// caller's default schema first and the source does not say whose.
    /// </summary>
    /// <param name="written">The name it writes.</param>
    /// <param name="qualified">Whether that name has its schema.</param>
    /// <param name="table">The table.</param>
    public static bool MayBe(ObjectName written, bool qualified, ObjectName table) =>
        MayBe(written.Name, table.Name) && (!qualified || MayBe(written.Schema, table.Schema));

    /// <summary>Whether one part of a name, as written, may be <paramref name="name"/>.</summary>
    /// <param name="written">The part a statement writes.</param>
    /// <param name="name">The part of the object's own name.</param>
    public static bool MayBe(string written, string name) =>
        NameComparison.Folds(written, name)
        || (SqlcmdVariableReference.IsIn(written), SqlcmdVariableReference.IsIn(name)) switch
        {
            (true, true) => true,
            (true, false) => Allows(written, name),
            (false, true) => Allows(name, written),
            _ => false,
        };

    /// <summary>Whether some value of the variables in <paramref name="pattern"/> makes it <paramref name="name"/>.</summary>
    private static bool Allows(string pattern, string name)
    {
        var rest = pattern;
        var expression = "^";
        while (SqlcmdVariableReference.FirstIn(rest) is { } variable)
        {
            var at = rest.IndexOf(variable, StringComparison.Ordinal);
            expression += Regex.Escape(rest[..at]) + ".*";
            rest = rest[(at + variable.Length)..];
        }

        return Regex.IsMatch(name, expression + Regex.Escape(rest) + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline | RegexOptions.NonBacktracking);
    }
}
