using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// Finds JSON built as text by its construction, wherever it is written, in every module of the project and every query file:
/// the inventory for modernisation the note <see cref="InferenceCodes.JsonBuiltAsText"/> gives (docs/decisions/0085-json-built-as-text-is-a-note-wherever-it-is-written.md). It reads the
/// SQL alone, so it reports what is never read as JSON too, which typing would never see: a column that holds JSON assembled
/// as text and that no caller reads with <c>json_query</c> is, rightly, a string.
/// </summary>
/// <remarks>
/// Two constructions are reported, each once, at the outermost expression. One is a concatenation (<c>+</c> or <c>concat</c>)
/// whose text is a JSON array or object, each part that is not a literal standing for a value, for text inside a string, or,
/// where a key goes, for a key or for members, and that shows it is JSON: a comma or a quotation mark in its literals, a brace
/// in an array's, a <c>string_agg</c> or <c>concat_ws</c>, or a part that builds JSON. That leaves out T-SQL's own brackets,
/// <c>'[' + name + ']'</c> quoting an identifier and text such as <c>'[' + n + ' KEYS]'</c>, and braces around a name or display
/// text, <c>'{' + name + '}'</c>, which a reader of the corpora meets often. The other is <c>concat_ws</c> with a comma between
/// values one of which is a literal JSON string, <c>'"retail"'</c>, whose brackets may be elsewhere.
/// </remarks>
internal static class JsonTextNotes
{
    /// <summary>
    /// A note for each place JSON is built as text, in the order of their files and positions: those found in the SQL, and those
    /// typing found where it reads such text (<paramref name="read"/>), each place once.
    /// </summary>
    public static IEnumerable<Diagnostic> In(DatabaseModel model, IReadOnlyList<QueryFile> queries, IEnumerable<Diagnostic> read)
    {
        var notes = new List<(SourceLocation At, Diagnostic Note)>();
        foreach (var (span, body) in Bodies(model, queries))
        {
            var finder = new Finder();
            body.Accept(finder);
            notes.AddRange(finder.Found.Select(f => (span.At(f.Expression), Note(span.At(f.Expression), f.Expression, f.Aggregated))));
        }

        var found = notes.Select(n => n.At).ToHashSet();
        foreach (var note in read)
        {
            if (note.At is SourceLocation at && !found.Contains(at))
                notes.Add((at, note));
        }
        return notes
            .OrderBy(n => n.At.File, StringComparer.Ordinal).ThenBy(n => n.At.Line).ThenBy(n => n.At.Column)
            .Select(n => n.Note);
    }

    /// <summary>The body of every module of the project written in T-SQL, and of every query file, with where it is.</summary>
    internal static IEnumerable<(SourceSpan Span, TSqlFragment Body)> Bodies(DatabaseModel model, IReadOnlyList<QueryFile> queries)
    {
        var bodies = new List<(SourceSpan Span, TSqlFragment? Body)>();
        bodies.AddRange(model.Procedures.Select(p => (p.Span, (TSqlFragment?)Statements(p.Body))));
        bodies.AddRange(model.Triggers.Select(t => (t.Span, (TSqlFragment?)Statements(t.Body))));
        bodies.AddRange(model.Views.Select(v => (v.Span, (TSqlFragment?)v.Query)));
        bodies.AddRange(model.Functions.Select(f => (f.Span, f switch
        {
            ScalarFunction scalar => (TSqlFragment?)Statements(scalar.Body),
            TableFunction table => Statements(table.Body),
            InlineFunction inline => inline.Query,
        })));
        bodies.AddRange(queries.Select(q => (q.Span, (TSqlFragment?)q.Statements)));
        foreach (var (span, body) in bodies)
        {
            if (body is not null)
                yield return (span, body);
        }
    }

    private static StatementList? Statements(ModuleBody body) => body is SqlBody { Statements: var statements } ? statements : null;

    /// <summary>The note for JSON built as text by <paramref name="expression"/>, at <paramref name="at"/>.</summary>
    /// <param name="aggregated">Whether it holds a <c>string_agg</c>, which <c>json_arrayagg</c> replaces; else <c>json_array</c> does.</param>
    public static Diagnostic Note(SourceLocation at, ScalarExpression expression, bool aggregated) =>
        InferenceCodes.JsonBuiltAsText.At(at, Message(expression, aggregated));

