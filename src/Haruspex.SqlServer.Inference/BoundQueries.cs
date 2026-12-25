using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Inference;

/// <summary>The single queries a query is made of.</summary>
internal static class BoundQueries
{
    /// <summary>The queries of every set operation in <paramref name="query"/>, in the order written, or the query itself where it is one.</summary>
    /// <param name="query">A query.</param>
    public static IEnumerable<BoundQuery> Of(BoundQuery query) => query switch
    {
        BoundParenthesis parenthesis => Of(parenthesis.Inner),
        BoundSetOperation set => Of(set.First).Concat(Of(set.Second)),
        _ => [query],
    };
}
