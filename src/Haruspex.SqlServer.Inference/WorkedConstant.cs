using System.Globalization;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// A whole number, or a <c>NULL</c> of a whole number's type, that SQL Server works an expression out to be when it creates a module: it refuses to sort by one, as by a literal
/// (<see cref="SortConstant"/>; observed: <c>RefusedConstantObservationTests</c>; docs/decisions/0271).
/// </summary>
/// <remarks>
/// The forms are a closed list, since the server keeps some that read nothing, such as <c>ISNULL(1, 2)</c>, <c>UPPER('a')</c> and <c>RAND(1)</c>. It keeps a step that would fail as well: one
/// divided by 0, or whose result its own type doesn't hold, so <c>2147483647 + 1 - 1</c> is no constant.
/// </remarks>
/// <param name="Type">Its type: <c>tinyint</c>, <c>smallint</c>, <c>int</c> or <c>bigint</c>.</param>
/// <param name="Value">Its value; null for <c>NULL</c>.</param>
internal sealed record WorkedConstant(BuiltInType Type, long? Value)
{
    /// <summary>Whether it is a whole number that could be a column's position, which a window has an error of its own for: an <c>int</c> from 1, and no other type.</summary>
    public bool IsPosition => Type == BuiltInType.Int && Value >= 1;

    /// <summary>What <paramref name="expression"/> is worked out to be; null for a form that isn't on the list, and for a literal alone.</summary>
    /// <param name="expression">What is sorted by.</param>
    /// <param name="typeOf">The type of an expression there, or null where it isn't known exactly.</param>
    public static WorkedConstant? Of(ScalarExpression expression, Func<ScalarExpression, OperandType?> typeOf)
    {
        ArgumentNullException.ThrowIfNull(typeOf);
        return SortConstant.Of(expression) is null ? new Reader(typeOf).Read(expression) : null;
    }

