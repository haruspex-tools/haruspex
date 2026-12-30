using Haruspex.SqlServer.Inference.Lattice;
using Haruspex.SqlServer.Inference.Typing;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// The functions that read a value's bits (LEFT_SHIFT, RIGHT_SHIFT, BIT_COUNT, GET_BIT, SET_BIT), BASE64_ENCODE, BASE64_DECODE
// and TERTIARY_WEIGHTS. docs/built-in-functions.md ("Bit and encoding functions") gives the rules, observed in
// FunctionObservationTests.BitsAndBase64.cs.
internal sealed partial class Typer
{
    /// <summary>The longest binary value, in bytes, whose Base64 text fits <c>varchar(8000)</c>: 4 characters for every 3 bytes.</summary>
    private const int MostBytesInBase64 = 6000;

    /// <summary>
    /// <c>LEFT_SHIFT(x, n)</c>, <c>RIGHT_SHIFT(x, n)</c> and <c>SET_BIT(x, offset [, bit])</c>: x's type, as the shift operators
    /// have it (<see cref="Bitwise.Shifted"/>), NULL only when an argument is. x is an integer or a binary value, n and the offset an integer, and
    /// the bit an integer or a <c>bit</c>; the server refuses anything else (8116). An offset outside the value's bits (9838), a
    /// bit other than 0 or 1 (9839) and a value past 8,000 bytes (8152) are errors under any options, never NULL (observed:
    /// The_bit_functions_keep_their_values_type_and_are_null_only_for_a_null_argument,
    /// The_bit_functions_refuse_what_they_cannot_read_and_fail_outside_a_values_bits).
    /// </summary>
    private Value BitsChanged(FunctionCall call, ReadScope scope) =>
        BitsRead(call, scope, Bitwise.Shifted);

    /// <summary><c>GET_BIT(x, offset)</c>: a <c>bit</c>, with the arguments, the NULLs and the errors of <see cref="BitsChanged"/>.</summary>
    private Value BitAt(FunctionCall call, ReadScope scope) =>
        BitsRead(call, scope, (value, offset) => Bitwise.Shifted(value, offset) is null ? null : ScalarType.Of(BuiltInType.Bit));

    private Value BitsRead(FunctionCall call, ReadScope scope, Func<ScalarType, ScalarType, ScalarType?> result)
    {
        var (values, unknown) = Arguments(call.Parameters, scope);
        if (unknown is not null)
            return unknown;
        if (call.Parameters.Any(p => IsNullLiteral(p))
            || TypeOf(values[0]) is not { } value || TypeOf(values[1]) is not { } offset || result(value, offset) is not { } type
            || (values.Count > 2 && TypeOf(values[2]) is not ({ IsInteger: true } or { IsBit: true })))
        {
            return NotModelled(call, "SQL Server refuses anything but an integer or a binary value, an integer offset, and an integer or a bit to set.");
        }

        // Bits move within the value's own bytes, so it stays as long as it was (observed: A_fixed_length_value_is_as_long_as_the_value_it_comes_from_and_no_claim_says_more).
        return OfLength(Typed(type, Reasons(values), call), [values[0]], type, At(call), beside: false);
    }

    /// <summary>
    /// <c>BIT_COUNT(x)</c> of an integer or a binary value: a <c>bigint</c> from 0 to the bits x has, NULL only when x is: 8, 16, 32
    /// or 64 for an integer, 8 for each byte of a binary value's declared length, and 64,000 for <c>varbinary(max)</c>, which is
    /// an error (8152) past 8,000 bytes (observed: Bit_count_is_a_bigint_from_0_to_the_bits_its_value_has).
    /// </summary>
    private Value BitCount(FunctionCall call, ReadScope scope)
    {
        var value = Expression(call.Parameters[0], scope);
        if (value.Shape is UnknownShape)
            return value;
        long? bits = IsNullLiteral(call.Parameters[0]) ? null : TypeOf(value) switch
        {
            { IsBinary: true, IsMax: true } => 8L * BuiltInType.MostBytes,
            { IsBinary: true, Length: var bytes } => 8L * bytes,
            { Type: var t } when t == BuiltInType.TinyInt => 8,
            { Type: var t } when t == BuiltInType.SmallInt => 16,
            { Type: var t } when t == BuiltInType.Int => 32,
            { Type: var t } when t == BuiltInType.BigInt => 64,
            _ => null,
        };
        return bits is { } most
            ? Within(Typed(ScalarType.Of(BuiltInType.BigInt), value.NullableBecause, call), 0, most, "BIT_COUNT")
            : NotModelled(call, "SQL Server refuses BIT_COUNT of anything but an integer or a binary value.");
    }

