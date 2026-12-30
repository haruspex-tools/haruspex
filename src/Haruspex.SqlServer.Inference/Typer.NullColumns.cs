using System.Collections.Frozen;
using Haruspex.SqlServer.Inference.Lattice;
using Haruspex.SqlServer.Inference.Typing;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// What the server takes for the NULL literal (BareNull), where a value is typed: a rule for a NULL written holds for each. Whether a column is one
// depends on the scope it is read in, and what the server folds is asked of an expression alone, so the columns that are found are kept.
internal sealed partial class Typer
{
    /// <summary>
    /// Whether <paramref name="expression"/> is the NULL literal to the server: written, or a column that is only NULL, or made of such. The columns
    /// are those <see cref="FindNullColumns"/> found, which <see cref="Selected"/> does before it reads an expression.
    /// </summary>
    private bool IsNullLiteral(ScalarExpression? expression) => NullLiteralOrNot(expression) is true;

    private bool? NullLiteralOrNot(ScalarExpression? expression) => Inference.BareNull.Is(expression, NullLiteralOrNot, IsNullColumn);

    /// <summary>Whether <paramref name="expression"/> is <c>NULL</c> as written, or a column that is only NULL, which folds as one (observed:
    /// <c>A_column_that_is_only_null_is_typed_as_the_null_literal_is</c>).</summary>
    private bool IsNullOrNullColumn(ScalarExpression expression) => Strip(expression) is NullLiteral or ColumnReferenceExpression && IsNullLiteral(Strip(expression));

    /// <summary>
    /// The functions that take any number and give its type, and that take NULL for a <c>float</c>; ROUND its length too. POWER does for its first argument
    /// (observed: <c>An_operator_and_a_function_of_null_have_the_types_the_server_gives</c>).
    /// </summary>
    internal static readonly FrozenSet<BuiltInFunction> FloatOfNull = new[]
    {
        ScalarFunctions.Abs, ScalarFunctions.Ceiling, ScalarFunctions.Floor, ScalarFunctions.Sign, ScalarFunctions.Radians, ScalarFunctions.Degrees, ScalarFunctions.Round,
    }.ToFrozenSet();

    /// <summary>
    /// An operator with the NULL literal on one side, or a product of two whose sign makes an <c>int</c> of them: NULL, of the type the operator gives two values
    /// of the other's type, a string's or a binary value's own of length 1 beside it (observed:
    /// <c>An_operator_and_a_function_of_null_have_the_types_the_server_gives</c>).
    /// </summary>
    /// <param name="binary">The operator.</param>
    /// <param name="first">Its first operand.</param>
    /// <param name="second">Its second.</param>
    /// <param name="scope">The scope it is read in.</param>
    /// <param name="typing">The type it gives beside a value of one, or null where the server refuses the pair.</param>
    private Value BesideNull(BinaryExpression binary, ScalarExpression first, ScalarExpression second, ReadScope scope, Func<ScalarType, Operand, ScalarType?> typing)
    {
        var (none, other) = IsNullLiteral(first) ? (first, second) : (second, first);
        if (IsNullLiteral(other))
            return NullOf(binary);
        var value = Expression(other, Through(binary, other, scope));
        if (value.Shape is UnknownShape)
            return value;
        if (value.IsLiveJson)
            return NotModelled(binary, "NULL beside JSON is not modelled yet.");
        if (NullIfMayFold(other) || MayCountANull(value, other))
            return NotModelled(binary, "its type depends on whether SQL Server folds an operand to a constant, whose digits it would count.");
        if (OperandOf(value, other, arithmetic: true) is not { } operand)
            return NotModelled(binary, "an operand of this type is not modelled yet.");
        if (typing(operand.Type, operand) is not { } type)
            return NotModelled(binary, $"SQL Server refuses it: NULL beside {operand.Type.Text}.");
        if (Uncertain(value) && (OperandOf(value, other, least: true, arithmetic: true) is not { } fewest || typing(fewest.Type, fewest) != type))
            return NotModelled(binary, "its type depends on whether SQL Server folds an operand to a constant, whose digits it would count.");

        // Where a session's CONCAT_NULL_YIELDS_NULL may be off, + keeps the string.
        if (binary.BinaryExpressionType == BinaryExpressionType.Add && operand.Type.IsString && summaries.Session.ConcatenatingNullKeepsTheString)
            return Typed(type, value.NullableBecause, binary);
        return Typed(type, NullReasons.Join(NullOf(none).NullableBecause, value.NullableBecause), binary);
    }

