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
    /// <summary>Whether it is a string that is run, which a SQLCMD variable keeps from being read, rather than a deployment script.</summary>
    public bool IsString { get; init; }

    /// <summary>What it is, for a message: "the deployment script" or "the string".</summary>
    public string What => IsString ? "the string" : "the deployment script";

    /// <summary>Whether a DML trigger it creates may be on <paramref name="table"/>: whether it holds the table's name, without its schema.</summary>
    /// <param name="table">The table.</param>
    public bool MayBeOn(ObjectName table) => Names is not { } names || names.Contains(table.Name, StringComparer.OrdinalIgnoreCase);
}
