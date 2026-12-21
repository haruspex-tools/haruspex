using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// What SQL Server refuses a module for because an operator doesn't take its operands' types (<see cref="OperandPairs"/>): the binary
/// operators, <c>~</c>, a minus, the comparisons, <c>IN</c>, <c>BETWEEN</c>, a simple <c>CASE</c>, <c>NULLIF</c>, a quantified
/// comparison and <c>LIKE</c>. Nothing is said where an operand's type isn't known exactly, so a refusal is told apart from what is
/// only not modelled (docs/decisions/0233-an-operator-the-server-refuses-refuses-its-module.md).
/// </summary>
/// <param name="level">The database's compatibility level, or null where it isn't known.</param>
internal sealed class OperatorRefusals(int? level) : ICreateCheck
{
    /// <summary>Each sign that a product takes from its first operand, and that product (<see cref="OperandTypes.Unsigned"/>).</summary>
    private readonly Dictionary<TSqlFragment, BinaryExpression> signed = new(ReferenceEqualityComparer.Instance);

    /// <summary>The products with a sign inside them, which the server groups otherwise than the parser does (<see cref="OperandTypes.SignsWithin"/>).</summary>
    private readonly HashSet<TSqlFragment> regrouped = new(ReferenceEqualityComparer.Instance);

