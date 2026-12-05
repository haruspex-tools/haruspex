using Haruspex.Emit.JsonSchema.Model;
using Haruspex.Ir;

namespace Haruspex.Emit.JsonSchema.Lowering;

/// <summary>
/// The claims a person made rather than inference (<see cref="IrDocument.Overrides"/>), as notes at their places: what the
/// database proves and what a person asserts stay distinguishable in the schema, as they are in the IR. A claim may be the config
/// file's or the SQL's (<c>haruspex.jsonSchema</c>, <c>haruspex.results</c>), which the IR doesn't tell apart, so the note names
/// neither (docs/decisions/0152-a-procedure-s-results-may-be-declared-in-the-sql.md).
/// </summary>
internal sealed class DeclaredClaims(IrDocument document)
{
    private readonly ILookup<(string Object, string Path), IrOverride> byPlace =
        document.Overrides.ToLookup(o => (o.Object, o.Path));

    /// <summary>
    /// A note for each claim declared at <paramref name="place"/>, with the reason the file gives as it gives it, ending in one full
    /// stop: none is added after a reason that already ends a sentence.
    /// </summary>
    public IEnumerable<SchemaNote> At(Place? place) =>
        place is null
            ? []
            : byPlace[(place.Object, place.Path)].Select(o =>
                new SchemaNote(Sentence($"Declared, not inferred ({IrWireNames.Of(o.Setting)}{(o.Via is { } via ? $", through {via}" : "")}){(o.Why is { } why ? ": " + why : "")}")));

    private static string Sentence(string text) => text.EndsWith('.') || text.EndsWith('?') || text.EndsWith('!') ? text : text + ".";
}
