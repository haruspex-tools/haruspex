using Haruspex.Collections;

namespace Haruspex.Emit.Types.Model;

/// <summary>A property of an object type.</summary>
/// <param name="Key">The key, as the data names it; the printer quotes one that is not an identifier.</param>
/// <param name="Type">The type of its value when it is there.</param>
/// <param name="Optional">
/// Whether the key may be left out: <c>key?: T | undefined</c>, with <c>undefined</c> written out, as Zod's <c>.optional()</c> infers
/// it, so that the type is the same under <c>exactOptionalPropertyTypes</c>.
/// </param>
internal sealed record TypeProperty(string Key, TypeExpression Type, bool Optional = false)
{
    /// <summary>Why the field is what it is, a sentence a line (<see cref="Ir.IrFieldText"/>), written after the type's notes.</summary>
    public EquatableArray<string> Explanation { get; init; } = [];

    /// <summary>The database's description of the field or parameter, the first lines of the comment above it; null for none.</summary>
    public string? Description { get; init; }
}
