using System.Globalization;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// The names of the columns <c>FOR XML EXPLICIT</c> takes after its <c>Tag</c> and <c>Parent</c>, a column at a time: <c>element!tag</c>, then an attribute's name and a directive
/// where they are wanted, <c>[item!1!id!element]</c>. The element's and the attribute's names can be any, and a tag has one element (observed: <c>An_explicit_document_s_columns_name_an_element_and_a_tag</c>).
/// </summary>
public sealed class ExplicitNames
{
    /// <summary>The longest number read here: the server takes longer ones, but which it takes for 0 isn't known.</summary>
    private const int Digits = 9;

    private static readonly string[] Directives = ["element", "elementxsinil", "xml", "hide", "cdata", "xmltext", "id", "idref", "idrefs", "nmtoken", "nmtokens"];

    private readonly Dictionary<int, string> elements = [];

    /// <summary>The tags with an <c>xmltext</c>, of which each has one (6827).</summary>
    private readonly HashSet<int> texts = [];

    /// <summary>Takes the next column's name, and says what the server makes of it. Once it refuses one, or it isn't known, the rest mean nothing.</summary>
    /// <param name="name">The name, null for a column without one.</param>
    public ExplicitName Add(string? name)
    {
        if (name is null)
            return ExplicitName.NoTag;
        if (!name.All(char.IsAscii))
            return ExplicitName.Unknown;
        var parts = name.Split('!');
        if (parts.Length == 1 || !parts[1].All(char.IsAsciiDigit))
            return ExplicitName.NoTag;

        // A directive is read before the element's name and the tag's number are.
        var directive = parts.Length > 3 ? parts[3] : null;
        if (directive is not null && !Directives.Contains(directive, StringComparer.OrdinalIgnoreCase))
            return ExplicitName.NoDirective;
        if (parts.Length > 4 || parts[1].Length > Digits)
            return ExplicitName.Unknown;
        if (parts[0].Length == 0 || parts[1].All(c => c == '0'))
            return ExplicitName.NoTag;

        var tag = int.Parse(parts[1], CultureInfo.InvariantCulture);
        if (elements.TryGetValue(tag, out var element) && element != parts[0])
            return ExplicitName.OtherElement;
        elements[tag] = parts[0];

        // The server takes cdata with some types alone (6843).
        return Is("cdata") || (Is("xmltext") && !texts.Add(tag)) ? ExplicitName.Unknown : ExplicitName.Taken;

        bool Is(string one) => one.Equals(directive, StringComparison.OrdinalIgnoreCase);
    }
}
