using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>Whether a query never returns a row, for the warning HAR2111 alone (docs/decisions/0275-json-is-warned-of-as-several-objects-whatever-it-holds.md).</summary>
internal sealed partial class Cardinality
{
    /// <summary>
    /// Whether <paramref name="query"/> reads a source that never gives a row, on no outer join's optional side, so that it returns none either, or fails. An aggregate without a
    /// <c>GROUP BY</c> has a row over none; with one, <c>GROUP BY ()</c> among them, no rows are no groups (observed:
    /// A_call_with_a_path_or_a_separator_it_can_t_take_never_gives_a_row, An_aggregate_with_group_by_returns_no_row_over_no_rows).
    /// </summary>
    /// <param name="query">The query.</param>
    /// <param name="scope">Its scope.</param>
    public bool GivesNoRow(QuerySpecification query, ReadScope scope) =>
        scope.Bound.Sources.Any(s => s is { Optional: null, Target: RelationTarget } && scope.Of(s).GivesNoRow)
        && (query.GroupByClause is not null || (query.HavingClause is null && !HasAggregate(query, scope) && !MayBeOneAggregate(query, scope.Bound)));
}
