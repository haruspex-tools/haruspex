using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// Whether a query is a plain lookup: a query of one table that asks nothing else of any other. Over a table that SQL Server may scan for a key (<see cref="Table.KeyScan"/>), the
/// server was seen to seek the key of a plain lookup alone (observed: A_plain_lookup_is_sought_whatever_the_table_and_whatever_it_is_read_through). No rule of the server's is
/// known to say so, so this is an allow list: it names each piece of a query it knows, and a query with any other isn't plain.
/// </summary>
internal static class PlainLookup
{
    /// <summary>Whether a query's text is a plain lookup's, whatever its one source is.</summary>
    public static bool Is(QuerySpecification query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var pieces = new Pieces(query);
        query.Accept(pieces);
        return pieces.AreAllKnown;
    }

    /// <summary>
    /// Whether the table itself adds nothing to a query of it: no security policy, whose predicate the server adds to the query (observed:
    /// A_security_policy_that_reads_a_table_has_a_plain_lookup_scanned), and no computed column that may read another table (observed:
    /// A_computed_column_that_reads_a_table_has_a_plain_lookup_scanned).
    /// </summary>
    public static bool Is(Table table)
    {
        ArgumentNullException.ThrowIfNull(table);
        return table.SecurityPolicy is null && table.Columns.All(c =>
        {
            if (c.ComputedExpression is not { } expression)
                return true;
            var pieces = new Pieces(null);
            expression.Accept(pieces);
            return pieces.AreAllKnown;
        });
    }

    /// <param name="whole">The query, the one <c>SELECT</c> known; null for an expression.</param>
    private sealed class Pieces(QuerySpecification? whole) : TSqlFragmentVisitor
    {
        public bool AreAllKnown { get; private set; } = true;

        public override void Visit(TSqlFragment node) => AreAllKnown &= IsKnown(node);

        /// <summary>A derived table is asked by itself, as a view is.</summary>
        public override void ExplicitVisit(QueryDerivedTable node)
        {
        }

        private bool IsKnown(TSqlFragment node) => node switch
        {
            QuerySpecification query => ReferenceEquals(query, whole),
            FunctionCall { CallTarget: null, OverClause: null } call =>
                BuiltInFunctions.Named(call.FunctionName.Value, FunctionForm.Scalar) is not null || BuiltInFunctions.Named(call.FunctionName.Value, FunctionForm.Aggregate) is not null,
            FunctionCall => false,
            FromClause from => from.TableReferences.Count == 1,
            TopRowFilter top => !top.Percent && !top.WithTies,
            GroupByClause group => group is { GroupByOption: GroupByOption.None, All: false },
            NamedTableReference or SchemaObjectFunctionTableReference
                or WhereClause or HavingClause or OrderByClause or OffsetClause or ExpressionWithSortOrder or ExpressionGroupingSpecification or JsonForClause or JsonForClauseOption
                or SelectScalarExpression or SelectStarExpression or SelectSetVariable
                or Literal or ColumnReferenceExpression or VariableReference or GlobalVariableExpression
                or Identifier or MultiPartIdentifier or IdentifierOrValueExpression or DataTypeReference
                or BinaryExpression or UnaryExpression or ParenthesisExpression or CaseExpression or WhenClause or CoalesceExpression or NullIfExpression or IIfCall
                or CastCall or TryCastCall or ConvertCall or TryConvertCall or LeftFunctionCall or RightFunctionCall or ParameterlessCall or AtTimeZoneCall
                or BooleanComparisonExpression or BooleanBinaryExpression or BooleanNotExpression or BooleanParenthesisExpression or BooleanIsNullExpression or BooleanTernaryExpression
                or LikePredicate or InPredicate or DistinctPredicate => true,
            _ => false,
        };
    }
}
