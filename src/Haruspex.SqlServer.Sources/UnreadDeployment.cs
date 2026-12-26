using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// A pre- or post-deployment script haruspex can't read in full: one that doesn't parse (another sqlcmd command, a variable no
/// one defines), or a file it includes that can't be found or read. Or a string that a script or a body runs, which a SQLCMD variable keeps from parsing
/// (<see cref="LiteralDynamicSql.NamesUnread"/>). What it does to an object it names isn't known, so every
/// table, procedure, function and view whose name it holds is doubted. A keyword search would miss an <c>ALTER</c>, so the
/// names are every identifier in its tokens, which claims less than a search for what it does would.
/// </summary>
/// <param name="identifiers">The names it holds, ignoring case; null when not even those are known (an include not found), so that it names every object.</param>
/// <param name="at">Where it is.</param>
/// <param name="mayCreateTriggers">
/// Whether it may create a trigger: its text may say <c>TRIGGER</c>, in any case, or isn't known (<see cref="UnreadTriggers"/>).
/// </param>
/// <param name="triggerNames">
/// The names a trigger it may create may be on, its string literals' words included; null for every name.
/// </param>
internal sealed class UnreadDeployment(IReadOnlySet<string>? identifiers, SourceLocation at, bool mayCreateTriggers, IReadOnlySet<string>? triggerNames)
{
    /// <summary>Whether it may create a trigger.</summary>
    public bool MayCreateTriggers { get; } = mayCreateTriggers;

    /// <summary>The names a trigger it may create may be on; null for every name.</summary>
    public IReadOnlySet<string>? TriggerNames { get; } = triggerNames;

    /// <summary>The names it holds, ignoring case; null for every name.</summary>
    public IReadOnlySet<string>? Identifiers { get; } = identifiers;

    /// <summary>Whether it is a string that is run, rather than a script.</summary>
    public bool IsString { get; init; }

    /// <summary>The names it holds that hold a variable, each of which may be another; none where there are none, as nearly always.</summary>
    private readonly string[] variable = [.. (identifiers ?? new HashSet<string>()).Where(SqlcmdVariableReference.IsIn)];

    /// <summary>The change it may make of <paramref name="name"/>, which it names.</summary>
    public Redefinition Of(ObjectName name) => new(name, IsString ? RedefiningStatement.UnreadString : RedefiningStatement.UnreadScript, At);

    /// <summary>Where it is.</summary>
    public SourceLocation At { get; } = at;

    /// <summary>
    /// Whether it may name <paramref name="name"/>: holds its name, without its schema, as an identifier, or one that it may be where a SQLCMD variable
    /// is part of it (<see cref="WrittenName"/>).
    /// </summary>
    public bool Names(ObjectName name) =>
        Identifiers is null || Identifiers.Contains(name.Name) || variable.Any(i => WrittenName.MayBe(i, name.Name)) || (SqlcmdVariableReference.IsIn(name.Name) && Identifiers.Any(i => WrittenName.MayBe(i, name.Name)));
}
