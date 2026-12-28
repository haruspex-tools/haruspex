using Haruspex.Collections;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// The SQL type a result set's column is sent as, which <c>WITH RESULT SETS</c> converts from. It says more than the column's shape,
/// which has one form for JSON text of any length, for a value of the type <c>json</c> and for a vector.
/// </summary>
/// <param name="Type">The type.</param>
/// <param name="MayBeConstantNull">
/// Whether SQL Server may fold it to a constant NULL, which converts to any type: no call fails then for the type alone (observed:
/// <c>A_constant_null_and_a_path_not_taken_fail_no_call_and_any_other_null_does</c>).
/// </param>
/// <param name="IsLeast">Whether it is the shortest string of several the column may be: <c>nvarchar(4000)</c> for JSON that may be <c>nvarchar(max)</c>.</param>
/// <param name="Content">What is known of every value.</param>
internal sealed record SentType(ScalarType Type, bool MayBeConstantNull, bool IsLeast = false, SentContent Content = SentContent.Any)
{
    /// <summary>The width of a character of its string, by its collation (<c>Typer.CharacterWidths.cs</c>).</summary>
    public CharacterWidths Widths { get; init; } = CharacterWidths.Unknown;

    /// <summary>Every string it may be, where they are known exactly; null where they aren't.</summary>
    public EquatableArray<string>? Values { get; init; }

    /// <summary>The type as a warning names it.</summary>
    public string Text => IsLeast ? $"{Type.Text} or longer" : Type.Text;
}
