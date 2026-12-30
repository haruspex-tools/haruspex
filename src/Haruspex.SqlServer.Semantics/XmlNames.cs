namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// Which names SQL Server takes for the elements and attributes a <c>FOR XML</c> writes: the row's, the root's and those in a
/// <c>PATH</c>'s columns (observed: <c>A_row_s_or_a_root_s_name_is_an_xml_name</c>, <c>A_path_is_refused_for_the_first_of_its_steps_that_is_none</c>).
/// </summary>
/// <param name="namespaces">Whether the statement has a <c>WITH XMLNAMESPACES</c>, so that a prefix may be declared.</param>
/// <param name="nil">Whether the document has <c>ELEMENTS XSINIL</c>, which declares the prefix <c>xsi</c>.</param>
public sealed class XmlNames(bool namespaces, bool nil)
{
    /// <summary>What the server makes of <paramref name="name"/>.</summary>
    /// <param name="name">The name of an element or an attribute, without the <c>@</c>.</param>
    public XmlNameKind Read(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (name == "xmlns")
            return XmlNameKind.IsXmlns;
        if (IsPlain(name))
            return XmlNameKind.Taken;

        // Which characters beyond Latin-1 XML allows isn't looked up here, nor is the middle dot, which it allows and is no letter.
        if (!name.All(char.IsAscii))
            return XmlNameKind.Unknown;
        if (!name.Contains(':', StringComparison.Ordinal))
            return XmlNameKind.None;

        // Two names with a colon between them are read, and anything else with a colon isn't: the server looks at the prefix first in some.
        if (name.Split(':') is not [var prefix, var local] || !IsPlain(prefix) || !IsPlain(local) || local == "xmlns")
            return XmlNameKind.Unknown;
        return prefix switch
        {
            "xml" => XmlNameKind.Taken,
            "xmlns" => XmlNameKind.IsXmlns,
            _ when namespaces || (nil && prefix.Equals("xsi", StringComparison.OrdinalIgnoreCase)) => XmlNameKind.Unknown,
            _ => XmlNameKind.Undeclared,
        };
    }

    private static bool IsPlain(string name)
    {
        return name.Length > 0 && (IsLetter(name[0]) || name[0] == '_') && name.All(c => IsLetter(c) || char.IsAsciiDigit(c) || c is '_' or '-' or '.');

        // The letters of Latin-1, whose × and ÷ are none.
        static bool IsLetter(char c) => char.IsAsciiLetter(c) || c is >= 'À' and <= 'ÿ' and not ('×' or '÷');
    }
}
