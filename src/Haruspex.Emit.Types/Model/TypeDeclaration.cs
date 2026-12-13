using Haruspex.Collections;

namespace Haruspex.Emit.Types.Model;

/// <summary>
/// One type the module declares: an object as an <c>interface</c>, anything else as a <c>type</c>. A shape several exported names
/// share is unexported, and each name is exported as it.
/// </summary>
/// <param name="Name">The name it is declared under.</param>
/// <param name="Summary">A sentence for the reader, above it; null for none.</param>
/// <param name="Type">The type.</param>
/// <param name="Exported">Whether the module exports it.</param>
/// <param name="Internal">
/// Whether an unexported shape is exported after all, for the modules that import it from a shared file, marked <c>@internal</c>
/// (<c>docs/decisions/0075-what-several-modules-share-is-written-once-in-a-shared-file.md</c>).
/// </param>
internal sealed record TypeDeclaration(string Name, string? Summary, TypeExpression Type, bool Exported = true, bool Internal = false)
{
    /// <summary>Why the fields of a type exported as a shape another type shares are what they are, a line each.</summary>
    public EquatableArray<string> Explanation { get; init; } = [];

    /// <summary>The database's description of the procedure the declaration is of, the comment's first lines; null for none.</summary>
    public string? Description { get; init; }
}
