using Haruspex.Ir;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// JSON_PATH_EXISTS and JSON_MODIFY: a document and a path, read as the server reads them. The rules, observed in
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
    /// (Json_modify_is_nvarchar_max_or_json_of_a_json_document_and_null_only_for_a_null_document). What the modified document
    /// holds is not modelled: it is unknown, with the reason, as a json column's content is. A value it refuses (a date, money,
    /// binary, a uniqueidentifier, xml, a json value) is not modelled; live JSON is read as a value, since only a json-typed one is
    /// refused, and then the procedure gives no value to compare.
    /// </summary>
    private Value JsonModify(FunctionCall call, ReadScope scope)
    {
        var (document, path) = (Expression(call.Parameters[0], scope), Expression(call.Parameters[1], scope));
        if (PathRefused(call, document, path, modify: true) is { } refused)
            return refused;
        var value = Expression(call.Parameters[2], scope);
        if (value.Shape is UnknownShape && !value.IsLiveJson)
            return value;
        var written = Strip(call.Parameters[2]) is NullLiteral || value.IsLiveJson
            || TypeOf(value) is { IsString: true } or { IsInteger: true } or { IsDecimal: true } or { IsApproximate: true } or { IsBit: true };
        if (!written)
            return NotModelled(call, "a value of this type is not modelled, and SQL Server refuses a date, money, binary, a uniqueidentifier and xml.");
        var why = Unsupported(IrUnknownReason.JsonShapeUnknown, $"{Text(call)} is JSON whose content is the document's with the value written at the path, which is not modelled.", At(call));
        return new Value(why, document.NullableBecause, IsLiveJson: true);
    }

    /// <summary>
    /// Why a call of JSON_PATH_EXISTS or JSON_MODIFY is not modelled, by its document and path, or null when both are read: an
    /// unknown document or path, one the server refuses (one that isn't a string or JSON, the NULL literal as a path, an error
    /// when it runs, a literal path it can't read), or one not read.
    /// </summary>
    private Value? PathRefused(FunctionCall call, Value document, Value path, bool modify)
    {
        if (document.Shape is UnknownShape && !document.IsLiveJson)
            return document;
        if (path.Shape is UnknownShape)
            return path;
        if (!document.IsLiveJson && Strip(call.Parameters[0]) is not NullLiteral && StringOf(document) is null)
            return NotModelled(call, "a document that is not a string or JSON is not modelled, and SQL Server refuses one.");
        if (Strip(call.Parameters[1]) is NullLiteral || StringOf(path) is null)
            return NotModelled(call, "a path that is not a string is not modelled, and SQL Server refuses one, the NULL literal among them.");

        // A literal path is read as JSON_VALUE's is (JsonPath.Parse), after JSON_MODIFY's append; one it doesn't read the server
        // refuses (13607) or reads as several values, so it is not modelled.
        if (LiteralOf(call.Parameters[1]) is ({ } literal and StringLiteral, _)
            && JsonPath.Parse(modify && literal.Value.TrimStart(' ').StartsWith("append ", StringComparison.Ordinal) ? literal.Value.TrimStart(' ')["append ".Length..] : literal.Value, out var why) is null)
        {
            return NotModelled(call, $"a literal path that is not read is not modelled: {why}.");
        }

        return null;
    }
}
