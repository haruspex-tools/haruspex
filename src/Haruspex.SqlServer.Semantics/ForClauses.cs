using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// The FOR clause that closes a derived table's or CTE's query, parentheses around the query looked through, which change nothing
/// (observed: <c>Each_derived_table_cte_or_values_list_whose_columns_are_not_each_named_once_is_refused_at_create</c>).
/// </summary>
public static class ForClauses
{
    /// <summary><paramref name="query"/> with the parentheses around it taken away, unless they hold a FOR clause of their own.</summary>
    /// <param name="query">The query as written.</param>
    public static QueryExpression Unwrapped(QueryExpression query) =>
        query is QueryParenthesisExpression { ForClause: null } parenthesis ? Unwrapped(parenthesis.QueryExpression) : query;

    /// <summary>
    /// The FOR clause of <paramref name="query"/>, parentheses looked through: a set operation's is its own, or its last query's as
    /// the parser gives it. Null where it has none.
    /// </summary>
    /// <param name="query">The query as written.</param>
    public static ForClause? Of(QueryExpression query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var unwrapped = Unwrapped(query);
        return unwrapped.ForClause ?? (unwrapped is BinaryQueryExpression binary ? Last(binary)?.ForClause : null);
    }

    private static QuerySpecification? Last(QueryExpression query) => query switch
    {
        BinaryQueryExpression binary => Last(binary.SecondQueryExpression),
        QuerySpecification specification => specification,
        _ => null,
    };
}
