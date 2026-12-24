using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// Which expressions surely stay expressions to SQL Server, neither a constant nor the column inside them. It works out what it can when it
/// creates a module, so <c>CASE WHEN 1=1 THEN id END</c> is the column <c>id</c> to it, as <c>CAST(id AS int)</c> is where the column may be null, and <c>LEN('a')</c> a constant, where
/// <c>id+0</c>, <c>UPPER('a')</c> and <c>ISNULL(id, id)</c> are what they are written as (observed: <c>RefusedClauseObservationTests</c>).
/// </summary>
internal static class ComputedExpression
{
    /// <summary>The functions without an argument that were seen to stay calls; <c>PI()</c> is a constant.</summary>
    private static readonly BuiltInFunction[] Called = [ScalarFunctions.GetDate, ScalarFunctions.GetUtcDate, ScalarFunctions.SysDateTime, ScalarFunctions.NewId, ScalarFunctions.Rand];

    /// <summary>Whether <paramref name="expression"/> surely is one; false for a form that wasn't observed.</summary>
    /// <param name="expression">An expression, out of its parentheses.</param>
    public static bool Surely(ScalarExpression expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        if (expression is PrimaryExpression { Collation: not null })
            return false;
        return expression switch
        {
            ScalarSubquery => true,
            BinaryExpression or LeftFunctionCall or RightFunctionCall or UnaryExpression { UnaryExpressionType: not UnaryExpressionType.Positive } => Reads(expression),
            FunctionCall { Parameters.Count: 0 } call => Typer.TypingOf(call)?.Function is { } function && Called.Contains(function),
            FunctionCall call => call.OverClause is not null || Typer.IsAggregate(call) || Reads(call),

            // A condition that reads nothing, or has a NULL, an AND or an OR in it, may be worked out: CASE id WHEN NULL THEN 1 ELSE id END is the column id.
            SearchedCaseExpression searched => searched.WhenClauses.All(w => w.WhenExpression switch
            {
                BooleanComparisonExpression compared => Reads(compared) && IsGiven(compared.FirstExpression) && IsGiven(compared.SecondExpression),
                LikePredicate like => Reads(like) && IsGiven(like.FirstExpression) && IsGiven(like.SecondExpression),
                _ => false,
            }),
            SimpleCaseExpression simple => simple.InputExpression is ColumnReferenceExpression or VariableReference && simple.WhenClauses.All(w => IsGiven(w.WhenExpression)),
            _ => false,
        };
    }

    /// <summary>Whether a value is a column, a variable or a literal that isn't <c>NULL</c>.</summary>
    private static bool IsGiven(ScalarExpression value) => value is ColumnReferenceExpression or VariableReference or (Literal and not NullLiteral);

    private static bool Reads(TSqlFragment fragment)
    {
        var finder = new Finder();
        fragment.Accept(finder);
        return finder.Found;
    }

    private sealed class Finder : TSqlFragmentVisitor
    {
        public bool Found { get; private set; }

        public override void Visit(ColumnReferenceExpression node) => Found |= node.ColumnType == ColumnType.Regular;

        public override void Visit(VariableReference node) => Found = true;
    }
}
