namespace Haruspex.Ir;

/// <summary>
/// A CLR user-defined type's definition (0.48): the assembly and class its values come from (<c>CREATE TYPE … EXTERNAL NAME
/// assembly.[class]</c>), so that a parameter of it in two documents can be shown to take the same values. The assembly itself is
/// held in <see cref="IrDocument.Assemblies"/> by its name, when the source has its bytes.
/// Why: docs/decisions/0170-the-ir-carries-an-xml-schema-collection-s-and-a-clr-type-s-definition.md.
/// </summary>
/// <param name="Schema">The schema it is defined in, as the database names it.</param>
/// <param name="Name">Its name within its schema, as the database names it.</param>
/// <param name="Assembly">The name of the assembly its class is in, as the database names it.</param>
/// <param name="Class">Its class, with its namespace, as <c>EXTERNAL NAME</c> gives it.</param>
/// <param name="At">Where it is created, as <c>path:line:column</c> relative to the source root.</param>
public sealed record IrClrType(string Schema, string Name, string Assembly, string Class, string At)
{
    /// <summary>Its name as the database writes it: the schema and the name, each in brackets (<c>[geo].[point]</c>).</summary>
    public string Bracketed => IrSqlNames.Bracketed(Schema, Name);
}
