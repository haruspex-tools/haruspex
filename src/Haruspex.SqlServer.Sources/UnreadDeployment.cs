using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// A pre- or post-deployment script haruspex can't read in full: one that doesn't parse (another sqlcmd command, a variable no
/// one defines), or a file it includes that can't be found or read. Or a string that a script or a body runs, which a SQLCMD variable keeps from parsing
/// (<see cref="LiteralDynamicSql.NamesUnread"/>). What it does to an object it names isn't known, so every
/// object and type whose name it holds is doubted. A keyword search would miss an <c>ALTER</c>, so the
/// names are every identifier in its tokens and every word of its strings, which it may run (<see cref="LiteralDynamicSql.NamesIn"/>). That claims less than a search for what it does would.
/// </summary>
/// <param name="identifiers">The names it holds, each as written; null when not even those are known (an include not found), so that it names every object.</param>
/// <param name="at">Where it is.</param>
/// <param name="text">Its text, its strings' included, which they may run; null when it isn't known.</param>
internal sealed class UnreadDeployment(IReadOnlySet<string>? identifiers, SourceLocation at, string? text)
{
    /// <summary>What it may do to a write, by its words. A name with a variable in it may be any, and a variable that a deployment script doesn't set may be any word.</summary>
    public UnreadScript Script => new(Identifiers is { } names && variable.Length == 0 ? [.. names.Order(StringComparer.Ordinal)] : null, At)
    {
        IsString = IsString,
        MayCreateTriggers = MaySay("TRIGGER"),
        MayAddKeys = MaySay("REFERENCES"),
        MayGiveNames = MaySay("VIEW") || MaySay("SYNONYM") || MaySay("sp_rename") || MaySay("TRANSFER"),
    };

    private bool MaySay(string word) =>
        text is null || text.Contains(word, StringComparison.OrdinalIgnoreCase) || text.Contains(SqlcmdVariableReference.Unset, StringComparison.OrdinalIgnoreCase);

    /// <summary>The names it holds, each as written; null for every name.</summary>
    public IReadOnlySet<string>? Identifiers { get; } = identifiers;

    /// <summary>Whether it is a string that is run, rather than a script.</summary>
    public bool IsString { get; init; }

    /// <summary>The names it holds that hold a variable, each of which may be another; none where there are none, as nearly always.</summary>
    private readonly string[] variable = [.. (identifiers ?? new HashSet<string>()).Where(SqlcmdVariableReference.IsIn)];

    /// <summary>The change it may make of <paramref name="name"/>, which it names.</summary>
    public Redefinition Of(ObjectName name) => new(name, IsString ? RedefiningStatement.UnreadString : RedefiningStatement.UnreadScript, At);

    /// <summary>
    /// What it may do to the name of <paramref name="target"/>, a synonym, a sequence, a type or an XML schema collection that it names: take it away, and make another. None for any
    /// other object, which has a <see cref="Redefinition"/> to say so (<see cref="Of"/>).
    /// </summary>
    /// <param name="space">The set of names it is in.</param>
    /// <param name="target">The object.</param>
    /// <param name="names">How the database compares names.</param>
    public IReadOnlyList<NameChange> NameChangesOf(NameSet space, SchemaObject target, NameComparison names)
    {
        ArgumentNullException.ThrowIfNull(target);
        if (target is not (Synonym or Sequence or UserType or XmlSchemaCollection) || !MayName(target.Name, names))
            return [];
        var taken = TakenAway(space, target.Name);
        return [taken, taken with { Appears = true, IsUnfollowed = true }];
    }

    /// <summary>That it may take away an object it names.</summary>
    /// <param name="space">The set of names it is in.</param>
    /// <param name="name">The object's name.</param>
    public NameChange TakenAway(NameSet space, ObjectName name) =>
        new(space, name.Schema, name.Name, Appears: false, IsString ? "string that can't be read" : "deployment script that can't be read", At);

    /// <summary>Where it is.</summary>
    public SourceLocation At { get; } = at;

    /// <summary>
    /// Whether it may name <paramref name="name"/>: holds, as an identifier, a name that may be its own without its schema, or one that it may be where a
    /// SQLCMD variable is part of either (<see cref="WrittenName"/>).
    /// </summary>
    /// <param name="name">The object.</param>
    /// <param name="names">How the database compares names, the same at each call.</param>
    public bool MayName(ObjectName name, NameComparison names)
    {
        if (Identifiers is null || Identifiers.Contains(name.Name) || variable.Any(i => WrittenName.MayBe(i, name.Name, names)))
            return true;
        if (SqlcmdVariableReference.IsIn(name.Name))
            return Identifiers.Any(i => WrittenName.MayBe(i, name.Name, names));
        if (byName is null)
        {
            byName = new NameMap<string>(names);
            foreach (var identifier in Identifiers)
                byName.Add(identifier, identifier);
        }

        return byName.MayBe(name.Name).Any();
    }

    /// <summary><see cref="Identifiers"/>, found by a name that may be one of them; null before the first is asked for.</summary>
    private NameMap<string>? byName;
}
