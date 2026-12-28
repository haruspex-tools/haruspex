using Haruspex.Ir;
using Haruspex.SqlServer.Inference.Lattice;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// JSON built here, traced to where it is read. Every rule here was observed on SQL Server 2025 RTM-CU10 before it
// was relied on, and is kept as a test (JsonTracingObservationTests in the differential tests). See README.md, "JSON built
// here, traced".
internal sealed partial class Typer
{
    /// <summary>
    /// Whether a place of this declared value keeps JSON text written to it unchanged: <c>nvarchar(max)</c>. A shorter type cuts
    /// it short without an error, and <c>varchar</c> may change characters its code page lacks (observed), so neither is traced.
    /// </summary>
    internal static bool Traced(Shape declared) =>
        declared is ScalarShape scalar && SqlTypes.IsNVarCharMax(scalar);

    internal static bool Traced(Value declared) => !declared.IsLiveJson && Traced(declared.Shape);

    // ---- json_query ---------------------------------------------------------------------------------------------------

    /// <summary>
    /// What <c>json_query</c>'s argument holds: a literal that is a JSON document its exact shape, as JSON text never null; a
    /// literal that is not, an unknown saying why (it is an error, 13609, observed); anything else its value, a CASE, IIF,
    /// CHOOSE or COALESCE read as JSON (<see cref="ReadScope.FoldingMoot"/>).
    /// </summary>
    internal Value JsonQueryArgument(ScalarExpression argument, ReadScope scope)
    {
        if (LiteralOf(argument) is ({ } literal and StringLiteral, false))
        {
            var parsed = JsonLiterals.Parse(literal.Value, literal is StringLiteral { IsNational: true }, At(literal));
            return parsed is UnknownShape unknown ? Value.Unknown(unknown) : new Value(new JsonTextShape(parsed), []);
        }

        return Expression(argument, scope.FoldingMootAt(Strip(argument)));
    }

    /// <summary>
    /// Whether an expression is built JSON whose SQL type is <c>nvarchar(max)</c>, so that a column <c>SELECT … INTO</c> makes of
    /// it holds the JSON as text: a FOR JSON subquery, or a constructor that is surely not of the type <c>json</c>
    /// (<see cref="BuiltOfTypeJson"/>), which makes a <c>json</c> column (observed:
    /// Select_into_makes_nvarchar_max_of_built_json_and_json_of_returning_json,
    /// A_constructor_given_a_json_value_is_json_and_any_other_is_nvarchar_max). Anything else live, such as json_query, is not read
    /// (its type follows its argument's).
    /// </summary>
    internal static bool BuiltAsText(Value value, ScalarExpression expression) => OfTypeJson(value) is false && Strip(expression) switch
    {
        ScalarSubquery subquery => ForOf(subquery.QueryExpression) is JsonForClause,
        FunctionCall { CallTarget: null } call => IsConstructor(call),
        _ => false,
    };

    // ---- the type json ------------------------------------------------------------------------------------------------------
    //
    // Observed on SQL Server 2025 RTM-CU10 at levels 130 to 170, none of which differs. A constructor is of the type json where a
    // value given to it is, whatever else it is given, and nvarchar(max) where none is; so are CASE, COALESCE and UNION ALL.
    // json_query and json_modify follow their document, OPENJSON gives a column its declared type, and a FOR JSON subquery is
    // nvarchar(max) even over a json column. The tests are A_constructor_given_a_json_value_is_json_and_any_other_is_nvarchar_max
    // and the ones after it.

    /// <summary>
    /// Whether <paramref name="value"/> is of the SQL type <c>json</c>; null where that isn't known. What a value of unknown shape
    /// says is not read, unless it is live JSON: a rule hands one back from an operand, whose type is not the result's.
    /// </summary>
    private static bool? OfTypeJson(Value value) =>
        value.Shape is UnknownShape ? null : value.IsTypeJson ?? (value.IsLiveJson || value.Shape is OpaqueShape ? null : false);

    /// <summary>
    /// Whether <paramref name="expression"/>, whose value is <paramref name="value"/>, is of the SQL type <c>json</c>: what its value says,
    /// or else its own type where that is known exactly (<see cref="OperandTypes"/>), or its document's for a <c>json_query</c> or a
    /// <c>json_modify</c> whose content isn't known; null where none says.
    /// </summary>
    private bool? OfTypeJson(ScalarExpression expression, Value value, ReadScope scope)
    {
        if (IsNullLiteral(expression))
            return false;
        if (OfTypeJson(value) is { } known)
            return known;
        if (summaries.OperandTypes.Of(expression, scope.Bound, binder) is { Type: { } type })
            return type.Type == BuiltInType.Json;
        return Strip(expression) is FunctionCall { CallTarget: null, Parameters: [var document, ..] } call
            && BuiltInFunctions.Named(call.FunctionName.Value, FunctionForm.Scalar) is { } function
            && (function == ScalarFunctions.JsonQuery || function == ScalarFunctions.JsonModify)
            ? OfTypeJson(document, Expression(document, scope), scope)
            : null;
    }

