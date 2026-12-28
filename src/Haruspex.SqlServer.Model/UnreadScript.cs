using Haruspex.Collections;
using Haruspex.Diagnostics;

namespace Haruspex.SqlServer.Model;

/// <summary>
/// A pre- or post-deployment script haruspex can't read, or a string that a SQLCMD variable keeps from being read, for what it may do to a write: fire a trigger it
/// creates, change rows through a foreign key it adds, or reach another object that it gives the name. What it may do is told by its words, in any case and anywhere in its
/// text: none of it can be done without them except by dynamic SQL built at run time, which no other claim assumes runs either
/// (<c>docs/decisions/0216-a-ddl-trigger-counts-where-the-project-has-it.md</c>). One whose text isn't known may do it all.
/// </summary>
/// <param name="Names">The names it holds, as identifiers; null when not even those are known, so that it may name any object.</param>
/// <param name="At">Where it is.</param>
public sealed record UnreadScript(EquatableArray<string>? Names, SourceLocation At)
{
    /// <summary>Whether it is a string that is run, rather than a deployment script.</summary>
    public bool IsString { get; init; }

    /// <summary>Whether it may create a trigger: a DDL trigger on the database or the server for any event, or a DML trigger on any table or view it may name, each of which may return result sets.</summary>
    public bool MayCreateTriggers { get; init; }

    /// <summary>Whether it may add a foreign key with an action, between any two tables it may name.</summary>
    public bool MayAddKeys { get; init; }

    /// <summary>Whether it may make a view or a synonym of a name, or give the name to another object, so that a write to it reaches a table that isn't known.</summary>
    public bool MayGiveNames { get; init; }

    /// <summary>What it is, for a message: "the deployment script" or "the string".</summary>
    public string What => IsString ? "the string" : "the deployment script";

    /// <summary>Whether it may name <paramref name="name"/>: whether it holds one that may be the name, without its schema.</summary>
    /// <param name="name">The name.</param>
    /// <param name="comparison">How the database compares names.</param>
    public bool MayName(ObjectName name, NameComparison comparison)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        return Names is not { } names || names.Any(n => comparison.May(n, name.Name));
    }
}
