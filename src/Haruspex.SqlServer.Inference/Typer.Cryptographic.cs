using Haruspex.Collections;
using Haruspex.Ir;
using Haruspex.SqlServer.Inference.Lattice;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// The cryptographic functions: the key and certificate ids and names, encrypting and decrypting, signing and verifying,
// IS_OBJECTSIGNED and CRYPT_GEN_RANDOM. Each has the type the server fixes, whatever its arguments, and is nullable unless it is
// never NULL in any state (decision 0146). A key or certificate a call names may resolve to nothing the caller can see when the
// procedure runs (out-of-range, as a catalogue lookup, decision 0174), and one it uses may not be usable: a symmetric key not open in
// the session, or a key, passphrase, password or authenticator that doesn't fit the bytes (key-unusable, decision 0193). The three
// property functions are sql_variant, and unknown. README.md in this folder ("Cryptographic functions") gives the rules, observed in
// FunctionObservationTests.Cryptographic.cs.
internal sealed partial class Typer
{
    /// <summary>
    /// What a cryptographic function reads in an argument's place. The server refuses any other type there (8116, observed:
    /// The_cryptographic_functions_refuse_a_bare_null_and_an_argument_of_a_type_they_do_not_read), so another is not modelled.
    /// </summary>
    internal enum Keyed
    {
        /// <summary>An id of a key, a certificate or an object, or a length or a flag: int, and no other integer.</summary>
        Int,

        /// <summary>A name, a class or a kind: char, varchar, nchar or nvarchar.</summary>
        Name,

        /// <summary>A private key's password: nchar or nvarchar.</summary>
        Password,

        /// <summary>A text, bytes, a passphrase or an authenticator: a string or a binary value.</summary>
        Bytes,

        /// <summary>A signature, a thumbprint or a seed: varbinary.</summary>
        VarBinary,

        /// <summary>What KEY_NAME reads: a ciphertext, varbinary, or a key's GUID.</summary>
        CipherOrGuid,

        /// <summary>A key's GUID: uniqueidentifier.</summary>
        Guid,
    }

    /// <summary>
    /// One argument a cryptographic function reads: its kind, whether a bare <c>NULL</c> is taken there (elsewhere the server refuses
    /// it, 8116), and whether a NULL there makes the result NULL, so that its reasons are the call's.
    /// </summary>
    internal readonly record struct KeyedArgument(Keyed Kind, bool BareNull = false, bool Passes = true)
    {
        /// <summary>A password, a flag or an authenticator, whose NULL the call reads as none, or as one that doesn't fit.</summary>
        public static KeyedArgument Optional(Keyed kind, bool bareNull = false) => new(kind, bareNull, Passes: false);
    }

    /// <summary>
    /// A cryptographic function's call: <paramref name="type"/>, with the reasons of each argument that <see cref="KeyedArgument.Passes"/>
    /// and <paramref name="adds"/>. A bare NULL where the server refuses one, or an argument of a type it doesn't read, is not
    /// modelled. A bare NULL where it is taken adds no reason: what NULL gives there is the function's own (a password of none).
    /// </summary>
    private Value Cryptographic(FunctionCall call, ReadScope scope, ScalarType type, KeyedArgument[] reads, params IrNullReason[] adds)
    {
        var because = (EquatableArray<IrNullReason>)[];
        for (var i = 0; i < call.Parameters.Count; i++)
        {
            var read = reads[i];
            if (Strip(call.Parameters[i]) is NullLiteral)
            {
                if (!read.BareNull)
                    return NotModelled(call, "SQL Server refuses a bare NULL there (8116).");
                continue;
            }

            var value = Expression(call.Parameters[i], scope);
            if (value.Shape is UnknownShape)
                return value;
            if (!TakenAs(read.Kind, TypeOf(value)))
                return NotModelled(call, "an argument of a type SQL Server doesn't read there is not modelled: it refuses most (8116).");
            if (read.Passes)
                because = NullReasons.Join(because, value.NullableBecause);
        }

        return Typed(type, NullReasons.Join(because, [.. adds]), call);
    }

    /// <summary>Whether a value of <paramref name="type"/> is one the server reads in a place of this kind (observed in the refusals' test).</summary>
    private static bool TakenAs(Keyed kind, ScalarType? type) => type is not null && kind switch
    {
        Keyed.Int => type.Type == BuiltInType.Int,
        Keyed.Name => type.IsString,
        Keyed.Password => type.IsString && type.Type.IsNational,
        Keyed.Bytes => type.IsString || type.IsBinary,
        Keyed.VarBinary => type.Type == BuiltInType.VarBinary,
        Keyed.CipherOrGuid => type.Type == BuiltInType.VarBinary || type.Type == BuiltInType.UniqueIdentifier,
        Keyed.Guid => type.Type == BuiltInType.UniqueIdentifier,
        _ => false,
    };

    /// <summary>A key, certificate or object that may resolve to nothing the caller can see, or an argument outside what it reads: <c>out-of-range</c>, saying which.</summary>
    private IrNullReason OutOfRangeWhen(TSqlFragment call, string when) => OutOfRangeAt(call) with { Detail = when };

    /// <summary>A key the call may not be able to use: <c>key-unusable</c>, saying which states (decision 0193).</summary>
    private IrNullReason Unusable(TSqlFragment call, string when) => new(IrNullRule.KeyUnusable, At(call).ToString()) { Detail = when };

    /// <summary>
    /// <c>CRYPT_GEN_RANDOM(length [, seed])</c>: varbinary(8000). Of a literal length from 1 to 8,000 and no seed, never null and exactly
    /// that many bytes; with any other length, or a seed of any kind, <c>out-of-range</c>, since a length outside 1 to 8,000 and a seed
    /// shorter than the length give NULL (observed:
    /// Crypt_gen_random_is_exactly_its_length_from_1_to_8000_and_null_outside_it_or_for_a_seed_shorter_than_it). A NULL seed gives
    /// bytes, so the seed's reasons are not the call's. Its bytes differ each time it is read.
    /// </summary>
    private Value RandomBytes(FunctionCall call, ReadScope scope)
    {
        var type = new ScalarType(BuiltInType.VarBinary, BuiltInType.MostBytes);
        if (call.Parameters.Count == 1 && IntegerLiteralOf(call.Parameters[0]) is ({ } literal, false)
            && int.TryParse(literal.Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) && n is >= 1 and <= 8000)
        {
            var value = Cryptographic(call, scope, type, [new(Keyed.Int)]);
            if (value.Shape is not ScalarShape scalar)
                return value;
            var length = new IrLength(n, IsFixed: true, IrLengthUnit.Bytes, IrByteEncoding.Unknown, new IrFactSource(IrFactSourceKind.Engine, $"CRYPT_GEN_RANDOM of {n} bytes"));
            return value with { Shape = scalar with { Type = scalar.Type with { Facets = (scalar.Type.Facets ?? new IrFacets()) with { Length = length } } } };
        }

        return Cryptographic(call, scope, type, [new(Keyed.Int), KeyedArgument.Optional(Keyed.VarBinary, bareNull: true)],
            OutOfRangeWhen(call, "NULL for a length outside 1 to 8,000, or a seed shorter than the length"));
    }
}
