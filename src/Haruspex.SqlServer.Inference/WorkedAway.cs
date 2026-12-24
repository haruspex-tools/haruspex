using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// What SQL Server may work away when it creates a module, before it looks at which columns a query reads: in <c>CASE WHEN 1 = 0 THEN id END</c>, <c>COALESCE(1, id)</c> and
/// <c>id = NULL</c> it never comes to <c>id</c>, nor in <c>CASE WHEN GROUPING(a) = 1 THEN id END</c> where every grouping set has <c>a</c>. It works out what has constants alone, and a comparison with a <c>NULL</c> it has worked out, and keeps anything else that reads a column, a
/// variable or a subquery, <c>id * 0</c> and <c>id + NULL</c> among them (observed: <c>What_the_server_works_away_is_not_said_to_be_read</c>).
/// </summary>
internal static class WorkedAway
{
    /// <summary>The functions without an argument that were seen to stay calls, none of which gives <c>NULL</c>; <c>PI()</c> is a constant.</summary>
    private static readonly BuiltInFunction[] Called = [ScalarFunctions.GetDate, ScalarFunctions.GetUtcDate, ScalarFunctions.SysDateTime, ScalarFunctions.NewId, ScalarFunctions.Rand];

    /// <summary>The parts of <paramref name="fragment"/> that may be worked away: none of the columns in them is surely read.</summary>
    /// <param name="fragment">A clause or an expression.</param>
    public static IReadOnlyList<TSqlFragment> In(TSqlFragment fragment)
    {
        ArgumentNullException.ThrowIfNull(fragment);
        var finder = new Finder();
        fragment.Accept(finder);
        return finder.Found;
    }

    /// <summary>Whether a call is of a function without an argument that surely stays one.</summary>
    /// <param name="call">A call.</param>
    public static bool IsCalled(FunctionCall call)
    {
        ArgumentNullException.ThrowIfNull(call);
        return call.Parameters.Count == 0 && Typer.TypingOf(call)?.Function is { } function && Called.Contains(function);
    }

    /// <summary>Whether <paramref name="value"/> surely stays an expression that reads something, whatever constants are beside it; false for a form that wasn't observed.</summary>
    /// <param name="value">An expression.</param>
    public static bool Stays(ScalarExpression value) => value switch
    {
        ColumnReferenceExpression { ColumnType: ColumnType.Regular } or VariableReference or ScalarSubquery => true,
        ParenthesisExpression inner => Stays(inner.Expression),
        UnaryExpression signed => Stays(signed.Expression),
        BinaryExpression binary => Stays(binary.FirstExpression) || Stays(binary.SecondExpression),
        CastCall cast => Stays(cast.Parameter),
        TryCastCall cast => Stays(cast.Parameter),
        ConvertCall convert => Stays(convert.Parameter),
        TryConvertCall convert => Stays(convert.Parameter),
        LeftFunctionCall left => left.Parameters.Any(Stays),
        RightFunctionCall right => right.Parameters.Any(Stays),
        FunctionCall { OverClause: not null } => true,

        // The type an ISJSON looks for is parsed as a column, but the server works ISJSON(NULL, VALUE) out as NULL. It keeps the call where the literal is any other, which isn't said here.
        FunctionCall call when Typer.TypingOf(call)?.Function == ScalarFunctions.IsJson => call.Parameters is [var text, ..] && Stays(text),

        // Where every grouping set has the column, the server works a GROUPING of it out as 0.
        FunctionCall call when GroupRefusals.IsGrouping(call) => false,
        FunctionCall call => Typer.IsAggregate(call) || call.Parameters.Any(Stays),
        CoalesceExpression coalesce => Stays(coalesce.Expressions[0]),
        NullIfExpression pair => IsKept(pair.FirstExpression, pair.SecondExpression),
        IIfCall choice => IsKept(choice.Predicate),
        SearchedCaseExpression searched => IsKept(searched.WhenClauses[0].WhenExpression),
        SimpleCaseExpression simple => IsKept(simple.InputExpression, simple.WhenClauses[0].WhenExpression),
        _ => false,
    };

