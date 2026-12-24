using Haruspex.Ir;
using Haruspex.SqlServer.Inference.Lattice;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// JSON_PATH_EXISTS, JSON_CONTAINS and JSON_MODIFY: a document and a path, read as the server reads them. The rules, observed in
// FunctionObservationTests.JsonPathsAndUnistr.cs, are in README.md in this folder ("JSON paths and UNISTR"), and why each claims
// what it does in docs/decisions/0157-a-function-claims-what-holds-wherever-its-value-is-read.md.
internal sealed partial class Typer
{
    /// <summary>
    /// <c>JSON_PATH_EXISTS(document, path)</c> of a document of any string type or JSON and a path of any string type: int, NULL
    /// only when the document is, since text that isn't JSON gives 0 and a NULL path is an error (observed:
    /// Json_path_exists_is_an_int_of_0_or_1_and_null_only_for_a_null_document). The function table bounds it to 0 and 1.
    /// </summary>
    private Value JsonPathExists(FunctionCall call, ReadScope scope)
    {
        var (document, path) = (Expression(call.Parameters[0], scope), Expression(call.Parameters[1], scope));
        if (PathRefused(call, document, path, modify: false) is { } refused)
            return refused;
        return Typed(ScalarType.Of(BuiltInType.Int), document.NullableBecause, call);
    }

    /// <summary>
    /// <c>JSON_MODIFY(document, path, value)</c>: the document with the value written at the path, as live JSON, which FOR JSON
    /// and the constructors nest as JSON and a variable holds as text (observed:
    /// Json_modify_nests_as_json_in_for_json_and_the_constructors_but_not_through_a_variable). Its text is nvarchar(max), json of a
    /// json document; NULL only when the document is, since a NULL value removes the key or writes null, and a NULL path, a
    /// document that isn't a JSON object or array and a path it can't use are errors
    /// (Json_modify_is_nvarchar_max_or_json_of_a_json_document_and_null_only_for_a_null_document). Where the document's shape is
    /// known and the path is a literal, it holds that shape with the value written (<see cref="JsonPathWrite"/>); where the document
    /// is only known to be JSON, its content is unknown, saying which part isn't known. A document that isn't known to be JSON gives
    /// text that may not be either, and a value that may be written raw does the same (<c>WrittenRaw</c>). A value it refuses (a date, money, binary, a uniqueidentifier, xml, a
    /// json value) is not modelled; live JSON is read as a value, since only a json-typed one is refused, and then the procedure
    /// gives no value to compare.
    /// </summary>
    private Value JsonModify(FunctionCall call, ReadScope scope)
    {
        var (document, path) = (Expression(call.Parameters[0], scope), Expression(call.Parameters[1], scope));
        if (PathRefused(call, document, path, modify: true) is { } refused)
            return refused;
        // Not ReadScope.WritingAsJson: json_modify nests a CASE whose last result is JSON built here as JSON over a whole table but
        // as text under a filter, a join or TOP, so the plan decides (observed:
        // A_case_whose_last_result_is_json_built_here_is_json_in_json_object_and_json_array_in_any_query_with_a_from_but_not_in_json_modify).
        var value = Expression(call.Parameters[2], scope);
        var isNull = Strip(call.Parameters[2]) is NullLiteral;
        var written = isNull || value.IsLiveJson || value.Shape is UnknownShape
            || TypeOf(value) is { IsString: true } or { IsInteger: true } or { IsDecimal: true } or { IsApproximate: true } or { IsBit: true };
        if (!written)
            return NotModelled(call, "a value of this type is not modelled, and SQL Server refuses a date, money, binary, a uniqueidentifier and xml.");

        // A value that may be written as raw text makes the document text that is not JSON: a CASE of a string and JSON_QUERY writes the
        // string unquoted (observed: Json_modify_writes_a_value_whose_json_form_differs_by_row_as_raw_text_where_it_is_not_json).
        if (WrittenRaw(value, Text(call.Parameters[2]), At(call.Parameters[2]), modified: true) is { } raw)
            return Value.Unknown(raw);

        // It reads the document only as far as its path takes it, and gives the rest back as it is, with no error (observed:
        // A_value_that_may_be_json_is_written_into_a_document_as_it_is, the forms whose name has modify_text).
        if (!document.IsSurelyJson && document.Shape is not JsonTextShape && Strip(call.Parameters[0]) is not NullLiteral && DocumentOf(call.Parameters[0], () => document, out _) is null)
        {
            return Value.Unknown(new UnknownShape(
                IrUnknownReason.JsonShapeUnknown,
                $"{Text(call)} modifies text that isn't known to be JSON. SQL Server reads it only as far as the path takes it and gives the rest back as it is, so the result may not be JSON. "
                    + "Write json_query around the document, which gives JSON, NULL or an error.",
                At(call))
            { IsWrittenRaw = true });
        }

        return new Value(Modified(call, document, new JsonPathWrite.Written(value.Shape.Stated(), value.NullableBecause, isNull)), document.NullableBecause, IsLiveJson: true) { IsLongJson = true };
    }

