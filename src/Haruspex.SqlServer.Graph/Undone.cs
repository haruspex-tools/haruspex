using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Graph;

/// <summary>
/// What some statement of a source takes away or turns off, in a script, in a module's body or in a string that either runs, so that what the object's definition says may no longer be so. Whether
/// the statement runs isn't known, nor whether another turns it on again.
/// </summary>
internal sealed class Undone
{
    /// <summary>The objects that lose a part, or whose definition no longer does what it says.</summary>
    public HashSet<ObjectName> Reduced { get; } = [];

    /// <summary>The constraints that are turned off, each by its table and its name; the name is null for every one of the table's.</summary>
    public List<(ObjectName Table, string? Constraint)> Unchecked { get; } = [];

    /// <summary>The temporal tables that are parted from their history.</summary>
    public HashSet<ObjectName> Unversioned { get; } = [];

    /// <summary>The security policies that are turned off, or made so.</summary>
    public HashSet<ObjectName> OffPolicies { get; } = [];

    /// <summary>The triggers on the database or the server that are dropped, or turned off; the name is null for every one there.</summary>
    public List<(bool OnServer, string? Name, bool IsDrop, SourceLocation At, bool IsOfFolder)> DdlTriggers { get; } = [];

    /// <summary>Each statement that may drop, rename, move or turn off a trigger on a table or view, or a synonym, by where it is. What it names is among the names of whatever holds it.</summary>
    public Dictionary<SourceLocation, TSqlStatement> Statements { get; } = [];
}
