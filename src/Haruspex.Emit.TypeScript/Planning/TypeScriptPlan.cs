using Haruspex.Collections;
using Haruspex.Ir;

namespace Haruspex.Emit.TypeScript.Planning;

/// <summary>
/// What a module declares, in what order and under what names, decided before any schema is built: the first of the
/// emitter's three stages (<see cref="TypeScriptPlanner.Plan"/>). A stage's output, handed to the next once: nothing compares two plans.
/// </summary>
/// <param name="document">The document emitted.</param>
/// <param name="graph">Its named types as a graph, which the later stages ask about cycles.</param>
/// <param name="options">The emitter's settings, which the plan carries to the later stages and never reads.</param>
/// <param name="imports">The application's schemas the module imports, by module, each module's names sorted.</param>
/// <param name="usesJsonText">Whether any value is JSON text of known content, which needs the module's helper.</param>
/// <param name="entries">The schemas declared, in order.</param>
/// <typeparam name="TOptions">The emitter's settings.</typeparam>
internal sealed class TypeScriptPlan<TOptions>(
    IrDocument document,
    IrTypeGraph graph,
    TOptions options,
    EquatableArray<TypeScriptImport> imports,
    bool usesJsonText,
    EquatableArray<TypeScriptPlanEntry> entries)
{
    /// <summary>The document emitted.</summary>
    public IrDocument Document { get; } = document;

    /// <summary>Its named types as a graph, which the later stages ask about cycles.</summary>
    public IrTypeGraph Graph { get; } = graph;

    /// <summary>The emitter's settings.</summary>
    public TOptions Options { get; } = options;

    /// <summary>The application's schemas the module imports, by module, each module's names sorted.</summary>
    public EquatableArray<TypeScriptImport> Imports { get; } = imports;

    /// <summary>Whether any value is JSON text of known content, which needs the module's helper.</summary>
    public bool UsesJsonText { get; } = usesJsonText;

    /// <summary>The schemas declared, in order.</summary>
    public EquatableArray<TypeScriptPlanEntry> Entries { get; } = entries;

    /// <summary>
    /// The named types a parameter's inferred JSON reaches (0.49): what a caller sends, where a key no read of the body names is
    /// lost, so a closed one refuses a key it doesn't list whatever the objects setting says
    /// (docs/decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md, after decision 0009).
    /// </summary>
    public IReadOnlySet<string> InferredTypes => field ??= Graph.ReachableFrom(Document.Objects.SelectMany(o => o.Parameters).Select(p => p.InferredContent).OfType<IrType>());

    /// <summary>
    /// The named types only a parameter's declared JSON reaches: what a caller sends, and nothing a result or an inferred parameter
    /// shares, so a declared bound on a number in one is checked exactly on the caller's double. A type a result reaches too is
    /// read by <c>JSON.parse</c> there, where only the bound at the nearest double is sound
    /// (docs/decisions/0189-a-declared-parameter-s-bounds-are-checked-before-it-is-sent.md).
    /// </summary>
    public IReadOnlySet<string> DeclaredOnlyTypes => field ??= DeclaredOnly();

    private HashSet<string> DeclaredOnly()
    {
        var parameters = Document.Objects.SelectMany(o => o.Parameters).ToList();
        var elsewhere = Graph.ReachableFrom(Document.Objects.SelectMany(o => o.Results?.Select(r => r.Type) ?? []))
            .Concat(InferredTypes)
            .Concat(Graph.ReachableFrom(parameters.Where(p => p.Content is null).Select(p => p.Type)))
            .ToHashSet(StringComparer.Ordinal);
        return [.. Graph.ReachableFrom(parameters.Select(p => p.Content).OfType<IrType>()).Where(name => !elsewhere.Contains(name))];
    }
}
