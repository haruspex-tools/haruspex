using System.Globalization;
using System.Numerics;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// Whether a condition can raise an error at run time: the one place that decides it. README.md in this folder, "Conditions that
// can't raise", gives the rules, and decision 0161 why; StatementFlowObservationTests.Raises.cs holds the observations. Anything
// not listed there may raise, which claims less: the refusal walk then follows a path that failed and goes on.
internal sealed partial class Typer
{
    /// <summary>
    /// Whether <paramref name="condition"/> can't raise an error at run time, under any session setting: <c>NOT</c>, <c>AND</c> and
    /// <c>OR</c> over <c>IS [NOT] NULL</c>, comparisons, <c>BETWEEN</c>, <c>IN</c> of a list and <c>LIKE</c> of a pattern whose type
    /// can't be max and without <c>ESCAPE</c>,
    /// each of operands that read a variable or a literal (or <c>ISNULL</c> or <c>COALESCE</c> of them) and that the server compares
    /// without a conversion that can fail. False for anything else: arithmetic, a conversion that may fail, a function, a subquery.
    /// </summary>
    /// <param name="condition">An <c>IF</c>'s condition.</param>
    /// <param name="scope">What its variables are.</param>
    internal bool NeverRaises(BooleanExpression condition, ReadScope scope)
    {
        return condition switch
        {
            BooleanParenthesisExpression parenthesis => NeverRaises(parenthesis.Expression, scope),
            BooleanNotExpression not => NeverRaises(not.Expression, scope),
            BooleanBinaryExpression binary => NeverRaises(binary.FirstExpression, scope) && NeverRaises(binary.SecondExpression, scope),
            BooleanIsNullExpression isNull => Quiet(isNull.Expression) is not null,
            BooleanComparisonExpression comparison => Comparable(Quiet(comparison.FirstExpression), Quiet(comparison.SecondExpression)),
            BooleanTernaryExpression between when Quiet(between.FirstExpression) is { } value =>
                Comparable(value, Quiet(between.SecondExpression)) && Comparable(value, Quiet(between.ThirdExpression)),
            InPredicate { Subquery: null } list when Quiet(list.Expression) is { } value => list.Values.All(v => Comparable(value, Quiet(v))),

            // LIKE converts both sides to strings; of strings that conversion is only to Unicode. But a pattern of a max type past
            // 8,000 bytes is cut short with an error (8152), and an ESCAPE of more than one character fails (506), so neither is
            // counted (observed: A_like_pattern_of_a_max_type_past_8000_bytes_raises_and_one_of_another_type_never_does).
            LikePredicate { EscapeExpression: null } like => Text(Quiet(like.FirstExpression)) && Text(Quiet(like.SecondExpression)) && Bounded(like.SecondExpression),
            _ => false,
        };

        static bool Text(QuietOperand? operand) => operand is { IsNull: true } or { Type.Type.Family: TypeFamily.String };

        // A LIKE pattern whose type can't be max: a variable declared so, a literal the server types with its length (at most 4,000
        // UTF-16 code units, or 2,000 characters of varchar, which take at most four bytes each, so never past 8,000 bytes; longer
        // ones the server types max), NULL, or ISNULL of such a first argument, whose type it takes. COALESCE takes its widest
        // argument's length, and anything else isn't known not to be max.
        bool Bounded(ScalarExpression pattern) => pattern switch
        {
            ParenthesisExpression { Collation: null } parenthesis => Bounded(parenthesis.Expression),
            NullLiteral => true,
            StringLiteral literal when !literal.Value.Contains("$(", StringComparison.Ordinal) => literal.Value.Length <= (literal.IsNational ? 4000 : 2000),
            VariableReference => Quiet(pattern) is { Type: { Type.Family: TypeFamily.String, Length: not -1 } },
            FunctionCall { CallTarget: null, Parameters: [var first, _] } call when BuiltInFunctions.Named(call.FunctionName.Value, FunctionForm.Scalar) == ScalarFunctions.IsNull => Bounded(first),
            _ => false,
        };

        // Read for its type only when its every part can't raise: a variable, a literal, and ISNULL or COALESCE of them.
        QuietOperand? Quiet(ScalarExpression expression)
        {
            switch (expression)
            {
                case PrimaryExpression { Collation: not null }:
                    return null;
                case ParenthesisExpression parenthesis:
                    return Quiet(parenthesis.Expression);
                case NullLiteral:
                    return new QuietOperand(null, IsNull: true);

                // Reading a variable can't fail, whatever its type, so IS NULL of one never raises; it holds its declared type,
                // to which every assignment converts.
                case VariableReference variable:
                    return new QuietOperand(DeclaredShape(Binder.Resolve(variable, scope.Names)) is ScalarShape { BuiltIn: var declared } ? declared : null, IsNull: false);
                case IntegerLiteral or StringLiteral or UnaryExpression { UnaryExpressionType: UnaryExpressionType.Negative or UnaryExpressionType.Positive, Expression: IntegerLiteral }:
                    return TypeOf(Expression(expression, scope)) is { } literal ? new QuietOperand(literal, IsNull: false) : null;

                // COALESCE's type is its arguments' of highest precedence, so among integers or among strings it only widens.
                // Each of those has a precedence.
                case CoalesceExpression coalesce:
                    var arguments = coalesce.Expressions.Select(Quiet).OfType<QuietOperand>().ToList();
                    if (arguments.Count < coalesce.Expressions.Count || !(arguments.All(Integral) || arguments.All(a => a is { IsNull: true } or { Type.Type.Family: TypeFamily.String })))
                        return null;
                    var typed = arguments.Select(a => a.Type).OfType<ScalarType>().ToList();
                    return typed.Count == 0 ? new QuietOperand(null, IsNull: true) : new QuietOperand(typed.Aggregate((x, y) => x.Type.RanksAtLeast(y.Type) is true ? x : y), IsNull: false);

                // ISNULL's type is its first argument's, to which the second is converted: a string is cut short without an error,
                // but an integer may overflow (220, 8115), unless the first is a bit, which takes any number, or the second fits.
                case FunctionCall { CallTarget: null, Parameters: [var first, var second] } call when BuiltInFunctions.Named(call.FunctionName.Value, FunctionForm.Scalar) == ScalarFunctions.IsNull:
                    return Quiet(first) is { Type: { } kept } checkedFirst && Quiet(second) is { } replacement && Replaces(kept, replacement, second) ? checkedFirst : null;
                default:
                    return null;
            }
        }
    }

