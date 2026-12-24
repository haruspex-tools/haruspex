using System.Collections.Frozen;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// Whether a value written into JSON may be text that SQL Server writes as it is, so that the document isn't JSON. README.md in this
// folder ("Text written raw into JSON") gives the rules and the observations they rest on (RawJsonObservationTests in the differential tests).
internal sealed partial class Typer
{
    /// <summary>
    /// The value an expression gives, marked by the expression's form where its shape isn't known (<see cref="Value.Marked"/>):
    /// <list type="bullet">
    /// <item>A parenthesis, a scalar subquery and a column that isn't a table's pass on the marks of the value they hold.</item>
    /// <item>CASE, IIF, CHOOSE, COALESCE, ISNULL, <c>json_object</c> and <c>json_array</c> marked theirs by their results or values, which they typed.</item>
    /// <item>NULLIF gives its first argument or NULL, and so passes on its marks.</item>
    /// <item><c>json_query</c> gives JSON, an error or NULL, whatever text it reads.</item>
    /// <item>A conversion to <c>nvarchar(max)</c> or <c>json</c> keeps JSON whole, whether it is still JSON to SQL Server or text; one to a shorter
    /// type may cut it.</item>
    /// <item><c>$IDENTITY</c> is a number and <c>$ROWGUID</c> a <c>uniqueidentifier</c>, never JSON.</item>
    /// <item>Anything else is never raw where it is made of nothing that may be JSON, and may be raw otherwise. An operator is never raw:
    /// its result is new text or a number.</item>
    /// <item>A plus sign, which SQL Server drops, passes on its operand's marks.</item>
    /// </list>
    /// </summary>
    private Value MarkedByForm(Value value, ScalarExpression expression, ReadScope scope)
    {
        if (value.IsLiveJson || value.Why is null)
            return value;
        if (expression is PrimaryExpression { Collation: not null })
            return value.Marked(HoldsNoJson(expression, scope), surelyJson: false);
        return expression switch
        {
            ParenthesisExpression or ScalarSubquery => value,
            ColumnReferenceExpression { ColumnType: ColumnType.IdentityCol or ColumnType.RowGuidCol or ColumnType.PseudoColumnIdentity or ColumnType.PseudoColumnRowGuid } => value.Marked(neverRaw: true, surelyJson: false),
            ColumnReferenceExpression column => binder.Resolve(column, scope.Bound) is TableColumn { Column.IsComputed: false } ? value.Marked(neverRaw: true, surelyJson: false) : value,
            UnaryExpression { UnaryExpressionType: UnaryExpressionType.Positive } when LiteralOf(expression) is null => value,
            BinaryExpression or UnaryExpression or VariableReference => value.Marked(neverRaw: true, surelyJson: false),
            _ => TypingOf(expression)?.Function switch
            {
                { } function when MarksItsOwn.Contains(function) => value,
                { } function when function == ScalarFunctions.JsonQuery => value.Marked(neverRaw: false, surelyJson: true),
                { } function when GivesScalar.Contains(function) => value.Marked(neverRaw: true, surelyJson: false),
                _ when TargetOf(expression) is { } target && value.IsSurelyJson && KeepsJsonWhole(target) => value,
                _ when expression is SearchedCaseExpression or SimpleCaseExpression => value,
                _ => value.Marked(HoldsNoJson(expression, scope), surelyJson: false),
            },
        };
    }

    private static readonly FrozenSet<BuiltInFunction> MarksItsOwn = new[]
    {
        ScalarFunctions.Iif, ScalarFunctions.Choose, ScalarFunctions.Coalesce, ScalarFunctions.IsNull, ScalarFunctions.NullIf, ScalarFunctions.JsonObject, ScalarFunctions.JsonArray,
    }.ToFrozenSet();

    /// <summary>The functions that read JSON or its text and give a scalar.</summary>
    private static readonly FrozenSet<BuiltInFunction> GivesScalar =
        new[] { ScalarFunctions.JsonValue, ScalarFunctions.JsonPathExists, ScalarFunctions.JsonContains, ScalarFunctions.IsJson, ScalarFunctions.Len }.ToFrozenSet();

