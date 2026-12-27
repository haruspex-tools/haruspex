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

    /// <summary>Whether one part of a name, as written, may be <paramref name="name"/>: the database may take one for the other, or some value of a variable in either makes them one.</summary>
    /// <param name="written">The part a statement writes.</param>
    /// <param name="name">The part of the object's own name.</param>
    /// <param name="names">How the database compares names.</param>
    public static bool MayBe(string written, string name, NameComparison names) => (SqlcmdVariableReference.IsIn(written), SqlcmdVariableReference.IsIn(name)) switch
    {
        (true, true) => true,
        (true, false) => Allows(written, name, names),
        (false, true) => Allows(name, written, names),
        _ => names.May(written, name),
    };

    /// <summary>
    /// Whether one part of a name, as written, is <paramref name="name"/> for a rule that rests on it: where the collation takes the two for one, and where they
    /// differ only in case and it isn't known to tell them apart, as every name is found here. Under one where case counts, <c>Bolt</c> is no <c>bolt</c>.
    /// </summary>
    /// <param name="written">The part a statement writes.</param>
    /// <param name="name">The part of the object's own name.</param>
    /// <param name="names">How the database compares names.</param>
    public static bool Is(string written, string name, NameComparison names) => names.Compare(written, name) switch
    {
        NameMatch.Same => true,
        NameMatch.Different => false,
        _ => NameComparison.Folds(written, name),
    };

    /// <summary>
    /// Whether some value of the variables in <paramref name="pattern"/> may make it <paramref name="name"/>: whether each text around them may be a part of the name, in their order,
    /// the first where it begins and the last where it ends.
    /// </summary>
    private static bool Allows(string pattern, string name, NameComparison names)
    {
        // The first place in the name where what follows a text already found may begin.
        var from = 0;
        var rest = pattern;
        while (SqlcmdVariableReference.FirstIn(rest) is { } variable)
        {
            var at = rest.IndexOf(variable, StringComparison.Ordinal);
            var text = rest[..at];
            var ends = Enumerable.Range(from, name.Length - from + 1);
            var found = text.Length == 0 ? from
                : rest.Length == pattern.Length ? ends.Where(end => names.May(text, name[..end])).Select(end => (int?)end).FirstOrDefault()
                : ends.Where(end => Enumerable.Range(from, end - from + 1).Any(start => names.May(text, name[start..end]))).Select(end => (int?)end).FirstOrDefault();
            if (found is not { } end)
                return false;
            from = end;
            rest = rest[(at + variable.Length)..];
        }

        return rest.Length == 0 || Enumerable.Range(from, name.Length - from + 1).Any(start => names.May(rest, name[start..]));
    }
}
