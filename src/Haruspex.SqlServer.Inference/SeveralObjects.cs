using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// Warns of <c>FOR JSON … WITHOUT_ARRAY_WRAPPER</c> over a query that may return more than one row, <see cref="InferenceCodes.SeveralObjects"/>:
/// it is claimed as one object, and SQL Server writes one object for each row, with a comma between
/// (docs/decisions/0240-json-without-its-array-wrapper-is-claimed-as-one-object.md).
/// </summary>
/// <remarks>
/// Typing says which clauses may be over several rows (<see cref="Summaries.Several"/>). What reads the text is found here, from the SQL,
/// since each reader does something else with it, and the message says what. Nothing is said where the text before it opens an array, or may
/// have, or where the SQL only asks about it. Observed in
/// <c>SeveralObjectsObservationTests</c>.
/// </remarks>
internal static class SeveralObjects
{
    private const string Advice =
        "For a list, remove WITHOUT_ARRAY_WRAPPER. For one object, compare a whole primary key or unique constraint with =, or write TOP (1) with an ORDER BY.";

    /// <summary>The <c>FOR JSON</c> clause of <paramref name="query"/> when it has <c>WITHOUT_ARRAY_WRAPPER</c>, or null.</summary>
    public static JsonForClause? Clause(QueryExpression query) =>
        Typer.ForOf(query) is JsonForClause json && json.Options.Any(o => o.OptionKind == JsonForClauseOptions.WithoutArrayWrapper) ? json : null;

    /// <summary>
    /// A warning for each clause typing found (<see cref="Summaries.Several"/>), in the order of their files and positions. One in an object or a query file that SQL Server
    /// surely refuses is left out: it never runs, and <see cref="InferenceCodes.RefusedObject"/> says so. So is one in a statement refused for a column that isn't there
    /// or for a call in <c>FROM</c> (<see cref="NotFoundColumns.Refuses"/>), so this is asked after that class gives its warnings.
    /// </summary>
    public static IEnumerable<Diagnostic> In(DatabaseModel model, IReadOnlyList<QueryFile> queries, Summaries summaries)
    {
        if (summaries.Several.Count == 0)
            return [];

        List<SourceSpan> refused = [.. RefusedObjects.Spans(model, summaries), .. RefusedFiles.Spans(summaries, queries)];
        var calls = summaries.RefusedCalls.Except(summaries.TakenCalls).ToHashSet();
        var several = summaries.Several.Where(at => !refused.Exists(r => r.Holds(at)) && !summaries.NotFound.Refuses(at, queries, calls));

        var read = new Dictionary<SourceLocation, string?>();
        foreach (var (span, body) in JsonTextNotes.Bodies(model, queries))
        {
            var readers = new Readers(model);
            body.Accept(readers);
            foreach (var (clause, how) in readers.Found)
                read[span.At(clause)] = how;
        }

        return several
            .Where(at => !read.TryGetValue(at, out var how) || how is not null)
            .OrderBy(at => at.File, StringComparer.Ordinal).ThenBy(at => at.Line).ThenBy(at => at.Column)
            .Select(at => InferenceCodes.SeveralObjects.At(at, Message(read.GetValueOrDefault(at) ?? "")));
    }

    private static string Message(string reader) =>
        $"The query may return more than one row, and FOR JSON with WITHOUT_ARRAY_WRAPPER then writes {{…}},{{…}}, which isn't JSON.{reader} {Advice}";

    /// <summary>Whether <paramref name="fragment"/> has a query <c>FOR JSON … WITHOUT_ARRAY_WRAPPER</c> in it.</summary>
    public static bool IsIn(TSqlFragment fragment)
    {
        var finder = new Finder();
        fragment.Accept(finder);
        return finder.Found;
    }

    private sealed class Finder : TSqlFragmentVisitor
    {
        public bool Found { get; private set; }

        public override void Visit(JsonForClauseOption node) => Found |= node.OptionKind == JsonForClauseOptions.WithoutArrayWrapper;
    }

    /// <summary>What a piece of joined text is a part of, by what is written before it.</summary>
    private enum Place
    {
        /// <summary>An array, or text after a value that isn't a literal, which may have opened one: several objects are fine there, or may be.</summary>
        Array,

        /// <summary>An object, whose key takes one value, or text that opens nothing.</summary>
        One,
    }

    /// <summary>
    /// What reads each unwrapped <c>FOR JSON</c> subquery, and each variable that holds one's text: a sentence for the message, or null where there
    /// is nothing to say.
    /// </summary>
    private sealed class Readers(DatabaseModel model) : TSqlFragmentVisitor
    {
        private const string First = " reads the first object and drops the rest without an error.";

        /// <summary>The functions that only ask about a text, or cut it or put text into it by position, of which nothing is said.</summary>
        private static readonly HashSet<BuiltInFunction> Asking =
        [
            ScalarFunctions.IsJson, ScalarFunctions.JsonPathExists, ScalarFunctions.JsonContains, ScalarFunctions.Len, ScalarFunctions.DataLength,
            ScalarFunctions.CharIndex, ScalarFunctions.PatIndex, ScalarFunctions.HashBytes, ScalarFunctions.Checksum, ScalarFunctions.BinaryChecksum,
            ScalarFunctions.Substring, ScalarFunctions.Stuff,
        ];