    /// <summary>
    /// Whether the document <c>OPENJSON</c> reads is of the type <c>json</c>, for what it gives a <c>vector(n)</c> column (<see cref="OpenJsonColumn"/>):
    /// its own type where that is known exactly, or else what its value says, but null for JSON text that doesn't say what type holds it.
    /// </summary>
    private bool? DocumentOfTypeJson(ScalarExpression document, Value value, ReadScope scope) =>
        !IsNullLiteral(document) && summaries.OperandTypes.Of(document, scope.Bound, binder) is { Type: { } type } ? type.Type == BuiltInType.Json
        : value is { Shape: JsonTextShape, IsTypeJson: null } ? null
        : OfTypeJson(document, value, scope);

    /// <summary>
    /// Whether <c>json_query</c> gives a value of the type <c>json</c>, as its document is. A document read for what it holds
    /// (<see cref="JsonQueryArgument"/>) may be a CASE or a COALESCE whose type isn't known, which its value then doesn't say.
    /// </summary>
    private bool? DocumentOfTypeJson(FunctionCall call, Value document, ReadScope scope) =>
        Strip(call.Parameters[0]) is CoalesceExpression or CaseExpression or IIfCall or FunctionCall ? document.IsTypeJson : OfTypeJson(call.Parameters[0], document, scope);

    /// <summary>Whether a constructor given values of these types is of the type <c>json</c>: where it says so, or any of them is.</summary>
    private static bool? BuiltOfTypeJson(FunctionCall call, IEnumerable<bool?> values) => call.ReturnType is { Count: > 0 } ? true : Together(values);

    /// <summary>Whether values of these types make one of the type <c>json</c> together: any of them that is does; null where it rests on one not known.</summary>
    private static bool? Together(IEnumerable<bool?> types)
    {
        bool? together = false;
        foreach (var type in types)
        {
            if (type is true)
                return true;
            together = type is null ? null : together;
        }

        return together;
    }

    /// <summary>Whether a column of a schema (<c>OPENJSON … WITH</c>) is declared <c>json</c>; null where its type isn't resolved.</summary>
    private bool? IsJson(DataTypeReference declared) => TargetType(declared) is { } type ? type.Type == BuiltInType.Json : null;

    // ---- CAST and CONVERT of JSON -------------------------------------------------------------------------------------------
    //
    // Observed on SQL Server 2025 RTM-CU10 and kept as tests (JsonTracingObservationTests, "conversions"): live JSON converted
    // to its own type, or to json, is still JSON, which FOR JSON and the constructors nest unescaped; converted to any other
    // type, or with a style (even 0) to a string type, it is text, which they escape; but below compatibility level 130 the
    // server ignores a style given with its own type, so it is still JSON there (FromLiveJson). So a FOR JSON subquery (nvarchar(max)) cast to nvarchar(max) stays JSON, while a json
    // value cast to nvarchar(max) becomes text holding it, and either cast to nvarchar(4000) is text cut short. JSON text built
    // WITHOUT_ARRAY_WRAPPER cast to json is JSON again.

    /// <summary>
    /// <c>CAST(x AS json)</c> and its forms, where x is JSON built here: live JSON of the same shape, null when x is. Live JSON
    /// stays live, and JSON text is made live, as json_query makes it. Anything else is not modelled yet.
    /// The json type parses the text again, which writes a float as a number of 10 places (1.5e-11 as 0.0000000000) and refuses
    /// one past 1e28 (1007; observed: Json_converted_to_json_rewrites_a_float_as_a_decimal_of_ten_places). The shape still
    /// holds because a float in JSON claims only that it is a number, with no facets; a float facet would have to be dropped here.
    /// </summary>
    private Value JsonCast(ScalarExpression operand, TSqlFragment call, ReadScope scope)
    {
        var value = Expression(operand, scope);
        if (DimensionsOf(value) is not null)
            return VectorToJson(value);
        if (value.IsLiveJson)
            return value with { IsLongJson = true, IsTypeJson = true, Digits = value.Digits, Pieces = value.Pieces };
        if (value.Shape is UnknownShape)
            return value;
        if (value.Shape is JsonTextShape { Content: { } content })
            return new Value(content, value.NullableBecause, IsLiveJson: true) { IsLongJson = true, IsTypeJson = true };
        return NotModelled(call, "a conversion to this type is not modelled yet.");
    }

    /// <summary>
    /// The compatibility level from which a style given to <c>CONVERT</c> with live JSON's own type makes it text. Below it the
    /// server ignores the style, a NULL one included, so the conversion changes nothing and the JSON is still JSON (observed:
    /// <c>Json_converted_with_a_style_to_its_own_type_is_json_below_level_130_and_text_from_it</c>).
    /// </summary>
    private const int StyleMakesTextLevel = 130;

