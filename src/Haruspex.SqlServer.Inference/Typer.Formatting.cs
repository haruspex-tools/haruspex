using Haruspex.SqlServer.Inference.Lattice;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// FORMAT, RAND, CHECKSUM, BINARY_CHECKSUM and ISNUMERIC: functions whose type the server fixes whatever they are given, and
// which the server refuses some arguments of when the procedure is created. The rules, observed in
// FunctionObservationTests.Formatting.cs, are in README.md in this folder ("Formatting, checksums and tests"), and why each
// claims what it does in docs/decisions/0157-a-function-claims-what-holds-wherever-its-value-is-read.md.
internal sealed partial class Typer
{
    /// <summary>
    /// <c>FORMAT(value, format [, culture])</c> of a number (not a bit) or a date or time: nvarchar(4000). NULL when the value is,
    /// and for a format it can't apply, so always <c>out-of-range</c>; a NULL format is the default one, and a NULL culture an
    /// error, so neither adds its reasons (observed:
    /// Format_is_nvarchar_4000_of_a_number_or_a_date_and_null_for_a_null_value_or_a_format_it_cannot_apply). Past 4000 characters
    /// it is an error under any options, never cut short or NULL. Without a culture its text is the session language's,
    /// so no value is claimed. Any other value, and a format or culture that isn't a string, the server refuses when the procedure
    /// is created (Format_refuses_a_value_that_is_not_a_number_or_a_date_and_a_format_or_culture_that_is_not_a_string).
    /// </summary>
    private Value Format(FunctionCall call, ReadScope scope)
    {
        var (values, unknown) = Arguments(call.Parameters, scope);
        if (unknown is not null)
            return unknown;
        if (Strip(call.Parameters[0]) is NullLiteral || TypeOf(values[0]) is not ({ IsNumber: true } or { IsDateOrTime: true }))
            return NotModelled(call, "SQL Server refuses FORMAT of a value that is not a number or a date or time, the NULL literal included.");
        if (call.Parameters.Skip(1).Any(p => Strip(p) is NullLiteral) || values.Skip(1).Any(v => StringOf(v) is null))
            return NotModelled(call, "SQL Server refuses a format or culture that is not a string, the NULL literal included.");
        return Typed(new ScalarType(BuiltInType.NVarChar, 4000), NullReasons.Join(values[0].NullableBecause, [OutOfRangeAt(call)]), call);
    }

    /// <summary>
    /// <c>RAND([seed])</c>: float, NULL only when the seed is. The seed is converted to int, so one that may be past int's range
    /// overflows: an error by default, NULL under the caller's options (observed:
    /// Rand_is_a_float_null_only_for_a_null_seed_or_one_that_overflows_int). A seed that doesn't convert to
    /// int implicitly the server refuses. Its values are from 0 and below 1, which is not claimed: an IR bound below 1 is exact,
    /// but FOR JSON writes a float with 16 significant digits, which may round a value below 1 up to it, and an inclusive 1 is
    /// not what the engine states. It reads more than its arguments (<see cref="FunctionTyping.ReadsOnlyItsArguments"/>), and the
    /// server computes it once for each call in a query (Rand_is_computed_once_for_each_call_in_a_query_not_for_each_row), so it
    /// is never a value computed again after a filter (<see cref="Evaluations"/>).
    /// </summary>
    private Value Rand(FunctionCall call, ReadScope scope)
    {
        var floating = ScalarType.Of(BuiltInType.Float);
        if (call.Parameters.Count == 0)
            return Typed(floating, [], call);
        var seed = Expression(call.Parameters[0], scope);
        if (seed.Shape is UnknownShape)
            return seed;
        if (TypeOf(seed) is not { } type || ConversionChart.Of(type.Type, BuiltInType.Int) != ConversionKind.Implicit)
            return NotModelled(call, "a seed that does not convert to int implicitly is not modelled, and SQL Server refuses a date.");
        return Typed(floating, type.IsBit || FitsInt(seed, call.Parameters[0]) ? seed.NullableBecause : NullReasons.Join(seed.NullableBecause, Overflow(call)), call);
    }

    /// <summary>
    /// <c>CHECKSUM(…)</c> and <c>BINARY_CHECKSUM(…)</c>, of arguments or of every column (<c>*</c>): int, never NULL, NULL arguments
    /// included (observed: Checksum_and_binary_checksum_are_int_never_null_even_over_only_nulls). CHECKSUM refuses xml, json, text,
    /// ntext, image, a spatial or vector value and the NULL literal; BINARY_CHECKSUM skips them, and is refused only when it is given
    /// nothing else. Those inference doesn't model are unknown as arguments already. The <c>*</c> form reads the columns of every
    /// table in scope, whose types aren't checked here: one it refuses makes a procedure the server doesn't create, or a call
    /// that fails when it runs, so the type claims nothing of a value that is given.
    /// </summary>
    private Value Checksum(FunctionCall call, ReadScope scope, bool binary)
    {
        var int32 = ScalarType.Of(BuiltInType.Int);
        if (call.Parameters is [ColumnReferenceExpression { ColumnType: ColumnType.Wildcard }])
            return Typed(int32, [], call);
        var (values, unknown) = Arguments(call.Parameters, scope);
        if (unknown is not null)
            return unknown;
        static bool Skipped(ScalarExpression argument, Value value) =>
            Strip(argument) is NullLiteral || (!value.IsLiveJson && TypeOf(value) is { } type && (type.Type == BuiltInType.Xml || type.Type == BuiltInType.Image));
        var skipped = call.Parameters.Zip(values, Skipped).ToList();
        if (values.Any(v => v.IsLiveJson || TypeOf(v) is null))
            return NotModelled(call, "a checksum of a value that is not a scalar is not modelled, and SQL Server refuses json.");
        if (binary && skipped.All(s => s))
            return NotModelled(call, "SQL Server refuses BINARY_CHECKSUM of nothing but xml, image and the NULL literal.");
        return !binary && skipped.Any(s => s) ? NotModelled(call, "SQL Server refuses CHECKSUM of xml, image or the NULL literal.") : Typed(int32, [], call);
    }

    /// <summary>
    /// <c>ISNUMERIC(x)</c> of a string, a number, a bit, binary, a uniqueidentifier, a datetime or a smalldatetime, or the NULL
    /// literal: int, never NULL, since NULL gives 0 (observed: Isnumeric_is_an_int_of_0_or_1_never_null_even_for_null). The
    /// function table bounds it to 0 and 1. The other date and time types, xml, json and sql_variant the server refuses.
    /// </summary>
    private Value IsNumeric(FunctionCall call, ReadScope scope)
    {
        var value = Expression(call.Parameters[0], scope);
        if (value.Shape is UnknownShape)
            return value;
        var read = Strip(call.Parameters[0]) is NullLiteral
            || (TypeOf(value) is { } type && type.Type != BuiltInType.Xml
                && (type.IsString || type.IsNumber || type.IsBit || (type.IsBinary && type.Type != BuiltInType.Image) || type.Type == BuiltInType.UniqueIdentifier
                    || type.Type == BuiltInType.DateTime || type.Type == BuiltInType.SmallDateTime));
        return read ? Typed(ScalarType.Of(BuiltInType.Int), [], call) : NotModelled(call, "ISNUMERIC of a value of this type is not modelled, and SQL Server refuses the date and time types but datetime and smalldatetime.");
    }
}
