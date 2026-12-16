using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// A <c>WITH</c> that names a CTE twice, which SQL Server refuses (error 239, observed:
/// <c>A_with_that_names_a_cte_twice_is_refused</c>), so no statement with one is ever run, and none is typed: each reader of a
/// <c>WITH</c> asks here first rather than letting one of the two win. Two names are one as the database's collation compares them
/// (<see cref="NameComparison"/>), which doesn't settle every pair, and a <c>WITH</c> whose names may or may not be one isn't typed
/// either.
/// </summary>
/// <remarks>
/// A pair the comparison calls the same is refused, one it doesn't settle is unknown, and one it calls different is two CTEs, which
/// every lookup binds apart under the same comparison (observed: <c>A_with_whose_ctes_differ_only_in_case_or_accent_is_refused_or_two_by_the_collation</c>:
/// <c>a</c> and <c>A</c> are refused under <c>_CI</c> and are two under <c>_CS</c> and <c>_BIN2</c>, and <c>a</c> and <c>á</c> are
/// refused under <c>_AI</c>). The comparison leaves a pair that differs only in accents unsettled, under <c>_AI</c> too, since which
/// characters an accent-insensitive collation takes for which isn't modelled; refusing such a pair would be true, but no more than
/// leaving it unknown claims.
/// </remarks>
public static class CommonTables
{
    /// <summary>
    /// The first CTE of <paramref name="with"/> whose name an earlier one's is, or may be, under <paramref name="names"/>, and why
    /// the statement isn't typed; null when every name is its own.
    /// </summary>
    /// <param name="with">The statement's <c>WITH</c>.</param>
    /// <param name="names">How the database compares names.</param>
    public static (CommonTableExpression At, string Why)? Repeated(WithCtesAndXmlNamespaces? with, NameComparison names)
    {
        ArgumentNullException.ThrowIfNull(names);
        var ctes = with?.CommonTableExpressions ?? [];
        for (var i = 1; i < ctes.Count; i++)
        {
            for (var j = 0; j < i; j++)
            {
                var earlier = ctes[j].ExpressionName.Value;
                var later = ctes[i].ExpressionName.Value;
                switch (names.Compare(earlier, later))
                {
                    case NameMatch.Same:
                        return (ctes[i], $"its WITH names the CTE {later.TrimEnd(' ')} twice, which SQL Server refuses (error 239)");
                    case NameMatch.Unsure:
                        return (ctes[i], $"its WITH names the CTEs {earlier} and {later}, which may be one name under {names.Describe}, which SQL Server refuses (error 239), or two, which is not modelled");
                }
            }
        }

        return null;
    }
}
