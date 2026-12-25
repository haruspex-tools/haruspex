using Haruspex.Collections;
using Haruspex.Diagnostics;

namespace Haruspex.SqlServer.Model;

/// <summary>
/// A pre- or post-deployment script haruspex can't read that may create triggers: a DDL trigger on the database or the server for
/// any event, and a DML trigger on any table it may name, each of which may return result sets the caller receives. Only a script
/// that may say <c>TRIGGER</c>, in any case and anywhere in its text, or whose text isn't known, is one: a trigger can't be created
/// without the word except by dynamic SQL built at run time, which no other claim assumes runs either
/// (<c>docs/decisions/0216-a-ddl-trigger-counts-where-the-project-has-it.md</c>).
/// </summary>
/// <param name="Names">The names the script holds, as identifiers; null when not even those are known, so that it may name any table.</param>
/// <param name="At">Where the script is.</param>
public sealed record UnreadTriggers(EquatableArray<string>? Names, SourceLocation At)
{
    /// <summary>Whether a DML trigger it creates may be on <paramref name="table"/>: whether it holds the table's name, without its schema.</summary>
    /// <param name="table">The table.</param>
    /// <param name="comparison">How the database compares names: a name of the script's that may be the table's counts.</param>
    public bool MayBeOn(ObjectName table, NameComparison comparison)
    {
        ArgumentNullException.ThrowIfNull(comparison);
        return Names is not { } names || names.Any(n => comparison.May(n, table.Name));
    }
}
