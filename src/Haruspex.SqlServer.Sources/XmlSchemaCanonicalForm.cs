using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Schema;
using Haruspex.Collections;
using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// The canonical form of an XML schema collection's schema documents, and its digests (<see cref="XmlSchemaDocument"/>): what the IR
/// holds of a collection (0.48), so that equal digests are equal collections on the server, and two spellings of one collection may
/// still digest apart, which is sound and only noisy.
/// </summary>
/// <remarks>
/// <para>
/// The texts, those a collection was created with and those each <c>ALTER XML SCHEMA COLLECTION … ADD</c> gave it, are taken
/// together as one sequence of top-level <c>xs:schema</c> elements, each written in a form that leaves out only what XML and XML
/// Schema give no meaning, so it can't change what the collection accepts:
/// </para>
/// <list type="bullet">
/// <item>the XML declaration, comments and processing instructions, which carry no schema component;</item>
/// <item>whitespace-only text between elements: every XML Schema element has element-only content but <c>xs:documentation</c> and
/// <c>xs:appinfo</c>, whose content validates nothing;</item>
/// <item>the order of an element's attributes, which XML gives no meaning, sorted by namespace and then local name;</item>
/// <item>how text and attribute values are escaped (a character reference, a CDATA section, quotes), and whether an empty element
/// is written in one tag or two, which parse alike.</item>
/// </list>
/// <para>
/// It keeps everything else as written: element order, prefixes and every namespace declaration where it is made (a prefix decides
/// what a QName such as <c>type="xs:int"</c> means), attribute values after XML's normalisation of them, and all other text. Which
/// texts a schema document came from is left out too: observed, one CREATE of two schemas and a CREATE of one with an ADD of the
/// other give the same collection (<c>XML_SCHEMA_NAMESPACE</c> alike). The form is close to Canonical XML's without comments, but
/// its own, since .NET's implementation of that is in a package this repository doesn't take.
/// </para>
/// Why: docs/decisions/0170-the-ir-carries-an-xml-schema-collection-s-and-a-clr-type-s-definition.md.
/// </remarks>
internal static partial class XmlSchemaCanonicalForm
{
    /// <summary>The digest of each schema document of <paramref name="texts"/>, in order; null when there are none, or any text isn't XML schema documents alone.</summary>
    public static EquatableArray<XmlSchemaDocument>? Digests(IReadOnlyList<string> texts)
    {
        if (texts.Count == 0)
            return null;
        var settings = new XmlReaderSettings
        {
            ConformanceLevel = ConformanceLevel.Fragment,
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            IgnoreWhitespace = true,
        };
        var documents = new List<XmlSchemaDocument>();
        try
        {
            foreach (var text in texts)
            {
                using var reader = XmlReader.Create(new StringReader(Declaration().Replace(text, "", 1)), settings);
                reader.MoveToContent();
                while (!reader.EOF)
                {
                    if (reader.NodeType != XmlNodeType.Element || reader.LocalName != "schema" || reader.NamespaceURI != XmlSchema.Namespace)
                        return null;
                    var target = reader.GetAttribute("targetNamespace") ?? "";
                    var form = new StringBuilder();
                    Element(reader, form);
                    documents.Add(new XmlSchemaDocument(target, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(form.ToString())))));
                    reader.MoveToContent();
                }
            }
        }
        catch (XmlException)
        {
            return null;
        }

        return documents.Count == 0 ? null : [.. documents];
    }

    /// <summary>The element the reader is on, written in canonical form, leaving the reader after it.</summary>
    private static void Element(XmlReader reader, StringBuilder form)
    {
        var name = reader.Name;
        form.Append('<').Append(name);
        var attributes = new List<(string Namespace, string Local, string Name, string Value)>();
        if (reader.MoveToFirstAttribute())
        {
            do
            {
                attributes.Add((reader.NamespaceURI, reader.LocalName, reader.Name, reader.Value));
            }
            while (reader.MoveToNextAttribute());
            reader.MoveToElement();
        }

        foreach (var (_, _, attribute, value) in attributes.OrderBy(a => a.Namespace, StringComparer.Ordinal).ThenBy(a => a.Local, StringComparer.Ordinal))
            form.Append(' ').Append(attribute).Append("=\"").Append(Escaped(value, inAttribute: true)).Append('"');
        form.Append('>');

        if (reader.IsEmptyElement)
        {
            reader.Read();
        }
        else
        {
            reader.Read();
            var text = new StringBuilder();
            while (reader.NodeType != XmlNodeType.EndElement)
            {
                switch (reader.NodeType)
                {
                    case XmlNodeType.Element:
                        Flush(text, form);
                        Element(reader, form);
                        continue;
                    case XmlNodeType.Text or XmlNodeType.CDATA:
                        text.Append(reader.Value);
                        break;
                    case XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace:
                        // Between elements, of no meaning; inside text, the reader gives it as part of the text node.
                        break;
                    default:
                        throw new XmlException($"A schema holds a node of the kind {reader.NodeType}, which its canonical form doesn't write.");
                }

                reader.Read();
            }

            Flush(text, form);
            reader.Read();
        }

        form.Append("</").Append(name).Append('>');
    }

    /// <summary>Text read so far, written once as one run, so that text split by a CDATA section writes as it would whole.</summary>
    private static void Flush(StringBuilder text, StringBuilder form)
    {
        if (text.Length == 0)
            return;
        form.Append(Escaped(text.ToString(), inAttribute: false));
        text.Clear();
    }

    /// <summary>Text escaped as Canonical XML escapes it, so that no two values write alike.</summary>
    private static string Escaped(string value, bool inAttribute)
    {
        var escaped = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            escaped.Append(c switch
            {
                '&' => "&amp;",
                '<' => "&lt;",
                '>' when !inAttribute => "&gt;",
                '"' when inAttribute => "&quot;",
                '\t' when inAttribute => "&#x9;",
                '\n' when inAttribute => "&#xA;",
                '\r' => "&#xD;",
                _ => c.ToString(),
            });
        }

        return escaped.ToString();
    }

    /// <summary>An XML declaration at the start of a text, which a fragment may not have.</summary>
    [GeneratedRegex(@"^\s*<\?xml[^?]*\?>", RegexOptions.CultureInvariant)]
    private static partial Regex Declaration();
}
