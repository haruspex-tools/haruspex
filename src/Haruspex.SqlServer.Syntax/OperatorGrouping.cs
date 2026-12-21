using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Syntax;

/// <summary>
/// Groups the binary operators of parsed text as SQL Server does. ScriptDom binds <c>&lt;&lt;</c> and <c>&gt;&gt;</c> before every other
/// binary operator; the server binds them as <c>+</c>, <c>-</c>, <c>&amp;</c>, <c>|</c>, <c>^</c> and <c>||</c>, from left to right, after <c>*</c>,
/// <c>/</c> and <c>%</c>: <c>1 + 1 &lt;&lt; 2</c> is 8, not 5. ScriptDom groups the others as the server does (observed:
/// <c>OperatorGroupingObservationTests</c>; docs/decisions/0112-a-script-is-parsed-as-the-server-parses-each-batch.md).
/// </summary>
/// <remarks>
/// The tree is put right once, where text is parsed, so that whatever reads an expression reads the server's grouping. Parentheses
/// stay as written, and a sign stays on the operand it is written on: what a sign before a product is of is the reader's to know, as it
/// is without a shift.
/// </remarks>
public static class OperatorGrouping
{
    /// <summary>Regroups every expression of <paramref name="fragment"/> in place, and gives it back.</summary>
    /// <typeparam name="T">The kind of fragment.</typeparam>
    /// <param name="fragment">What a parser gave, or null.</param>
    public static T? AsServer<T>(T? fragment)
        where T : TSqlFragment
    {
        if (fragment?.ScriptTokenStream is { } tokens && tokens.Any(t => t.TokenType is TSqlTokenType.LeftShift or TSqlTokenType.RightShift))
            fragment.Accept(new Regrouping());
        return fragment;
    }

    private sealed class Regrouping : TSqlFragmentVisitor
    {
        private readonly HashSet<BinaryExpression> grouped = new(ReferenceEqualityComparer.Instance);

        public override void ExplicitVisit(BinaryExpression node)
        {
            ArgumentNullException.ThrowIfNull(node);
            if (!grouped.Contains(node))
                Regroup(node);
            base.ExplicitVisit(node);
        }

        /// <summary>Regroups the operators from <paramref name="outermost"/> down to parentheses and other operands; it stays the outermost.</summary>
        private void Regroup(BinaryExpression outermost)
        {
            var nodes = new List<BinaryExpression>();
            var operands = new List<ScalarExpression>();
            var operators = new List<BinaryExpressionType>();
            Read(outermost);
            grouped.UnionWith(nodes);
            if (!operators.Any(IsShift) || operators.All(IsShift))
                return;

            // The nodes are used again, the outermost last, so that what holds it holds the regrouped expression.
            var free = new Queue<BinaryExpression>(nodes.Skip(1).Append(outermost));
            var terms = new List<ScalarExpression> { operands[0] };
            var between = new List<BinaryExpressionType>();
            for (var i = 0; i < operators.Count; i++)
            {
                if (IsProduct(operators[i]))
                {
                    terms[^1] = Joined(terms[^1], operators[i], operands[i + 1]);
                }
                else
                {
                    between.Add(operators[i]);
                    terms.Add(operands[i + 1]);
                }
            }

            _ = between.Select((type, i) => (type, term: terms[i + 1])).Aggregate(terms[0], (left, next) => Joined(left, next.type, next.term));

            void Read(ScalarExpression expression)
            {
                if (expression is not BinaryExpression binary)
                {
                    operands.Add(expression);
                    return;
                }

                nodes.Add(binary);
                Read(binary.FirstExpression);
                operators.Add(binary.BinaryExpressionType);
                Read(binary.SecondExpression);
            }

            BinaryExpression Joined(ScalarExpression left, BinaryExpressionType type, ScalarExpression right)
            {
                var node = free.Dequeue();
                node.FirstExpression = left;
                node.BinaryExpressionType = type;
                node.SecondExpression = right;
                node.FirstTokenIndex = left.FirstTokenIndex;
                node.LastTokenIndex = right.LastTokenIndex;
                return node;
            }
        }

        private static bool IsShift(BinaryExpressionType type) => type is BinaryExpressionType.LeftShift or BinaryExpressionType.RightShift;

        private static bool IsProduct(BinaryExpressionType type) => type is BinaryExpressionType.Multiply or BinaryExpressionType.Divide or BinaryExpressionType.Modulo;
    }
}
