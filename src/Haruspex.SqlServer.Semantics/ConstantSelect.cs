using System.Collections.Frozen;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// A <c>WITH</c> that defines a CTE for a <c>SELECT</c> of values alone, <c>WITH c AS (…) SELECT 5 AS z</c>, which SQL Server refuses as
/// it parses the text (422), whatever the CTE reads (observed:
/// <c>A_with_that_defines_a_cte_for_a_select_of_values_alone_is_refused_at_create</c>).
/// </summary>
/// <remarks>
/// <para>
/// Whether the statement reads the CTE isn't what decides it: <c>SELECT 5 AS z WHERE 1 = 1</c> doesn't, and is created. It is
/// refused where the statement needs no query: a <c>SELECT</c> of its own, with no clause but its select list (and a <c>WINDOW</c>), whose
/// values hold no subquery, aggregate, window function, <c>NEXT VALUE FOR</c>, or call of a user's function or a type's method. Where
/// it sets variables, a user's function or a method doesn't count as one: <c>SELECT @n = dbo.f(1)</c> is refused and
/// <c>SELECT dbo.f(1) AS z</c> is created. A cursor's query, a view's, and an <c>INSERT</c>'s are never refused for it.
/// </para>
/// <para>
/// Each kind of expression and each built-in function listed here was seen to be refused, so one that isn't listed says nothing.
/// </para>
/// </remarks>
public static class ConstantSelect
{
    /// <summary>The expressions, and the parts of them, that need no query.</summary>
    private static readonly FrozenSet<Type> Values = new[]
    {
        typeof(IntegerLiteral), typeof(NumericLiteral), typeof(RealLiteral), typeof(MoneyLiteral), typeof(StringLiteral), typeof(BinaryLiteral), typeof(NullLiteral), typeof(OdbcLiteral), typeof(IdentifierLiteral),
        typeof(VariableReference), typeof(GlobalVariableExpression), typeof(ColumnReferenceExpression), typeof(ParameterlessCall),
        typeof(ParenthesisExpression), typeof(UnaryExpression), typeof(BinaryExpression), typeof(AtTimeZoneCall),
        typeof(CastCall), typeof(TryCastCall), typeof(ConvertCall), typeof(TryConvertCall), typeof(ParseCall), typeof(TryParseCall),
        typeof(CoalesceExpression), typeof(NullIfExpression), typeof(IIfCall), typeof(SearchedCaseExpression), typeof(SearchedWhenClause), typeof(SimpleCaseExpression), typeof(SimpleWhenClause),
        typeof(LeftFunctionCall), typeof(RightFunctionCall), typeof(OdbcFunctionCall), typeof(PartitionFunctionCall), typeof(AIGenerateEmbeddingsFunctionCall), typeof(JsonKeyValue),
        typeof(BooleanComparisonExpression), typeof(BooleanBinaryExpression), typeof(BooleanNotExpression), typeof(BooleanParenthesisExpression), typeof(BooleanIsNullExpression),
        typeof(BooleanTernaryExpression), typeof(InPredicate), typeof(LikePredicate), typeof(DistinctPredicate), typeof(FullTextPredicate), typeof(RegexpLikePredicate),
        typeof(SelectScalarExpression), typeof(SelectSetVariable), typeof(SelectStarExpression), typeof(IdentifierOrValueExpression),
        typeof(Identifier), typeof(MultiPartIdentifier), typeof(SchemaObjectName), typeof(SqlDataTypeReference), typeof(UserDataTypeReference), typeof(XmlDataTypeReference), typeof(VectorDataTypeReference),
    }.ToFrozenSet();

    /// <summary>The aggregates the server takes for values here: they need a <c>GROUP BY</c>, which this has none of.</summary>
    private static readonly FrozenSet<BuiltInFunction> OfAGroup = new[] { AggregateFunctions.Grouping, AggregateFunctions.GroupingId }.ToFrozenSet();

    /// <summary>
    /// The first such statement in <paramref name="body"/>, reached or not, and where it ends, since the server finds it only once it
    /// has read the statement: what it refuses inside the statement as it parses comes first. Null where there is none.
    /// </summary>
    /// <param name="body">A module's statements, or a query file's; never a view's or an inline function's query.</param>
    public static (ModuleRefusal Why, int Offset)? First(StatementList body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var finder = new Finder();
        body.Accept(finder);
        return finder.Found;
    }

    private static bool NeedsNoQuery(SelectStatement select)
    {
        if (select is not { Into: null, On: null, OptimizerHints.Count: 0, ComputeClauses.Count: 0 }
            || Inner(select.QueryExpression) is not
            {
                FromClause: null, WhereClause: null, GroupByClause: null, HavingClause: null, OrderByClause: null, OffsetClause: null, ForClause: null,
                TopRowFilter: null, UniqueRowFilter: not UniqueRowFilter.Distinct,
            } query)
        {
            return false;
        }

        var reader = new Reader(query.SelectElements.Any(e => e is SelectSetVariable));
        foreach (var element in query.SelectElements)
            element.Accept(reader);
        return reader.OnlyValues;
    }

    /// <summary>The one query inside parentheses that have no clause of their own; null for a set operation.</summary>
    private static QuerySpecification? Inner(QueryExpression query) => query switch
    {
        QuerySpecification specification => specification,
        QueryParenthesisExpression { OrderByClause: null, OffsetClause: null, ForClause: null } parenthesis => Inner(parenthesis.QueryExpression),
        _ => null,
    };

    private sealed class Finder : TSqlFragmentVisitor
    {
        private readonly HashSet<SelectStatement> ofCursors = [];

        public (ModuleRefusal Why, int Offset)? Found { get; private set; }

        public override void Visit(CursorDefinition node)
        {
            if (node.Select is not null)
                ofCursors.Add(node.Select);
        }

        public override void Visit(SelectStatement node)
        {
            if (Found is null && node.WithCtesAndXmlNamespaces is { CommonTableExpressions: { Count: > 0 } ctes } && !ofCursors.Contains(node) && NeedsNoQuery(node))
                Found = (ModuleRefusal.UnreadCte(ctes[0].ExpressionName.Value), node.StartOffset + node.FragmentLength);
        }
    }

    /// <summary>Whether everything in a select list is one of <see cref="Values"/>.</summary>
    /// <param name="sets">Whether the <c>SELECT</c> sets variables.</param>
    private sealed class Reader(bool sets) : TSqlFragmentVisitor
    {
        public bool OnlyValues { get; private set; } = true;

        public override void Visit(TSqlFragment fragment) => OnlyValues &= fragment switch
        {
            FunctionCall { OverClause: null, WithinGroupClause: null } call => call.CallTarget is not null || IsValue(call),
            // What a user's function or a method is called on.
            MultiPartIdentifierCallTarget or ExpressionCallTarget or UserDefinedTypeCallTarget or UserDefinedTypePropertyAccess => sets,
            _ => Values.Contains(fragment.GetType()),
        };

        private static bool IsValue(FunctionCall call) =>
            BuiltInFunctions.Named(call.FunctionName.Value, FunctionForm.Aggregate) is { } aggregate
                ? OfAGroup.Contains(aggregate)
                : BuiltInFunctions.Named(call.FunctionName.Value, FunctionForm.Scalar) is not null;
    }
}
