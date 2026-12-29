using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Inference.Lattice;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// SQL Server 2025's vector(n): what a value of it is, and the conversions to and from it. Why it is JSON text holding an array
// of reals: docs/decisions/0184-a-vector-is-json-text-holding-its-dimensions-reals.md. The observations are in the differential
// tests' VectorObservationTests.
internal sealed partial class Typer
{
    /// <summary>The most dimensions a vector may be declared with (2717 past it, observed).</summary>
    private const int MostDimensions = 1998;

    /// <summary>
    /// What a value of <paramref name="type"/> is when it is <c>vector(n)</c> of 1 to 1998 dimensions and the base type
    /// <c>float32</c>: an array of exactly n reals, none null, live JSON (the caller makes the value so). SQL Server stores each
    /// item as a <c>float32</c>, refuses <c>NaN</c>, <c>Infinity</c>, <c>null</c>, a string and a number past <c>real</c>'s
    /// range in its text, and nests the array as JSON inside <c>FOR JSON</c> and the constructors; a client that doesn't
    /// negotiate the vector feature, as the pinned mssql driver doesn't, receives it as JSON text, which a rowset makes of any
    /// live value (observed: A_vector_reaches_the_driver_as_json_text_of_its_dimensions_finite_reals_and_nests_as_an_array).
    /// n is the declared type's, never what a value's text holds. Null for any other type: <c>vector(n, float16)</c>, preview
    /// only on RTM-CU10, is not resolved as a vector and stays unknown.
    /// </summary>
    internal static Shape? VectorShape(ScalarType? type, SourceLocation at) =>
        type is { Precision: var n } && type.Type == BuiltInType.Vector && n is >= 1 and <= MostDimensions
            ? new ArrayShape(SqlTypes.ToConvertedShape(ScalarType.Of(BuiltInType.Real), at), [], n, n)
            : null;

    /// <summary>
    /// The greatest double the server keeps as an item of a vector, 2^128 - 2^103 - 2^75, as exact decimal text: the next double up,
    /// 2^128 - 2^103, is the midpoint between <c>real</c>'s largest and 2^128, which rounds to even, past the range (42241). So a
    /// number's text is refused exactly when its double, rounded to a <c>real</c>, is infinite (observed:
    /// A_vector_parameter_takes_the_text_of_its_dimensions_numbers_rounding_each_to_a_real_and_refuses_the_rest).
    /// </summary>
    private const string GreatestItem = "340282356779733623858607532500980858880";

    /// <summary>
    /// <c>real</c>'s greatest, 2^128 - 2^104, as exact decimal text: the greatest double a vector keeps as an item at compatibility
    /// levels 100 to 120, which refuse the next double up (42241), where 130 and above round it to this (observed:
    /// A_vector_parameter_takes_the_text_of_its_dimensions_numbers_rounding_each_to_a_real_and_refuses_the_rest).
    /// </summary>
    private const string GreatestItemBelow130 = "340282346638528859811704183484516925440";

    /// <summary>
    /// What a procedure's <c>vector(n)</c> parameter takes, when <paramref name="type"/> is one <see cref="VectorShape"/> types: the
    /// text of a JSON array of exactly n numbers, each at most <see cref="GreatestItem"/> from 0, or <see cref="GreatestItemBelow130"/>
    /// at a compatibility level known to be below 130. The server converts the text to the parameter's type and refuses any other
    /// (42204 or 13671, 13609, 13670, 42241), and rounds every other number to the nearest <c>real</c>, below its least to 0, without
    /// an error, so nothing finer is claimed. A result's items keep no range: what a vector holds is already a real. Why:
    /// docs/decisions/0188-a-vector-parameter-takes-an-array-of-its-dimensions-reals.md, and for the lower levels
    /// docs/decisions/0231-a-construct-a-compatibility-level-refuses-is-unknown-at-a-level-known-to-refuse-it.md.
    /// </summary>
    /// <param name="type">The parameter's type.</param>
    /// <param name="level">The project's compatibility level, when it is known. Where it isn't, the bound is 130's: a number
    /// between the two is then refused at a lower level, an error and never a wrong value.</param>
    /// <param name="at">Where the parameter is declared.</param>
    internal static Shape? VectorParameterShape(ScalarType? type, int? level, SourceLocation at)
    {
        if (VectorShape(type, at) is not ArrayShape { Items: ScalarShape item } array)
            return null;
        var from = new IrFactSource(IrFactSourceKind.Type, "real");
        var greatest = level < 130 ? GreatestItemBelow130 : GreatestItem;
        var bounded = item.WithFacets((item.Type.Facets ?? new IrFacets()) with
        {
            Min = new IrBound("-" + greatest, Inclusive: true, from),
            Max = new IrBound(greatest, Inclusive: true, from),
        });
        return new JsonTextShape(array with { Items = bounded });
    }

