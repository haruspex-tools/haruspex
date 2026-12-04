using Haruspex.Collections;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources;

namespace Haruspex.Tests.Sources;

/// <summary>
/// The canonical form of an xml schema collection's schema documents (<see cref="XmlSchemaCanonicalForm"/>), whose digests the IR
/// holds (0.48): what it leaves out gives two spellings one digest, and anything it keeps that differs gives two. Equal digests must
/// mean equal collections on the server, so the form leaves out only what XML Schema gives no meaning. Why:
/// docs/decisions/0170-the-ir-carries-an-xml-schema-collection-s-and-a-clr-type-s-definition.md.
/// </summary>
public class XmlSchemaCanonicalFormTests
{
    private const string Order = """<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:o" xmlns="urn:o" elementFormDefault="qualified"><xs:element name="order"><xs:complexType><xs:sequence><xs:element name="qty" type="xs:int"/><xs:element name="note" type="xs:string" minOccurs="0"/></xs:sequence><xs:attribute name="channel" type="xs:string"/></xs:complexType></xs:element></xs:schema>""";

    private const string Notes = """<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:n"><xs:element name="memo" type="xs:string"/></xs:schema>""";

    private static EquatableArray<XmlSchemaDocument> Of(params string[] texts) =>
        XmlSchemaCanonicalForm.Digests(texts) ?? throw new InvalidOperationException("No canonical form.");

    public static TheoryData<string, string> Unchanged { get; } = new()
    {
        { "an XML declaration", "<?xml version=\"1.0\" encoding=\"UTF-16\"?>" + Order },
        { "a comment", Order.Replace("<xs:element name=\"order\">", "<!-- the order --><xs:element name=\"order\">", StringComparison.Ordinal) },
        { "a processing instruction", Order.Replace("<xs:sequence>", "<xs:sequence><?editor fold?>", StringComparison.Ordinal) },
        { "whitespace between elements", Order.Replace("><", ">\n  <", StringComparison.Ordinal) },
        { "attributes in another order", Order.Replace("""<xs:element name="qty" type="xs:int"/>""", """<xs:element type="xs:int" name="qty"/>""", StringComparison.Ordinal) },
        { "a namespace declaration in another order", Order.Replace("""xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:o" xmlns="urn:o" """, """xmlns="urn:o" targetNamespace="urn:o" xmlns:xs="http://www.w3.org/2001/XMLSchema" """, StringComparison.Ordinal) },
        { "single quotes", Order.Replace("\"", "'", StringComparison.Ordinal) },
        { "an empty element written in two tags", Order.Replace("""<xs:element name="qty" type="xs:int"/>""", """<xs:element name="qty" type="xs:int"></xs:element>""", StringComparison.Ordinal) },
        { "a character reference for a character", Order.Replace("name=\"qty\"", "name=\"q&#x74;y\"", StringComparison.Ordinal) },
    };

    [Theory]
    [MemberData(nameof(Unchanged))]
    public void What_xml_schema_gives_no_meaning_digests_alike(string what, string spelt)
    {
        Assert.NotNull(what);
        Assert.Equal(Of(Order), Of(spelt));
    }

    [Fact]
    public void Documentation_written_as_text_or_in_a_cdata_section_digests_alike() =>
        Assert.Equal(
            Of(Order.Replace("<xs:element name=\"order\">", "<xs:element name=\"order\"><xs:annotation><xs:documentation>a &lt;b&gt; c</xs:documentation></xs:annotation>", StringComparison.Ordinal)),
            Of(Order.Replace("<xs:element name=\"order\">", "<xs:element name=\"order\"><xs:annotation><xs:documentation><![CDATA[a <b> c]]></xs:documentation></xs:annotation>", StringComparison.Ordinal)));

    [Fact]
    public void Schemas_in_one_text_or_added_one_by_one_digest_alike()
    {
        // As CREATE … AS N'<a/><b/>' and CREATE … AS N'<a/>' then ALTER … ADD N'<b/>' give them; observed alike on the server, which
        // gives both the same XML_SCHEMA_NAMESPACE (decision 0170).
        Assert.Equal(Of(Order + Notes), Of(Order, Notes));
        Assert.Equal([new XmlSchemaDocument("urn:o", Of(Order)[0].Sha256), new XmlSchemaDocument("urn:n", Of(Notes)[0].Sha256)], Of(Order, Notes));
    }