    /// <summary>
    /// <c>BASE64_ENCODE(x [, url_safe])</c> of a binary value: <c>varchar(8000)</c>, or <c>varchar(max)</c> when x may be longer than
    /// <see cref="MostBytesInBase64"/>. NULL only when x is: a NULL flag is read as 0, so its reasons are not the call's. The flag is
    /// an <c>int</c> or a <c>bit</c>, and the server refuses anything else (observed:
    /// Base64_encode_is_varchar_8000_or_max_past_6000_bytes_and_reads_a_null_flag_as_0).
    /// </summary>
    private Value Base64Encode(FunctionCall call, ReadScope scope)
    {
        var (values, unknown) = Arguments(call.Parameters, scope);
        if (unknown is not null)
            return unknown;
        if (TypeOf(values[0]) is not { IsBinary: true } type)
            return NotModelled(call, "BASE64_ENCODE of a value that is not binary is not modelled.");
        if (values.Count > 1 && !(TypeOf(values[1]) is { } flag && (flag.IsBit || flag.Type == BuiltInType.Int)))
            return NotModelled(call, "SQL Server refuses a second argument that is not an int or a bit.");
        var length = type.IsMax || type.Length > MostBytesInBase64 ? -1 : BuiltInType.MostBytes;
        return Typed(ScalarType.CharacterString(national: false, varying: true, length), values[0].NullableBecause, call);
    }

    /// <summary>
    /// <c>BASE64_DECODE(s)</c> of a <c>char</c> or a <c>varchar</c>: <c>varbinary(8000)</c>, max of max, NULL only when s is. Text that
    /// isn't Base64 is an error (9803) under any options, and a national string is refused (observed:
    /// Base64_decode_is_varbinary_8000_or_max_and_text_that_is_not_base64_is_an_error).
    /// </summary>
    private Value Base64Decode(FunctionCall call, ReadScope scope)
    {
        var value = Expression(call.Parameters[0], scope);
        if (value.Shape is UnknownShape)
            return value;
        if (IsNullLiteral(call.Parameters[0]) || StringOf(value) is not { IsNational: false } type)
            return NotModelled(call, "BASE64_DECODE of a value that is not a char or a varchar is not modelled.");
        return Typed(ScalarType.ByteString(varying: true, type.IsMax ? -1 : BuiltInType.MostBytes), value.NullableBecause, call);
    }

    /// <summary>
    /// <c>TERTIARY_WEIGHTS(s)</c> of a <c>char</c> or a <c>varchar</c>: <c>varbinary</c> of two bytes for each of its length, at most
    /// 8,000, max of max. Always <c>out-of-range</c>: it is NULL for a string whose collation has no tertiary weights, which most
    /// have not, and a collation isn't followed through expressions (observed:
    /// Tertiary_weights_is_two_bytes_a_character_and_null_unless_its_collation_has_them).
    /// </summary>
    private Value TertiaryWeights(FunctionCall call, ReadScope scope)
    {
        var value = Expression(call.Parameters[0], scope);
        if (value.Shape is UnknownShape)
            return value;
        if (IsNullLiteral(call.Parameters[0]) || StringOf(value) is not { IsNational: false } type)
            return NotModelled(call, "SQL Server refuses TERTIARY_WEIGHTS of anything but a char or a varchar.");
        var weights = ScalarType.ByteString(varying: true, type.IsMax ? -1 : Math.Min(2 * type.Length, BuiltInType.MostBytes));
        return Typed(weights, NullReasons.Join(value.NullableBecause, [OutOfRangeWhen(call, "NULL for a string whose collation has no tertiary weights")]), call);
    }
}
