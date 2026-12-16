using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// A <c>WITH</c> that names a CTE twice, which SQL Server refuses (error 239, observed:
/// <c>A_with_that_names_a_cte_twice_is_refused</c>), so no statement with one is ever run, and none is typed: each reader of a
/// <c>WITH</c> asks here first rather than letting one of the two win.
/// </summary>
public static class CommonTables
{
    /// <summary>The first CTE of <paramref name="with"/> whose name an earlier one has; null when every name is its own.</summary>
    /// <remarks>
    /// Names are compared without case. Under a database collation that compares by case the server takes <c>a</c> and <c>A</c> for
    /// two CTEs (observed), and such a statement is then refused here though it runs, which claims less.
    /// </remarks>
    public static CommonTableExpression? Repeated(WithCtesAndXmlNamespaces? with)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return with?.CommonTableExpressions.FirstOrDefault(c => !seen.Add(c.ExpressionName.Value));
    }

    /// <summary>Why a statement whose <c>WITH</c> repeats <paramref name="cte"/>'s name is not typed.</summary>
    public static string Refused(CommonTableExpression cte)
    {
        ArgumentNullException.ThrowIfNull(cte);
        return $"its WITH names the CTE {cte.ExpressionName.Value} twice, which SQL Server refuses (error 239)";
    }
}
