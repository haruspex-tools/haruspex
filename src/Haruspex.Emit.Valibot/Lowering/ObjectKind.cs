using Haruspex.Collections;
using Haruspex.Emit.Valibot.Model;

namespace Haruspex.Emit.Valibot.Lowering;

/// <summary>How a named type's object treats a key it doesn't list, and whether its schema refers to itself.</summary>
/// <param name="Strict">Whether such a key fails parsing (<c>v.strictObject</c>).</param>
/// <param name="Loose">Whether it is kept (<c>v.looseObject</c>).</param>
/// <param name="Cycle">The types of its cycle in ordinal order, empty for a type on none.</param>
/// <param name="RecursiveKeys">The keys of its fields that refer back into its cycle in ordinal order; none for a type on none.</param>
/// <param name="UnionKeys">
/// Those of <paramref name="RecursiveKeys"/> whose field holds a union of two object types or more, which tells its variants apart
/// (<see cref="TypeLowering"/>): a copy of the object reads such a field's schema from this one's entries, since to write it again
/// would write the copy again inside it, without end.
/// </param>
internal sealed record ObjectKind(bool Strict, bool Loose, EquatableArray<string> Cycle, EquatableArray<string> RecursiveKeys, EquatableArray<string> UnionKeys)
{
    /// <summary>Whether its schema refers to itself, so that it is declared with its fields apart (<see cref="ValibotDeclaration.Recursive"/>).</summary>
    public bool Recursive => RecursiveKeys.Count > 0;
}
