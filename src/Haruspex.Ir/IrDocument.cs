using Haruspex.Collections;

namespace Haruspex.Ir;

/// <summary>The inferred shapes of a set of database objects.</summary>
/// <remarks>
/// Two documents are equal when the IR's JSON says the same of them: the same source, objects, named types, unknowns, overrides,
/// folds and table types, in any order where the file's order is a sort (<see cref="IrDocumentOrder"/>), with each record compared by
/// value. So a document read back from its file equals the one written, and that is the round trip the format promises.
/// </remarks>
/// <param name="Source">Where the shapes were inferred from.</param>
/// <param name="Objects">The objects typed: procedures and query files.</param>
/// <param name="Types">The named object types, referenced from <see cref="IrRef"/>.</param>
/// <param name="Unknowns">Everything that could not be typed, with the reason.</param>
public sealed record IrDocument(
    IrSource Source,
    EquatableArray<IrObject> Objects,
    IReadOnlyDictionary<string, IrObjectType> Types,
    EquatableArray<IrUnknown> Unknowns)
{
    /// <summary>
    /// The IR format's version, the one every document is written in and the only one a reader reads. The IR is versioned
    /// separately from the tool, because it is a file that other programs read: a change a reader would notice changes this.
    /// 0.46 is the format reset before haruspex's first release, read alone; a later version is labelled by content, so that a
    /// released reader goes on reading every document that uses nothing newer.
    /// Why: docs/decisions/0162-the-ir-is-reset-at-0-46-and-read-alone.md.
    /// </summary>
    public const string CurrentVersion = "0.46";

    /// <summary>
    /// The versions a reader reads: <see cref="CurrentVersion"/> alone. A document of any other is refused, with a message that says to
    /// write it again from its source. Why: docs/decisions/0162-the-ir-is-reset-at-0-46-and-read-alone.md.
    /// </summary>
    public static IReadOnlyList<string> ReadableVersions { get; } = [CurrentVersion];

    /// <summary>
    /// Whether it declares the response of an external REST endpoint: a declaration in <see cref="Endpoints"/>, or a claim that an
    /// object reads one (<see cref="IrOverrideSetting.EndpointJson"/>).
    /// </summary>
    internal bool DeclaresEndpoints => Endpoints.Count > 0 || Overrides.Any(o => o.Setting == IrOverrideSetting.EndpointJson);

    /// <summary>
    /// Whether it declares a parameter's JSON: a declaration in <see cref="Parameters"/>, a parameter's
    /// <see cref="IrParameter.Content"/>, or a claim that an object reads one (<see cref="IrOverrideSetting.ParameterJson"/>).
    /// </summary>
    internal bool DeclaresParameters =>
        Parameters.Count > 0 || Overrides.Any(o => o.Setting == IrOverrideSetting.ParameterJson) || Objects.Any(o => o.Parameters.Any(p => p.Content is not null));

    /// <summary>
    /// Whether it declares the JSON a CLR function returns: a declaration in <see cref="Functions"/>, or a claim that an object reads
    /// one (<see cref="IrOverrideSetting.FunctionJson"/>).
    /// </summary>
    internal bool DeclaresFunctions => Functions.Count > 0 || Overrides.Any(o => o.Setting == IrOverrideSetting.FunctionJson);

    /// <summary>
    /// The table types the document's table-valued parameters take, by the key a parameter names (<see cref="IrParameter.TableType"/>),
    /// the type's name as the source writes it (<c>sales.line_list</c>) (0.26). Empty when no parameter is of one.
    /// </summary>
    public EquatableMap<string, IrTableType> TableTypes { get; init; } = [];

    /// <summary>
    /// The columns the config file declares to hold JSON of a schema, each with the files it read (0.28), sorted by column. Empty
    /// when none is declared.
    /// </summary>
    public EquatableArray<IrColumnDeclaration> Columns { get; init; } = [];

    /// <summary>
    /// The external REST endpoints the config file declares a response for, each with the files it read (0.36), sorted by
    /// endpoint. Empty when none is declared.
    /// </summary>
    public EquatableArray<IrEndpointDeclaration> Endpoints { get; init; } = [];

    /// <summary>
    /// The procedures' and functions' parameters declared to hold JSON of a schema, each with the files it read (0.37), sorted by
    /// parameter. Empty when none is declared.
    /// </summary>
    public EquatableArray<IrParameterDeclaration> Parameters { get; init; } = [];

    /// <summary>
    /// The CLR functions' values and table functions' columns declared to return JSON of a schema, each with the files it read
    /// (0.40), sorted by function and then column. Empty when none is declared.
    /// </summary>
    public EquatableArray<IrFunctionDeclaration> Functions { get; init; } = [];

    /// <summary>
    /// The claims made by the config file rather than inferred: a nullability, a type or a value set an override
    /// declared. Empty when nothing was overridden. Kept so that what the database proves and what a person asserts stay
    /// distinguishable in the file, though an emitter needs neither: the types already carry the result.
    /// </summary>
    public EquatableArray<IrOverride> Overrides { get; init; } = [];

    /// <summary>
    /// The folds the canonical value sets name, by name: how each collation the document relies on compares strings (0.20).
    /// Empty when no set is canonical.
    /// </summary>
    public EquatableMap<string, IrFold> Folds { get; init; } = [];

    /// <summary>Whether <paramref name="other"/> says the same, as the remarks above define it.</summary>
    public bool Equals(IrDocument? other) =>
        other is not null
        && Source == other.Source
        && IrDocumentOrder.Objects(this).SequenceEqual(IrDocumentOrder.Objects(other))
        && Types.Count == other.Types.Count
        && Types.All(t => other.Types.TryGetValue(t.Key, out var type) && t.Value == type)
        && IrDocumentOrder.Unknowns(this).SequenceEqual(IrDocumentOrder.Unknowns(other))
        && IrDocumentOrder.Overrides(this).SequenceEqual(IrDocumentOrder.Overrides(other))
        && Folds == other.Folds
        && TableTypes == other.TableTypes
        && IrDocumentOrder.Columns(this).SequenceEqual(IrDocumentOrder.Columns(other))
        && IrDocumentOrder.Endpoints(this).SequenceEqual(IrDocumentOrder.Endpoints(other))
        && IrDocumentOrder.Parameters(this).SequenceEqual(IrDocumentOrder.Parameters(other))
        && IrDocumentOrder.Functions(this).SequenceEqual(IrDocumentOrder.Functions(other));

    /// <summary>A hash that ignores order, as equality does: from what the document holds, not where.</summary>
    public override int GetHashCode() =>
        HashCode.Combine(Source, Objects.Count, Types.Count, Unknowns.Count, Overrides.Count);
}
