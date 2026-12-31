using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// The queries SQL Server combines the columns of at once: those of a set operation and of any other of the same kind inside it, whose parentheses
/// don't count. <c>1 UNION ALL date UNION ALL datetime</c> is a datetime, though 1 and a date alone are refused; beside another
/// operation, or <c>UNION</c> beside <c>UNION ALL</c>, the inner one is combined first, as each <c>EXCEPT</c> is (observed:
/// <c>RefusedConversionObservationTests</c>).
/// </summary>
internal static class QueryChain
{
    /// <summary>The queries of the chain <paramref name="outermost"/> ends, in the order written.</summary>
    /// <param name="outermost">A set operation.</param>
    public static IReadOnlyList<BoundQuery> Of(BoundSetOperation outermost)
    {
        ArgumentNullException.ThrowIfNull(outermost);
        // One list for them all: a list for each operation copies what is inside it again, which grows with the square of a long chain (SetOperationGrowthTests).
        List<BoundQuery> queries = [];
        Add(outermost.First);
        Add(outermost.Second);
        return queries;

        void Add(BoundQuery query)
        {
            if (Continues(outermost, query) is not { } inner)
            {
                queries.Add(query);
                return;
            }

            Add(inner.First);
            Add(inner.Second);
        }
    }

    /// <summary>The set operation <paramref name="query"/> is, in parentheses or not, or null.</summary>
    /// <param name="query">A query.</param>
    public static BoundSetOperation? OperationIn(BoundQuery query)
    {
        while (query is BoundParenthesis parenthesis)
            query = parenthesis.Inner;
        return query as BoundSetOperation;
    }

    /// <summary>The set operation <paramref name="inner"/> is, when it is combined with <paramref name="outer"/> it is directly inside; else null.</summary>
    /// <param name="outer">A set operation.</param>
    /// <param name="inner">One of its two queries.</param>
    public static BoundSetOperation? Continues(BoundSetOperation outer, BoundQuery inner)
    {
        ArgumentNullException.ThrowIfNull(outer);
        return OperationIn(inner) is { } set && outer.Operation.BinaryQueryExpressionType is not BinaryQueryExpressionType.Except
            && set.Operation.BinaryQueryExpressionType == outer.Operation.BinaryQueryExpressionType && set.Operation.All == outer.Operation.All ? set : null;
    }

    /// <summary>
    /// Whether <paramref name="inner"/>, one of the queries of <paramref name="outer"/>, is an <c>INTERSECT</c> or an <c>EXCEPT</c> inside another that it isn't combined with at once, which can't compare
    /// its values by an error of its own (observed: <c>SetOperationOrderObservationTests</c>).
    /// </summary>
    /// <param name="outer">A set operation.</param>
    /// <param name="inner">One of its two queries.</param>
    public static bool IsInside(BoundSetOperation outer, BoundQuery inner)
    {
        ArgumentNullException.ThrowIfNull(outer);
        return outer.Operation.BinaryQueryExpressionType != BinaryQueryExpressionType.Union && OperationIn(inner) is { Operation.BinaryQueryExpressionType: not BinaryQueryExpressionType.Union }
            && Continues(outer, inner) is null;
    }

    /// <summary>
    /// Whether <paramref name="set"/> is, or its queries hold, an <c>INTERSECT</c> after another operation without parentheses. The server takes the
    /// <c>INTERSECT</c> first, but ScriptDom groups them left to right, so what is combined with what isn't what the tree says (observed:
    /// <c>RefusedConversionObservationTests</c>).
    /// </summary>
    /// <param name="set">A set operation.</param>
    public static bool Regrouped(BoundSetOperation set)
    {
        ArgumentNullException.ThrowIfNull(set);
        return (set.Operation.BinaryQueryExpressionType == BinaryQueryExpressionType.Intersect
                && set.First is BoundSetOperation { Operation.BinaryQueryExpressionType: not BinaryQueryExpressionType.Intersect })
            || (set.First is BoundSetOperation first && Regrouped(first))
            || (set.Second is BoundSetOperation second && Regrouped(second));
    }
}