    /// <inheritdoc/>
    public void Check(TSqlFragment node, CreateScope scope, List<PlacedRefusal> found)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(found);
        switch (node)
        {
            case BinaryExpression binary:
                Binary(binary, scope, found);
                break;
            case UnaryExpression { UnaryExpressionType: not UnaryExpressionType.Positive } unary when !regrouped.Contains(unary):
                var (whole, of) = signed.TryGetValue(unary, out var product) ? (product, scope.TypeOf(product)) : ((ScalarExpression)unary, scope.TypeOf(unary.Expression));
                if (of is not null && OperandPairs.Refusal(unary.UnaryExpressionType, of.Type, level) is { } error)
                {
                    // A minus before a string or binary literal, in parentheses or not, has an error of its own at every level (observed:
                    // OperandTypeObservationTests), where one before any other value of the type has the type's.
                    if (unary.UnaryExpressionType == UnaryExpressionType.Negative && ReferenceEquals(whole, unary) && InParentheses(unary.Expression) is StringLiteral or BinaryLiteral)
                        error = "403";
                    var symbol = unary.UnaryExpressionType == UnaryExpressionType.BitwiseNot ? "~" : "-";
                    Add(found, whole, new ModuleRefusal($"{Text(whole)} has an operand of {of.Text}, which SQL Server refuses (error {error})", UnaryRemedy(unary.UnaryExpressionType, symbol, of)));
                }

                break;

            case SetVariableStatement { Expression: { } value } set:
                Assignment(set, set.AssignmentKind, set.Variable, null, value, scope, found);
                break;
            case SelectSetVariable set:
                Assignment(set, set.AssignmentKind, set.Variable, null, set.Expression, scope, found);
                break;
            case AssignmentSetClause { NewValue: { } value } set:
                Assignment(set, set.AssignmentKind, set.Variable, set.Column, value, scope, found);
                break;

            // Outside an operator's own node, each comparison the server makes: of the operands in the order it checks them.
            case BooleanComparisonExpression comparison when OperatorOf(comparison.ComparisonType) is { } op:
                Pair(comparison, op, comparison.FirstExpression, comparison.SecondExpression, scope, found);
                break;
            case SubqueryComparisonPredicate quantified when OperatorOf(quantified.ComparisonType) is { } op:
                Pair(quantified, op, quantified.Expression, quantified.Subquery, scope, found);
                break;

            // IS DISTINCT FROM takes what = takes, and two values of xml or of json; beside a NULL literal it wasn't observed.
            case DistinctPredicate distinct when scope.TypeOf(distinct.FirstExpression)?.Type is { } l && scope.TypeOf(distinct.SecondExpression)?.Type is { } r
                && !(l.Type == r.Type && l.Type.IsAnyOf(BuiltInType.Xml, BuiltInType.Json)):
                Pair(distinct, PairOperator.Equality, distinct.FirstExpression, distinct.SecondExpression, scope, found);
                break;
            case BooleanTernaryExpression between:
                _ = Pair(between, PairOperator.Order, between.FirstExpression, between.SecondExpression, scope, found)
                    || Pair(between, PairOperator.Order, between.FirstExpression, between.ThirdExpression, scope, found);
                break;

            // The server checks a list from its end (observed: RefusedOperatorObservationTests).
            case InPredicate { Subquery: { } subquery } listed:
                Pair(listed, PairOperator.Equality, listed.Expression, subquery, scope, found);
                break;
            case InPredicate listed:
                _ = listed.Values.Reverse().Any(v => Pair(listed, PairOperator.Equality, listed.Expression, v, scope, found));
                break;
            case SimpleCaseExpression simple:
                _ = simple.WhenClauses.Any(w => Pair(w.WhenExpression, simple, PairOperator.Equality, simple.InputExpression, w.WhenExpression, scope, found));
                break;
            case NullIfExpression nullIf:
                Pair(nullIf, PairOperator.Equality, nullIf.FirstExpression, nullIf.SecondExpression, scope, found);
                break;
            case LikePredicate like:
                Pair(like, PairOperator.Like, like.FirstExpression, like.SecondExpression, scope, found);
                break;
        }
    }

    private void Binary(BinaryExpression binary, CreateScope scope, List<PlacedRefusal> found)
    {
        if (!regrouped.Contains(binary) && OperandTypes.SignsWithin(binary))
            Regroup(binary);
        if (regrouped.Contains(binary) || OperandTypes.OperatorOf(binary.BinaryExpressionType) is not { } op)
            return;

        // The outermost product comes first, and is what a sign before the chain is of.
        var left = OperandTypes.Unsigned(binary);
        if (!ReferenceEquals(left, binary.FirstExpression))
            signed.TryAdd(binary.FirstExpression, binary);
        else if (OperandTypes.IsProduct(binary))
            SignedChain(binary);
        if (scope.TypeOf(left) is { } l && scope.TypeOf(binary.SecondExpression) is { } r && OperandPairs.Refusal(op, l.Type, r.Type, level) is { } error)
        {
            var symbol = Symbol(binary.BinaryExpressionType);
            Add(found, binary, new ModuleRefusal($"{Text(binary)} has operands of {l.Text} and {r.Text}, which SQL Server refuses (error {error})", Remedy(op, symbol, l, r)));
        }
    }

    /// <summary>
    /// <c>x op= e</c>, whose operator takes what <c>x op (e)</c>'s does (observed:
    /// <c>RefusedOperatorObservationTests</c>). What <c>x</c> can't hold is another refusal.
    /// </summary>
    private void Assignment(TSqlFragment at, AssignmentKind kind, VariableReference? variable, ColumnReferenceExpression? column, ScalarExpression value, CreateScope scope, List<PlacedRefusal> found)
    {
        if (kind == AssignmentKind.Equals || (column as ScalarExpression ?? variable) is not { } assigned || Typer.Compound(kind, assigned, value, at) is not { } operation
            || OperandTypes.OperatorOf(operation.BinaryExpressionType) is not { } op)
        {
            return;
        }

        if ((column is not null ? scope.TypeOfAssigned(column) : scope.TypeOf(variable)) is { } l && scope.TypeOf(value) is { } r && OperandPairs.Refusal(op, l.Type, r.Type, level) is { } error)
        {
            var symbol = Symbol(operation.BinaryExpressionType);
            Add(found, at, new ModuleRefusal(
                $"{Text(at).TrimEnd(';')} has operands of {l.Text} and {r.Text}, which SQL Server refuses (error {error})",
                Converted(r).Any(t => OperandPairs.Refusal(op, l.Type, t, level ?? 170) is null) ? $"convert the value to a type {symbol} takes beside {l.Text}" : $"write it without {symbol}="));
        }
    }

    /// <summary>Records every operator of <paramref name="expression"/> down to parentheses as one whose operands aren't known.</summary>
    private void Regroup(ScalarExpression? expression)
    {
        if (expression is UnaryExpression sign)
        {
            regrouped.Add(sign);
            Regroup(sign.Expression);
        }
        else if (expression is BinaryExpression binary)
        {
            regrouped.Add(binary);
            Regroup(binary.FirstExpression);
            Regroup(binary.SecondExpression);
        }
    }

    /// <summary>Records that the sign before a chain of products is of the whole chain, not of the first product in it.</summary>
    private void SignedChain(BinaryExpression outermost)
    {
        var first = outermost.FirstExpression;
        while (first is BinaryExpression inner && OperandTypes.IsProduct(inner))
            first = inner.FirstExpression;
        if (first is UnaryExpression { UnaryExpressionType: not UnaryExpressionType.BitwiseNot })
            signed.TryAdd(first, outermost);
    }

    private bool Pair(TSqlFragment whole, PairOperator op, ScalarExpression left, ScalarExpression right, CreateScope scope, List<PlacedRefusal> found) =>
        Pair(whole, whole, op, left, right, scope, found);

    /// <summary>Whether the server refuses to compare <paramref name="left"/> with <paramref name="right"/> in <paramref name="whole"/>, which is then added.</summary>
    private bool Pair(TSqlFragment at, TSqlFragment whole, PairOperator op, ScalarExpression left, ScalarExpression right, CreateScope scope, List<PlacedRefusal> found)
    {
        if (scope.TypeOf(left) is not { } l || scope.TypeOf(right) is not { } r || OperandPairs.Refusal(op, l.Type, r.Type, level) is not { } error)
            return false;
        var why = op == PairOperator.Like
            ? $"{Text(whole)} has operands of {l.Text} and {r.Text}, which SQL Server refuses (error {error})"
            : $"{Text(whole)} compares {l.Text} with {r.Text}, which SQL Server refuses (error {error})";
        Add(found, at, new ModuleRefusal(why, Remedy(op, op == PairOperator.Like ? "LIKE" : "the comparison", l, r)));
        return true;
    }

    private static void Add(List<PlacedRefusal> found, TSqlFragment at, ModuleRefusal why) =>
        found.Add(new PlacedRefusal(at, at.StartOffset + at.FragmentLength, why));

    // ---- what to do instead --------------------------------------------------------------------------------------------------

    /// <summary>
    /// What creates the module: one operand converted where that is enough, both where it takes both, and otherwise the module
    /// without the operator. Worked out from the pairs the operator takes and the conversions <c>CAST</c> makes, both held to the server's.
    /// </summary>
    private string Remedy(PairOperator op, string symbol, OperandType left, OperandType right)
    {
        bool Takes(ScalarType? l, ScalarType? r) => OperandPairs.Refusal(op, l, r, level ?? 170) is null;
        var lefts = Converted(left).ToList();
        var rights = Converted(right).ToList();
        if (lefts.Any(l => Takes(l, right.Type)) || rights.Any(r => Takes(left.Type, r)))
            return $"convert one of them to a type {symbol} takes beside the other";
        return lefts.Any(l => rights.Any(r => Takes(l, r))) ? $"convert both to types {symbol} takes" : $"write it without {symbol}";
    }

    private string UnaryRemedy(UnaryExpressionType op, string symbol, OperandType operand) =>
        Converted(operand).Any(t => OperandPairs.Refusal(op, t, level ?? 170) is null) ? $"convert it to a type {symbol} takes" : $"write it without {symbol}";

    /// <summary>The types <c>CAST</c> converts an operand to; a NULL literal to any.</summary>
    private static IEnumerable<ScalarType> Converted(OperandType operand) =>
        BuiltInType.All
            .Where(to => operand.Type is not { Type: var from } || ConversionChart.Of(from, to) is ConversionKind.Implicit or ConversionKind.Explicit)
            .Select(ScalarType.Of);

    // ---- operators -----------------------------------------------------------------------------------------------------------

    private static PairOperator? OperatorOf(BooleanComparisonType type) => type switch
    {
        BooleanComparisonType.Equals or BooleanComparisonType.NotEqualToBrackets or BooleanComparisonType.NotEqualToExclamation => PairOperator.Equality,
        BooleanComparisonType.GreaterThan or BooleanComparisonType.LessThan or BooleanComparisonType.GreaterThanOrEqualTo or BooleanComparisonType.LessThanOrEqualTo
            or BooleanComparisonType.NotLessThan or BooleanComparisonType.NotGreaterThan => PairOperator.Order,
        _ => null,
    };

    private static string Symbol(BinaryExpressionType type) => type switch
    {
        BinaryExpressionType.Add => "+",
        BinaryExpressionType.Subtract => "-",
        BinaryExpressionType.Multiply => "*",
        BinaryExpressionType.Divide => "/",
        BinaryExpressionType.Modulo => "%",
        BinaryExpressionType.BitwiseAnd => "&",
        BinaryExpressionType.BitwiseOr => "|",
        BinaryExpressionType.BitwiseXor => "^",
        BinaryExpressionType.LeftShift => "<<",
        BinaryExpressionType.RightShift => ">>",
        _ => "||",
    };

    private static ScalarExpression InParentheses(ScalarExpression expression)
    {
        while (expression is ParenthesisExpression { Expression: { } inner })
            expression = inner;
        return expression;
    }

    private static string Text(TSqlFragment fragment) => FragmentText.OneLine(fragment);
}
