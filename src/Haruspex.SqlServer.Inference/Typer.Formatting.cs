using Haruspex.SqlServer.Inference.Lattice;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// FORMAT, CHECKSUM, BINARY_CHECKSUM and ISNUMERIC: functions whose type the server fixes whatever they are given, and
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
    /// <c>CHECKSUM(…)</c> and <c>BINARY_CHECKSUM(…)</c>, of arguments or of every column (<c>*</c>): int, never NULL, NULL arguments
    /// included (observed: Checksum_and_binary_checksum_are_int_never_null_even_over_only_nulls). CHECKSUM refuses xml, json, text,
    /// ntext, image, a spatial or vector value and the NULL literal; BINARY_CHECKSUM skips them, and is refused only when it is given
    /// nothing else. Both read a hierarchyid and a sql_variant (observed: Checksum_and_binary_checksum_read_a_hierarchyid_and_a_sql_variant_and_no_other_type_without_a_scalar_model). One whose type isn't known exactly is unknown. The <c>*</c> form reads the columns of every
    /// table in scope, whose types aren't checked here: one it refuses makes a procedure the server doesn't create, or a call
    /// that fails when it runs, so the type claims nothing of a value that is given.
    /// </summary>
    private Value Checksum(FunctionCall call, ReadScope scope, bool binary)
    {
        var int32 = ScalarType.Of(BuiltInType.Int);
        if (call.Parameters is [ColumnReferenceExpression { ColumnType: ColumnType.Wildcard }])
            return Typed(int32, [], call);
        var skipped = new List<bool>();
        foreach (var argument in call.Parameters)
        {
            var given = Selected(argument, scope);
            var type = Opaque(argument, given, scope);
            if (type is null)
            {
                var value = given.AsOperand();
                if (value.Shape is UnknownShape)
                    return value;
                if (value.IsLiveJson || TypeOf(value) is not { } scalar)
                    return NotModelled(call, "a checksum of a value that is not a scalar is not modelled, and SQL Server refuses json.");
                type = scalar.Type;
            }

            skipped.Add(Strip(argument) is NullLiteral || !(type.IsAnyOf(BuiltInType.HierarchyId, BuiltInType.SqlVariant)
                || type.Family is not (TypeFamily.LargeObject or TypeFamily.Xml or TypeFamily.Json or TypeFamily.Clr or TypeFamily.Vector)));
        }

        if (binary && skipped.All(s => s))
            return NotModelled(call, "SQL Server refuses BINARY_CHECKSUM of nothing but types it can't read (8184) and the NULL literal.");
        return !binary && skipped.Any(s => s) ? NotModelled(call, "SQL Server refuses CHECKSUM of xml, json, text, ntext, image, a spatial or vector value and the NULL literal (8116).") : Typed(int32, [], call);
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