    /// <summary>
    /// What the note says: the expression, whether it builds an array or an object (by its first literal), and the constructor
    /// that builds the same JSON, escaping each value: <c>json_object</c> for an object, <c>json_array</c> or, where
    /// <c>string_agg</c> makes the items, <c>json_arrayagg</c> for an array, with <c>json_object</c> inside for an array of
    /// objects.
    /// </summary>
    private static string Message(ScalarExpression expression, bool aggregated)
    {
        var parts = new List<ScalarExpression>();
        Flatten(expression, parts);
        var text = FragmentText.OneLine(expression);
        if (parts is [StringLiteral first, ..] && first.Value.TrimStart().StartsWith('{'))
        {
            return aggregated
                ? $"{text} builds a JSON object as text; build it with json_object(…) (SQL Server 2022 on) or FOR JSON PATH, and what string_agg makes inside it with json_arrayagg(…) or json_objectagg(…) (SQL Server 2025, Azure SQL), which escape each key and value, write each key once, and which haruspex types exactly."
                : $"{text} builds a JSON object as text; build it with json_object(…) (SQL Server 2022 on) or FOR JSON PATH, which escape each key and value, write each key once, and which haruspex types exactly.";
        }

        var literals = new LiteralFinder();
        expression.Accept(literals);
        var objects = literals.Found.Any(l => l.Contains('{', StringComparison.Ordinal));
        return aggregated
            ? $"{text} builds a JSON array as text; build it with json_arrayagg({(objects ? "json_object(…)" : "…")}) (SQL Server 2025, Azure SQL), which escapes each value and which haruspex types exactly. Like string_agg, it is NULL over no rows."
            : $"{text} builds a JSON array as text; build it with json_array({(objects ? "json_object(…), …" : "…")}) (SQL Server 2022 on), which escapes each value, leaves out a NULL as concat_ws does, and which haruspex types exactly.";
    }

    /// <summary>Every string literal written in an expression.</summary>
    private sealed class LiteralFinder : TSqlFragmentVisitor
    {
        public List<string> Found { get; } = [];

        public override void Visit(StringLiteral node) => Found.Add(node.Value);
    }

    /// <summary>Visits a body, recording each outermost construction and not looking inside it again.</summary>
    private sealed class Finder : TSqlFragmentVisitor
    {
        public List<(ScalarExpression Expression, bool Aggregated)> Found { get; } = [];

        public override void ExplicitVisit(BinaryExpression node)
        {
            if (node.BinaryExpressionType != BinaryExpressionType.Add)
            {
                base.ExplicitVisit(node);
                return;
            }

            // a + b + c is (a + b) + c, and each of the two may be a construction. The parts are read once for the whole chain, since reading them again for each + in it would take the square of its length.
            List<BinaryExpression> chain = [node];
            while (Typer.Strip(chain[^1].FirstExpression) is BinaryExpression { BinaryExpressionType: BinaryExpressionType.Add } inner)
                chain.Add(inner);
            chain.Reverse();
            var parts = new List<ScalarExpression>();
            Flatten(chain[0].FirstExpression, parts);
            var ends = new List<int>();
            foreach (var plus in chain)
            {
                Flatten(plus.SecondExpression, parts);
                ends.Add(parts.Count);
            }

            // The outermost, as it is when each is visited from the outside in; then what is beside it.
            var closed = Closes(parts);
            var found = chain.Count - 1;
            while (found >= 0 && !(closed.Contains(ends[found]) && IsJson(chain[found], parts[..ends[found]])))
                found--;
            if (found >= 0)
                Record(chain[found]);
            else
                chain[0].FirstExpression.Accept(this);
            foreach (var plus in chain.Skip(found < 0 ? 0 : found + 1))
                plus.SecondExpression.Accept(this);
        }

        public override void ExplicitVisit(FunctionCall node)
        {
            if (Bracketed(node) || QuotedWs(node))
                Record(node);
            else
                base.ExplicitVisit(node);
        }

        private void Record(ScalarExpression node)
        {
            var aggregates = new AggregateFinder();
            node.Accept(aggregates);

            // Over a path's steps no constructor builds it: the server refuses json_arrayagg there (174), so there is no advice to give.
            if (!aggregates.OverPath)
                Found.Add((node, aggregates.Found));
        }
    }

    /// <summary>Whether a <c>string_agg</c> is written anywhere in an expression, and whether an aggregate over a path's steps is.</summary>
    private sealed class AggregateFinder : TSqlFragmentVisitor
    {
        public bool Found { get; private set; }

        public bool OverPath { get; private set; }

        public override void Visit(FunctionCall node)
        {
            Found |= node.CallTarget is null && BuiltInFunctions.Named(node.FunctionName.Value, FunctionForm.Aggregate) == AggregateFunctions.StringAgg;
            OverPath |= Typer.IsGraphPathAggregate(node);
            base.Visit(node);
        }
    }

