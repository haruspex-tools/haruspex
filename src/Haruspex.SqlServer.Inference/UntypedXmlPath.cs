using System.Text.RegularExpressions;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// The path of an XML method over an instance without a schema collection, where it is of a closed list of forms: names, <c>*</c> and a last <c>text()</c> or attribute, joined by <c>/</c> or
/// <c>//</c>, each with nothing or one whole number in brackets, and perhaps parentheses with a number after them round the start (<c>(/a/b)[1]/c[1]</c>); <c>/</c> and <c>.</c> too. SQL Server
/// takes each of them, but for what its method makes of the nodes (observed: <c>XmlMethodCallObservationTests</c>).
/// </summary>
/// <remarks>
/// A step without a number may give several nodes. An attribute is one node of its element, so it is read only where that is one: a path that may give an attribute of several elements, or
/// that has <c>//</c> before steps that all have a number, isn't read. Nor is one with a prefix, a function, a comparison, an axis, a comment or a prolog.
/// The number has up to 28 digits, more being refused (2342), and the space round the path is XML's own: a space, a tab or the end of a line (2333 or 2222 for any other).
/// </remarks>
internal static partial class UntypedXmlPath
{
    private const string Name = @"[A-Za-z_][A-Za-z0-9_.\-]*";
    private const string Number = @"(?: ?\[[0-9]{1,28}\])";
    private const string Step = $@"(?:{Name}|\*)(?![(:A-Za-z0-9_.\-]){Number}?";
    private const string Last = $@"(?:text\(\)|@(?:{Name}|\*)(?![:A-Za-z0-9_.\-])){Number}?";
    private const string Relative = $@"(?:{Step}(?://?{Step})*(?://?{Last})?|text\(\){Number}?)";
    private const string Space = @"[ \t\r\n]*";
    private const string Path = $@"(?://?{Relative}|//{Last}|{Relative})";

    /// <summary>How many nodes the path <paramref name="text"/> may give.</summary>
    /// <param name="text">The path, as the method is given it.</param>
    public static XmlPathNodes Nodes(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (Form().Match(text) is not { Success: true } match)
            return XmlPathNodes.Unread;

        // What parentheses with a number after them give is one node, so only the steps after them count.
        var steps = match.Groups["path"].Success ? match.Groups["path"].Value : match.Groups["rest"].Value;
        var several = Steps().Matches(steps).Any(s => !s.Value.StartsWith('@') && !s.Value.EndsWith(']'));
        if (steps.Contains("@*", StringComparison.Ordinal))
            return XmlPathNodes.Unread;
        if (steps.Contains("//", StringComparison.Ordinal) && !several)
            return XmlPathNodes.Unread;
        if (steps.Contains('@', StringComparison.Ordinal))
            return several || steps.Contains("//", StringComparison.Ordinal) ? XmlPathNodes.Unread : XmlPathNodes.One;
        return several ? XmlPathNodes.Several : XmlPathNodes.One;
    }

    /// <summary>Whether the path <paramref name="text"/>, of a form read here, may end in an attribute, which <c>query()</c> can't give by itself (2396).</summary>
    /// <param name="text">The path.</param>
    public static bool HasAttribute(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Contains('@', StringComparison.Ordinal);
    }

    [GeneratedRegex($@"^{Space}(?:[./]|\({Path}\){Number}(?<rest>(?://?{Step})*(?://?{Last})?)|(?<path>{Path})){Space}\z", RegexOptions.CultureInvariant)]
    private static partial Regex Form();

    [GeneratedRegex(@"[^/]+", RegexOptions.CultureInvariant)]
    private static partial Regex Steps();
}
