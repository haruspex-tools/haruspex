using Haruspex.Collections;
using Haruspex.Ir;

namespace Haruspex.Emit.Valibot.Model;

/// <summary>A property of an object schema or an object argument: a key and its value's schema.</summary>
/// <param name="Key">The key, as the data names it; the printer quotes one that is not an identifier.</param>
/// <param name="Value">The value's schema.</param>
/// <param name="Recursive">
/// Whether the value refers back into the object's own cycle (a tree's children). Such a property's schema names the cycle's
/// schemas through <c>v.lazy</c>, and its type is written by hand beside the type Valibot infers for the others, since TypeScript
/// can't infer a type from a schema that refers to itself (<see cref="ValibotDeclaration.Recursive"/>).
/// </param>
internal sealed record ValibotProperty(string Key, ValibotExpression Value, bool Recursive = false)
{
    /// <summary>
    /// Whether a copy of the object reads this property's schema from the object's own entries
    /// (<see cref="ValibotExpression.LazyEntry"/>), so that the schema's annotation must name it: a recursive property that holds a
    /// union of objects, which are told apart by such copies.
    /// </summary>
    public bool Entry { get; init; }

    /// <summary>
    /// Why the field is what it is, a sentence a line (<see cref="IrFieldText"/>), written after the value's notes in
    /// the comment above the property; none when the setting asks for none.
    /// </summary>
    public EquatableArray<string> Explanation { get; init; } = [];

    /// <summary>
    /// The database's description of what the property is (<see cref="IrField.Description"/>, <see cref="IrParameter.Description"/>),
    /// written as the first lines of the comment above it; its value already ends <c>v.description(…)</c> with it (<see cref="ValibotExpression.Described"/>).
    /// Null for none.
    /// </summary>
    public string? Description { get; init; }
}
