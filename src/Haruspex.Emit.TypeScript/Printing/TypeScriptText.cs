using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Haruspex.Ir;

namespace Haruspex.Emit.TypeScript.Printing;

/// <summary>
/// Comments, keys and strings as TypeScript writes them, whatever the module around them holds. Names and descriptions come from
/// the database, where a bracketed identifier or an extended property may hold anything, so each is made safe for its place here.
/// </summary>
internal static class TypeScriptText
{
    /// <summary>A documentation comment of <paramref name="lines"/>: one line for one, a line each for more, none for none.</summary>
    public static string Documentation(IReadOnlyList<string> lines, string indent) => lines switch
    {
        [] => "",
        [var line] => indent + "/** " + Comment(line) + " */\n",
        _ => indent + "/**\n" + string.Concat(lines.Select(line => indent + " * " + Comment(line) + "\n")) + indent + " */\n",
    };

    /// <summary>
    /// A description from the database as lines of a documentation comment: a line each of its own, blank ones and trailing space
    /// left out, and each <c>@</c> written <c>\@</c>, since TypeScript reads one after a space as a tag, which an editor
    /// (<c>@deprecated</c>) or a tool that compiles checks from tags (<c>@maxLength</c>) would act on. None for none.
    /// </summary>
    public static IEnumerable<string> DescriptionLines(string? description) => description is null
        ? []
        : description.Split('\n').Select(line => line.TrimEnd().Replace("@", "\\@", StringComparison.Ordinal)).Where(line => line.Length > 0);

    /// <summary>
    /// A header line broken between words to fit 120 columns with its <c>// </c>; a list item's continuation lines are indented
    /// under its text.
    /// </summary>
    public static IEnumerable<string> Wrapped(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        const int width = 120 - 3;
        var indent = line.StartsWith("- ", StringComparison.Ordinal) ? "  " : "";
        var current = new StringBuilder();
        foreach (var word in line.Split(' '))
        {
            if (current.Length > 0 && current.Length + 1 + word.Length > width)
            {
                yield return current.ToString();
                current.Clear().Append(indent);
            }

            if (current.Length > 0 && current.ToString() != indent)
                current.Append(' ');
            current.Append(word);
        }

        yield return current.ToString();
    }

    /// <summary>Text made safe inside a comment: neither a <c>*/</c> nor a line break ends it early.</summary>
    public static string Comment(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Replace("*/", "*\\/", StringComparison.Ordinal)
            .Replace("\r", " ", StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Replace("\u2028", " ", StringComparison.Ordinal)
            .Replace("\u2029", " ", StringComparison.Ordinal);
    }

    /// <summary>A property key: as it is when it is an identifier, otherwise a quoted string. A reserved word is a valid key.</summary>
    public static string Key(string name) => IrIdentifiers.IsIdentifier(name) ? name : DoubleQuoted(name);

    /// <summary>A string literal in double quotes.</summary>
    public static string DoubleQuoted(string text) => "\"" + Escaped(text) + "\"";

    /// <summary>A string literal in single quotes.</summary>
    public static string SingleQuoted(string text) => "'" + Escaped(text).Replace("'", "\\'", StringComparison.Ordinal) + "'";

    /// <summary>A string's characters escaped as in JSON, which is valid inside a TypeScript string literal of either quote.</summary>
    private static string Escaped(string text) => JsonEncodedText.Encode(text, JavaScriptEncoder.UnsafeRelaxedJsonEscaping).ToString();
}
