using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// The calls of a rowset function in <c>FROM</c> that never return a row, by the constants they are written with: each is refused, fails or has nothing to read. The warning
/// HAR2111 alone leaves a query of one out (docs/decisions/0275-json-is-warned-of-as-several-objects-whatever-it-holds.md). No claim of a type, a NULL or a number of rows rests on this.
/// </summary>
internal static class RowsetCalls
{
    /// <summary>
    /// Whether <c>OPENJSON</c> fails with <paramref name="path"/>: a number, <c>NULL</c>, or a literal that isn't a path (13607, 8116). It does so at the first
    /// document that isn't <c>NULL</c>, and gives no row for one that is. A path in brackets or with a quoted key that haruspex can't read may be one the server takes, and so may
    /// one that can be read once its white space is gone: the server takes a tab or the end of a line wherever it takes a blank, and a blank after the dot too.
    /// </summary>
    /// <param name="path">The second argument; null where there is none.</param>
    public static bool HasNoPath(ScalarExpression? path) => Bare(path) switch
    {
        NullLiteral or IntegerLiteral or NumericLiteral => true,
        StringLiteral text => !SqlcmdVariableReference.IsIn(text) && JsonPath.Parse(string.Concat(text.Value.Where(c => !char.IsWhiteSpace(c) && !char.IsControl(c))), out _) is null && text.Value.AsSpan().IndexOfAny('[', '"') < 0,
        _ => false,
    };

    /// <summary>
    /// Whether <c>STRING_SPLIT</c> never gives a row: a string that is <c>NULL</c>, which gives none, or a separator that is <c>NULL</c> or a literal of any length but one
    /// character (214), which fails at the first string that isn't <c>NULL</c>. A character of two code units is one or two by the database's collation, so it says nothing.
    /// </summary>
    /// <param name="arguments">The string, the separator and the ordinal, if any.</param>
    public static bool HasNoPiece(IList<ScalarExpression> arguments) => IsNull(arguments[0]) || Bare(arguments[1]) switch
    {
        NullLiteral => true,
        StringLiteral text => !SqlcmdVariableReference.IsIn(text) && text.Value.EnumerateRunes().Count() != 1,
        _ => false,
    };

    /// <summary>
    /// Whether a regular expression's rowset function never gives a row: a string, a pattern or flags that are <c>NULL</c>, which match nothing, or flags with a letter other than
    /// <c>i</c>, <c>m</c>, <c>s</c> and <c>c</c>, in small letters, which fail at the first string that isn't <c>NULL</c> (19303).
    /// </summary>
    /// <param name="arguments">The string, the pattern and the flags, if any.</param>
    public static bool HasNoMatch(IList<ScalarExpression> arguments) => arguments.Any(IsNull)
        || (arguments.Count > 2 && Bare(arguments[2]) is StringLiteral flags && !SqlcmdVariableReference.IsIn(flags) && flags.Value.Any(c => c is not ('c' or 'i' or 's' or 'm')));

    /// <summary>Whether a value is the <c>NULL</c> literal, in parentheses or not, which a function takes for a string though its own type is <c>int</c>.</summary>
    /// <param name="value">The value, as written.</param>
    public static bool IsNull(ScalarExpression value) => Bare(value) is NullLiteral;

    /// <summary>Whether <c>STRING_SPLIT</c> is refused for its third argument, a literal that is neither 0, 1 nor <c>NULL</c> (4199, 8116).</summary>
    private static bool HasNoOrdinal(GlobalFunctionTableReference call) => call.Parameters.Count > 2 && Bare(call.Parameters[2]) switch
    {
        NullLiteral => false,
        IntegerLiteral { Value: var digits } => digits.TrimStart('0') is not ("" or "1") || (digits.EndsWith('1') && IsNegated(call.Parameters[2])),
        Literal => true,
        _ => false,
    };

    /// <summary>Whether <c>GENERATE_SERIES</c> is refused for a step of zero (4199).</summary>
    private static bool HasNoStep(GlobalFunctionTableReference call) =>
        call.Parameters.Count > 2 && Bare(call.Parameters[2]) is Literal { LiteralType: LiteralType.Integer or LiteralType.Numeric, Value: var step } && step.AsSpan().IndexOfAnyExcept('0', '.') < 0;

    /// <summary>
    /// Whether <c>GENERATE_SERIES</c> is refused for the types it is given (8116, 5373): one that is neither a whole number nor a decimal, or two that differ, but for two
    /// decimals. A type that isn't known says nothing, nor does the <c>NULL</c> literal, which takes another's.
    /// </summary>
    /// <param name="arguments">The arguments.</param>
    /// <param name="types">The type of each; null where it isn't known.</param>
    public static bool HasNoType(IEnumerable<ScalarExpression> arguments, IEnumerable<ScalarType?> types)
    {
        var known = arguments.Zip(types).Where(a => !IsNull(a.First)).Select(a => a.Second).OfType<ScalarType>().ToList();
        return known.Exists(t => t is { IsInteger: false, IsDecimal: false }) || known.Select(t => t.IsDecimal ? BuiltInType.Decimal : t.Type).Distinct().Count() > 1;
    }

    /// <summary>
    /// Whether a fragment has a call, at any depth, that is refused for a literal it is given, whatever is known of the rest: a string or a step of zero for
    /// <c>GENERATE_SERIES</c>, a number or an ordinal that isn't 0 or 1 for <c>STRING_SPLIT</c>.
    /// </summary>
    /// <param name="fragment">What the server compiles at once.</param>
    public static bool AreRefusedIn(TSqlFragment fragment)
    {
        var finder = new Finder();
        fragment.Accept(finder);
        return finder.Found;
    }

    private static ScalarExpression? Bare(ScalarExpression? value) => value switch
    {
        ParenthesisExpression { Expression: var inner } => Bare(inner),
        UnaryExpression { UnaryExpressionType: UnaryExpressionType.Negative or UnaryExpressionType.Positive, Expression: var inner } => Bare(inner),
        _ => value,
    };

    /// <summary>Whether the signs before a value turn it negative: <c>-(-1)</c> is 1.</summary>
    private static bool IsNegated(ScalarExpression value) => value switch
    {
        ParenthesisExpression { Expression: var inner } => IsNegated(inner),
        UnaryExpression { UnaryExpressionType: UnaryExpressionType.Negative, Expression: var inner } => !IsNegated(inner),
        UnaryExpression { UnaryExpressionType: UnaryExpressionType.Positive, Expression: var inner } => IsNegated(inner),
        _ => false,
    };

    private sealed class Finder : TSqlFragmentVisitor
    {
        public bool Found { get; private set; }

        public override void Visit(GlobalFunctionTableReference node)
        {
            var function = BuiltInFunctions.Named(node.Name.Value);
            Found |= (function == RowsetFunctions.GenerateSeries && (node.Parameters.Any(p => Bare(p) is StringLiteral) || HasNoStep(node)))
                || (function == RowsetFunctions.StringSplit && (node.Parameters.Take(2).Any(p => Bare(p) is IntegerLiteral or NumericLiteral) || HasNoOrdinal(node)));
        }
    }
}
