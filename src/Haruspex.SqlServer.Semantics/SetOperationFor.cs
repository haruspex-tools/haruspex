using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// A derived table or CTE whose query puts <c>FOR XML</c> or <c>FOR JSON</c> after a set operation, which SQL Server refuses as it
/// parses the text (1086), over a missing table too (observed: <c>What_the_server_refuses_as_it_parses_is_reported_in_the_text_s_order</c>).
/// </summary>
public static class SetOperationFor
{
    /// <summary>The first such derived table or CTE in <paramref name="fragment"/>, and where its FOR clause stands; null where there is none.</summary>
    /// <param name="fragment">A module's body, a view's or function's query, or a query file.</param>
    public static (ModuleRefusal Why, int Offset)? First(TSqlFragment fragment)
    {
        ArgumentNullException.ThrowIfNull(fragment);
        var finder = new Finder();
        fragment.Accept(finder);
        return finder.Found;
    }

    private sealed class Finder : TSqlFragmentVisitor
    {
        public (ModuleRefusal Why, int Offset)? Found { get; private set; }

        public override void Visit(QueryDerivedTable node) => Check("derived table", node.Alias?.Value ?? "", node.QueryExpression);

        public override void Visit(CommonTableExpression node) => Check("CTE", node.ExpressionName.Value, node.QueryExpression);

        private void Check(string relation, string name, QueryExpression query)
        {
            if (Found is null && ForClauses.Unwrapped(query) is BinaryQueryExpression && ForClauses.Of(query) is { } clause and (XmlForClause or JsonForClause))
                Found = (ModuleRefusal.AfterSetOperation(relation, name, clause is XmlForClause ? "FOR XML" : "FOR JSON"), clause.StartOffset);
        }
    }
}
