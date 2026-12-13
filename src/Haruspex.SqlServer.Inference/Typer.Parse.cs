using Haruspex.Ir;
using Haruspex.SqlServer.Inference.Lattice;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// PARSE and TRY_PARSE, which read a string as a number or a date in a culture. README.md, "Conversions: `CAST`, `CONVERT`,
// assignments and arguments", gives the rules; the observations are in FunctionObservationTests.Parse.cs.
internal sealed partial class Typer
{
    /// <summary>
    /// <c>PARSE(text AS type [USING culture])</c>: of the target type, a decimal always described as numeric, NULL when the text is.
    /// What can't be read is an error under any options, never NULL, and for <c>TRY_PARSE</c> NULL (<c>failed-conversion</c>). A
    /// decimal is rounded to its places without a word, NUMERIC_ROUNDABORT on or not. A culture that is NULL or names none is an
    /// error (9818) for both, whatever the text, so its reasons are not the result's (observed:
    /// Parse_is_the_target_type_and_null_only_for_null_text_and_try_parse_also_for_text_it_cannot_read,
    /// A_null_culture_is_an_error_for_parse_and_try_parse_never_null). The culture, or the session's language without one,
    /// changes which value is read, and so whether TRY_PARSE gives NULL, never the type; no value is claimed.
    /// </summary>
    private Value Parsed(DataTypeReference target, ScalarExpression text, ScalarExpression? culture, TSqlFragment call, ReadScope scope, bool attempt)
    {
        var type = SyntaxReader.Type(target);
        if (type is not { Kind: SqlTypeKind.BuiltIn } || ParsedInto(SchemaRules.ResolveType(model, type)?.Scalar) is not { } to)
            return NotModelled(call, "SQL Server refuses to parse into anything but a number (not a bit) or a date or time, an alias type included.");
        var value = Expression(text, scope);
        if (value.Shape is UnknownShape)
            return value;
        if (value.IsLiveJson)
            return NotModelled(call, "parsing JSON built here is not modelled.");
        if (Strip(text) is NullLiteral || StringOf(value) is null)
            return NotModelled(call, "SQL Server refuses to parse anything but a char, varchar, nchar or nvarchar, the NULL literal included.");
        if (culture is not null && Strip(culture) is not NullLiteral)
        {
            var named = Expression(culture, scope);
            if (named.Shape is UnknownShape)
                return named;
            if (StringOf(named) is null)
                return NotModelled(call, "SQL Server refuses a culture that is not a string.");
        }

        return Typed(to, attempt ? NullReasons.Join(value.NullableBecause, [new IrNullReason(IrNullRule.FailedConversion, At(call).ToString())]) : value.NullableBecause, call);
    }

    /// <summary>The type parsing into <paramref name="target"/> gives, or null for one the server refuses (10761).</summary>
    private static ScalarType? ParsedInto(ScalarType? target) => target switch
    {
        { IsDecimal: true } => target with { Type = BuiltInType.Numeric },
        { IsNumber: true } or { IsDateOrTime: true } => target,
        _ => null,
    };
}
