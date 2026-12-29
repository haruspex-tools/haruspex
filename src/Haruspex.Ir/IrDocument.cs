using Haruspex.Collections;

namespace Haruspex.Ir;

/// <summary>The inferred shapes of a set of database objects.</summary>
/// <remarks>
/// Two documents are equal when the IR's JSON says the same of them: the same source, objects, named types, unknowns, overrides
/// and table types, in any order where the file's order is a sort (<see cref="IrDocumentOrder"/>), with each record compared by
/// value. Its folds are equal too, since each canonical value set carries its own (<see cref="IrDocumentFolds"/>). So a document
/// read back from its file equals the one written, and that is the round trip the format promises.
/// </remarks>
/// <param name="Source">Where the shapes were inferred from.</param>
/// <param name="Objects">The objects typed: procedures and query files.</param>
/// <param name="Types">The named object types, referenced from <see cref="IrRef"/>.</param>
/// <param name="Unknowns">Each place whose claim rests on something that could not be typed, with the reason (<see cref="IrUnknown"/>).</param>
public sealed record IrDocument(
    IrSource Source,
    EquatableArray<IrObject> Objects,
    IReadOnlyDictionary<string, IrObjectType> Types,
    EquatableArray<IrUnknown> Unknowns)
{
    /// <summary>
    /// The IR format's newest version, which labels a document holding anything it added, such as a parameter's JSON inferred from the
    /// body's reads (<see cref="FirstInferredContent"/> lists them all). No release has carried it, so it may still change. The IR is versioned
    /// separately from the tool, because it is a file that other programs read: a change a reader would notice changes this. 0.46 is
    /// the format reset before haruspex's first release (<see cref="ResetVersion"/>); a later version is labelled by content, so that
    /// a reader of an earlier one goes on reading every document that uses nothing newer (<see cref="Version"/>).
    /// Why: docs/decisions/0162-the-ir-is-reset-at-0-46-and-read-alone.md, docs/decisions/0166-a-side-may-say-optional.md,
    /// docs/decisions/0170-the-ir-carries-an-xml-schema-collection-s-and-a-clr-type-s-definition.md and
    /// docs/decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md.
    /// </summary>
    public const string CurrentVersion = "0.49";

    /// <summary>
    /// The version that added the definitions of <c>xml</c> schema collections, CLR types and assemblies, which labels a document
    /// holding one and no inferred parameter content. Why: docs/decisions/0170-the-ir-carries-an-xml-schema-collection-s-and-a-clr-type-s-definition.md.
    /// </summary>
    public const string UserTypesVersion = "0.48";

    /// <summary>
    /// The version that added a field's side saying <see cref="IrPresence.Optional"/>, which labels a document holding one and no
    /// definition of a user's type. Why: docs/decisions/0166-a-side-may-say-optional.md.
    /// </summary>
    public const string OptionalSideVersion = "0.47";

    /// <summary>
    /// The version of the reset before haruspex's first release, which labels every document that holds nothing a later version
    /// added. Why: docs/decisions/0162-the-ir-is-reset-at-0-46-and-read-alone.md.
    /// </summary>
    public const string ResetVersion = "0.46";

    /// <summary>
    /// The versions a reader reads, oldest first: <see cref="ResetVersion"/>, <see cref="OptionalSideVersion"/>,
    /// <see cref="UserTypesVersion"/> and <see cref="CurrentVersion"/>, since a document of each is a document of the next that holds
    /// nothing the next added, and means the same. A document of any other is refused, with a message that says to write it again
    /// from its source. Why: docs/decisions/0024-an-ir-reader-reads-only-versions-whose-documents-mean-what-its-own-do.md.
    /// </summary>
    public static IReadOnlyList<string> ReadableVersions { get; } = [ResetVersion, OptionalSideVersion, UserTypesVersion, CurrentVersion];

    /// <summary>
    /// The version the document is labelled with: the oldest that says all it says. <see cref="CurrentVersion"/> when it holds
    /// anything 0.49 added (<see cref="FirstInferredContent"/>), else <see cref="UserTypesVersion"/> when it holds the definition of a
    /// user's type, else <see cref="OptionalSideVersion"/> when a field's side says <see cref="IrPresence.Optional"/>, else
    /// <see cref="ResetVersion"/>, so that a document holding none of them is written byte for byte as before 0.47. Why:
    /// docs/decisions/0166-a-side-may-say-optional.md,
    /// docs/decisions/0170-the-ir-carries-an-xml-schema-collection-s-and-a-clr-type-s-definition.md and
    /// docs/decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md.
    /// </summary>
    public string Version => HoldsInferredContent ? CurrentVersion : HoldsUserTypeDefinitions ? UserTypesVersion : HoldsOptionalSide ? OptionalSideVersion : ResetVersion;

    /// <summary>
    /// Whether a parameter holds inferred content, or why it isn't inferred, or a number is whole or has a step, or a table type's column
    /// is JSON text, or a value may be null for a key it can't use, or a value or a result is unknown because the database refuses its SQL, or its
    /// source's or baseline's compatibility level is declared or collation is given, or something is assumed of either (0.49).
    /// </summary>
    internal bool HoldsInferredContent => FirstInferredContent(this) is not null;

    /// <summary>
    /// The path of the first thing 0.49 added that the document holds, or null when it holds none: a parameter's inferred content or
    /// why it isn't inferred, a key a strict read may require or whose reads are given, a whole number, a step, a table type's column of JSON text, a declared
    /// compatibility level, a source's collation, what is assumed of one, a reason a key may not be usable, or an unknown whose reason is a refusal.
    /// </summary>
    internal static string? FirstInferredContent(IrDocument document)
    {
        for (var i = 0; i < document.Objects.Count; i++)
        {
            for (var j = 0; j < document.Objects[i].Parameters.Count; j++)
            {
                var parameter = document.Objects[i].Parameters[j];
                if (parameter.InferredContent is not null || parameter.ContentNotInferred is not null)
                    return $"$.objects[{i}].parameters[{j}].{(parameter.InferredContent is not null ? "inferredContent" : "contentNotInferred")}";
            }
        }

        // A key a strict read may require, and one whose reads are given, is a key of inferred content, so each is said only in a document
        // labelled 0.49.
        foreach (var (name, type) in document.Types)
        {
            for (var k = 0; k < type.Fields.Count; k++)
            {
                if (type.Fields[k].MayBeRequired)
                    return $"$.types.{name}.fields[{k}].mayBeRequired";
                if (type.Fields[k].Reads.Count > 0)
                    return $"$.types.{name}.fields[{k}].reads";
            }
        }

        // A whole number (0.49), which a parameter's declared integer gives. Why:
        // docs/decisions/0190-a-declared-integer-is-checked-whole-before-it-is-sent.md.
        if (IrDocumentScalars.Of(document).FirstOrDefault(s => s.Scalar.Facets?.Whole is not null) is { Path: { } path })
            return path + ".whole";

        // A step (0.49), which a parameter's declared multipleOf gives. Why:
        // docs/decisions/0194-a-declared-step-is-checked-before-it-is-sent.md.
        if (IrDocumentScalars.Of(document).FirstOrDefault(s => s.Scalar.Facets?.Step is not null) is { Path: { } stepped })
            return stepped + ".step";

        // A table type's column of JSON text (0.49), a json or vector column. Why:
        // docs/decisions/0196-a-table-type-s-json-or-vector-column-is-json-text-as-its-parameter-is.md.
        if (FirstJsonTextColumn(document) is { } column)
            return column;

        // A compatibility level the config file declares (0.49), for the source or its baseline. Why:
        // docs/decisions/0200-a-folder-s-compatibility-level-is-declared-in-the-config-file.md.
        if (document.Source.CompatibilityLevel is not null)
            return "$.source.compatibilityLevel";
        if (document.Source.Baseline?.CompatibilityLevel is not null)
            return "$.source.baseline.compatibilityLevel";

        // The database's collation (0.49), for the source or its baseline. Why:
        // docs/decisions/0254-a-source-gives-its-collation-where-what-a-caller-sends-is-held-in-it.md.
        if (document.Source.Collation is not null)
            return "$.source.collation";
        if (document.Source.Baseline?.Collation is not null)
            return "$.source.baseline.collation";

        // What the config file has the tool assume (0.49), of the source or its baseline. Why:
        // docs/decisions/0245-a-team-can-accept-a-rare-race-by-name.md.
        if (document.Source.Assumptions.Count > 0)
            return "$.source.assumptions";
        if (document.Source.Baseline is { Assumptions.Count: > 0 })
            return "$.source.baseline.assumptions";

        // A null rule 0.49 added. Why: docs/decisions/0193-a-key-a-call-may-not-be-able-to-use-is-a-null-reason-of-its-own.md and
        // docs/decisions/0246-inserted-under-an-instead-of-trigger-is-the-row-proposed.md.
        // An unknown whose SQL the database refuses (0.49). Why:
        // docs/decisions/0247-a-refusal-is-an-unknown-reason-of-its-own.md.
        return FirstNewNullRule(document)?.Path ?? FirstRefused(document);
    }

    /// <summary>The path of the first table type's column whose type is JSON text (0.49), to its <c>type</c>; null when none is.</summary>
    private static string? FirstJsonTextColumn(IrDocument document)
    {
        foreach (var (key, tableType) in document.TableTypes.OrderBy(t => t.Key, StringComparer.Ordinal))
        {
            for (var i = 0; i < tableType.Columns.Count; i++)
            {
                if (tableType.Columns[i].Type is IrJsonText)
                    return $"$.tableTypes{IrPath.Key(key)}.columns[{i}].type";
            }
        }

        return null;
    }

    /// <summary>The null rules 0.49 added: a document in which a reason has one is labelled 0.49.</summary>
    internal static IReadOnlyList<IrNullRule> NewNullRules { get; } = [IrNullRule.ProposedRow, IrNullRule.KeyUnusable];

    /// <summary>The first reason of a rule 0.49 added (<see cref="NewNullRules"/>), and the path of its <c>rule</c>; null when none is.</summary>
    internal static (string Path, IrNullRule Rule)? FirstNewNullRule(IrDocument document) =>
        IrDocumentReasons.Of(document).FirstOrDefault(r => NewNullRules.Contains(r.Reason.Rule)) is { Path: { } path, Reason.Rule: var rule } ? (path + ".rule", rule) : null;

    /// <summary>The path of the first unknown whose reason is <see cref="IrUnknownReason.Refused"/> (0.49), a type's or a listed one's, to its <c>reason</c>; null when none is.</summary>
    internal static string? FirstRefused(IrDocument document)
    {
        if (IrDocumentScalars.Nodes(document).FirstOrDefault(n => n.Node is IrUnknownType { Reason: IrUnknownReason.Refused }) is { Path: { } path })
            return path + ".reason";
        for (var i = 0; i < document.Unknowns.Count; i++)
        {
            if (document.Unknowns[i].Reason == IrUnknownReason.Refused)
                return $"$.unknowns[{i}].reason";
        }

        return null;
    }

    /// <summary>Whether it holds the definition of an <c>xml</c> schema collection, a CLR type or an assembly (0.48).</summary>
    internal bool HoldsUserTypeDefinitions => XmlSchemaCollections.Count > 0 || ClrTypes.Count > 0 || Assemblies.Count > 0;

    /// <summary>Whether a field's side, one database's field in a combined document, says <see cref="IrPresence.Optional"/> (0.47).</summary>
    internal bool HoldsOptionalSide => FirstOptionalSide(this) is not null;

    /// <summary>
    /// The first side that says <see cref="IrPresence.Optional"/>, in the order the file holds them (types by name, then fields, then
    /// the baseline's side before the candidate's), as the JSON path of its <c>presence</c>; null when none does.
    /// </summary>
    internal static string? FirstOptionalSide(IrDocument document)
    {
        foreach (var (name, type) in IrDocumentOrder.Types(document))
        {
            foreach (var (field, i) in type.Fields.Select((f, i) => (f, i)))
            {
                var (baseline, candidate) = field.Sides switch
                {
                    IrBothSides both => (both.Baseline, both.Candidate),
                    IrBaselineOnly only => (only.Baseline, null),
                    IrCandidateOnly only => (null, only.Candidate),
                    null => (null, null),
                };
                var at = $"$.types{IrPath.Key(name)}.fields[{i}].sides";
                if (baseline?.Presence == IrPresence.Optional)
                    return at + ".baseline.presence";
                if (candidate?.Presence == IrPresence.Optional)
                    return at + ".candidate.presence";
            }
        }

        return null;
    }

    /// <summary>
    /// Whether it declares the response of an external REST endpoint: a declaration in <see cref="IrDeclarations.Endpoints"/>, or a claim that an
    /// object reads one (<see cref="IrOverrideSetting.EndpointJson"/>).
    /// </summary>
    internal bool DeclaresEndpoints => Declarations.Endpoints.Count > 0 || Overrides.Any(o => o.Setting == IrOverrideSetting.EndpointJson);

    /// <summary>
    /// Whether it declares a parameter's JSON: a declaration in <see cref="IrDeclarations.Parameters"/>, a parameter's
    /// <see cref="IrParameter.Content"/>, or a claim that an object reads one (<see cref="IrOverrideSetting.ParameterJson"/>).
    /// </summary>
    internal bool DeclaresParameters =>
        Declarations.Parameters.Count > 0 || Overrides.Any(o => o.Setting == IrOverrideSetting.ParameterJson) || Objects.Any(o => o.Parameters.Any(p => p.Content is not null));

    /// <summary>
    /// Whether it declares the JSON a CLR function returns: a declaration in <see cref="IrDeclarations.Functions"/>, or a claim that an object reads
    /// one (<see cref="IrOverrideSetting.FunctionJson"/>).
    /// </summary>
    internal bool DeclaresFunctions => Declarations.Functions.Count > 0 || Overrides.Any(o => o.Setting == IrOverrideSetting.FunctionJson);

    /// <summary>
    /// The table types the document's table-valued parameters take, by the key a parameter names (<see cref="IrParameter.TableType"/>),
    /// the type's name as the source writes it (<c>sales.line_list</c>) (0.26). Empty when no parameter is of one.
    /// </summary>
    public EquatableMap<string, IrTableType> TableTypes { get; init; } = [];

    /// <summary>
    /// The <c>xml</c> schema collections its parameters and table types' columns are typed by, where the source gives their schemas,
    /// by the key each names (<see cref="IrParameter.XmlSchemaCollection"/>), the collection's name as the database writes it
    /// (<c>shop.order_schema</c>) (0.48). Empty when nothing is typed by one.
    /// </summary>
    public EquatableMap<string, IrXmlSchemaCollection> XmlSchemaCollections { get; init; } = [];

    /// <summary>
    /// The CLR user-defined types its parameters and table types' columns are of, by the key each names
    /// (<see cref="IrParameter.ClrType"/>), the type's name as the database writes it (<c>geo.point</c>) (0.48). Empty when nothing
    /// is of one.
    /// </summary>
    public EquatableMap<string, IrClrType> ClrTypes { get; init; } = [];

    /// <summary>
    /// The assemblies those CLR types' classes are in, and every one those reference that SQL Server doesn't provide itself, by name
    /// (0.48). Empty when there are none.
    /// </summary>
    public EquatableMap<string, IrAssembly> Assemblies { get; init; } = [];

    /// <summary>
    /// The columns, endpoints, parameters and CLR functions a person declared to hold JSON of a schema, each with the files it read;
    /// empty when nothing is declared.
    /// </summary>
    public IrDeclarations Declarations { get; init; } = new();

    /// <summary>
    /// The claims made by the config file rather than inferred: a nullability, a type or a value set an override
    /// declared. Empty when nothing was overridden. Kept so that what the database proves and what a person asserts stay
    /// distinguishable in the file, though an emitter needs neither: the types already carry the result.
    /// </summary>
    public EquatableArray<IrOverride> Overrides { get; init; } = [];

    /// <summary>Whether <paramref name="other"/> says the same, as the remarks above define it.</summary>
    public bool Equals(IrDocument? other) =>
        other is not null
        && Source == other.Source
        && IrDocumentOrder.Objects(this).SequenceEqual(IrDocumentOrder.Objects(other))
        && Types.Count == other.Types.Count
        && Types.All(t => other.Types.TryGetValue(t.Key, out var type) && t.Value == type)
        && IrDocumentOrder.Unknowns(this).SequenceEqual(IrDocumentOrder.Unknowns(other))
        && IrDocumentOrder.Overrides(this).SequenceEqual(IrDocumentOrder.Overrides(other))
        && TableTypes == other.TableTypes
        && XmlSchemaCollections == other.XmlSchemaCollections
        && ClrTypes == other.ClrTypes
        && Assemblies == other.Assemblies
        && Declarations == other.Declarations;

    /// <summary>A hash that ignores order, as equality does: from what the document holds, not where.</summary>
    public override int GetHashCode() =>
        HashCode.Combine(Source, Objects.Count, Types.Count, Unknowns.Count, Overrides.Count);
}