    /// <summary>The type a CAST or CONVERT, or its TRY_ form, converts to; null for any other expression.</summary>
    private static DataTypeReference? TargetOf(ScalarExpression expression) => expression switch
    {
        CastCall cast => cast.DataType,
        TryCastCall cast => cast.DataType,
        ConvertCall convert => convert.DataType,
        TryConvertCall convert => convert.DataType,
        _ => null,
    };

    private bool KeepsJsonWhole(DataTypeReference target) =>
        SchemaRules.ResolveType(model, SyntaxReader.Type(target))?.Scalar is { } type && (type.Type == BuiltInType.Json || (type.Type == BuiltInType.NVarChar && type.IsMax));

    /// <summary>
    /// The value of a CASE, IIF, CHOOSE or COALESCE, marked as every one of its results is, a NULL literal left out. A literal that is a
    /// JSON document is JSON beside JSON, as is JSON text, where the type they combine to keeps each whole.
    /// </summary>
    private Value MarkedAsResults(Value value, List<(ScalarExpression Expression, Value? Value)> results, SourceLocation at, ReadScope scope)
    {
        if (value.IsLiveJson || value.Why is null)
            return value;
        List<(ScalarExpression Expression, Value Value)> given = [];
        foreach (var (expression, result) in results)
        {
            if (result is not null)
                given.Add((expression, result));
        }

        return value.Marked(
            given.All(g => g.Value.IsNeverRaw),
            given.All(g => g.Value.IsSurelyJson || IsShortJsonLiteral(g.Expression, g.Value)) || AllJsonText());

        bool AllJsonText() =>
            given.All(g => g.Value.Why is null) && JsonContent(given) is (true, _)
            && CombinedText(given, at) is { } whole && !MayChange(given, whole.Type, OneCollation(given, scope));
    }

    /// <summary>
    /// An ISNULL's value, marked by its arguments. It is JSON only where its first argument is (observed: an ISNULL of text and JSON is
    /// written as a string). The second is converted to the first's type, which for JSON is a national string of
    /// at least 4000 characters: a short literal arrives whole, and JSON built here may not (<c>isnull_cut</c> in RawJsonObservationTests).
    /// But where the server may leave out the first (<see cref="MayBeItsSecond"/>), the ISNULL is a string or its second, which may be raw or JSON.
    /// </summary>
    private Value MarkedAsIsNull(Value value, FunctionCall call, Value first, Func<Value> second, ReadScope scope)
    {
        var (a, b) = (call.Parameters[0], call.Parameters[1]);
        if (!first.IsNeverRaw || Strip(b) is NullLiteral || !MayBeItsSecond(a, first, scope) || second().IsNeverRaw)
            return value.Marked(first.IsNeverRaw, first.IsSurelyJson && (Strip(b) is NullLiteral || IsShortJsonLiteral(b, null)));
        return value.Why is null && !TextEitherWay(call, scope)
            ? NotModelled(call, "SQL Server writes it into JSON as a string, or as its second argument is written where the plan finds the first to be NULL.")
            : value.Marked(neverRaw: false, surelyJson: false);
    }

    /// <summary>
    /// Whether the server may give an ISNULL's second argument in its place, JSON or not: where the plan finds the first,
    /// <paramref name="a"/>, to be NULL and both are of one type (observed: the <c>isnull_null</c> forms of RawJsonObservationTests). JSON
    /// is <c>nvarchar(4000)</c> or <c>nvarchar(max)</c>, so a first argument of any other type is never left out. Nor is one that is never NULL,
    /// or a stored column, but for one of a row an outer join may not give. What else the plan finds isn't modelled, so anything else may be.
    /// </summary>
    private bool MayBeItsSecond(ScalarExpression a, Value first, ReadScope scope)
    {
        if (first.Why is null && first.NullableBecause.Count == 0)
            return false;
        if (TypeOf(first) is { } type && !(type.Type == BuiltInType.NVarChar && (type.IsMax || type.Length == ShortNational.Length)))
            return false;
        return !(Strip(a) is ColumnReferenceExpression { ColumnType: ColumnType.Regular } column
            && binder.Resolve(column, scope.Bound) is TableColumn { Column.IsComputed: false, Source.Optional: null });
    }

    /// <summary>Whether an expression is a literal that is a JSON document or the JSON null, of at most the 4000 characters every type of JSON here holds.</summary>
    private bool IsShortJsonLiteral(ScalarExpression expression, Value? value) =>
        LiteralOf(expression) is (StringLiteral { Collation: null } literal, _) && literal.Value.Length <= ShortNational.Length
        && JsonContent([(expression, value ?? FromString(literal))]) is (true, _);

