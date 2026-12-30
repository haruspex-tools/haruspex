using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>What <see cref="WrittenNames"/> does with one kind of statement or table source.</summary>
/// <param name="Reason">What it does to what it names, or why it names no object of the project, in a few words.</param>
/// <param name="Read">Reads its own names, those of its parts apart; null for one that has none.</param>
internal sealed record AccessRow(string Reason, Action<WrittenNamesFinder, TSqlFragment>? Read)
{
    /// <summary>
    /// Whether a name without a schema is looked for in the module's schema. A query and a write look there; whoever runs any other statement decides, a body's
    /// <c>CREATE</c>, <c>DROP</c> and <c>sp_rename</c> observed (A_name_a_body_makes_or_drops_without_a_schema_is_the_callers) and the rest taken for the same, which
    /// considers every schema.
    /// </summary>
    public bool InModule { get; init; }
}