    private sealed class Reader(Func<ScalarExpression, OperandType?> typeOf)
    {
        public WorkedConstant? Read(ScalarExpression expression)
        {
            if (expression is PrimaryExpression { Collation: not null } || TypeOf(expression) is not { } type)
                return null;
            return expression switch
            {
                ParenthesisExpression inner => Read(inner.Expression),
                IntegerLiteral literal => int.TryParse(literal.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? new WorkedConstant(type, number) : null,
                UnaryExpression unary => Read(unary.Expression) is { Value: { } value } ? Held(type, Signed(unary.UnaryExpressionType, value, type)) : null,
                BinaryExpression product when OperandTypes.IsProduct(product) => Product(product),
                BinaryExpression binary => Read(binary.FirstExpression) is { Value: { } first } && Read(binary.SecondExpression) is { Value: { } second }
                    ? Held(type, Worked(binary.BinaryExpressionType, first, second, type)) : null,
                CastCall { DataType: SqlDataTypeReference } cast => Converted(cast.Parameter, type),
                TryCastCall { DataType: SqlDataTypeReference } cast => Converted(cast.Parameter, type),
                ConvertCall { DataType: SqlDataTypeReference, Style: null } convert => Converted(convert.Parameter, type),
                NullIfExpression pair => NullIf(pair, type),
                CoalesceExpression coalesce => Coalesce(coalesce, type),
                IIfCall choice => IsWhole(choice.ThenExpression) && IsWhole(choice.ElseExpression) && Holds(choice.Predicate) is { } holds ? Given(holds ? choice.ThenExpression : choice.ElseExpression, type) : null,
                SearchedCaseExpression searched => Case(searched, searched.WhenClauses, w => Holds(w.WhenExpression), type),
                SimpleCaseExpression simple => Case(simple, simple.WhenClauses, w => Compared(BooleanComparisonType.Equals, simple.InputExpression, w.WhenExpression), type),
                _ => null,
            };
        }

        /// <summary>The type of an expression where it is a whole number's.</summary>
        private BuiltInType? TypeOf(ScalarExpression expression) => typeOf(expression)?.Type?.Type is { } type && Range(type) is not null ? type : null;

        // ---- steps -----------------------------------------------------------------------------------------------------

        private static Int128? Signed(UnaryExpressionType sign, Int128 value, BuiltInType type) => sign switch
        {
            UnaryExpressionType.Positive => value,
            UnaryExpressionType.Negative => -value,

            // A tinyint has no sign, so its bits are turned over within its eight.
            UnaryExpressionType.BitwiseNot => type == BuiltInType.TinyInt ? byte.MaxValue - value : ~value,
            _ => null,
        };

        private static Int128? Worked(BinaryExpressionType step, Int128 first, Int128 second, BuiltInType type) => step switch
        {
            BinaryExpressionType.Add => first + second,
            BinaryExpressionType.Subtract => first - second,
            BinaryExpressionType.Multiply => first * second,
            BinaryExpressionType.BitwiseAnd => first & second,
            BinaryExpressionType.BitwiseOr => first | second,
            BinaryExpressionType.BitwiseXor => first ^ second,

            // The least number of a type has no opposite, and the server keeps what is left when it is divided by -1 too, which would be 0.
            BinaryExpressionType.Divide when second != 0 => first / second,
            BinaryExpressionType.Modulo when second != 0 && !(second == -1 && first == Range(type)?.Least) => first % second,
            _ => null,
        };

        /// <summary>
        /// A chain of products, from the left. A sign before the first operand is of the whole chain to the server, so each step has to fit its type without the sign:
        /// <c>-CAST(200 AS tinyint) * CAST(2 AS tinyint)</c> is kept. Nothing is said of a sign after the first operand and before another product.
        /// </summary>
        private WorkedConstant? Product(BinaryExpression whole)
        {
            var steps = new Stack<BinaryExpression>();
            ScalarExpression first = whole;
            while (first is BinaryExpression step && OperandTypes.IsProduct(step))
            {
                steps.Push(step);
                first = step.FirstExpression;
            }

            var negative = false;
            while (first is UnaryExpression { UnaryExpressionType: not UnaryExpressionType.BitwiseNot } sign)
            {
                negative ^= sign.UnaryExpressionType == UnaryExpressionType.Negative;
                first = sign.Expression;
            }

            if (OperandTypes.SignsWithin(whole) || Over(first) || steps.Any(s => Over(s.SecondExpression)) || Read(first) is not { Type: var type, Value: { } value })
                return null;
            foreach (var step in steps)
            {
                if (Read(step.SecondExpression) is not { Value: { } second } by)
                    return null;
                type = Range(by.Type)?.Most > Range(type)?.Most ? by.Type : type;
                if (Held(type, Worked(step.BinaryExpressionType, value, second, type)) is not { Value: { } next })
                    return null;
                value = next;
            }

            return !negative ? new WorkedConstant(type, value) : Held(type == BuiltInType.TinyInt ? BuiltInType.SmallInt : type, -(Int128)value);

            // The server takes the bits of the product too where a sign follows the ~.
            static bool Over(ScalarExpression operand) =>
                operand is UnaryExpression { UnaryExpressionType: UnaryExpressionType.BitwiseNot, Expression: UnaryExpression sign } && (sign.UnaryExpressionType != UnaryExpressionType.BitwiseNot || Over(sign));
        }

        /// <summary>A step's result where its type holds it.</summary>
        private static WorkedConstant? Held(BuiltInType type, Int128? value) => value >= Range(type)?.Least && value <= Range(type)?.Most ? new WorkedConstant(type, (long)value.Value) : null;

        private WorkedConstant? Converted(ScalarExpression from, BuiltInType to) => from is NullLiteral ? new WorkedConstant(to, null)
            : Read(from) is not { } value ? null
            : value.Value is null ? value with { Type = to }
            : Held(to, value.Value);

        // ---- choices ---------------------------------------------------------------------------------------------------

        private WorkedConstant? NullIf(NullIfExpression pair, BuiltInType type)
        {
            if (Read(pair.FirstExpression) is not { } first || (pair.SecondExpression is not NullLiteral && Read(pair.SecondExpression) is null))
                return null;
            var second = pair.SecondExpression is NullLiteral ? null : Read(pair.SecondExpression)?.Value;
            return new WorkedConstant(type, first.Value == second ? null : first.Value);
        }

        private WorkedConstant? Coalesce(CoalesceExpression coalesce, BuiltInType type)
        {
            if (!coalesce.Expressions.All(IsWhole))
                return null;
            foreach (var expression in coalesce.Expressions)
            {
                if (Given(expression, type) is not { Value: var value })
                    return null;
                if (value is not null)
                    return new WorkedConstant(type, value);
            }

            return new WorkedConstant(type, null);
        }

        private WorkedConstant? Case<T>(CaseExpression whole, IList<T> clauses, Func<T, bool?> holds, BuiltInType type)
            where T : WhenClause
        {
            if (!clauses.All(c => IsWhole(c.ThenExpression)) || (whole.ElseExpression is { } otherwise && !IsWhole(otherwise)))
                return null;
            foreach (var clause in clauses)
            {
                if (holds(clause) is not { } taken)
                    return null;
                if (taken)
                    return Given(clause.ThenExpression, type);
            }

            return whole.ElseExpression is { } last ? Given(last, type) : new WorkedConstant(type, null);
        }

        /// <summary>What a choice gives, as the choice's own type, which is the highest of all it may give.</summary>
        private WorkedConstant? Given(ScalarExpression expression, BuiltInType type) => expression is NullLiteral ? new WorkedConstant(type, null) : Read(expression) is { } value ? value with { Type = type } : null;

        /// <summary>Whether what a choice may give is <c>NULL</c>, or a whole number that is worked out, a column or a variable. Another form beside the one taken wasn't observed.</summary>
        private bool IsWhole(ScalarExpression expression) => expression is NullLiteral || (TypeOf(expression) is not null && (expression is ColumnReferenceExpression or VariableReference || Read(expression) is not null));

        /// <summary>Whether a comparison of two constants holds; null for any other condition.</summary>
        private bool? Holds(BooleanExpression condition) => condition switch
        {
            BooleanParenthesisExpression inner => Holds(inner.Expression),
            BooleanComparisonExpression compared => Compared(compared.ComparisonType, compared.FirstExpression, compared.SecondExpression),
            _ => null,
        };

        /// <summary>Whether two constants compare so. Nothing is said beside a <c>NULL</c>, whose comparison follows a setting.</summary>
        private bool? Compared(BooleanComparisonType how, ScalarExpression one, ScalarExpression other) => Read(one)?.Value is not { } first || Read(other)?.Value is not { } second ? null : how switch
        {
            BooleanComparisonType.Equals => first == second,
            BooleanComparisonType.NotEqualToBrackets or BooleanComparisonType.NotEqualToExclamation => first != second,
            BooleanComparisonType.GreaterThan => first > second,
            BooleanComparisonType.GreaterThanOrEqualTo or BooleanComparisonType.NotLessThan => first >= second,
            BooleanComparisonType.LessThan => first < second,
            BooleanComparisonType.LessThanOrEqualTo or BooleanComparisonType.NotGreaterThan => first <= second,
            _ => null,
        };
    }

    /// <summary>The least and the most a whole number's type holds; null for any other type.</summary>
    private static (Int128 Least, Int128 Most)? Range(BuiltInType type) =>
        type == BuiltInType.TinyInt ? (byte.MinValue, byte.MaxValue)
        : type == BuiltInType.SmallInt ? (short.MinValue, short.MaxValue)
        : type == BuiltInType.Int ? (int.MinValue, int.MaxValue)
        : type == BuiltInType.BigInt ? (long.MinValue, long.MaxValue)
        : null;
}
