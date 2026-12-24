using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// A pre- or post-deployment script haruspex can't read in full: one that doesn't parse (another sqlcmd command, a variable no
/// one defines), or a file it includes that can't be found or read. What it does to an object it names isn't known, so every
/// table, procedure, function and view whose name it holds is doubted. A keyword search would miss an <c>ALTER</c>, so the
/// names are every identifier in its tokens, which claims less than a search for what it does would.
/// </summary>
/// <param name="identifiers">The names it holds, each as written; null when not even those are known (an include not found), so that it names every object.</param>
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

    /// <summary>The names it holds, each as written; null for every name.</summary>
    public IReadOnlySet<string>? Identifiers { get; } = identifiers;

    /// <summary>Where it is.</summary>
    public SourceLocation At { get; } = at;

    /// <summary>Whether it may name <paramref name="name"/>: holds, as an identifier, a name that may be its own without its schema.</summary>
    /// <param name="name">The object.</param>
    /// <param name="names">How the database compares names, the same at each call.</param>
    public bool MayName(ObjectName name, NameComparison names)
    {
        if (Identifiers is null || Identifiers.Contains(name.Name))
            return true;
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