    /// <summary>
    /// Whether nothing an expression is made of may be JSON: it calls no function that gives JSON, holds no query, and names no column that
    /// may hold JSON. It reads the syntax, so what a rule didn't type counts too. A date part (<c>DATEADD(day, …)</c>) reads as a column that
    /// can't be bound, which claims less.
    /// </summary>
    private bool HoldsNoJson(ScalarExpression expression, ReadScope scope)
    {
        var finder = new JsonFinder();
        expression.Accept(finder);
        return !finder.MayGiveJson && finder.Columns.All(column => column.ColumnType == ColumnType.Wildcard || (column.ColumnType == ColumnType.Regular && binder.Resolve(column, scope.Bound) switch
        {
            Unresolved => false,
            TableColumn { Column.IsComputed: false } => !Column(column, scope).IsLiveJson,
            _ => Column(column, scope).IsNeverRaw,
        }));
    }

    /// <summary>
    /// Why a document isn't known to be JSON once <paramref name="value"/> is written into it; null where it is. A value SQL Server
    /// refuses says that alone, since writing it another way doesn't help. Whether the JSON is text or of the type <c>json</c>
    /// isn't known here, so the reason says only what holds for both (observed:
    /// The_advice_for_a_document_holds_for_json_held_as_text_and_for_the_type_json).
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="what">What it is, as the reason names it.</param>
    /// <param name="at">Where it is written.</param>
    /// <param name="modified">Whether <c>json_modify</c> writes it, which takes no value of the type <c>json</c> (8116),
    /// <c>json_query</c>'s of one among them.</param>
    private static UnknownShape? WrittenRaw(Value value, string what, SourceLocation at, bool modified = false) => value.Why is not { } why || value.IsNeverRaw || value.IsSurelyJson
        ? null
        : why.IsWrittenRaw || why.Reason == IrUnknownReason.Refused ? why : new UnknownShape(
            why.Reason,
            $"{what} may give text that isn't JSON, which SQL Server may write into the document as it is where the JSON beside it is held as text. "
                + $"To write JSON, make every value it may give a JSON object or array, and put {(modified ? "json_query(CAST(... AS nvarchar(max)))" : "json_query")} around the whole. "
                + $"To write a string, make a string of the JSON inside it: CAST(... AS nvarchar(max)) + ''. Its own shape isn't known: {why.Detail}",
            at)
        { IsWrittenRaw = true };

    private UnknownShape? WrittenRaw(IReadOnlyList<ScalarExpression> written, IReadOnlyList<Value> values) =>
        values.Select((v, i) => WrittenRaw(v, Text(written[i]), At(written[i]))).FirstOrDefault(why => why is not null);

    /// <summary>
    /// Why the document <c>FOR JSON</c> writes of a row isn't known to be JSON. A statement that returns it says so of its result set,
    /// which can't be listed then: a set listed as JSON is parsed, whatever its shape, as with a masked one (<see cref="MaskedJson"/>).
    /// Columns that can't be listed may hold such text too.
    /// </summary>
    private static UnknownShape? WrittenRaw(Row row) =>
        row.Columns.Select(c => WrittenRaw(c.Value, $"The column {c.Name}", c.At)).FirstOrDefault(why => why is not null) ?? row.Unlisted;

    /// <summary>Finds what may give JSON in an expression, and the columns it names.</summary>
    private sealed class JsonFinder : TSqlFragmentVisitor
    {
        public List<ColumnReferenceExpression> Columns { get; } = [];

        public bool MayGiveJson { get; private set; }

        public override void Visit(ColumnReferenceExpression node) => Columns.Add(node);

        public override void Visit(QueryExpression node) => MayGiveJson = true;

        /// <summary>A user's function gives a string to SQL Server, and a built-in one haruspex doesn't know may give JSON.</summary>
        public override void Visit(FunctionCall node) =>
            MayGiveJson |= node.CallTarget is null && (BuiltInFunctions.Named(node.FunctionName.Value) is not { } function
                || (function.Name.StartsWith("json_", StringComparison.OrdinalIgnoreCase) && !GivesScalar.Contains(function)));
    }
}
