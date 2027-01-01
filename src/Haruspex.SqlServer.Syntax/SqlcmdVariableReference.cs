using System.Globalization;
using System.Security.Cryptography;
using System.Text;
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
    /// What a reference to a SQLCMD variable that no <c>:setvar</c> before it sets is read as begins with: a name no object has, so that a
    /// statement through one is found by its name afterwards by whoever reads the script. The deployment gives the value, and
    /// a project's <c>SqlCmdVariable</c> default is only a default, so the name isn't known.
    /// </summary>
    /// <remarks>
    /// Each variable has a name of its own (<see cref="UnsetFor"/>), so that an object named through one isn't taken for an object named through another. Two variables may still
    /// hold one value, and either may hold the name of an object that the source has, so that the names differ never says that the objects do.
    /// </remarks>
    public const string Unset = "haruspex_unset_";

    /// <summary>
    /// What <c>$(DatabaseName)</c> is read as: a deployment gives it the name of the database it deploys to, so a reader may know which one it is.
    /// </summary>
    public static string UnsetDatabaseName { get; } = UnsetFor(DatabaseName);

    private const string DatabaseName = "DatabaseName";

    /// <summary>The longest variable whose name is in what it is read as. One reading is then about 30 characters long at most, and several fit in the 128 that the server lets a name have.</summary>
    private const int LongestShown = 12;

    /// <summary>How much of its hash stands for a longer name, or one with a character that a name without brackets can't hold.</summary>
    private const int HashLength = 10;

    /// <summary>
    /// What a variable that nothing sets is read as, the same for each way to write its name, since sqlcmd ignores case: <c>haruspex_unset_6_REGION</c> for <c>$(Region)</c>. The
    /// name's length says where it ends, so that <c>$(Log)_old</c> isn't read as <c>$(Log_old)</c> is, and how long the reference is in the script (<see cref="PlaceAsWritten"/>).
    /// </summary>
    /// <param name="variable">The variable's name.</param>
    public static string UnsetFor(string variable)
    {
        ArgumentNullException.ThrowIfNull(variable);
        var name = variable.ToUpperInvariant();
        return name.Length <= LongestShown && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_')
            ? string.Create(CultureInfo.InvariantCulture, $"{Unset}{name.Length}_{name}")
            : string.Create(CultureInfo.InvariantCulture, $"{Unset}h{name.Length}_{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..HashLength]}");
    }

    /// <summary>Whether a text is what a variable that nothing sets is read as, and nothing else.</summary>
    /// <param name="text">The text.</param>
    public static bool IsUnset(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return UnsetAt(text, 0) is { } unset && unset.Length == text.Length;
    }

    /// <summary>Whether a text holds what a variable that nothing sets is read as.</summary>
    /// <param name="text">The text.</param>
    public static bool HoldsUnset(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Contains(Unset, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A name with a reference again for each variable that nothing sets, for whoever finds by <see cref="IsIn(string)"/> a name that may be another's. A variable whose name isn't
    /// in what it is read as gets what is there.
    /// </summary>
    /// <param name="name">The name, as a deployment script's is read.</param>
    public static string AsReference(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var written = new StringBuilder();
        var from = 0;
        for (var at = Next(0); at >= 0; at = Next(at + 1))
        {
            if (UnsetAt(name, at) is not { } unset)
                continue;
            written.Append(name, from, at - from).Append("$(").Append(unset.Variable).Append(')');
            from = at + unset.Length;
            at = from - 1;
        }

        return written.Append(name, from, name.Length - from).ToString();

        int Next(int start) => name.IndexOf(Unset, start, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Puts each token of a deployment script, or of a string in one, at the column where the script has it: what a variable that nothing sets is read as is longer or shorter than the
    /// reference that is written there.
    /// </summary>
    /// <param name="tokens">The tokens, each at its column in the text that was parsed.</param>
    public static void PlaceAsWritten(IList<TSqlParserToken> tokens)
    {
        ArgumentNullException.ThrowIfNull(tokens);
        var longer = 0;
        foreach (var token in tokens)
        {
            token.Column -= longer;
            if (token.Text is { } text)
                longer = text.LastIndexOf('\n') is var end and >= 0 ? Longer(text[(end + 1)..]) : longer + Longer(text);
        }
    }

    /// <summary>The column where the script has what is at a place in the text that it is read as.</summary>
    /// <param name="text">The text.</param>
    /// <param name="line">The line, from 1.</param>
    /// <param name="column">The column in the text, from 1.</param>
    public static int ColumnAsWritten(string text, int line, int column)
    {
        ArgumentNullException.ThrowIfNull(text);
        var start = 0;
        for (var i = 1; i < line && start >= 0; i++)
            start = text.IndexOf('\n', start) + 1 is var next and > 0 ? next : -1;
        return start < 0 || column < 1 ? column : column - Longer(text[start..Math.Min(start + column - 1, text.Length)]);
    }

    /// <summary>How many characters longer a text is than the script's, for the variables whole in it.</summary>
    private static int Longer(string text)
    {
        var longer = 0;
        for (var at = text.IndexOf(Unset, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(Unset, at + 1, StringComparison.OrdinalIgnoreCase))
            longer += UnsetAt(text, at) is { } unset ? unset.Length - unset.Written : 0;
        return longer;
    }

    /// <summary>The variable, as it is read, that starts at <paramref name="start"/>, how long that is, and how long the reference to it is; null where none does.</summary>
    private static (string Variable, int Length, int Written)? UnsetAt(string text, int start)
    {
        if (UnsetStart().Match(text, start) is not { Success: true } match)
            return null;
        var named = int.Parse(match.Groups["length"].Value, CultureInfo.InvariantCulture);
        var length = match.Groups["hash"].Success ? HashLength : named;
        var end = match.Index + match.Length + length;
        return end <= text.Length ? (text[(end - length)..end], end - start, named + "$()".Length) : null;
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

    [GeneratedRegex(@"\G" + Unset + "(?<hash>h)?(?<length>[0-9]{1,5})_", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex UnsetStart();

    [GeneratedRegex("""\$\((?<name>[^\s"()$]+)\)""", RegexOptions.CultureInvariant)]
    private static partial Regex Anywhere();

    [GeneratedRegex("""\G\$\((?<name>[^\s"()$]+)\)""", RegexOptions.CultureInvariant)]
    private static partial Regex Anchored();
}
