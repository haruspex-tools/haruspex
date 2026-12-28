using Haruspex.Diagnostics;

namespace Haruspex.SqlServer.Model;

/// <summary>
/// A name written as neither of two that are declared, but as either in another case, where the collation may take one for the other in some case
/// (<see cref="NameComparison.MayMeet"/>): <c>Cafe</c> beside <c>cafe</c> and <c>Café</c>. SQL Server may take it for either, and which isn't followed, so what either
/// stands for isn't known (docs/decisions/0265-a-name-that-may-be-another-s-in-another-case-is-unknown.md).
/// </summary>
/// <param name="Written">The name as written.</param>
/// <param name="One">What it is in another case.</param>
/// <param name="Other">What it may be instead.</param>
/// <param name="Collation">What compares the names (<see cref="NameComparison.Describe"/>).</param>
/// <param name="At">Where it is written; null where the reader knows.</param>
public sealed record Respelling(string Written, string One, string Other, string Collation, SourceLocation? At)
{
    /// <summary>Why neither is known, and what to do, in a sentence or two.</summary>
    public string Why =>
        $"{(At is { } at ? $"{Written}, written at {at}," : Written)} is neither {One} nor {Other} as created, and {Collation} may take it for either. Write each name exactly as it was created.";
}
