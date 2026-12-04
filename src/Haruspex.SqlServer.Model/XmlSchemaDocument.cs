namespace Haruspex.SqlServer.Model;

/// <summary>
/// One schema document of an XML schema collection, a top-level <c>xs:schema</c>, as the digest of its canonical form: what the IR
/// holds of a collection, so that two can be compared without their text. Why:
/// docs/decisions/0170-the-ir-carries-an-xml-schema-collection-s-and-a-clr-type-s-definition.md.
/// </summary>
/// <param name="TargetNamespace">Its <c>targetNamespace</c>, empty when it has none.</param>
/// <param name="Sha256">The SHA-256 of its canonical form's UTF-8 bytes, in lower-case hexadecimal.</param>
public sealed record XmlSchemaDocument(string TargetNamespace, string Sha256);
