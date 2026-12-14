using Haruspex.Collections;

namespace Haruspex.Ir;

/// <summary>
/// An assembly a CLR type's class is in, or that one references, as the source holds it (0.48). Its bytes decide everything its
/// code does, so a document holds every assembly a CLR type's values come from, or not the type. Why:
/// docs/decisions/0170-the-ir-carries-an-xml-schema-collection-s-and-a-clr-type-s-definition.md.
/// </summary>
/// <param name="Version">Its version, as its own metadata gives it (<c>1.0.0.0</c>), which says what changed and decides nothing.</param>
/// <param name="Sha256">The SHA-256 of its bytes, in lower-case hexadecimal.</param>
/// <param name="PermissionSet">What the server lets its code do.</param>
/// <param name="References">
/// The names of the assemblies its metadata references, sorted, but for those SQL Server itself provides: each a key of
/// <see cref="IrDocument.Assemblies"/>.
/// </param>
/// <param name="At">Where it is created, as <c>path:line:column</c> relative to the source root.</param>
public sealed record IrAssembly(string Version, string Sha256, IrPermissionSet PermissionSet, EquatableArray<string> References, string At)
{
    /// <summary>Whether it is what <paramref name="other"/> is: the same bytes and permission set, wherever each is created.</summary>
    /// <param name="other">The other assembly.</param>
    public bool Defines(IrAssembly other) => other is not null && this with { At = other.At } == other;
}