    /// <summary>Whether a value surely isn't a <c>NULL</c> that is known when the module is created, which a comparison with it would come to.</summary>
    private static bool IsGiven(ScalarExpression value) => value switch
    {
        NullLiteral => false,
        Literal => true,
        ParenthesisExpression inner => IsGiven(inner.Expression),
        UnaryExpression signed => IsGiven(signed.Expression),
        CastCall { Parameter: Literal and not NullLiteral } or ConvertCall { Parameter: Literal and not NullLiteral } => true,
        FunctionCall call when IsCalled(call) || GroupRefusals.IsGrouping(call) => true,
        _ => Stays(value),
    };

    /// <summary>Whether a comparison of two values surely isn't worked out.</summary>
    private static bool IsKept(ScalarExpression one, ScalarExpression other) => IsGiven(one) && IsGiven(other) && (Stays(one) || Stays(other));

    /// <summary>Whether a condition surely isn't worked out, nor any part of it: one part may decide the whole, as <c>1 = 0</c> does beside an <c>AND</c>.</summary>
    private static bool IsKept(BooleanExpression condition) => condition switch
    {
        BooleanParenthesisExpression inner => IsKept(inner.Expression),
        BooleanNotExpression not => IsKept(not.Expression),
        BooleanBinaryExpression both => IsKept(both.FirstExpression) && IsKept(both.SecondExpression),
        BooleanComparisonExpression compared => IsKept(compared.FirstExpression, compared.SecondExpression),
        DistinctPredicate compared => IsKept(compared.FirstExpression, compared.SecondExpression),
        BooleanIsNullExpression isNull => Stays(isNull.Expression),
        LikePredicate like => IsKept(like.FirstExpression, like.SecondExpression) && (like.EscapeExpression is null || IsGiven(like.EscapeExpression)),
        InPredicate { Subquery: not null } among => IsGiven(among.Expression),
        InPredicate among => among.Values.All(v => IsKept(among.Expression, v)),
        SubqueryComparisonPredicate compared => IsGiven(compared.Expression),

        // It is two comparisons, and 1 BETWEEN 2 AND id is worked out from the first.
        BooleanTernaryExpression between => IsKept(between.FirstExpression, between.SecondExpression) && IsKept(between.FirstExpression, between.ThirdExpression),
        ExistsPredicate => true,
        _ => false,
    };

    private sealed class Finder : TSqlFragmentVisitor
    {
        public List<TSqlFragment> Found { get; } = [];

        public override void Visit(BooleanExpression node)
        {
            if (!IsKept(node))
                Found.Add(node);
        }

        public override void Visit(SearchedCaseExpression node) => Branches(node, node.WhenClauses, w => IsKept(w.WhenExpression));

        public override void Visit(SimpleCaseExpression node)
        {
            // The input is read by its comparisons alone.
            if (!IsKept(node.InputExpression, node.WhenClauses[0].WhenExpression))
                Found.Add(node);
            Branches(node, node.WhenClauses, w => IsKept(node.InputExpression, w.WhenExpression));
        }

        public override void Visit(IIfCall node)
        {
            if (!IsKept(node.Predicate))
                Found.AddRange([node.ThenExpression, node.ElseExpression]);
        }

        public override void Visit(CoalesceExpression node) => Found.AddRange(node.Expressions.SkipWhile(Stays).Skip(1));

        public override void Visit(NullIfExpression node)
        {
            if (!IsKept(node.FirstExpression, node.SecondExpression))
                Found.Add(node);
        }

        /// <summary>From the first branch whose condition may be worked out, no branch is surely there, nor is the <c>ELSE</c>.</summary>
        private void Branches<T>(CaseExpression node, IList<T> branches, Func<T, bool> isKept)
            where T : WhenClause
        {
            var kept = branches.TakeWhile(isKept).Count();
            if (kept == branches.Count)
                return;
            Found.AddRange(branches.Skip(kept));
            if (node.ElseExpression is { } other)
                Found.Add(other);
        }
    }
}
