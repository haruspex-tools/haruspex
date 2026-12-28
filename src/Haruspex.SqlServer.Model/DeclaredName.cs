using Haruspex.Diagnostics;

namespace Haruspex.SqlServer.Model;

/// <summary>The name a <c>CREATE TABLE</c> gives a <c>CHECK</c> or a <c>DEFAULT</c>.</summary>
/// <param name="Name">The name.</param>
/// <param name="At">Where the constraint is written; null in a package, which doesn't say.</param>
public sealed record DeclaredName(string Name, SourceLocation? At = null);
