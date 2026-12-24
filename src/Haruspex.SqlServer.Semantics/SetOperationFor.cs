using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// <c>FOR XML</c> or <c>FOR JSON</c> on a query of a set operation, which SQL Server refuses as it parses the text (1086), over a missing
/// table too, unless an <c>INTERSECT</c> stands beside that query; then it is created, and the clause is that query's alone (observed:
/// <c>A_for_clause_on_a_query_of_a_set_operation_is_refused_unless_an_intersect_stands_beside_it</c>).
/// </summary>
/// <remarks>
/// A clause that ends a set operation is on its last query: <c>a UNION b FOR JSON PATH</c> in a subquery, a derived table, a CTE, or as a
/// view's or inline function's own query. The server takes <c>INTERSECT</c> before the others, so <c>a UNION b INTERSECT c FOR …</c> is
/// created and <c>a INTERSECT b UNION c FOR …</c> refused. A statement's own set operation takes the clause as a whole, whatever its
/// operators, and has it on itself as parsed; its queries can have none.
/// </remarks>
public static class SetOperationFor
{
    /// <summary>The first such clause in <paramref name="fragment"/> that is refused, and where it stands; null where there is none.</summary>
    /// <param name="fragment">A module's body, a view's or inline function's query, or a query file.</param>
    public static (ModuleRefusal Why, int Offset)? First(TSqlFragment fragment)
    {
        ArgumentNullException.ThrowIfNull(fragment);
        var finder = new Finder((fragment as SelectStatement)?.QueryExpression);
        fragment.Accept(finder);
        return finder.Found;
    }

    /// <summary>The <c>FOR XML</c> or <c>FOR JSON</c> that <paramref name="query"/>, one query of a set operation, has for itself, parentheses looked through; null where it has none.</summary>
    /// <param name="query">The query as written.</param>
    public static ForClause? OfOne(QueryExpression query)
    {
        ArgumentNullException.ThrowIfNull(query);
        return ForClauses.Unwrapped(query).ForClause is { } clause and (XmlForClause or JsonForClause) ? clause : null;
    }

    /// <param name="own">A view's or inline function's own query, or null where statements are read.</param>
    private sealed class Finder(QueryExpression? own) : TSqlFragmentVisitor
    {
        private readonly HashSet<QueryExpression> continued = [];

        private readonly Dictionary<QueryExpression, string> places = own is null ? [] : new() { [ForClauses.Unwrapped(own)] = "its own query" };

        public (ModuleRefusal Why, int Offset)? Found { get; private set; }

        public override void Visit(QueryDerivedTable node) => places[ForClauses.Unwrapped(node.QueryExpression)] = $"its derived table {ModuleRefusal.Shown(node.Alias?.Value ?? "")}";

        public override void Visit(CommonTableExpression node) => places[ForClauses.Unwrapped(node.QueryExpression)] = $"its CTE {ModuleRefusal.Shown(node.ExpressionName.Value)}";

        public override void Visit(ScalarSubquery node) => places[ForClauses.Unwrapped(node.QueryExpression)] = "a subquery in it";

        public override void Visit(BinaryQueryExpression node)
        {
            // The parser gives a chain left to right, the last operation outermost; each is read once, from there.
            if (continued.Contains(node))
                return;
            var queries = new List<QueryExpression>();
            var operators = new List<BinaryQueryExpressionType>();
            QueryExpression first = node;
            while (first is BinaryQueryExpression operation)
            {
                continued.Add(operation);
                queries.Insert(0, operation.SecondQueryExpression);
                operators.Insert(0, operation.BinaryQueryExpressionType);
                first = operation.FirstQueryExpression;
            }

            queries.Insert(0, first);
            for (var i = 0; i < queries.Count; i++)
            {
                var last = i == queries.Count - 1;
                if (OfOne(queries[i]) is not { } clause
                    || (i > 0 && operators[i - 1] == BinaryQueryExpressionType.Intersect)
                    || (!last && operators[i] == BinaryQueryExpressionType.Intersect))
                {
                    continue;
                }

                if (Found is null || clause.StartOffset < Found.Value.Offset)
                    Found = (ModuleRefusal.InSetOperation(places.GetValueOrDefault(node, "a query in it"), clause is XmlForClause ? "FOR XML" : "FOR JSON", ends: last && queries[i] is not QueryParenthesisExpression), clause.StartOffset);
            }
        }
    }
}