    /// <summary>
    /// The dimensions of a value <see cref="VectorShape"/> made, read back from its shape: live JSON holding exactly n non-null
    /// reals. Only a vector has that shape here; any other value is not a vector, and SQL Server refuses it where a vector is read
    /// (8116, observed).
    /// </summary>
    private static int? DimensionsOf(Value value) => value.IsLiveJson ? DimensionsOf(value.Shape) : null;

    /// <summary>The dimensions of a shape <see cref="VectorShape"/> made; null for any other.</summary>
    internal static int? DimensionsOf(Shape shape) =>
        shape is ArrayShape { Items: ScalarShape { BuiltIn: { } item }, ItemsNullableBecause.Count: 0, MinItems: { } n, MaxItems: { } m }
        && item == ScalarType.Of(BuiltInType.Real) && n == m
            ? n
            : null;

    /// <summary>Whether <paramref name="declared"/>, the shape of a variable or a column as declared, is a vector's (<see cref="VectorShape"/>).</summary>
    internal static bool IsVector(Shape declared) => DimensionsOf(declared) is not null;

    /// <summary>
    /// Why a place of <paramref name="declared"/> isn't known to hold what its type says once <paramref name="value"/> is put there; null where
    /// it is. SQL Server checks text and <c>json</c> against a <c>vector(n)</c> as it converts them, so those make n reals or fail, and
    /// so does a vector known to hold n. A vector whose items aren't known is put there as it is, whatever it holds
    /// (docs/decisions/0184-a-vector-is-json-text-holding-its-dimensions-reals.md), and any other unknown value may be one, but for one that is
    /// surely JSON (<see cref="Value.IsSurelyJson"/>), which is converted.
    /// </summary>
    internal static UnknownShape? Unchecked(Shape declared, Value value) =>
        IsVector(declared) && !value.IsSurelyJson ? value.Why : null;

    /// <summary>
    /// The <c>vector(n)</c> columns of the table variable <paramref name="table"/> that were given a vector not known to hold n
    /// (<see cref="Unchecked(Shape, Value)"/>), each with why; none for a name that is no table variable.
    /// </summary>
    internal IEnumerable<(string Column, UnknownShape Why)> UncheckedColumns(LocalName table, ReadScope scope)
    {
        if (scope.Names.TableVariable(table) is not { Declaration: { } definition } || TableVariableValues(definition).Values is not { } values)
            yield break;
        foreach (var (column, declared) in definition.Columns.Zip(values))
        {
            if (scope.State.Stored.TryGetValue(new ColumnSlot(table, column.Name), out var stored) && Unchecked(declared.Shape, stored) is { } why)
                yield return (column.Name, why);
        }
    }

    /// <summary>
    /// Why the rows of a table variable that <paramref name="arguments"/> passes a function of the project aren't known
    /// (<see cref="UncheckedColumns"/>); null where each is as its type says. A function's body is read with its table's columns as declared.
    /// </summary>
    private UnknownShape? UncheckedRows(IEnumerable<ScalarExpression> arguments, ReadScope scope) =>
        arguments.Select(Strip).OfType<VariableReference>()
            .SelectMany(v => UncheckedColumns(Binder.Resolve(v, scope.Names).Name, scope))
            .Select(c => c.Why)
            .FirstOrDefault();

    /// <summary>
    /// <c>CAST</c>, <c>CONVERT</c> and their <c>TRY_</c> forms to <c>vector(n)</c>: the target's dimensions. Text and <c>json</c>
    /// convert; one that isn't a vector of n is an error under <c>CAST</c> and <c>CONVERT</c>, whatever the caller's options, and
    /// NULL under the <c>TRY_</c> forms (a number past <c>real</c>'s range is an error under both). A vector of n converts to
    /// itself; one of other dimensions is an error under every form. A value of unknown shape stays unknown, unless it is surely JSON, whose
    /// text is checked whatever it holds: it may be a vector, which isn't checked again (<see cref="Unchecked(Shape, Value)"/>). Anything else is refused (529), and so is
    /// <c>vector(n, float16)</c> here (observed: A_conversion_to_a_vector_is_an_error_for_text_that_is_not_one_and_null_under_try_cast).
    /// </summary>
    private Value ToVector(ScalarType target, ScalarExpression operand, TSqlFragment call, ReadScope scope, bool attempt)
    {
        if (VectorShape(target, At(call)) is not { } shape)
            return NotModelled(call, $"a conversion to {target.Text} is not modelled.");
        if (IsNullLiteral(operand))
            return new Value(shape, [new IrNullReason(IrNullRule.NullLiteral, At(operand).ToString())], IsLiveJson: true) { IsTypeJson = false };

        var value = Expression(operand, scope);
        if (value.Shape is UnknownShape read)
        {
            if (!value.IsSurelyJson)
                return value;
            summaries.Assigned.Record(read);
        }

        if (DimensionsOf(value) is { } n)
        {
            return n == target.Precision
                ? new Value(shape, value.NullableBecause, IsLiveJson: true) { IsTypeJson = false }
                : NotModelled(call, $"SQL Server refuses to convert a vector of {n} dimensions to {target.Text} (42204).");
        }

        if (!value.IsSurelyJson && TypeOf(value) is not { IsString: true })
            return NotModelled(call, $"SQL Server converts only text, json and a vector to {target.Text}.");
        var because = attempt ? NullReasons.Join(value.NullableBecause, [new IrNullReason(IrNullRule.FailedConversion, At(call).ToString())]) : value.NullableBecause;
        return new Value(shape, because, IsLiveJson: true) { IsTypeJson = false };
    }