    /// <summary>
    /// <c>JSON_CONTAINS(document, value [, path [, mode]])</c> of a json document: int, NULL when the document is and where the path
    /// finds nothing, a strict one and none at all among them, since without one it looks in an array's items and an object
    /// has none; so always <c>json-null-or-absent</c>. A NULL value to search for gives 0, and a NULL mode is the default, so their reasons are not the
    /// call's; a NULL path, a path it can't read and a mode other than 0 or 1 are errors (observed:
    /// Json_contains_is_0_or_1_null_where_its_path_finds_nothing_and_0_for_a_null_search_value). The server refuses a document
    /// held as text, and any argument of a type left out below
    /// (Json_contains_refuses_what_it_cannot_read_and_is_there_at_every_compatibility_level). The function table bounds it to 0 and 1.
    /// </summary>
    private Value JsonContains(FunctionCall call, ReadScope scope)
    {
        var document = Expression(call.Parameters[0], scope);
        if (document is { Shape: UnknownShape, IsLiveJson: false })
            return document;
        if (!IsJsonTyped(call.Parameters[0], scope))
            return NotModelled(call, "its document is not known to be of the type json, and SQL Server refuses any other, text holding JSON included.");
        var (values, unknown) = Arguments(call.Parameters.Skip(1), scope);
        if (unknown is not null)
            return unknown;
        bool IsNull(int i) => Strip(call.Parameters[i]) is NullLiteral;
        if (IsNull(1) || TypeOf(values[0]) is not ({ IsString: true } or { IsInteger: true } or { IsDecimal: true } or { IsBit: true }))
            return NotModelled(call, "SQL Server refuses to search for anything but a string, an integer, a decimal or a bit.");
        if (call.Parameters.Count > 2 && (IsNull(2) || StringOf(values[1]) is null))
            return NotModelled(call, "a path that is not a string is not modelled, and SQL Server refuses one, the NULL literal among them.");
        if (call.Parameters.Count > 3 && !IsNull(3) && TypeOf(values[2])?.Type != BuiltInType.Int)
            return NotModelled(call, "SQL Server refuses a mode that is not an int.");
        return Typed(
            ScalarType.Of(BuiltInType.Int),
            NullReasons.Join(document.NullableBecause, [new IrNullReason(IrNullRule.JsonNullOrAbsent, At(call).ToString()) { Detail = "NULL where the path finds nothing" }]),
            call);
    }

    /// <summary>
    /// Whether an expression is of the type <c>json</c>: a table's column or a variable declared so, a constructor
    /// <c>RETURNING json</c> or a conversion to it. Live JSON is not enough, since a FOR JSON subquery is <c>nvarchar(max)</c>.
    /// Of anything else the type isn't known here (a derived table's column, json_query), so it claims nothing. This is the
    /// type alone: a conversion of text that isn't live JSON is of the type json, but its value is unknown where it is typed.
    /// </summary>
    private bool IsJsonTyped(ScalarExpression expression, ReadScope scope)
    {
        var declared = Strip(expression) switch
        {
            ColumnReferenceExpression column => binder.Resolve(column, scope.Bound) is TableColumn { Column: { IsComputed: false, Type: var type } } ? type : null,
            VariableReference variable => Binder.Resolve(variable, scope.Names) switch
            {
                ParameterVariable parameter => parameter.Parameter.Type,
                LocalVariable local => local.Type,
                _ => null,
            },
            _ => null,
        };
        return (declared is null ? LiveJsonType(expression) : SchemaRules.ResolveType(model, declared)?.Scalar)?.Type == BuiltInType.Json;
    }

