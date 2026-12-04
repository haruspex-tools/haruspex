using Haruspex.Diagnostics;

namespace Haruspex.SqlServer.Model;

/// <summary>
/// A .NET assembly the database holds (<c>CREATE ASSEMBLY</c>): what a CLR type's values come from. An assembly is the database's,
/// not a schema's, so its name has one part. Why the model reads it:
/// docs/decisions/0170-the-ir-carries-an-xml-schema-collection-s-and-a-clr-type-s-definition.md.
/// </summary>
/// <param name="Name">Its name in the database.</param>
/// <param name="Span">Where it is created.</param>
/// <param name="Definition">
/// What it is, from its bytes; null when the source doesn't hold them (it is created from a file, or altered after it is
/// created), or holds what can't be read as an assembly of that name, so that nothing says it is unchanged.
/// </param>
public sealed record ClrAssembly(string Name, SourceSpan Span, ClrAssemblyDefinition? Definition);