    /// <summary>
    /// A vector converted to a string: its text, which is too long for the string is an error under <c>CAST</c> and <c>CONVERT</c>,
    /// whatever the caller's options (42211), and NULL under the <c>TRY_</c> forms. To <c>json</c> it stays the array; to any other
    /// type it is refused (529) (observed: A_vector_converts_to_text_or_json_and_to_nothing_else).
    /// </summary>
    private Value FromVector(Value value, ScalarType target, Shape shape, TSqlFragment call, bool attempt)
    {
        if (!target.IsString)
            return NotModelled(call, $"SQL Server refuses to convert a vector to {target.Text}.");
        var because = attempt ? NullReasons.Join(value.NullableBecause, [new IrNullReason(IrNullRule.FailedConversion, At(call).ToString())]) : value.NullableBecause;
        return Value.Computed(shape, because);
    }

    /// <summary>
    /// A vector converted to <c>json</c>: its items written as decimals, each as <c>numeric</c> with 10 places, so an item past that
    /// range overflows. By default that is an error (8115), under <c>TRY_CAST</c> too, and the array keeps its n items; with the
    /// caller's <c>ANSI_WARNINGS</c> and <c>ARITHABORT</c> off the item is left out, so the array holds at most n (observed:
    /// A_vector_converts_to_text_or_json_and_to_nothing_else). <c>FOR JSON</c> and a constructor of <c>nvarchar(max)</c> write a vector's
    /// own text, and lose nothing.
    /// </summary>
    private Value VectorToJson(Value vector)
    {
        if (summaries.Session.OverflowIsAnError || vector.Shape is not ArrayShape array)
            return vector with { IsTypeJson = true, Digits = vector.Digits, Pieces = vector.Pieces };
        return new Value(array with { MinItems = null }, vector.NullableBecause, IsLiveJson: true) { IsTypeJson = true };
    }

    /// <summary>
    /// <paramref name="value"/> as something of the type <c>json</c> holds it: a vector is converted to <c>json</c> there as
    /// <c>CAST</c> converts it (<see cref="VectorToJson"/>), whether a <c>json</c> value beside it, a constructor or a function's return type
    /// makes it so (observed: A_number_past_the_range_of_json_is_left_out_of_what_is_of_the_type_json). Any other value is as it was.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <param name="ofJson">Whether what holds it is of the type <c>json</c>; null where that isn't known, when it may be.</param>
    internal Value HeldInJson(Value value, bool? ofJson) =>
        ofJson is not false && DimensionsOf(value) is not null ? VectorToJson(value) with { IsTypeJson = value.IsTypeJson } : value;

    /// <summary>
    /// Whether something of the type <c>json</c> may leave out <paramref name="value"/>, or not write it: a <c>float</c> or a <c>real</c>,
    /// which <c>json</c> writes as a decimal of 10 places, past that range, where the overflow isn't an error. A constructor leaves it out,
    /// with its key in an object, under NULL ON NULL too; <c>JSON_MODIFY</c> writes <c>null</c> for it at a new key, and
    /// changes nothing where the path finds a value. A <c>sql_variant</c> may hold one, and so may a value whose type isn't known (observed:
    /// A_number_past_the_range_of_json_is_left_out_of_what_is_of_the_type_json,
    /// Json_modify_of_the_type_json_does_not_write_a_number_past_its_range).
    /// </summary>
    private bool MayBeLeftOutOfJson(ScalarExpression expression, Value value, ReadScope scope)
    {
        if (summaries.Session.OverflowIsAnError || value.IsLiveJson || value.Shape is JsonTextShape || IsNullLiteral(expression))
            return false;
        var type = TypeOf(value) ?? (value.Shape is UnknownShape ? summaries.OperandTypes.Of(expression, scope.Bound, binder)?.Type : null);
        return type is null || type.IsApproximate || type.Type == BuiltInType.SqlVariant;
    }

