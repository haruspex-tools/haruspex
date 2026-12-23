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
/// since each reader does something else with it, and the message says what. Nothing is said where the text is a part of a larger
/// string, which may be the brackets that make it an array, or where the SQL only asks about it. Observed in
/// <c>SeveralObjectsObservationTests</c>.
/// </remarks>
internal static class SeveralObjects
{
    private const string Advice =
        "For a list, remove WITHOUT_ARRAY_WRAPPER. For one object, compare a whole primary key or unique constraint with =, or write TOP (1) with an ORDER BY.";

    /// <summary>The <c>FOR JSON</c> clause of <paramref name="query"/> when it has <c>WITHOUT_ARRAY_WRAPPER</c>, or null.</summary>
    public static JsonForClause? Clause(QueryExpression query) =>
        Typer.ForOf(query) is JsonForClause json && json.Options.Any(o => o.OptionKind == JsonForClauseOptions.WithoutArrayWrapper) ? json : null;

    /// <summary>A warning for each clause of <paramref name="several"/>, in the order of their files and positions.</summary>
    public static IEnumerable<Diagnostic> In(DatabaseModel model, IReadOnlyList<QueryFile> queries, IReadOnlySet<SourceLocation> several)
    {
        if (several.Count == 0)
            return [];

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

    /// <summary>
    /// What each unwrapped <c>FOR JSON</c> subquery that something reads directly is read by: a sentence for the message, or null where there
    /// is nothing to say.
    /// </summary>
    private sealed class Readers(DatabaseModel model) : TSqlFragmentVisitor
    {
        private readonly Dictionary<JsonForClause, string?> read = new(ReferenceEqualityComparer.Instance);
        private readonly List<(string Variable, JsonForClause Clause)> assigned = [];
        private readonly HashSet<string> joined = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> variables = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The clauses found. One whose text a variable is given takes what the body reads that variable with, or null where the body joins the
        /// variable to other text; one whose variable nothing here reads isn't there.
        /// </summary>
        public IEnumerable<KeyValuePair<JsonForClause, string?>> Found => read.Concat(assigned
            .Where(a => !read.ContainsKey(a.Clause) && (joined.Contains(a.Variable) || variables.ContainsKey(a.Variable)))
            .Select(a => KeyValuePair.Create(a.Clause, joined.Contains(a.Variable) ? null : $" The SQL also reads {a.Variable}:{variables[a.Variable]}")));

        public override void Visit(FunctionCall node)
        {
            var function = node.CallTarget is null ? BuiltInFunctions.Named(node.FunctionName.Value) : null;

            // A function of the project's takes the text as it is, and a constructor writes it in as a string.
            if (function is null || function == ScalarFunctions.JsonObject || function == ScalarFunctions.JsonArray
                || function == AggregateFunctions.JsonArrayAgg || function == AggregateFunctions.JsonObjectAgg)
            {
                return;
            }

            var how =
                function == ScalarFunctions.JsonQuery ? " json_query reads the first object and drops the rest without an error."
                : function == ScalarFunctions.JsonValue ? " json_value reads the first object alone, and fails (13609) for a key that object doesn't have."
                : function == ScalarFunctions.JsonModify ? " json_modify fails (13609)."
                : function == ScalarFunctions.IsNull ? ""
                : null;
            foreach (var parameter in node.Parameters)
            {
                Read(parameter, how);
                if (function == ScalarFunctions.Concat || function == ScalarFunctions.ConcatWithSeparator)
                    Join(parameter);
            }
        }

        public override void Visit(OpenJsonTableReference node) => Read(node.Variable, " openjson reads the first object and drops the rest without an error.");

        public override void Visit(LeftFunctionCall node) => Read(node.Parameters.FirstOrDefault(), null);

        public override void Visit(RightFunctionCall node) => Read(node.Parameters.FirstOrDefault(), null);

        public override void Visit(CastCall node) => Converted(node.Parameter, node.DataType, " Converting it to json fails (13609).");

        public override void Visit(ConvertCall node) => Converted(node.Parameter, node.DataType, " Converting it to json fails (13609).");

        public override void Visit(TryCastCall node) => Converted(node.Parameter, node.DataType, " Converting it to json gives NULL.");

        public override void Visit(TryConvertCall node) => Converted(node.Parameter, node.DataType, " Converting it to json gives NULL.");

        public override void Visit(BinaryExpression node)
        {
            foreach (var side in (ScalarExpression[])[node.FirstExpression, node.SecondExpression])
            {
                Read(side, null);
                Join(side);
            }
        }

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
            Assign(node.VariableName, node.Value, AssignmentKind.Equals);
        }

        public override void Visit(SetVariableStatement node) => Assign(node.Variable, node.Expression, node.AssignmentKind);

        public override void Visit(SelectSetVariable node) => Assign(node.Variable, node.Expression, node.AssignmentKind);

        private void Assign(VariableReference variable, ScalarExpression? value, AssignmentKind kind) => Assign(variable?.Name, value, kind);

        private void Assign(Identifier variable, ScalarExpression? value, AssignmentKind kind) => Assign(variable?.Value, value, kind);

        private void Assign(string? variable, ScalarExpression? value, AssignmentKind kind)
        {
            if (kind != AssignmentKind.Equals)
                Read(value, null);
            else if (variable is not null && Unwrapped(value) is { } clause)
                assigned.Add((variable, clause));
        }

        private void Converted(ScalarExpression? value, DataTypeReference? type, string how)
        {
            if (SchemaRules.ResolveType(model, SyntaxReader.Type(type))?.Type == BuiltInType.Json)
                Read(value, how);
        }

        /// <summary>Records what reads <paramref name="value"/>; the outermost reader, visited first, stands, so that ISNULL inside one says nothing.</summary>
        private void Read(ScalarExpression? value, string? how)
        {
            if (Unwrapped(value) is { } clause)
                read.TryAdd(clause, how);
            else if (how is { Length: > 0 } && value is not null && Typer.Strip(value) is VariableReference variable)
                variables.TryAdd(variable.Name, how);
        }

        private void Join(ScalarExpression value)
        {
            if (Typer.Strip(value) is VariableReference variable)
                joined.Add(variable.Name);
        }

        /// <summary>The clause of the unwrapped subquery a value is, in parentheses or as the first argument of ISNULL or COALESCE too.</summary>
        private static JsonForClause? Unwrapped(ScalarExpression? value) => value is null ? null : Typer.Strip(value) switch
        {
            ScalarSubquery subquery => Clause(subquery.QueryExpression),
            FunctionCall { CallTarget: null, Parameters: [var first, ..] } call when BuiltInFunctions.Named(call.FunctionName.Value, FunctionForm.Scalar) == ScalarFunctions.IsNull => Unwrapped(first),
            CoalesceExpression { Expressions: [var first, ..] } => Unwrapped(first),
            _ => null,
        };
    }
}
