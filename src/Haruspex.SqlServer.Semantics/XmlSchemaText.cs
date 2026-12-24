using System.Text;
using System.Text.RegularExpressions;

namespace Haruspex.SqlServer.Semantics;

/// <summary>What the server reads of an XML schema's text written without <c>N</c>.</summary>
internal static partial class XmlSchemaText
{
    /// <summary>
    /// Whether <paramref name="text"/>, written without <c>N</c>, is the schema the server reads in a database of
    /// <paramref name="collation"/>: the database's code page holds every character. Where an XML declaration names an encoding, the
    /// server reads the code page's bytes in that one (<c>é</c> as <c>й</c> under <c>windows-1251</c>), so only ASCII is, and only
    /// under an encoding known to keep it: <c>hz-gb-2312</c> reads <c>~{!!~}</c> as one character (observed:
    /// <c>A_schema_collection_written_without_n_is_the_text_the_databases_code_page_makes_of_it</c>).
    /// </summary>
    public static bool IsAsWritten(string text, string? collation)
    {
        var declarations = Declaration().Matches(text).Select(d => d.Value).Where(d => d.Contains("encoding", StringComparison.OrdinalIgnoreCase)).ToList();
        return declarations.Count == 0 ? CodePages.Holds(collation, text) : Ascii.IsValid(text) && declarations.All(d => KeepsAscii().IsMatch(d));
    }

    [GeneratedRegex(@"<\?xml\s[^>]*>", RegexOptions.CultureInvariant)]
    private static partial Regex Declaration();

    [GeneratedRegex("""\sencoding\s*=\s*["'](utf-8|us-ascii|iso-8859-[0-9]+|windows-125[0-9])["']""", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex KeepsAscii();
}