        /// <summary>The functions that give back their first argument's text, changed but as many objects as before.</summary>
        private static readonly HashSet<BuiltInFunction> Changing =
        [
            ScalarFunctions.IsNull, ScalarFunctions.Replace, ScalarFunctions.LTrim, ScalarFunctions.RTrim, ScalarFunctions.Trim, ScalarFunctions.Lower,
            ScalarFunctions.Upper,
        ];

        private readonly Dictionary<JsonForClause, string?> read = new(ReferenceEqualityComparer.Instance);
        private readonly List<(string Variable, JsonForClause Clause)> assigned = [];

        // Each reference of a variable, with what reads it there: a sentence, "" for a use that takes the text as it is, null for one of
        // which nothing is said, and whether it is a part of an array.
        private readonly Dictionary<VariableReference, (string? How, bool InArray)> uses = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<string> wrapped = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<ScalarExpression> joins = new(ReferenceEqualityComparer.Instance);

        /// <summary>
        /// The clauses found. One whose text a variable is given says what a function reads that variable with, and null where the body puts
        /// the variable in an array and never uses it otherwise, or puts it back in the variable in brackets.
        /// </summary>
        public IEnumerable<KeyValuePair<JsonForClause, string?>> Found => read.Concat(assigned
            .Where(a => !read.ContainsKey(a.Clause))
            .Select(a => KeyValuePair.Create(a.Clause, OfVariable(a.Variable))));