    /// <summary>
    /// A concatenation whose text is a JSON array or object, not all literals, that shows it is JSON (<see cref="JsonTextNotes"/>).
    /// </summary>
    private static bool Bracketed(ScalarExpression node)
    {
        if (!IsConcatenation(node))
            return false;
        var parts = new List<ScalarExpression>();
        Flatten(node, parts);
        return Closes(parts).Contains(parts.Count) && IsJson(node, parts);
    }

    /// <summary>
    /// Whether a concatenation whose parts' text is one JSON array or object (<see cref="Closes"/>), not all literals, shows that it is JSON.
    /// An object's own first brace shows nothing, so it is not counted.
    /// </summary>
    private static bool IsJson(ScalarExpression node, List<ScalarExpression> parts)
    {
        if (parts is not [StringLiteral first, .., StringLiteral] || first.Value.TrimStart() is not ['[' or '{', ..] opening || parts.All(p => p is StringLiteral))
            return false;
        var builders = new JsonBuilderFinder();
        node.Accept(builders);
        char[] evidence = opening[0] == '[' ? ['"', ',', '{'] : ['"', ','];
        return builders.Found || parts.OfType<StringLiteral>().Any(l => l.Value.IndexOfAny(evidence) >= 0 || (opening[0] == '{' && ColonBeforeValue(l.Value)));
    }

