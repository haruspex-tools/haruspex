using Haruspex.Collections;
using Haruspex.Ir;

namespace Haruspex.Emit.JsonSchema.Planning;

/// <summary>
/// What the document defines and in what order, decided before any schema is built: the first of the emitter's three stages
/// (<see cref="JsonSchemaPlanner"/>). A stage's output, handed to the next once: nothing compares two plans.
/// </summary>
/// <param name="document">The document emitted.</param>
/// <param name="options">The emitter's settings.</param>
/// <param name="entries">The definitions, in order.</param>
internal sealed class JsonSchemaPlan(IrDocument document, JsonSchemaOptions options, EquatableArray<JsonSchemaPlanEntry> entries)
{
    /// <summary>The document emitted.</summary>
    public IrDocument Document { get; } = document;

    /// <summary>Its named types as a graph, which the lowering asks about cycles.</summary>
    public IrTypeGraph Graph => field ??= IrTypeGraph.Of(Document);

    /// <summary>The emitter's settings.</summary>
    public JsonSchemaOptions Options { get; } = options;

    /// <summary>The definitions, in order.</summary>
    public EquatableArray<JsonSchemaPlanEntry> Entries { get; } = entries;

    /// <summary>
    /// The named types a parameter's inferred JSON reaches (0.49): what a caller sends, where a key no read of the body names is
    /// lost, so a closed one forbids a key it doesn't list whatever the objects setting says
    /// (docs/decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md, after decision 0009).
    /// </summary>
    public IReadOnlySet<string> InferredTypes => field ??= Graph.ReachableFrom(Document.Objects.SelectMany(o => o.Parameters).Select(p => p.InferredContent).OfType<IrType>());

    /// <summary>
    /// The named types the JSON of a parameter of the <c>json</c> type reaches, declared or inferred: what a caller sends as that type's
    /// text, which rewrites a number written with an exponent
    /// (docs/decisions/0195-a-json-parameter-s-numbers-are-checked-as-the-json-type-keeps-them.md).
    /// </summary>
    public IReadOnlySet<string> JsonTypeContents => field ??= Graph.ReachableFrom(Document.Objects.SelectMany(o => o.Parameters).Where(p => p.IsJsonType).Select(p => p.JsonContent).OfType<IrType>());
}