    /// <summary>
    /// Live JSON converted to a type other than json: unchanged when the type is its own and no style is given; text holding it when the type is
    /// <c>nvarchar(max)</c>, which holds any JSON unchanged; a string of the type, cut or padded, for any other string type
    /// (and <c>varchar(max)</c>, whose code page may replace a character with <c>?</c>, so its content is not claimed); not
    /// modelled for any other type, or when its own type is not known and may be the target's. With a style, its own type gives
    /// text at a level known to be <see cref="StyleMakesTextLevel"/> or above, the JSON at one known to be below, and is
    /// not modelled where the level isn't known, unless only the text is read (<see cref="TextEitherWay"/>). To any other type
    /// it is text at every level.
    /// </summary>
    /// <param name="shape">The target type's shape.</param>
    /// <param name="styled">Whether CONVERT is given a style, which leaves the text as it is but makes it text.</param>
    private Value FromLiveJson(Value value, ScalarExpression operand, ScalarType to, Shape shape, TSqlFragment call, ReadScope scope, bool styled, bool attempt)
    {
        if (!to.IsString)
            return NotModelled(call, "a conversion of JSON is not modelled yet.");
        var own = LiveJsonType(value, operand);

        // Live JSON is nvarchar(max) (built), nvarchar(4000) (json_query over a shorter string, observed with
        // sp_describe_first_result_set) or json, so only the first two can be its own type when it isn't known.
        var mayBeOwn = own is null ? to.Type == BuiltInType.NVarChar && (to.IsMax || to.Length == 4000) : own.Text == to.Text;
        var level = model.CompatibilityLevel;
        if (mayBeOwn && !(styled && (level >= StyleMakesTextLevel || TextEitherWay(call, scope))))
        {
            if (styled && level is null)
            {
                return NotModelled(
                    call,
                    $"JSON converted with a style to {(own is null ? "what may be " : "")}its own type nests as JSON below compatibility level {StyleMakesTextLevel}, where the server ignores the style, "
                        + $"and as text from {StyleMakesTextLevel} (observed); it is typed at a known level, and {LevelGiven()}" + (own is null ? "." : "; without the style it nests as JSON at every level.")).Marked(neverRaw: false, surelyJson: to.IsMax);
            }

            if (own is not null)
                return value;
            if (!to.IsMax || !TextEitherWay(call, scope))
                return NotModelled(call, "whether converted JSON stays JSON depends on its own type, which isn't known here.").Marked(neverRaw: false, surelyJson: to.IsMax);
        }

        // A json value longer than the type is an error, which TRY_ makes NULL; JSON built as text is cut short instead (observed:
        // Try_cast_of_json_to_a_type_too_short_for_it_is_null_and_of_json_built_as_text_is_cut_short).
        var because = attempt && !to.IsMax && own is not { IsString: true }
            ? NullReasons.Join(value.NullableBecause, [new IrNullReason(IrNullRule.FailedConversion, At(call).ToString())])
            : value.NullableBecause;

        return SqlTypes.IsNVarCharMax((ScalarShape)shape)
            ? new Value(new JsonTextShape(value.Shape), because)
            : Value.Computed(shape, because);
    }

    /// <summary>
    /// Whether only the text of an expression over JSON is read, so that it makes no difference whether it is JSON or text: it
    /// is under <c>json_query</c> or assigned (<see cref="ReadScope.FoldingMoot"/>), or directly a column the statement returns
    /// as rows (observed: Json_converted_with_a_style_is_the_same_text_at_every_level_where_only_its_text_is_read).
    /// </summary>
    private static bool TextEitherWay(TSqlFragment at, ReadScope scope) =>
        ReferenceEquals(at, scope.FoldingMoot) || IsColumnReturned(at, scope);

    /// <summary>
    /// The SQL type of live JSON, read from the expression that makes it: <c>nvarchar(max)</c> when built here as text
    /// (<see cref="BuiltAsText"/>), json where its value says so (<see cref="Value.IsTypeJson"/>), the target of a conversion; null
    /// for anything else, json_query over text among them (its type is short where the text's is).
    /// </summary>
    private ScalarType? LiveJsonType(Value value, ScalarExpression expression) =>
        OfTypeJson(value) is true ? ScalarType.Of(BuiltInType.Json)
        : BuiltAsText(value, expression) ? new ScalarType(BuiltInType.NVarChar, -1)
        : ConvertedTo(expression);

    /// <summary>The type an expression is converted to, where it is a conversion.</summary>
    private ScalarType? ConvertedTo(ScalarExpression expression) => Strip(expression) switch
    {
        CastCall cast => TargetType(cast.DataType),
        ConvertCall convert => TargetType(convert.DataType),
        TryCastCall cast => TargetType(cast.DataType),
        TryConvertCall convert => TargetType(convert.DataType),
        _ => null,
    };

    private ScalarType? TargetType(DataTypeReference target) => SchemaRules.ResolveType(model, SyntaxReader.Type(target))?.Scalar;
}