    /// <summary>
    /// Whether the constructor <paramref name="call"/> may leave out its value at <paramref name="i"/> (<see cref="MayBeLeftOutOfJson"/>). Such a
    /// value isn't of the type <c>json</c> itself, so only RETURNING json or another of the values, of these <paramref name="types"/>,
    /// makes the constructor of that type.
    /// </summary>
    private bool LeftOutOfJson(FunctionCall call, ScalarExpression expression, Value value, int i, List<bool?> types, ReadScope scope) =>
        MayBeLeftOutOfJson(expression, value, scope) && BuiltOfTypeJson(call, types.Where((_, other) => other != i)) is not false;

    /// <summary>
    /// <c>VECTOR_DISTANCE(metric, a, b)</c>, <c>VECTOR_NORM(v, norm)</c> and <c>VECTOR_NORMALIZE(v, norm)</c>: a float, or for
    /// <c>VECTOR_NORMALIZE</c> a vector of its argument's dimensions, NULL where a vector or the metric is (observed:
    /// The_vector_functions_are_null_only_for_a_null_argument). Each sums over the items, as <c>float32</c>, except the
    /// <c>cosine</c> metric and the <c>norminf</c> norm, so each else may overflow past <c>real</c>'s range: an error by default,
    /// NULL with the caller's <c>ANSI_WARNINGS</c> and <c>ARITHABORT</c> off. Only a literal names the metric or norm here; a
    /// variable or any other expression may name one that sums (observed:
    /// Vector_distance_and_vector_norm_are_float_and_overflow_past_real_only_where_they_sum). <c>VECTOR_NORMALIZE</c> of a zero vector is that zero vector
    /// (A_vector_scaled_by_its_norm_keeps_its_dimensions_and_a_zero_vector_stays_zero). The NULL literal is a NULL vector. A metric is read in
    /// any case, with trailing spaces, and a norm in any case, without. An argument that isn't a vector, a metric or norm that
    /// isn't a string or is a max one, vectors of two dimensions, and a literal metric or norm the server doesn't know are
    /// refused, and are not modelled (The_vector_functions_refuse_what_is_not_a_vector_vectors_of_two_dimensions_and_a_metric_they_do_not_know).
    /// </summary>
    private Value VectorFunction(FunctionCall call, ReadScope scope, BuiltInFunction function)
    {
        var distance = function == ScalarFunctions.VectorDistance;
        var named = distance ? call.Parameters[0] : call.Parameters[1];
        var vectors = distance ? call.Parameters.Skip(1).ToList() : [call.Parameters[0]];
        string[] known = distance ? ["cosine", "euclidean", "dot"] : ["norm1", "norm2", "norminf"];

        var bare = vectors.Where(v => IsNullLiteral(v)).ToList();
        var (values, unknown) = Arguments(vectors.Except(bare), scope);
        if (unknown is not null)
            return unknown;
        var dimensions = values.Select(DimensionsOf).ToList();
        if (dimensions.Any(n => n is null))
            return NotModelled(call, "SQL Server refuses a value that is not a vector where it reads one.");
        if (dimensions.Distinct().Count() > 1)
            return NotModelled(call, "SQL Server refuses vectors of two dimensions (42204).");
        if (values.Count == 0 && function == ScalarFunctions.VectorNormalize)
            return NotModelled(call, "the dimensions of VECTOR_NORMALIZE of the NULL literal are not modelled.");

        var because = NullReasons.Join(Reasons(values), [.. bare.Select(v => new IrNullReason(IrNullRule.NullLiteral, At(v).ToString()))]);
        string? literal = null;
        if (IsNullLiteral(named))
        {
            because = NullReasons.Join(because, [new IrNullReason(IrNullRule.NullLiteral, At(named).ToString())]);
        }
        else
        {
            var (metric, metricUnknown) = Arguments([named], scope);
            if (metricUnknown is not null)
                return metricUnknown;
            if (TypeOf(metric[0]) is not { IsString: true, IsMax: false })
                return NotModelled(named, "SQL Server refuses a metric or norm that is not a string or is a max string (8116).");
            if (LiteralOf(named) is ({ } text and StringLiteral, false))
            {
                var written = distance ? text.Value.TrimEnd(' ') : text.Value;
                literal = known.FirstOrDefault(k => k.Equals(written, StringComparison.OrdinalIgnoreCase));
                if (literal is null)
                    return NotModelled(named, $"SQL Server knows no such {(distance ? "metric" : "norm")}: it takes {known[0]}, {known[1]} or {known[2]}.");
            }

            because = NullReasons.Join(because, metric[0].NullableBecause);
        }

        if (literal is not ("cosine" or "norminf"))
            because = NullReasons.Join(because, Overflow(call));
        if (function == ScalarFunctions.VectorNormalize)
            return new Value(values[0].Shape, because, IsLiveJson: true) { IsTypeJson = false };
        return Typed(ScalarType.Of(BuiltInType.Float), because, call);
    }
}