    /// <summary>
    /// Whether a literal has a colon followed by the start of a JSON value, <c>:true</c> or <c>:"</c>: an object's member whose
    /// key another part writes, where <c>{n: items}</c> is display text.
    /// </summary>
    private static bool ColonBeforeValue(string text)
    {
        for (var i = text.IndexOf(':', StringComparison.Ordinal); i >= 0; i = text.IndexOf(':', i + 1))
        {
            var rest = text[(i + 1)..].TrimStart(' ', '\t', '\r', '\n');
            if (rest is ['"' or '[' or '{' or '-' or (>= '0' and <= '9'), ..] || rest.StartsWith("true", StringComparison.Ordinal)
                || rest.StartsWith("false", StringComparison.Ordinal) || rest.StartsWith("null", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a part is a line break or a tab written as <c>CHAR(10)</c>, <c>CHAR(13)</c> or <c>CHAR(9)</c>: whitespace between
    /// JSON's tokens, which code laying its JSON out on lines writes between the pieces.
    /// </summary>
    private static bool IsWhitespace(ScalarExpression part) =>
        part is FunctionCall { CallTarget: null, Parameters: [IntegerLiteral { Value: "9" or "10" or "13" }] } call
        && BuiltInFunctions.Named(call.FunctionName.Value, FunctionForm.Scalar) is { } function
        && function == ScalarFunctions.CharOf;

    /// <summary>
    /// After how many of the parts, from the first, their text is one JSON array or object, each part that is not a literal read as a value, as text where it is
    /// inside a string, or, where a key goes, as a key or as members: the lexical shape of JSON, not its content.
    /// More than one number where only white space follows.
    /// </summary>
    private static HashSet<int> Closes(List<ScalarExpression> parts)
    {
        var closed = new HashSet<int>();
        var read = 0;
        var open = new Stack<char>();
        var expect = 'v'; // v a value, c a comma or a close, k a key or a close, m after a key or members, : a colon, s inside a string, d done
        var key = false;
        foreach (var part in parts)
        {
            if (expect == 'd')
                closed.Add(read);
            read++;
            if (IsWhitespace(part) && expect is not 's')
                continue;
            if (part is not StringLiteral { Value: var text })
            {
                if (expect is 'v' && open.Count > 0)
                    expect = 'c';
                else if (expect is 'k')
                    expect = 'm';
                else if (expect is not 's')
                    return closed;
                continue;
            }

            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (expect == 's')
                {
                    if (c == '\\')
                        i++;
                    else if (c == '"')
                        expect = key ? ':' : 'c';
                    continue;
                }

                if (c is ' ' or '\t' or '\r' or '\n')
                    continue;
                switch (expect)
                {
                    case 'v' when c is '[' or '{':
                        open.Push(c);
                        expect = c == '[' ? 'v' : 'k';
                        break;
                    case 'v' when c == ']' && open.Count > 0 && open.Peek() == '[':
                    case 'k' when c == '}':
                    case 'c' when c is ']' or '}' && open.Count > 0 && open.Peek() == (c == ']' ? '[' : '{'):
                        open.Pop();
                        expect = open.Count == 0 ? 'd' : 'c';
                        break;
                    case 'v' when c == '"':
                        (expect, key) = ('s', false);
                        break;
                    case 'k' when c == '"':
                        (expect, key) = ('s', true);
                        break;
                    case ':' or 'm' when c == ':':
                        expect = 'v';
                        break;
                    case 'm' when c == ',':
                        expect = 'k';
                        break;
                    case 'm' when c == '}':
                        open.Pop();
                        expect = open.Count == 0 ? 'd' : 'c';
                        break;
                    case 'c' when c == ',' && open.Count > 0:
                        expect = open.Peek() == '[' ? 'v' : 'k';
                        break;
                    case 'v' when char.IsAsciiLetterOrDigit(c) || c is '-' or '.':
                        while (i + 1 < text.Length && (char.IsAsciiLetterOrDigit(text[i + 1]) || text[i + 1] is '-' or '+' or '.'))
                            i++;
                        expect = 'c';
                        break;
                    default:
                        return closed;
                }
            }
        }

        if (expect == 'd')
            closed.Add(read);
        return closed;
    }

    /// <summary>Whether a <c>string_agg</c>, <c>concat_ws</c>, a JSON constructor, <c>json_query</c> or <c>FOR JSON</c> is written in an expression.</summary>
    private sealed class JsonBuilderFinder : TSqlFragmentVisitor
    {
        public bool Found { get; private set; }

        public override void Visit(FunctionCall node)
        {
            if (node.CallTarget is null)
            {
                Found |= (BuiltInFunctions.Named(node.FunctionName.Value, FunctionForm.Aggregate) is { } aggregate
                        && (aggregate == AggregateFunctions.StringAgg || aggregate == AggregateFunctions.JsonArrayAgg || aggregate == AggregateFunctions.JsonObjectAgg))
                    || (BuiltInFunctions.Named(node.FunctionName.Value, FunctionForm.Scalar) is { } scalar
                        && (scalar == ScalarFunctions.ConcatWithSeparator || scalar == ScalarFunctions.JsonObject || scalar == ScalarFunctions.JsonArray || scalar == ScalarFunctions.JsonQuery));
            }

            base.Visit(node);
        }

        public override void Visit(JsonForClause node)
        {
            Found = true;
            base.Visit(node);
        }
    }

    /// <summary><c>concat_ws(',', …)</c> with a literal JSON string among its values, or among a <c>CASE</c>'s results there.</summary>
    private static bool QuotedWs(ScalarExpression node) =>
        node is FunctionCall { CallTarget: null, Parameters: { Count: >= 2 } arguments } call
        && BuiltInFunctions.Named(call.FunctionName.Value, FunctionForm.Scalar) == ScalarFunctions.ConcatWithSeparator
        && arguments[0] is StringLiteral { Value: var separator } && separator.Trim() == ","
        && arguments.Skip(1).Any(Quoted);

    private static bool Quoted(ScalarExpression value) => Typer.Strip(value) switch
    {
        StringLiteral literal => literal.Value.Trim() is { Length: >= 2 } text && text[0] == '"' && text[^1] == '"',
        SearchedCaseExpression searched => searched.WhenClauses.Any(w => Quoted(w.ThenExpression)) || (searched.ElseExpression is { } e && Quoted(e)),
        SimpleCaseExpression simple => simple.WhenClauses.Any(w => Quoted(w.ThenExpression)) || (simple.ElseExpression is { } e && Quoted(e)),
        IIfCall iif => Quoted(iif.ThenExpression) || Quoted(iif.ElseExpression),
        _ => false,
    };

    private static bool IsConcatenation(ScalarExpression node) => node switch
    {
        BinaryExpression { BinaryExpressionType: BinaryExpressionType.Add } => true,
        FunctionCall { CallTarget: null } call => BuiltInFunctions.Named(call.FunctionName.Value, FunctionForm.Scalar) == ScalarFunctions.Concat,
        _ => false,
    };

    /// <summary>The parts a concatenation joins, through parentheses and nested concatenations.</summary>
    private static void Flatten(ScalarExpression node, List<ScalarExpression> parts)
    {
        var stripped = Typer.Strip(node);
        switch (stripped)
        {
            case BinaryExpression { BinaryExpressionType: BinaryExpressionType.Add } plus:
                Flatten(plus.FirstExpression, parts);
                Flatten(plus.SecondExpression, parts);
                break;
            case FunctionCall call when IsConcatenation(call):
                foreach (var argument in call.Parameters)
                    Flatten(argument, parts);
                break;
            default:
                parts.Add(stripped);
                break;
        }
    }
}