    /// <summary>
    /// What JSON_MODIFY's document holds after the write: its shape with the value written at a literal path, or why that is
    /// unknown: the path isn't a literal, the document's shape isn't known, or the write's isn't; or every call is an error.
    /// </summary>
    private Shape Modified(FunctionCall call, Value document, JsonPathWrite.Written value)
    {
        var at = At(call);
        if (LiteralOf(call.Parameters[1]) is not ({ } literal and StringLiteral, false) || ModifyPath(literal.Value, out var append, out _) is not { } path)
            return Unsupported(IrUnknownReason.JsonShapeUnknown, $"{Text(call)} writes at a path that is not a literal, so where the value goes is not known.", at);
        if (DocumentOf(call.Parameters[0], () => document, out var notJson) is not ({ } shape, _))
            return notJson ?? Unsupported(IrUnknownReason.JsonShapeUnknown, $"{Text(call)} modifies a document that is not JSON built here or declared, so the document's shape is unknown.", at);

        var outcome = JsonPathWrite.Write(shape, path, append, value);
        if (outcome.Shape is { } modified)
            return modified;
        return Unsupported(IrUnknownReason.JsonShapeUnknown, outcome.NotKnown is { } why
            ? $"{Text(call)} writes JSON whose shape after the write is not known: {why}."
            : $"{Text(call)} never gives a value: {outcome.Fails}, so every call is an error.", at);
    }

    /// <summary>
    /// A JSON_MODIFY path, read as JSON_VALUE's is after its <c>append</c>, which comes before <c>lax</c> or <c>strict</c> and
    /// never after them (observed: 13607); null when it is not read, and then <paramref name="why"/> says why.
    /// </summary>
    private static JsonPath? ModifyPath(string text, out bool append, out string why)
    {
        var trimmed = text.TrimStart(' ');
        append = trimmed.StartsWith("append ", StringComparison.Ordinal);
        return JsonPath.Parse(append ? trimmed["append ".Length..] : text, out why);
    }

    /// <summary>
    /// Why a call of JSON_PATH_EXISTS or JSON_MODIFY is not modelled, by its document and path, or null when both are read: an
    /// unknown document or path, a literal path that may not be read as written (<see cref="OtherText"/>), one the server refuses
    /// (one that isn't a string or JSON, the NULL literal as a path, an error when it runs, a literal path it can't read), or one
    /// not read.
    /// </summary>
    private Value? PathRefused(FunctionCall call, Value document, Value path, bool modify)
    {
        var surelyJson = modify && document.IsSurelyJson;
        if (document.Shape is UnknownShape && !surelyJson && !document.IsLiveJson)
            return document;
        if (LiteralOf(call.Parameters[1]) is (StringLiteral written, false) && OtherText(model, written) is { } other)
            return Value.Unknown(Unsupported(IrUnknownReason.JsonShapeUnknown, $"{Text(call)} has a path that may not be the one written: {other}.", At(call)));
        if (path.Shape is UnknownShape)
            return path;
        if (!document.IsLiveJson && !surelyJson && Strip(call.Parameters[0]) is not NullLiteral && StringOf(document) is null)
            return NotModelled(call, "a document that is not a string or JSON is not modelled, and SQL Server refuses one.");
        if (Strip(call.Parameters[1]) is NullLiteral || StringOf(path) is null)
            return NotModelled(call, "a path that is not a string is not modelled, and SQL Server refuses one, the NULL literal among them.");

        // A literal path is read as JSON_VALUE's is (JsonPath.Parse), after JSON_MODIFY's append; one it doesn't read the server
        // refuses (13607) or reads as several values, so it is not modelled.
        if (LiteralOf(call.Parameters[1]) is ({ } literal and StringLiteral, _))
        {
            var append = false;
            if ((modify ? ModifyPath(literal.Value, out append, out var why) : JsonPath.Parse(literal.Value, out why)) is not { } read)
                return NotModelled(call, $"a literal path that is not read is not modelled: {why}.");

            // JSON_MODIFY writes at $ only to append (13619 otherwise, observed:
            // Json_modify_appends_to_an_array_makes_one_of_a_missing_key_and_changes_nothing_else).
            if (modify && !append && read.Steps.Count == 0)
                return NotModelled(call, "a path of $ alone is not modelled, and SQL Server refuses it unless it appends (13619).");
        }

        return null;
    }
}
