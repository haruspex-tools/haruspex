using System.Globalization;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// What an <c>ORDER BY</c> item is where it is no column and no expression of one: a constant or a variable. SQL Server refuses to sort by
/// either, but for a whole number in a query's own <c>ORDER BY</c>, which is a position in the select list, and a string there that is
/// the name of one of its columns (observed: <c>RefusedClauseObservationTests</c>).
/// </summary>
/// <remarks>
/// Only a literal is taken for a constant here, in parentheses and signed or not. The server works others out before it looks, such as <c>1 + 1</c> and
/// <c>CAST(1 AS int)</c>: <see cref="WorkedConstant"/> has those that are known.
/// </remarks>
/// <param name="Kind">What it is.</param>
/// <param name="Position">A whole number that fits an <c>int</c>, with its sign; null for any other constant.</param>
/// <param name="Text">A string without a <c>COLLATE</c>, which may name a column; null for anything else.</param>
internal sealed record SortConstant(SortConstant.Kinds Kind, int? Position = null, string? Text = null)
{
    /// <summary>The two kinds.</summary>
    internal enum Kinds
    {
        /// <summary>A literal, or NULL.</summary>
        Constant,

        /// <summary>A variable or a parameter.</summary>
        Variable,
    }

    /// <summary>What <paramref name="item"/> is, or null for any expression that isn't known to be one of the two.</summary>
    /// <param name="item">What is sorted by.</param>
    public static SortConstant? Of(ScalarExpression item) => item switch
    {
        ParenthesisExpression { Collation: null, Expression: var inner } => Of(inner),
        UnaryExpression { UnaryExpressionType: UnaryExpressionType.Positive, Expression: var inner } => Of(inner),
        UnaryExpression { UnaryExpressionType: UnaryExpressionType.Negative, Expression: var inner } => Of(inner) switch
        {
            // The least int has no opposite, so with another minus it is no position.
            { Kind: Kinds.Constant, Position: { } position } constant => constant with { Position = position == int.MinValue ? null : -position },
            { Kind: Kinds.Constant, Text: null } constant when !IsWhole(inner) => constant,
            { Kind: Kinds.Constant, Text: null } constant when IsLeast(inner) => constant with { Position = int.MinValue },
            _ => null,
        },
        VariableReference { Collation: null } => new SortConstant(Kinds.Variable),
        IntegerLiteral { Collation: null } whole => new SortConstant(Kinds.Constant, int.TryParse(whole.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var position) ? position : null),
        StringLiteral text => new SortConstant(Kinds.Constant, Text: text.Collation is null ? text.Value : null),
        NumericLiteral or RealLiteral or MoneyLiteral or BinaryLiteral or NullLiteral or OdbcLiteral => new SortConstant(Kinds.Constant),
        _ => null,
    };

    /// <summary>Whether it is 2147483648, which fits an <c>int</c> with a minus before it.</summary>
    private static bool IsLeast(ScalarExpression item) => item switch
    {
        ParenthesisExpression { Expression: var inner } => IsLeast(inner),
        Literal { Value: "2147483648" } => true,
        _ => false,
    };

    /// <summary>Whether it is a whole number: one too large for an <c>int</c> may fit once a minus is before it, as 2147483648 does.</summary>
    private static bool IsWhole(ScalarExpression item) => item switch
    {
        ParenthesisExpression { Expression: var inner } => IsWhole(inner),
        UnaryExpression { Expression: var inner } => IsWhole(inner),
        IntegerLiteral => true,
        NumericLiteral { Value: var digits } => digits.All(char.IsAsciiDigit),
        _ => false,
    };
}
