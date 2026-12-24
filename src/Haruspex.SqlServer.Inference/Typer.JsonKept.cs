using Haruspex.Diagnostics;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// Whether JSON text is still JSON once an expression has converted it to its own type. README.md in this folder ("JSON text that
// is cut") gives the rules and the observations they rest on (JsonTextCutObservationTests in the differential tests).
internal sealed partial class Typer
{
    /// <summary>
    /// The type an expression over JSON gives its text. Where <see cref="IsKnown"/> is false, some JSON built here is either <c>nvarchar(max)</c>
    /// or <c>nvarchar(4000)</c>, as <c>json_query</c>'s is by its argument, and <see cref="Type"/> is the shorter type that makes of the whole.
    /// </summary>
    private readonly record struct TextType(ScalarType Type, bool IsKnown);

    private static readonly ScalarType ShortNational = new(BuiltInType.NVarChar, BuiltInType.NVarChar.MostLength);

    /// <summary>The type of a graph table's id, which a conversion that keeps the id makes no longer (<see cref="Value.IsGraphId"/>).</summary>
    private static readonly ScalarType GraphIdType = new(BuiltInType.NVarChar, 1000);

    private static readonly ScalarType LongNational = new(BuiltInType.NVarChar, -1);

    /// <summary>
    /// The type of a string, or of JSON built here as text: <c>nvarchar(max)</c> where it is known to be (<see cref="Value.IsLongJson"/>), else not
    /// known. A json value is no string, but takes any text whole, as <c>nvarchar(max)</c> does. Null for anything else.
    /// </summary>
    private static TextType? TextOf(Value value)
    {
        if (!value.IsLiveJson)
            return StringOf(value) is { } type ? new(type, IsKnown: true) : null;
        if (value.IsLongJson)
            return new(LongNational, IsKnown: true);
        return new(value.IsGraphId ? GraphIdType : ShortNational, IsKnown: false);
    }

    /// <summary>
    /// The type of an expression over <paramref name="parts"/>, some of them JSON: what CASE, COALESCE or a set operation converts each to.
    /// Null when the parts aren't all strings or JSON, or their type isn't known.
    /// </summary>
    private TextType? CombinedText(IReadOnlyList<(ScalarExpression Expression, Value Value)> parts, SourceLocation at)
    {
        ScalarType? Over(ScalarType unknown) =>
            Chained([.. parts.Select(p => (p.Value.IsLiveJson ? Typed(TextOf(p.Value) is { IsKnown: true, Type: var known } ? known : unknown, [], at) : p.Value, p.Expression, at))]).Type;
        return Over(ShortNational) is { IsString: true } type ? new(type, Over(LongNational) == type) : null;
    }

    /// <summary>
    /// Whether any of <paramref name="parts"/> may not arrive whole as <paramref name="to"/>, the type they combine to: a
    /// <c>varchar</c> of over 4000 characters beside a national string, none of them of max, is cut to 4000 without an error, and
    /// characters may change where the parts aren't of one collation (<see cref="OneCollation(IEnumerable{ValueTuple{ScalarExpression, bool, bool}})"/>).
    /// JSON whose type isn't known is national and its type is one of those combined, so it arrives whole.
    /// </summary>
    private static bool MayChange(IEnumerable<(ScalarExpression Expression, Value Value)> parts, ScalarType to, bool sameCollation) =>
        parts.Any(p => TextOf(p.Value) is not { IsKnown: false } && MayChange(p.Expression, p.Value, to, sameCollation));

    /// <summary>
    /// Whether combining these parts converts none of them to another collation. A variable, a parameter or an expression over one
    /// takes the collation of a column beside it, so its characters may change (observed: <c>parameter_iif</c> and the forms after it in
    /// JsonTextCutObservationTests). So either one part at most isn't a literal, or every part is of the database's collation, or every
    /// part is a table's column, unchanged: SQL Server refuses to combine columns of two collations. A literal takes the collation of
    /// what is beside it too, and its own characters say what becomes of it (<see cref="MayChange(ScalarExpression, Value, ScalarType, bool)"/>).
    /// </summary>
    /// <param name="parts">Each part's expression, null for a star's column; whether it is known to be of the database's collation; and whether it is a table's column, unchanged.</param>
    private static bool OneCollation(IEnumerable<(ScalarExpression? Expression, bool IsPlain, bool IsColumn)> parts)
    {
        var others = parts.Where(p => p.Expression is null || LiteralOf(p.Expression) is null).ToList();
        return others.Count <= 1 || others.All(p => p.IsPlain) || others.All(p => p.IsColumn);
    }

    private bool OneCollation(IEnumerable<(ScalarExpression Expression, Value Value)> parts, ReadScope scope) =>
        OneCollation(parts.Select(p => ((ScalarExpression?)p.Expression, PlainCollation(p.Expression, scope), Origin(p.Expression, scope) is not null)));

    /// <summary>
    /// Whether <paramref name="value"/> may not arrive as it is when it is converted to <paramref name="to"/>, so that text that was
    /// JSON may not be:
    /// <list type="bullet">
    /// <item>cut, when it may be longer than the type;</item>
    /// <item>changed, when the type is of a code page: one that lacks a character has another in its place, which may be a quotation
    /// mark (<c>U+FF02</c> becomes <c>"</c>), and UTF-8 may need more bytes, so it may be cut too.</item>
    /// </list>
    /// </summary>
    /// <param name="expression">The expression the value is of; a literal's own characters say what becomes of it.</param>
    /// <param name="value">The value.</param>
    /// <param name="to">The string type it is converted to.</param>
    /// <param name="sameCollation">Whether the value is known to be of the collation the converted string has.</param>
    private static bool MayChange(ScalarExpression expression, Value value, ScalarType to, bool sameCollation)
    {
        if (TextOf(value) is not { } text)
            return true;
        var own = text.IsKnown || value.IsGraphId ? text.Type : LongNational;
        if (!to.IsMax && (own.IsMax || own.Length > to.Length))
            return true;
        if (to.IsNational)
            return false;
        if (LiteralOf(expression) is ({ } literal and StringLiteral, _))
            return !literal.Value.All(char.IsAscii);
        return own.IsNational || !sameCollation;
    }

    /// <summary>JSON text of <paramref name="content"/> that is a string of <paramref name="type"/>.</summary>
    private static JsonTextShape JsonText(Shape? content, TextType type, SourceLocation at) => new(content)
    {
        Text = !type.IsKnown || type.Type is { IsNational: true, IsVarying: true, IsMax: true } ? null : SqlTypes.ToConvertedShape(type.Type, at) as ScalarShape,
        IsTypeKnown = type.IsKnown,
    };
}