    /// <summary>
    /// Whether two operands are compared without a conversion that may fail: either is NULL; both are integers or bits, which
    /// convert only to a wider integer; both are strings, which convert only to Unicode; or both are of one type that converts
    /// to nothing else (observed: Comparisons_that_convert_nothing_or_only_widen_never_raise). Null, an operand that may raise,
    /// is never compared quietly.
    /// </summary>
    private static bool Comparable(QuietOperand? a, QuietOperand? b) => (a, b) switch
    {
        (null, _) or (_, null) => false,
        ({ IsNull: true }, _) or (_, { IsNull: true }) => true,
        ({ Type: { } x }, { Type: { } y }) => (Integral(a) && Integral(b))
            || (x.Type.Family == TypeFamily.String && y.Type.Family == TypeFamily.String)
            || (x == y && x.Type.Family is TypeFamily.Decimal or TypeFamily.Money or TypeFamily.Approximate or TypeFamily.Binary or TypeFamily.DateAndTime or TypeFamily.Uuid),
        _ => false,
    };

    /// <summary>A bit or an integer, which the server compares by widening the narrower.</summary>
    private static bool Integral(QuietOperand operand) => operand is { IsNull: true } or { Type.Type.Family: TypeFamily.Bit or TypeFamily.Integer };

    /// <summary>Whether ISNULL's replacement converts to its first argument's type without an error.</summary>
    private static bool Replaces(ScalarType kept, QuietOperand replacement, ScalarExpression written) => replacement switch
    {
        { IsNull: true } => true,
        { Type: { } type } when kept.Type.Family == TypeFamily.String => type.Type.Family == TypeFamily.String,
        { Type.Type.Family: TypeFamily.Bit or TypeFamily.Integer } when kept.Type == BuiltInType.Bit => true,
        { Type: { } type } when kept.Type.Family == TypeFamily.Integer && type.Type.Family is TypeFamily.Bit or TypeFamily.Integer =>
            type.Type == BuiltInType.Bit || kept.Type.RanksAtLeast(type.Type) is true || Fits(written, kept.Type),
        _ => false,
    };

    /// <summary>Whether an integer literal, signed or not, lies in an integer type's range.</summary>
    private static bool Fits(ScalarExpression written, BuiltInType type)
    {
        var (negative, literal) = written switch
        {
            IntegerLiteral plain => (false, plain),
            UnaryExpression { UnaryExpressionType: var sign, Expression: IntegerLiteral signed } => (sign == UnaryExpressionType.Negative, signed),
            _ => (false, null),
        };
        if (literal is null || !BigInteger.TryParse(literal.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var magnitude))
            return false;
        var value = ExactDecimal.Of(negative ? -magnitude : magnitude, 0);
        return type.Least is { } least && type.Greatest is { } greatest && value >= least && value <= greatest;
    }

    /// <summary>
    /// An operand that can't raise when it is read: its type, when it is a built-in scalar, or the NULL literal, which converts to
    /// any type without an error.
    /// </summary>
    private sealed record QuietOperand(ScalarType? Type, bool IsNull);
}
