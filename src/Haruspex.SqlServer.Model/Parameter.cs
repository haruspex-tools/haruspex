using Haruspex.Diagnostics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Model;

/// <summary>A parameter of a procedure or function as declared.</summary>
/// <param name="Name">Its name, with its <c>@</c>.</param>
/// <param name="Type">Its declared type; null when the declaration names a type ScriptDom gives no name (an untyped <c>xml</c>).</param>
/// <param name="IsOutput">Whether it is declared <c>OUTPUT</c>.</param>
/// <param name="Default">Its default, as ScriptDom parsed it; null when it has none, so an argument must be passed.</param>
/// <param name="At">Where it is declared.</param>
public sealed record Parameter(string Name, SqlType? Type, bool IsOutput, ScalarExpression? Default, SourceLocation At)
{
    /// <summary>
    /// Whether it is declared <c>READONLY</c>, which a table-valued parameter must be and no other may be. A caller may leave
    /// one out, and the procedure then reads an empty table.
    /// </summary>
    public bool IsReadOnly { get; init; }

    /// <summary>Whether it is declared <c>NOT NULL</c>, which the server takes only of a natively compiled module's (11555).</summary>
    public bool IsNotNull { get; init; }

    /// <summary>
    /// Whether its default is NULL, so that a call that leaves it out, or sends <c>DEFAULT</c> for it, gives it NULL: the literal
    /// NULL, or the keyword <c>DEFAULT</c>, which the server takes for NULL whatever the type (observed:
    /// <c>The_keyword_default_as_a_procedure_s_default_is_null_for_every_type</c>). Either word in brackets or quotes is a string,
    /// as any bare word is.
    /// </summary>
    public bool DefaultIsNull => Default is NullLiteral or DefaultLiteral;

    /// <summary>The parameter's name.</summary>
    public override string ToString() => Name;
}
