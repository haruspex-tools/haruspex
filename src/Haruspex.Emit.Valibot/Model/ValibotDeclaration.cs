using Haruspex.Collections;

namespace Haruspex.Emit.Valibot.Model;

/// <summary>
/// One schema the module declares: exported with the type inferred from it, <c>export const NameSchema = …</c> and
/// <c>export type Name</c>; or, for a shape several exported names share, unexported, <c>const name = …</c>.
/// </summary>
/// <param name="Name">The type's name, the schema's being the same with <c>Schema</c> after it; or an unexported schema's own name.</param>
/// <param name="Summary">A sentence for the reader of the generated file, written as a documentation comment above it; null for none.</param>
/// <param name="Schema">The schema.</param>
/// <param name="Exported">Whether the module exports it, with its type; a shared shape that no declared name holds is not.</param>
/// <param name="Internal">
/// Whether an unexported shape is exported after all, for the modules that import it from a shared file, marked
/// <c>@internal</c> and with no type, since it is no public name
/// (<c>docs/decisions/0075-what-several-modules-share-is-written-once-in-a-shared-file.md</c>).
/// </param>
internal sealed record ValibotDeclaration(string Name, string? Summary, ValibotExpression Schema, bool Exported = true, bool Internal = false)
{
    /// <summary>The name the module binds its schema to: <c>OrderSchema</c> for an exported type, an unexported shape's own name.</summary>
    public string Binding => Exported ? ValibotModule.SchemaOf(Name) : Name;

    /// <summary>
    /// Why the fields of a type exported as a shape another type shares are what they are, a line each, field by field: written
    /// above the export, since the shared schema's own properties can't say it for each type that shares it.
    /// </summary>
    public EquatableArray<string> Explanation { get; init; } = [];

    /// <summary>The database's description of the procedure the declaration is of (<see cref="Ir.IrObject.Description"/>), the comment's first lines; null for none.</summary>
    public string? Description { get; init; }

    /// <summary>
    /// Whether its type is what the schema takes (<c>v.InferInput</c>) rather than what it gives (<c>v.InferOutput</c>): a procedure's
    /// parameters where one is declared to hold JSON or is a vector, which a caller passes as the value and the schema turns into the
    /// text sent (<see cref="ValibotExpression.JsonSent"/>), and a table type's row with a vector column, and the parameters that send
    /// it. Elsewhere the two are the same type, and <c>v.InferOutput</c> is kept.
    /// </summary>
    public bool Input { get; init; }

    /// <summary>
    /// The cycle of two types or more it is on, named by its types, where the schema of one may spread the other properties of another
    /// (<see cref="ValibotExpression.ObjectSchema.Spread"/>) as the module loads: the declarations of one cycle are then written
    /// together, every type's other properties before the first schema. Null for any other declaration.
    /// </summary>
    public string? Cycle { get; init; }

    /// <summary>
    /// Whether it is an object with a property that refers back into its own cycle (<see cref="ValibotProperty.Recursive"/>). Its
    /// other properties are then an unexported object of their own, <c>NameFields</c> (<see cref="ValibotModule.FieldsOf"/>), its type
    /// is the type Valibot infers for that object with the recursive properties' types written out, and its schema is annotated
    /// with that type and spreads that object's entries before the recursive properties, which therefore come last.
    /// </summary>
    public bool Recursive => Exported && Schema is ValibotExpression.ObjectSchema obj && obj.Properties.Any(p => p.Recursive);
}
