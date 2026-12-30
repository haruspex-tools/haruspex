using Haruspex.Diagnostics;

namespace Haruspex.SqlServer.Model;

/// <summary>An element of a package that isn't among the statements of a <see cref="KeptSource"/>: of a kind haruspex doesn't read, or one the package leaves a name out of.</summary>
/// <param name="Type">Its type, as the package names it.</param>
/// <param name="At">Where it is.</param>
public sealed record UnkeptElement(string Type, SourceLocation At);