    public static TheoryData<string, string> Changed { get; } = new()
    {
        { "a prefix", Order.Replace("xs:", "xsd:", StringComparison.Ordinal).Replace("xmlns:xs=", "xmlns:xsd=", StringComparison.Ordinal) },
        { "an attribute's value", Order.Replace("type=\"xs:int\"", "type=\"xs:byte\"", StringComparison.Ordinal) },
        { "elements in another order", Order.Replace("""<xs:element name="qty" type="xs:int"/><xs:element name="note" type="xs:string" minOccurs="0"/>""", """<xs:element name="note" type="xs:string" minOccurs="0"/><xs:element name="qty" type="xs:int"/>""", StringComparison.Ordinal) },
        { "a default", Order.Replace("""<xs:attribute name="channel" type="xs:string"/>""", """<xs:attribute name="channel" type="xs:string" default="web"/>""", StringComparison.Ordinal) },
        { "a namespace declared on another element", Order.Replace(" xmlns=\"urn:o\"", "", StringComparison.Ordinal).Replace("<xs:element name=\"order\">", "<xs:element name=\"order\" xmlns=\"urn:o\">", StringComparison.Ordinal) },
        { "spaces inside an attribute's value", Order.Replace("name=\"note\"", "name=\" note\"", StringComparison.Ordinal) },
        { "documentation's text", Order.Replace("<xs:element name=\"order\">", "<xs:element name=\"order\"><xs:annotation><xs:documentation>An order.</xs:documentation></xs:annotation>", StringComparison.Ordinal) },
        { "a target namespace", Order.Replace("targetNamespace=\"urn:o\" xmlns=\"urn:o\"", "targetNamespace=\"urn:p\" xmlns=\"urn:p\"", StringComparison.Ordinal) },
    };

    [Theory]
    [MemberData(nameof(Changed))]
    public void Anything_else_that_differs_digests_apart(string what, string spelt)
    {
        Assert.NotNull(what);
        Assert.NotEqual(Of(Order), Of(spelt));
    }

    /// <summary>The order schema with a default for its attribute, spelt as given.</summary>
    private static string Defaulted(string value) =>
        Order.Replace("""<xs:attribute name="channel" type="xs:string"/>""", $"""<xs:attribute name="channel" type="xs:string" default="{value}"/>""", StringComparison.Ordinal);

    [Theory]
    [InlineData("a\nb")]
    [InlineData("a\tb")]
    [InlineData("a\r\nb")]
    public void A_line_break_or_tab_written_in_an_attribute_s_value_digests_as_the_space_xml_reads(string value) =>
        // XML reads each as a space (attribute-value normalisation); observed for a line feed and a tab: the server takes the same
        // documents for both.
        Assert.Equal(Of(Defaulted("a b")), Of(Defaulted(value)));

    [Theory]
    [InlineData("a&#xA;b")]
    [InlineData("a&#x9;b")]
    [InlineData("a&#xD;b")]
    public void A_line_break_or_tab_given_by_a_character_reference_digests_apart_from_a_space(string value) =>
        // A character reference survives normalisation, so the value holds the character itself. Observed: the server holds a
        // default of "a&#xA;b" and one of "a b" as two collections (their XML_SCHEMA_NAMESPACE differs), which give an absent
        // attribute different values; as an enumeration's value, each refuses the other's document (6926).
        Assert.NotEqual(Of(Defaulted("a b")), Of(Defaulted(value)));

    [Fact]
    public void Schemas_in_another_order_digest_apart() =>
        Assert.NotEqual(Of(Order, Notes), Of(Notes, Order));

    [Fact]
    public void A_digest_is_the_sha_256_of_the_canonical_form_in_lower_case_hexadecimal()
    {
        var digest = Assert.Single(Of("<xs:schema xmlns:xs='http://www.w3.org/2001/XMLSchema'>\n  <xs:element  name='a' />\n</xs:schema>"));

        Assert.Equal("", digest.TargetNamespace);
        Assert.Equal(
            Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData("""<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"><xs:element name="a"></xs:element></xs:schema>"""u8)),
            digest.Sha256);
    }

    [Theory]
    [InlineData("<other/>")]
    [InlineData("text")]
    [InlineData("<xs:schema xmlns:xs=\"http://www.w3.org/2001/XMLSchema\">")]
    [InlineData("<!DOCTYPE xs:schema [<!ENTITY e \"x\">]><xs:schema xmlns:xs=\"http://www.w3.org/2001/XMLSchema\"/>")]
    public void Text_that_is_not_xml_schemas_alone_has_no_canonical_form(string text) =>
        Assert.Null(XmlSchemaCanonicalForm.Digests([text]));

    [Fact]
    public void A_collection_with_no_text_has_no_canonical_form() =>
        Assert.Null(XmlSchemaCanonicalForm.Digests([]));
}
