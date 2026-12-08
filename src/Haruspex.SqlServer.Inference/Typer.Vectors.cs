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
    /// The dimensions of a value <see cref="VectorShape"/> made, read back from its shape: live JSON holding exactly n non-null
    /// reals. Only a vector has that shape here; any other value is not a vector, and SQL Server refuses it where a vector is read
    /// (8116, observed).
    /// </summary>
    private static int? DimensionsOf(Value value) =>
        value is { IsLiveJson: true, Shape: ArrayShape { Items: ScalarShape { BuiltIn: { } item }, ItemsNullableBecause.Count: 0, MinItems: { } n, MaxItems: { } m } }
        && item == ScalarType.Of(BuiltInType.Real) && n == m
            ? n
            : null;

    /// <summary>
    /// <c>CAST</c>, <c>CONVERT</c> and their <c>TRY_</c> forms to <c>vector(n)</c>: the target's dimensions. Text and <c>json</c>
    /// convert; one that isn't a vector of n is an error under <c>CAST</c> and <c>CONVERT</c>, whatever the caller's options, and
    /// NULL under the <c>TRY_</c> forms (a number past <c>real</c>'s range is an error under both). A vector of n converts to
    /// itself; one of other dimensions is an error under every form. Anything else is refused (529), and so is
    /// <c>vector(n, float16)</c> here (observed: A_conversion_to_a_vector_is_an_error_for_text_that_is_not_one_and_null_under_try_cast).
    /// </summary>
    private Value ToVector(ScalarType target, ScalarExpression operand, TSqlFragment call, ReadScope scope, bool attempt)
    {
        if (VectorShape(target, At(call)) is not { } shape)
            return NotModelled(call, $"a conversion to {target.Text} is not modelled.");
        if (Strip(operand) is NullLiteral)
            return new Value(shape, [new IrNullReason(IrNullRule.NullLiteral, At(operand).ToString())], IsLiveJson: true);

        var value = Expression(operand, scope);
        if (value.Shape is UnknownShape)
            return value;
        if (DimensionsOf(value) is { } n)
        {
            return n == target.Precision
                ? new Value(shape, value.NullableBecause, IsLiveJson: true)
                : NotModelled(call, $"SQL Server refuses to convert a vector of {n} dimensions to {target.Text} (42204).");
        }

        if (!value.IsLiveJson && TypeOf(value) is not { IsString: true })
            return NotModelled(call, $"SQL Server converts only text, json and a vector to {target.Text}.");
        var because = attempt ? NullReasons.Join(value.NullableBecause, [new IrNullReason(IrNullRule.FailedConversion, At(call).ToString())]) : value.NullableBecause;
        return new Value(shape, because, IsLiveJson: true);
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
    /// A_vector_converts_to_text_or_json_and_to_nothing_else). <c>FOR JSON</c> and the constructors write a vector's own text, and
    /// lose nothing.
    /// </summary>
    private Value VectorToJson(Value vector)
    {
        if (summaries.Session.OverflowIsAnError || vector.Shape is not ArrayShape array)
            return vector;
        return new Value(array with { MinItems = null }, vector.NullableBecause, IsLiveJson: true);
    }
}
