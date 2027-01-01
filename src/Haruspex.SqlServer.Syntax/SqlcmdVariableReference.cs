using System.Text.RegularExpressions;
using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Syntax;

/// <summary>
/// A SQLCMD variable reference, <c>$(Region)</c>: text that a deployment replaces with the variable's value before SQL Server
/// sees it, so a literal or a quoted name holding one is not what is written. The one definition of its form, which reading a
/// script's own <c>:setvar</c> and inferring a body both use.
/// </summary>
/// <remarks>
/// Observed on 15 Nov 2026 (decision 0046): SqlPackage 170.5.96 publishing a DACPAC, and sqlcmd running a script, replace a
/// reference in a string literal and in a bracketed name, not in a comment; the value may be empty, and is put in as text, so
/// one holding a quotation mark ends the string. A name has no space, quotation mark, parenthesis or dollar sign, as sqlcmd's.
/// </remarks>
public static partial class SqlcmdVariableReference
{
    /// <summary>
    /// What a reference to a SQLCMD variable that no <c>:setvar</c> before it sets is read as: a name no object has, so that a
    /// statement through one is found by its name afterwards by whoever reads the script. The deployment gives the value, and
    /// a project's <c>SqlCmdVariable</c> default is only a default, so the name isn't known.
    /// </summary>
    public const string Unset = "haruspex_sqlcmd_variable_unset";

    /// <summary>
    /// What <c>$(DatabaseName)</c> is read as where <see cref="Unset"/> is read for any other: a deployment gives it the name of the database it deploys to, so a reader may know which one it is.
    /// It holds <see cref="Unset"/>, so whoever looks for that finds both.
    /// </summary>
    public const string UnsetDatabaseName = Unset + "_database";

    private const string DatabaseName = "DatabaseName";

    /// <summary>What a variable that nothing sets is read as: <see cref="Unset"/>, or <see cref="UnsetDatabaseName"/>.</summary>
    /// <param name="variable">The variable's name.</param>
    public static string UnsetFor(string variable) => IsDatabaseName($"$({variable})") ? UnsetDatabaseName : Unset;

    /// <summary>Whether a text is what a variable that nothing sets is read as, and nothing else.</summary>
    /// <param name="text">The text.</param>
    public static bool IsUnset(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Equals(Unset, StringComparison.OrdinalIgnoreCase) || text.Equals(UnsetDatabaseName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Whether a name is <c>$(DatabaseName)</c> and nothing else, as written or as a deployment script's is read.</summary>
    /// <param name="name">The name.</param>
    public static bool IsDatabaseName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name == UnsetDatabaseName || name.Equals($"$({DatabaseName})", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The first reference in <paramref name="text"/>, such as <c>$(Region)</c>; null when there is none.</summary>
    public static string? FirstIn(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Contains("$(", StringComparison.Ordinal) && Anywhere().Match(text) is { Success: true } found ? found.Value : null;
    }

    /// <summary>Whether <paramref name="text"/> holds a reference that a deployment may replace.</summary>
    public static bool IsIn(string text) => FirstIn(text) is not null;

    /// <summary>Whether <paramref name="literal"/> is a string literal holding a reference, so that its written text is not its value.</summary>
    public static bool IsIn(Literal literal) => literal is StringLiteral { Value: var text } && IsIn(text);

    /// <summary>Whether one part of a name, as written, may be <paramref name="name"/>: the database may take one for the other, or some value of a variable in either makes them one.</summary>
    /// <param name="written">The part a statement writes.</param>
    /// <param name="name">The part of the object's own name.</param>
    /// <param name="names">How the database compares names.</param>
    public static bool MayBe(string written, string name, NameComparison names)
    {
        ArgumentNullException.ThrowIfNull(written);
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(names);
        return (IsIn(written), IsIn(name)) switch
        {
            (true, true) => true,
            (true, false) => Allows(written, name, names),
            (false, true) => Allows(name, written, names),
            _ => names.May(written, name),
        };
    }

    /// <summary>
    /// Whether some value of the variables in <paramref name="pattern"/> may make it <paramref name="name"/>: whether each text around them may be a part of the name, in their order,
    /// the first where it begins and the last where it ends.
    /// </summary>
    private static bool Allows(string pattern, string name, NameComparison names)
    {
        // The first place in the name where what follows a text already found may begin.
        var from = 0;
        var rest = pattern;
        while (FirstIn(rest) is { } variable)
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

    /// <summary>The reference starting exactly at <paramref name="start"/> in <paramref name="text"/>, with the variable's name as the group <c>name</c>.</summary>
    public static Match At(string text, int start)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Anchored().Match(text, start);
    }

    [GeneratedRegex("""\$\((?<name>[^\s"()$]+)\)""", RegexOptions.CultureInvariant)]
    private static partial Regex Anywhere();

    [GeneratedRegex("""\G\$\((?<name>[^\s"()$]+)\)""", RegexOptions.CultureInvariant)]
    private static partial Regex Anchored();
}
