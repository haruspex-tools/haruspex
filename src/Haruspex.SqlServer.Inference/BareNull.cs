using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// Whether SQL Server takes an expression for the NULL literal, which has no type: a <c>NULL</c> written, or one that comes through operators, functions and the columns
/// of queries that nothing gives a type. Whatever reads it gives it a type, so <c>ISNULL(d.n, 'abc')</c> over <c>(SELECT NULL AS n) AS d</c> is a
/// <c>varchar(3)</c>. Each form here was seen to be one, or not, at compatibility 100, 130 and 170 (<c>OperandTypeObservationTests</c>). Any other is not known, which is null.
/// </summary>
/// <remarks>A result set gives such a column as an <c>int</c>, and so do a view, an inline function, a scalar subquery and a recursive CTE.</remarks>
internal static class BareNull
{
    /// <summary>Whether <paramref name="expression"/> is one; null where that isn't known, or where the server refuses it for having no type.</summary>
    /// <param name="expression">The expression; null for an <c>ELSE</c> that isn't written, whose value is NULL.</param>
    /// <param name="part">The answer for an expression it is made of.</param>
    /// <param name="column">The answer for a column it is.</param>
    public static bool? Is(ScalarExpression? expression, Func<ScalarExpression?, bool?> part, Func<ColumnReferenceExpression, bool?> column) => expression switch
    {
        null => true,

        // Of anything without a type, COLLATE is refused (447).
        PrimaryExpression { Collation: not null } collated => Uncollated(collated, part, column) is false ? false : null,
        PrimaryExpression primary => Uncollated(primary, part, column),
        UnaryExpression { UnaryExpressionType: UnaryExpressionType.Negative } negated => IsSigned(negated),
        UnaryExpression signed => part(signed.Expression),
        BinaryExpression binary => Is(binary, part),
        _ => null,
    };

    /// <summary>Whether every one of <paramref name="answers"/> is yes: no where one is no, and else not known where one isn't.</summary>
    /// <param name="answers">The answers for the values that are taken together: a <c>CASE</c>'s results, a <c>VALUES</c> column's rows, or a set operation's queries.</param>
    public static bool? All(IEnumerable<bool?> answers)
    {
        ArgumentNullException.ThrowIfNull(answers);
        bool? all = true;
        foreach (var answer in answers)
        {
            if (answer is false)
                return false;
            all = answer is null ? null : all;
        }

        return all;
    }

    private static bool? Uncollated(PrimaryExpression expression, Func<ScalarExpression?, bool?> part, Func<ColumnReferenceExpression, bool?> column) => expression switch
    {
        ParenthesisExpression inner => part(inner.Expression),
        NullLiteral => true,
        Literal or ValueExpression or ScalarSubquery or CastCall or ConvertCall or TryCastCall or TryConvertCall or ParseCall or TryParseCall or AtTimeZoneCall or NextValueForExpression => false,
        ColumnReferenceExpression read => column(read),
        CoalesceExpression coalesce => Together([.. coalesce.Expressions], part),
        SearchedCaseExpression searched => Together([.. searched.WhenClauses.Select(w => w.ThenExpression), searched.ElseExpression], part),
        SimpleCaseExpression simple => Together([.. simple.WhenClauses.Select(w => w.ThenExpression), simple.ElseExpression], part),
        IIfCall iif => Together([iif.ThenExpression, iif.ElseExpression], part),
        NullIfExpression nullIf => Together([nullIf.FirstExpression], part),
        FunctionCall { CallTarget: not null } => false,
        _ when Typer.TypingOf(expression)?.Function is not { } function => null,
        FunctionCall { Parameters: { Count: 2 } given } call when Typer.TypingOf(call)?.Function == ScalarFunctions.IsNull => All(given.Select(part)),
        FunctionCall { Parameters: { Count: > 1 } given } call when Typer.TypingOf(call)?.Function == ScalarFunctions.Choose => All(given.Skip(1).Select(part)),
        FunctionCall { Parameters: { Count: > 0 } given } call when Typer.TypingOf(call)?.Function is { } most && (most == ScalarFunctions.Greatest || most == ScalarFunctions.Least) => All(given.Select(part)),

        // Every other function gives a type to what it makes of a NULL, or refuses one.
        _ => false,
    };

    /// <summary>
    /// The results of a <c>COALESCE</c>, a <c>CASE</c>, an <c>IIF</c> or a <c>NULLIF</c>, which the server refuses where every one is such a NULL and none is a column (4127, 8133, 4151).
    /// </summary>
    private static bool? Together(IReadOnlyList<ScalarExpression?> results, Func<ScalarExpression?, bool?> part)
    {
        var all = All(results.Select(part));
        return all is true && !results.Any(IsRead) ? null : all;
    }

    /// <summary>Whether an expression counts as a column there: one, with or without a <c>+</c>, or a <c>COALESCE</c> or <c>NULLIF</c> of one.</summary>
    private static bool IsRead(ScalarExpression? expression) => expression switch
    {
        ColumnReferenceExpression => true,
        ParenthesisExpression inner => IsRead(inner.Expression),
        UnaryExpression { UnaryExpressionType: UnaryExpressionType.Positive, Expression: var inner } => IsRead(inner),
        CoalesceExpression coalesce => coalesce.Expressions.Any(IsRead),
        NullIfExpression nullIf => IsRead(nullIf.FirstExpression),
        _ => false,
    };

    /// <summary>Whether what a minus is before is a written <c>NULL</c>, with other signs or none: of any other it makes an <c>int</c>, a column that is only NULL included.</summary>
    private static bool IsSigned(ScalarExpression expression) => expression switch
    {
        NullLiteral => true,
        ParenthesisExpression inner => IsSigned(inner.Expression),
        UnaryExpression { UnaryExpressionType: UnaryExpressionType.Positive or UnaryExpressionType.Negative, Expression: var inner } => IsSigned(inner),
        _ => false,
    };

    /// <summary>An operator's result. The bitwise ones and the shifts refuse two NULLs (402, 8116).</summary>
    private static bool? Is(BinaryExpression binary, Func<ScalarExpression?, bool?> part)
    {
        // A chain of an operator is as long as its first operands go, so the second is asked first.
        var second = part(binary.SecondExpression);
        if (second is false)
            return false;
        if (OperandTypes.SignsWithin(binary))
            return null;
        var both = All([second, part(OperandTypes.Unsigned(binary))]);
        if (both is not true)
            return both;
        return binary.BinaryExpressionType switch
        {
            BinaryExpressionType.BitwiseAnd or BinaryExpressionType.BitwiseOr or BinaryExpressionType.BitwiseXor or BinaryExpressionType.LeftShift or BinaryExpressionType.RightShift => null,

            // A minus before a product is before what the product gives.
            _ => !(OperandTypes.IsProduct(binary) && binary.FirstExpression is UnaryExpression { UnaryExpressionType: UnaryExpressionType.Negative }),
        };
    }
}
