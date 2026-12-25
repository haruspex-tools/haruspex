using System.Text;

namespace Haruspex.Ir;

/// <summary>
/// The place in the config file where a way out is written: what a procedure returns (<c>procedures["lib.p"].results</c>) or a
/// value in it (<c>procedures["lib.p"].paths["[].title"]</c>).
/// </summary>
/// <param name="Procedure">The procedure's id.</param>
/// <param name="Path">The value's path as the config file's <c>paths</c> take it, or null for all that the procedure returns.</param>
/// <param name="Setting">What the entry sets: <c>results</c>, or of a value <c>type</c> (with <c>import</c>) or <c>nullable</c>.</param>
public sealed record IrConfigEntry(string Procedure, string? Path, IrOverrideSetting Setting)
{
    /// <summary>The entry's place, as the config file's messages name one.</summary>
    public string Place =>
        $"procedures[{IrPath.Quote(Key(Procedure))}]" + (Path is { } path ? $".paths[{IrPath.Quote(path)}]" : ".results");

    /// <summary>
    /// A procedure's id as a key of <c>procedures</c>: the same, but with a part that holds <c>*</c> or <c>?</c> in brackets
    /// (<c>lib.[a*b]</c>), since the config file reads either bare as a pattern, which names no one procedure (HAR3007).
    /// </summary>
    public static string Key(string procedure)
    {
        ArgumentNullException.ThrowIfNull(procedure);
        var key = new StringBuilder();
        for (var i = 0; i < procedure.Length;)
        {
            // An id brackets a part that holds a dot or a bracket, and doubles each closing bracket in it.
            var end = i;
            if (procedure[i] == '[')
            {
                for (end++; end < procedure.Length && (procedure[end] != ']' || (end + 1 < procedure.Length && procedure[end + 1] == ']')); end++)
                {
                    if (procedure[end] == ']')
                        end++;
                }
            }

            end = procedure.IndexOf('.', end) is var dot and >= 0 ? dot : procedure.Length;
            var part = procedure[i..end];
            key.Append(part[..1] != "[" && part.AsSpan().ContainsAny('*', '?') ? $"[{part}]" : part);
            if (end < procedure.Length)
                key.Append('.');
            i = end + 1;
        }

        return key.ToString();
    }
}
