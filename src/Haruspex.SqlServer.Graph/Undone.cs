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
    /// <summary>Where each object that loses a part, or whose definition no longer does what it says, does so, and whether that is in a script of a folder itself.</summary>
    public Dictionary<ObjectName, List<(SourceLocation At, bool IsOfFolder)>> Reduced { get; } = [];

    /// <summary>The constraints that are turned off, each by its table and its name; the name is null for every one of the table's.</summary>
    public List<(ObjectName Table, string? Constraint)> Unchecked { get; } = [];

    /// <summary>The indexes of tables that are turned off, each by its table and its name; the name is null for every one of the table's.</summary>
    public List<(ObjectName Table, string? Index)> DisabledIndexes { get; } = [];

    /// <summary>The indexes that a <c>CREATE INDEX</c> says are not clustered, each by its table and its name, and whether it is unique.</summary>
    public List<(ObjectName Table, string Index, bool IsUnique)> Nonclustered { get; } = [];

    /// <summary>The temporal tables that are parted from their history.</summary>
    public HashSet<ObjectName> Unversioned { get; } = [];

    /// <summary>The security policies that are turned off, or made so.</summary>
    public HashSet<ObjectName> OffPolicies { get; } = [];

    /// <summary>The triggers on the database or the server that are dropped, or turned off; the name is null for every one there.</summary>
    public List<(bool OnServer, string? Name, bool IsDrop, SourceLocation At, bool IsOfFolder)> DdlTriggers { get; } = [];

    /// <summary>Each statement that may drop, rename, move or turn off a trigger on a table or view, or a synonym, by where it is. What it names is among the names of whatever holds it.</summary>
    public Dictionary<SourceLocation, TSqlStatement> Statements { get; } = [];

    /// <summary>
    /// Whether an object loses a part that what is said of it at <paramref name="at"/> may be. What a script of a folder takes away before it says so is no such part, since it makes that again.
    /// </summary>
    /// <param name="name">The object.</param>
    /// <param name="at">Where the statement is.</param>
    public bool IsReduced(ObjectName name, SourceLocation at) => Reduced.TryGetValue(name, out var each) && each.Any(r => !(r.IsOfFolder && IsBefore(r.At, at)));

    /// <summary>
    /// Whether a foreign key to a table may be turned off with the index it goes by, which turning that on again doesn't undo (observed: A_disabled_index_turns_off_the_keys_to_it_and_the_views_on_it).
    /// Which index a key goes by isn't written.
    /// </summary>
    /// <param name="table">The table.</param>
    /// <param name="names">How names compare.</param>
    public bool IsKeyOff(ObjectName table, NameComparison names) => DisabledIndexes.Any(d => d.Table.Equals(table) && !IsNonclustered(d, names, orUnique: false));

    /// <summary>Whether the index of a view of a table may be turned off with the table's clustered index (observed, as above).</summary>
    /// <param name="table">The table.</param>
    /// <param name="names">How names compare.</param>
    public bool IsViewOff(ObjectName table, NameComparison names) => DisabledIndexes.Any(d => d.Table.Equals(table) && !IsNonclustered(d, names, orUnique: true));

    /// <summary>Whether one place is before another in the same file.</summary>
    /// <param name="at">The one.</param>
    /// <param name="other">The other.</param>
    public static bool IsBefore(SourceLocation at, SourceLocation other) => at.File == other.File && (at.Line, at.Column).CompareTo((other.Line, other.Column)) < 0;

    private bool IsNonclustered((ObjectName Table, string? Index) disabled, NameComparison names, bool orUnique) =>
        disabled.Index is { } index && Nonclustered.Any(n => n.Table.Equals(disabled.Table) && names.Is(n.Index, index) && (orUnique || !n.IsUnique));
}
