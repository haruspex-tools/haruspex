using System.Text;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// The parts of an object's name given to a system procedure as a string, split as <c>PARSENAME</c> splits it, which is what
/// <c>sp_rename</c> and <c>sp_changeobjectowner</c> call (observed: Parsename_splits_a_name_as_the_reader_does).
/// </summary>
/// <remarks>
/// It isn't T-SQL's grammar: a part needs no brackets whatever it holds (<c>dbo.plant.first name</c>, <c>dbo.order</c>), and spaces and
/// comment marks are part of the name. Only a full stop ends a part, unless brackets or double quotes hold the whole of it.
/// </remarks>
internal static class ObjectNameText
{
    /// <summary>The most characters a part may have, as a <c>sysname</c>.</summary>
    private const int LongestPart = 128;

    /// <summary>The most parts a name has: a server, a database, a schema and an object.</summary>
    private const int MostParts = 4;

    /// <summary>
    /// The parts, as written from the first that isn't empty: one to four, the last never null, and a part left empty (<c>db..plant</c>)
    /// null. Null for a string <c>PARSENAME</c> gives no last part of, which either procedure refuses (15253).
    /// </summary>
    /// <param name="text">The string.</param>
    public static IReadOnlyList<string?>? Parts(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var parts = new List<string?>();
        for (var at = 0; ; at++)
        {
            if (parts.Count == MostParts || Part(text, ref at) is not { Length: <= LongestPart } part)
                return null;
            parts.Add(part.Length == 0 ? null : part);
            if (at == text.Length)
                break;
        }

        return parts[^1] is null ? null : [.. parts.SkipWhile(p => p is null)];
    }

    /// <summary>
    /// The part that starts at <paramref name="at"/>, which is left at the full stop or the end after it; null where a quotation mark or
    /// a bracket stands anywhere but around the whole part.
    /// </summary>
    private static string? Part(string text, ref int at)
    {
        if (at < text.Length && text[at] is '[' or '"')
            return Quoted(text, ref at);
        var end = text.IndexOf('.', at) is >= 0 and var stop ? stop : text.Length;
        var part = text[at..end];
        at = end;
        return part.AsSpan().ContainsAny("[]\"") ? null : part;
    }

    /// <summary>A part in brackets or double quotes, the closing one doubled where it is a character of the name; null when nothing closes it, or more follows.</summary>
    private static string? Quoted(string text, ref int at)
    {
        var closing = text[at] == '[' ? ']' : '"';
        var part = new StringBuilder();
        for (at++; at < text.Length; at++)
        {
            if (text[at] != closing)
            {
                part.Append(text[at]);
                continue;
            }

            at++;
            if (at == text.Length || text[at] == '.')
                return part.ToString();
            if (text[at] != closing)
                return null;
            part.Append(closing);
        }

        return null;
    }
}
