using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// A call by a name in brackets or quotes without a schema, <c>[LEN]('a')</c>, which SQL Server refuses as it parses the text, whether or not a function has the name and over a
/// missing table too. The error depends on where the call stands (observed: <c>A_call_by_a_name_in_brackets_is_refused_for_where_it_stands</c>).
/// </summary>
public static class BracketedCall
{
    /// <summary>The first in <paramref name="definition"/>, reached or not, and where it starts; null where there is none.</summary>
    /// <param name="definition">A module's statements, or a query.</param>
    public static (ModuleRefusal Why, int Offset)? First(TSqlFragment definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var finder = new Finder();
        definition.Accept(finder);
        return finder.First is { } call ? (ModuleRefusal.BracketedCall(FragmentText.OneLine(call.FunctionName), call.FunctionName.Value, finder.Error(call)), call.StartOffset) : null;
    }

    private sealed class Finder : TSqlFragmentVisitor
    {
        /// <summary>The calls a condition starts with, before which the server takes the name for a column's and misses the comparison (4145).</summary>
        private readonly HashSet<FunctionCall> leading = [];

        /// <summary>Where a <c>PRINT</c> or a <c>DEFAULT</c> starts and ends, in which the server takes any name for a column's (128).</summary>
        private readonly List<(int Start, int End)> constant = [];

        public FunctionCall? First { get; private set; }

        public int Error(FunctionCall call) =>
            constant.Any(c => call.StartOffset >= c.Start && call.StartOffset < c.End) ? 128
            : leading.Contains(call) ? 4145
            : StartsWithKeyword(call) ? 156 : 102;

        public override void Visit(FunctionCall node)
        {
            if (node is { CallTarget: null, FunctionName.QuoteType: not QuoteType.NotQuoted } && (First is null || node.StartOffset < First.StartOffset))
                First = node;
        }

        public override void Visit(PrintStatement node) => constant.Add((node.StartOffset, node.StartOffset + node.FragmentLength));

        public override void Visit(DefaultConstraintDefinition node) => constant.Add((node.StartOffset, node.StartOffset + node.FragmentLength));

        public override void Visit(BooleanComparisonExpression node) => Lead(node, node.FirstExpression);

        public override void Visit(BooleanIsNullExpression node) => Lead(node, node.Expression);

        public override void Visit(BooleanTernaryExpression node) => Lead(node, node.FirstExpression);

        public override void Visit(InPredicate node) => Lead(node, node.Expression);

        public override void Visit(LikePredicate node) => Lead(node, node.FirstExpression);

        public override void Visit(SubqueryComparisonPredicate node) => Lead(node, node.Expression);

        /// <summary>
        /// Adds the calls of a condition's first value that aren't in parentheses. Straight after a parenthesis, <c>([LEN]('a') = 1)</c> or <c>IIF([LEN]('a') = 1, …)</c>, the server doesn't know
        /// it for a condition yet, but for a <c>CHECK</c>'s own.
        /// </summary>
        private void Lead(TSqlFragment condition, ScalarExpression first)
        {
            var before = Before(condition.ScriptTokenStream, condition.FirstTokenIndex);
            if (before >= 0 && condition.ScriptTokenStream[before].TokenType == TSqlTokenType.LeftParenthesis
                && !(Before(condition.ScriptTokenStream, before) is >= 0 and var holder && condition.ScriptTokenStream[holder].TokenType == TSqlTokenType.Check))
            {
                return;
            }

            Add(first);
        }

        private void Add(ScalarExpression value)
        {
            switch (value)
            {
                case FunctionCall call:
                    leading.Add(call);
                    break;
                case UnaryExpression signed:
                    Add(signed.Expression);
                    break;
                case BinaryExpression both:
                    Add(both.FirstExpression);
                    Add(both.SecondExpression);
                    break;
            }
        }

        /// <summary>Whether the first argument starts with a keyword, such as <c>NULL</c>, after any parentheses, where the server stops instead of at the arguments' end.</summary>
        private static bool StartsWithKeyword(FunctionCall call) =>
            call.ScriptTokenStream.Skip(call.FunctionName.LastTokenIndex + 1).FirstOrDefault(t => !IsSpace(t) && t.TokenType != TSqlTokenType.LeftParenthesis) is { } first && first.IsKeyword();

        private static int Before(IList<TSqlParserToken> tokens, int index)
        {
            do
                index--;
            while (index >= 0 && IsSpace(tokens[index]));
            return index;
        }

        private static bool IsSpace(TSqlParserToken token) => token.TokenType is TSqlTokenType.WhiteSpace or TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment;
    }
}
