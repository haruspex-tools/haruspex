namespace Haruspex.Ir;

/// <summary>One schema document of a collection (0.48): the namespace it defines, and the SHA-256 of its canonical form.</summary>
/// <param name="TargetNamespace">Its <c>targetNamespace</c>, empty when it has none.</param>
/// <param name="Sha256">The SHA-256 of its canonical form's UTF-8 bytes, in lower-case hexadecimal.</param>
public sealed record IrXmlSchema(string TargetNamespace, string Sha256);