        private string? OfVariable(string name)
        {
            var its = uses.Where(u => u.Key.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(u => u.Value).ToList();
            if (wrapped.Contains(name) || (its.Exists(u => u.InArray) && its.TrueForAll(u => u.How is null)))
                return null;
            return its.Find(u => u.How is { Length: > 0 }).How is { } how ? $" The SQL also reads {name}:{how}" : "";
        }

        /// <summary>A variable no reader here takes is used as it is.</summary>
        public override void Visit(VariableReference node) => uses.TryAdd(node, ("", false));

        public override void Visit(FunctionCall node)
        {
            if (node.CallTarget is not null || BuiltInFunctions.Named(node.FunctionName.Value) is not { } function)
                return;
            if (function == ScalarFunctions.Concat || function == ScalarFunctions.ConcatWithSeparator)
            {
                Join(node);
                return;
            }

            if (Asking.Contains(function))
            {
                foreach (var parameter in node.Parameters)
                    Read(parameter, null);
            }
            else if (function == ScalarFunctions.JsonQuery)
            {
                Read(node.Parameters.FirstOrDefault(), " json_query" + First);
            }
            else if (function == ScalarFunctions.JsonValue)
            {
                Read(node.Parameters.FirstOrDefault(), " json_value reads the first object alone, and fails (13609) for a key that object doesn't have.");
            }
            else if (function == ScalarFunctions.JsonModify)
            {
                Read(node.Parameters.FirstOrDefault(), " json_modify fails (13609).");
            }
        }

        public override void Visit(OpenJsonTableReference node) => Read(node.Variable, " openjson" + First);

        public override void Visit(LeftFunctionCall node) => Read(node.Parameters.FirstOrDefault(), null);

        public override void Visit(RightFunctionCall node) => Read(node.Parameters.FirstOrDefault(), null);

        public override void Visit(CastCall node) => Converted(node.Parameter, node.DataType, " Converting it to json fails (13609).");

        public override void Visit(ConvertCall node) => Converted(node.Parameter, node.DataType, " Converting it to json fails (13609).");

        public override void Visit(TryCastCall node) => Converted(node.Parameter, node.DataType, " Converting it to json gives NULL.");

        public override void Visit(TryConvertCall node) => Converted(node.Parameter, node.DataType, " Converting it to json gives NULL.");

        public override void Visit(BinaryExpression node) => Join(node);

        public override void Visit(BooleanIsNullExpression node) => Read(node.Expression, null);

        public override void Visit(BooleanComparisonExpression node)
        {
            Read(node.FirstExpression, null);
            Read(node.SecondExpression, null);
        }

        public override void Visit(LikePredicate node) => Read(node.FirstExpression, null);

        public override void Visit(DeclareVariableElement node)
        {
            Converted(node.Value, node.DataType, " Converting it to json fails (13609).");
            Assign(node.VariableName?.Value, node.Value, AssignmentKind.Equals);
        }

        public override void Visit(SetVariableStatement node) => Assign(node.Variable, node.Expression, node.AssignmentKind);

        public override void Visit(SelectSetVariable node) => Assign(node.Variable, node.Expression, node.AssignmentKind);

        private void Assign(VariableReference? variable, ScalarExpression? value, AssignmentKind kind)
        {
            if (variable is null)
                return;
            uses.TryAdd(variable, (null, false));
            Assign(variable.Name, value, kind);
        }

        private void Assign(string? variable, ScalarExpression? value, AssignmentKind kind)
        {
            if (variable is null || value is null)
                return;

            // Text added to a variable stands after what it holds, which may have opened an array.
            if (kind != AssignmentKind.Equals)
            {
                Join(value, after: true);
                return;
            }

            if (Subquery(value) is { } clause)
                assigned.Add((variable, clause));

            // A variable put back in itself, changed, is no use of it; in brackets it is an array from there on.
            Join(value);
            foreach (var (part, place) in Parts(value))
            {
                if (part is VariableReference held && held.Name.Equals(variable, StringComparison.OrdinalIgnoreCase))
                {
                    uses[held] = (null, false);
                    if (place == Place.Array)
                        wrapped.Add(variable);
                }
            }
        }

        private void Converted(ScalarExpression? value, DataTypeReference? type, string how)
        {
            if (SchemaRules.ResolveType(model, SyntaxReader.Type(type))?.Type == BuiltInType.Json)
                Read(value, how);
        }

        /// <summary>Records what reads <paramref name="value"/>; the outermost reader, visited first, stands.</summary>
        private void Read(ScalarExpression? value, string? how, bool inArray = false)
        {
            switch (Text(value))
            {
                case ScalarSubquery subquery when Clause(subquery.QueryExpression) is { } clause:
                    read.TryAdd(clause, how);
                    break;
                case VariableReference variable:
                    uses.TryAdd(variable, (how, inArray));
                    break;
            }
        }

        /// <summary>Records what each text joined in <paramref name="value"/> is a part of, once for the whole of a join.</summary>
        private void Join(ScalarExpression value, bool after = false)
        {
            if (joins.Contains(value))
                return;
            var joined = joins.Count;
            var parts = Parts(value, after).ToList();
            if (joins.Count == joined && !after)
                return;
            foreach (var (part, place) in parts)
                Read(part, place == Place.Array ? null : "", place == Place.Array);
        }

        /// <summary>
        /// The texts joined in a value, in order, each with its place: the bracket that is open where it starts, by the literals before it. One
        /// that follows a key's colon is one value. Where no literal leaves one open, a value before it that isn't a literal may have.
        /// </summary>
        private IEnumerable<(ScalarExpression Part, Place Place)> Parts(ScalarExpression value, bool after = false)
        {
            var open = new Stack<char>();
            var mayBeOpen = after;
            var last = "";
            foreach (var part in Flat(value))
            {
                if (part is StringLiteral literal && !SqlcmdVariableReference.IsIn(literal))
                {
                    foreach (var c in literal.Value)
                    {
                        if (c is '[' or '{')
                            open.Push(c);
                        else if (c is ']' or '}')
                            open.TryPop(out _);
                    }

                    if (!string.IsNullOrWhiteSpace(literal.Value))
                        last = literal.Value.TrimEnd();
                    continue;
                }

                var inArray = !last.EndsWith(':') && (open.TryPeek(out var opened) ? opened == '[' : mayBeOpen);
                yield return (part, inArray ? Place.Array : Place.One);
                mayBeOpen = true;
                last = "";
            }
        }

        /// <summary>The operands of a value's <c>+</c> and <c>CONCAT</c>, through whatever gives back the text it is given.</summary>
        private IEnumerable<ScalarExpression> Flat(ScalarExpression value)
        {
            var text = Text(value) ?? value;
            switch (text)
            {
                case BinaryExpression { BinaryExpressionType: BinaryExpressionType.Add } add:
                    joins.Add(add);
                    return Flat(add.FirstExpression).Concat(Flat(add.SecondExpression));
                case FunctionCall { CallTarget: null } call when BuiltInFunctions.Named(call.FunctionName.Value, FunctionForm.Scalar) is { } function
                    && (function == ScalarFunctions.Concat || function == ScalarFunctions.ConcatWithSeparator):
                    joins.Add(call);
                    return call.Parameters.Skip(function == ScalarFunctions.Concat ? 0 : 1).SelectMany(Flat);
                default:
                    return [text];
            }
        }

        private static JsonForClause? Subquery(ScalarExpression value) => Text(value) is ScalarSubquery subquery ? Clause(subquery.QueryExpression) : null;

        /// <summary>
        /// The value whose text a value is, through parentheses, <c>COALESCE</c>, a conversion and the functions that only change it
        /// (<see cref="Changing"/>), each by its first argument.
        /// </summary>
        private static ScalarExpression? Text(ScalarExpression? value) => value is null ? null : Typer.Strip(value) switch
        {
            FunctionCall { CallTarget: null, Parameters: [var first, ..] } call when BuiltInFunctions.Named(call.FunctionName.Value, FunctionForm.Scalar) is { } function
                && Changing.Contains(function) => Text(first),
            CoalesceExpression { Expressions: [var first, ..] } => Text(first),
            CastCall cast => Text(cast.Parameter),
            ConvertCall convert => Text(convert.Parameter),
            TryCastCall cast => Text(cast.Parameter),
            TryConvertCall convert => Text(convert.Parameter),
            var other => other,
        };
    }
}