    /// <summary>A string or a binary value of <paramref name="type"/> with one of length 1 joined to it.</summary>
    private static ScalarType WithOne(ScalarType type) => type.IsBinary
        ? Bitwise.Joined(type, ScalarType.ByteString(varying: true, 1))
        : ScalarType.CharacterString(type.IsNational, varying: true, type.IsMax ? -1 : type.Length + 1);

    /// <summary>The functions that give NULL where any argument is, ROUND's third apart, which only makes less known.</summary>
    private static readonly FrozenSet<BuiltInFunction> NullOfNull = FloatOfNull.Concat(
    [
        ScalarFunctions.Power, ScalarFunctions.Upper, ScalarFunctions.Lower, ScalarFunctions.LTrim, ScalarFunctions.RTrim, ScalarFunctions.Reverse, ScalarFunctions.Left, ScalarFunctions.Right,
    ]).ToFrozenSet();

    /// <summary>
    /// What is known of a column's every value: that it is NULL, as the NULL literal is and an operator or a function of it, or the empty string <c>CONCAT</c>
    /// makes of NULLs alone (observed: <c>A_value_that_is_always_null_fits_each_type_it_converts_to_and_an_empty_string_most</c>).
    /// </summary>
    /// <param name="expression">The column's expression.</param>
    /// <param name="value">Its value.</param>
    private SentContent ContentOf(ScalarExpression expression, Value value)
    {
        // A + of strings keeps the other where every session has CONCAT_NULL_YIELDS_NULL off.
        var keeps = summaries.Session.ConcatenatingNullKeepsTheString && StringOf(value) is not null;
        if (IsNull(expression))
            return SentContent.Null;
        return Strip(expression) is FunctionCall { OverClause: null } call && TypingOf(call)?.Function is { } function
            && (function == ScalarFunctions.Concat ? call.Parameters : function == ScalarFunctions.ConcatWithSeparator ? call.Parameters.Skip(1) : null) is { } joined && joined.All(IsNullLiteral)
            ? SentContent.Empty : SentContent.Any;

        bool IsNull(ScalarExpression part) => IsNullLiteral(part) || Strip(part) switch
        {
            UnaryExpression unary => IsNull(unary.Expression),
            BinaryExpression binary => !(keeps && binary.BinaryExpressionType == BinaryExpressionType.Add) && (IsNull(binary.FirstExpression) || IsNull(binary.SecondExpression)),
            LeftFunctionCall left => left.Parameters.Any(IsNull),
            RightFunctionCall right => right.Parameters.Any(IsNull),
            FunctionCall { OverClause: null } called => TypingOf(called)?.Function is { } name && NullOfNull.Contains(name) && called.Parameters.Any(IsNull),
            _ => false,
        };
    }

    private bool? IsNullColumn(ColumnReferenceExpression column) => summaries.NullColumns.Contains(column);

    /// <summary>Finds the columns in <paramref name="expression"/> that are only NULL. A subquery's own are found as its query is read.</summary>
    /// <param name="expression">The expression.</param>
    /// <param name="scope">The scope it is read in.</param>
    private void FindNullColumns(ScalarExpression expression, ReadScope scope)
    {
        if (summaries.HoldsNullColumns)
            expression.Accept(new NullColumnFinder(c => IsNullColumn(binder.Resolve(c, scope.Bound), scope), summaries));
    }

    /// <summary>
    /// Whether a column is only NULL, so has no type: one of a derived table, a CTE, a <c>VALUES</c> list, a <c>PIVOT</c> or an <c>UNPIVOT</c> may
    /// be. A recursive CTE's has its anchor's type, and any other source's column a type of its own.
    /// </summary>
    private static bool IsNullColumn(Resolution column, ReadScope scope) =>
        column is RelationColumn { Relation: DerivedTable or CommonTable { IsRecursive: false } or ValuesTable or PivotTable or UnpivotTable, Ordinal: >= 0 and var ordinal } read
        && scope.Of(read.Source).NullLiterals is { } nulls && ordinal < nulls.Count && nulls[ordinal];

    private sealed class NullColumnFinder(Func<ColumnReferenceExpression, bool> isNull, Summaries summaries) : TSqlFragmentVisitor
    {
        public override void ExplicitVisit(ScalarSubquery node)
        {
        }

        public override void ExplicitVisit(QuerySpecification node)
        {
        }

        public override void Visit(ColumnReferenceExpression node)
        {
            if (node.ColumnType == ColumnType.Regular && !summaries.NullColumns.Contains(node) && isNull(node))
                summaries.NullColumns.Add(node);
        }
    }
}
