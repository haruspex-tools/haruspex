using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// A call by a name in brackets or quotes without a schema, <c>[LEN]('a')</c>, which SQL Server refuses as it parses the text, whether or not a function has the name and over a
/// missing table too. The error depends on where the call stands (observed: <c>A_call_by_a_name_in_brackets_is_refused_for_where_it_stands</c>).
/// </summary>
/// <remarks>
/// The server takes the name for a column's. Where a statement may end there, the parenthesis after it starts another, which only a <c>SELECT</c> may, so any other keyword is what it stops at (156),
/// and the end of a <c>MERGE</c> lacks its semicolon (10713). Where none may end, as inside a parenthesis or a <c>CASE</c>, it stops at the parenthesis (102). A view or inline function
/// is one query and no more, so nowhere in it may another statement start.
/// </remarks>
public static class BracketedCall
{
    /// <summary>
    /// The first in a module, reached or not, and where it starts; null where there is none. It isn't sure where its one argument is a subquery and a statement may end before it:
    /// <c>SELECT a FROM t WHERE a = [b]((SELECT 1))</c> is two statements to the server, which creates the module.
    /// </summary>
    /// <param name="definition">A module's statements, or the one query of a view or inline function.</param>
    /// <param name="returned">The table a function returns, which stands before its statements; null for any other module.</param>
    /// <param name="level">The declared compatibility level, or null: <c>TRY_CONVERT</c> is a keyword from 110, and the server stops at it below that with an error of its own (325).</param>
    public static (FoundRefusal Found, int Offset)? First(TSqlFragment definition, DeclaredTable? returned, int? level)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var finder = new Finder(isOneQuery: definition is not StatementList);
        definition.Accept(finder);
        foreach (var column in returned?.Columns ?? [])
        {
            column.ComputedExpression?.Accept(finder);
            if (column.Default is { } value)
                finder.InDefault(value);
        }

        foreach (var check in returned?.Checks ?? [])
            check.Expression.Accept(finder);
        if (finder.First is not { } call)
            return null;
        var error = finder.Error(call, level);
        return (new FoundRefusal(ModuleRefusal.BracketedCall(FragmentText.OneLine(call.FunctionName), call.FunctionName.Value, error), Sure: error is not null), call.StartOffset);
    }

    private sealed class Finder(bool isOneQuery) : TSqlFragmentVisitor
    {
        /// <summary>The calls a condition starts with, before which the server takes the name for a column's and misses the comparison (4145).</summary>
        private readonly HashSet<FunctionCall> leading = [];

        /// <summary>Where a <c>PRINT</c> or a <c>DEFAULT</c> starts and ends, in which the server takes any name for a column's (128).</summary>
        private readonly List<(int Start, int End)> constant = [];

        /// <summary>Where each <c>CASE</c> starts and ends, inside which no statement may end.</summary>
        private readonly List<(int Start, int End)> cases = [];

        /// <summary>Where a <c>MERGE</c>'s <c>UPDATE SET</c> and <c>OUTPUT</c> start and end, after which the server takes it to be over (10713).</summary>
        private readonly List<(int Start, int End)> ending = [];

        /// <summary>Where no statement may end, though no parenthesis is open: what a <c>BETWEEN</c> starts from, an <c>OFFSET</c>, the rest of a <c>MERGE</c>, and a join inside another.</summary>
        private readonly List<(int Start, int End)> unfinished = [];

        public FunctionCall? First { get; private set; }

        /// <summary>The error the server gives; null where it may give none.</summary>
        public int? Error(FunctionCall call, int? level)
        {
            if (IsIn(constant, call))
                return 128;
            if (leading.Contains(call))
                return 4145;
            if (isOneQuery || IsInParentheses(call))
                return 102;

            // A MERGE's own parts are in the MERGE, and a CASE in one of them is unfinished.
            if (IsIn(ending, call) && !IsIn(cases, call))
                return 10713;
            if (IsIn(unfinished, call) || IsIn(cases, call) || !StartsWithKeyword(call))
                return 102;
            return Argument(call)?.TokenType switch
            {
                TSqlTokenType.Select => IsASubquery(call) ? null : 102,
                TSqlTokenType.TryConvert when level < 110 => 325,
                _ => 156,
            };
        }

        public void InDefault(ScalarExpression value)
        {
            Add(constant, value);
            value.Accept(this);
        }

        public override void Visit(FunctionCall node)
        {
            if (node is { CallTarget: null, FunctionName.QuoteType: not QuoteType.NotQuoted } && (First is null || node.StartOffset < First.StartOffset))
                First = node;
        }

        public override void Visit(PrintStatement node) => Add(constant, node);

        public override void Visit(DefaultConstraintDefinition node) => Add(constant, node);

        public override void Visit(CaseExpression node) => Add(cases, node);

        public override void Visit(MergeSpecification node)
        {
            Add(unfinished, node);
            foreach (var update in node.ActionClauses.Select(c => c.Action).OfType<UpdateMergeAction>())
                Add(ending, update);
            foreach (var output in new TSqlFragment?[] { node.OutputClause, node.OutputIntoClause })
                Add(ending, output);
        }

        public override void Visit(OffsetClause node) => Add(unfinished, node);

        public override void Visit(QualifiedJoin node)
        {
            if (node.SecondTableReference is QualifiedJoin inner)
                Add(unfinished, inner);
        }

        public override void Visit(BooleanComparisonExpression node) => Lead(node, node.FirstExpression);

        public override void Visit(BooleanIsNullExpression node) => Lead(node, node.Expression);

        public override void Visit(BooleanTernaryExpression node)
        {
            Lead(node, node.FirstExpression);
            Add(unfinished, node.SecondExpression);
        }

        public override void Visit(DistinctPredicate node) => Lead(node, node.FirstExpression);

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
            Argument(call) is { } first && first.IsKeyword();

        /// <summary>The first token of a call's arguments that opens no parenthesis.</summary>
        private static TSqlParserToken? Argument(FunctionCall call) =>
            call.ScriptTokenStream.Skip(call.FunctionName.LastTokenIndex + 1).FirstOrDefault(t => !IsSpace(t) && t.TokenType != TSqlTokenType.LeftParenthesis);

        /// <summary>Whether a call's one argument is a subquery, in parentheses or not.</summary>
        private static bool IsASubquery(FunctionCall call)
        {
            var value = call.Parameters is [var only] ? only : null;
            while (value is ParenthesisExpression inner)
                value = inner.Expression;
            return value is ScalarSubquery;
        }

        /// <summary>Whether a parenthesis before a call is still open where it starts.</summary>
        private static bool IsInParentheses(FunctionCall call)
        {
            var closed = 0;
            for (var i = call.FirstTokenIndex - 1; i >= 0; i--)
            {
                if (call.ScriptTokenStream[i].TokenType == TSqlTokenType.RightParenthesis)
                    closed++;
                else if (call.ScriptTokenStream[i].TokenType == TSqlTokenType.LeftParenthesis && --closed < 0)
                    return true;
            }

            return false;
        }

        private static void Add(List<(int Start, int End)> places, TSqlFragment? place)
        {
            if (place is not null)
                places.Add((place.StartOffset, place.StartOffset + place.FragmentLength));
        }

        private static bool IsIn(List<(int Start, int End)> places, FunctionCall call) => places.Any(p => call.StartOffset >= p.Start && call.StartOffset < p.End);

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
