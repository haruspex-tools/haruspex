using Haruspex.Collections;

namespace Haruspex.Ir;

/// <summary>
/// An <c>xml</c> schema collection's definition (0.48): its schema documents, each as the digest of a canonical form, so that a
/// parameter of <c>xml(collection)</c> in two documents can be shown to take the same documents without the database at hand.
/// </summary>
/// <remarks>
/// Equal definitions are equal collections on the server: the canonical form leaves out only what XML Schema gives no meaning
/// (comments, the XML declaration, whitespace between elements, the order of an element's attributes, how its text is escaped),
/// and keeps everything else, prefixes and element order included. So two spellings of one collection may be held apart, which
/// is sound, but two collections are never held alike. Why: docs/decisions/0170-the-ir-carries-an-xml-schema-collection-s-and-a-clr-type-s-definition.md.
/// </remarks>
/// <param name="Schema">The schema it is defined in, as the database names it.</param>
/// <param name="Name">Its name within its schema, as the database names it.</param>
/// <param name="Schemas">
/// Its schema documents, each a top-level <c>xs:schema</c>, in the order they were given: those it was created with, then each
/// <c>ALTER XML SCHEMA COLLECTION … ADD</c> gave it.
/// </param>
/// <param name="At">Where it is created, as <c>path:line:column</c> relative to the source root.</param>
#pragma warning disable CA1711 // SQL Server's name for the object, which is no .NET collection.
public sealed record IrXmlSchemaCollection(string Schema, string Name, EquatableArray<IrXmlSchema> Schemas, string At)
#pragma warning restore CA1711
{
    /// <summary>Its name as the database writes it: the schema and the name, each in brackets (<c>[shop].[order_schema]</c>).</summary>
    public string Bracketed => IrSqlNames.Bracketed(Schema, Name);

    /// <summary>Whether it defines what <paramref name="other"/> does: the same schema documents in the same order, wherever each is defined.</summary>
    /// <param name="other">The other definition.</param>
    public bool Defines(IrXmlSchemaCollection other) => other is not null && Schemas == other.Schemas;

    /// <summary>
    /// Whether <paramref name="other"/> holds every schema document this one does, in the same order, and more after them: what an
    /// <c>ALTER XML SCHEMA COLLECTION … ADD</c> makes of it.
    /// </summary>
    /// <param name="other">The other definition.</param>
    public bool IsAddedToBy(IrXmlSchemaCollection other) =>
        other is not null && other.Schemas.Count > Schemas.Count && other.Schemas.Take(Schemas.Count).SequenceEqual(Schemas);
}
