using Haruspex.Collections;

namespace Haruspex.Ir;

/// <summary>
/// What changed between two documents, claim by claim: the structural comparison <c>haruspex check</c> reports, so that a
/// developer reads "<c>shop.list_orders results[0][].note: became nullable</c>" rather than a diff of two JSON files.
/// </summary>
/// <remarks>
/// <para>
/// Only claims are compared: what a reader of the document, or of code generated from it, may rely on. What says where a
/// claim came from is not a claim, so it is not compared: every location (<c>at</c>), the reasons a value may be null or
/// absent (only whether there is one is a claim), the sources of facts (<c>from</c>), the package a source was read from and
/// its hash (but a declared column's schema files, whose text is the claim: 0.28, which packages are declared builds: 0.31, and which
/// folders a source of several was read from: 0.32), an unknown's reason and detail (only that the value is unknown is a claim), the overrides (their effect is in
/// the types), and a type's identity and whether it is recursive (both follow from the types). So editing a procedure without
/// changing what it returns, or rebuilding a DACPAC, changes nothing here. Why: docs/decisions/0050-check-compares-claims-not-files.md.
/// </para>
/// <para>
/// Objects are matched by id, parameters and fields by name, result sets by position. A reference is followed into the type it
/// names on each side, so a type that is renamed is still compared field by field; each pair of names is followed once per
/// object, so a recursive type ends the walk. A change of a scalar's kind, or of a node's kind, is reported alone: what is
/// inside it is no longer comparable. The changes are in a stable order: the document's own, then each object's by id, each
/// in the order its walk meets them.
/// </para>
/// </remarks>
public static class IrComparison
{
    /// <summary>Every change in what <paramref name="after"/> claims from what <paramref name="before"/> claims; empty when they claim the same.</summary>
    public static EquatableArray<IrChange> Compare(IrDocument before, IrDocument after)
    {
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);

        var changes = new List<IrChange>();
        Source(before, after, changes);
        Folds(before, after, changes);
        Columns(before, after, changes);
        Endpoints(before, after, changes);
        Parameters(before, after, changes);
        Functions(before, after, changes);

        var earlier = before.Objects.ToDictionary(o => o.Id, StringComparer.Ordinal);
        var later = after.Objects.ToDictionary(o => o.Id, StringComparer.Ordinal);
        foreach (var id in earlier.Keys.Union(later.Keys).Order(StringComparer.Ordinal))
        {
            switch (earlier.GetValueOrDefault(id), later.GetValueOrDefault(id))
            {
                case (not null, null):
                    changes.Add(new IrChange(IrChangeKind.ObjectRemoved, id, ""));
                    break;
                case (null, not null):
                    changes.Add(new IrChange(IrChangeKind.ObjectAdded, id, ""));
                    break;
                case ({ } was, { } now):
                    new ObjectWalk(before, after, id, changes).Object(was, now);
                    break;
            }
        }

        return [.. changes];
    }

    private static void Source(IrDocument before, IrDocument after, List<IrChange> changes)
    {
        if (before.Source.Dialect != after.Source.Dialect)
            changes.Add(new IrChange(IrChangeKind.DialectChanged, "", "source.dialect", before.Source.Dialect, after.Source.Dialect));
        if (before.Source.Session != after.Source.Session)
            changes.Add(new IrChange(IrChangeKind.SessionChanged, "", "source.session", IrClaimText.Session(before.Source.Session), IrClaimText.Session(after.Source.Session)));
        Builds(before.Source, after.Source, "source.builds", changes);
        Level(before.Source, after.Source, "source.compatibilityLevel", changes);
        Assumptions(before.Source, after.Source, "source.assumptions", changes);
        var needed = IrDatabaseCollation.IsNeeded(before) && IrDatabaseCollation.IsNeeded(after);
        Collation(before.Source, after.Source, needed, "source.collation", changes);
        Folders(before.Source, after.Source, "source.paths", changes);
        if (before.Source.Baseline is { } was && after.Source.Baseline is { } now)
        {
            Builds(was, now, "source.baseline.builds", changes);
            Level(was, now, "source.baseline.compatibilityLevel", changes);
            Assumptions(was, now, "source.baseline.assumptions", changes);
            Collation(was, now, needed, "source.baseline.collation", changes);
            Folders(was, now, "source.baseline.paths", changes);
        }
    }

    /// <summary>
    /// The compatibility level declared in one source and not in the other, or another there (0.49). Every claim rests on it, as on a
    /// declared session, so a change of it is reported even where no claim the document shows changes.
    /// Why: docs/decisions/0200-a-folder-s-compatibility-level-is-declared-in-the-config-file.md.
    /// </summary>
    private static void Level(IrSource before, IrSource after, string path, List<IrChange> changes)
    {
        if (before.CompatibilityLevel != after.CompatibilityLevel)
            changes.Add(new IrChange(IrChangeKind.CompatibilityLevelChanged, "", path, IrClaimText.Level(before.CompatibilityLevel), IrClaimText.Level(after.CompatibilityLevel)));
    }

    /// <summary>
    /// What is assumed of one source and not of the other (0.49). A claim that rests on it isn't marked, so a change of it is reported even
    /// where no claim the document shows changes.
    /// Why: docs/decisions/0245-a-team-can-accept-a-rare-race-by-name.md.
    /// </summary>
    private static void Assumptions(IrSource before, IrSource after, string path, List<IrChange> changes)
    {
        if (before.Assumptions != after.Assumptions)
            changes.Add(new IrChange(IrChangeKind.AssumptionsChanged, "", path, IrClaimText.Assumptions(before.Assumptions), IrClaimText.Assumptions(after.Assumptions)));
    }

    /// <summary>
    /// The database's collation, where it is another, or known in one only (0.49). One left out because nothing in its document needs it is no
    /// change (<see cref="IrDatabaseCollation"/>): the type that needs it in the other is.
    /// Why: docs/decisions/0254-a-source-gives-its-collation-where-what-a-caller-sends-is-held-in-it.md.
    /// </summary>
    private static void Collation(IrSource before, IrSource after, bool needed, string path, List<IrChange> changes)
    {
        if (needed && !string.Equals(before.Collation, after.Collation, StringComparison.OrdinalIgnoreCase))
            changes.Add(new IrChange(IrChangeKind.CollationChanged, "", path, IrClaimText.Collation(before.Collation), IrClaimText.Collation(after.Collation)));
    }

    /// <summary>
    /// Each folder read in one source and not in the other (0.32), by its path, where either was read from several folders: the
    /// claims rest on the database being every script in them, so a folder added or removed is reported even where no claim the
    /// document shows changes. A source of one folder counts as its <see cref="IrSource.Path"/>. Two sources each of one place
    /// compare no paths: where a source was read from is not a claim, so renaming the database's only folder changes nothing.
    /// Why: docs/decisions/0127-a-source-may-be-several-folders.md.
    /// </summary>
    private static void Folders(IrSource before, IrSource after, string path, List<IrChange> changes)
    {
        if (before.Paths.Count == 0 && after.Paths.Count == 0)
            return;
        var was = Read(before);
        var now = Read(after);
        foreach (var folder in was.Union(now, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var then = was.Contains(folder, StringComparer.Ordinal);
            var later = now.Contains(folder, StringComparer.Ordinal);
            if (then != later)
                changes.Add(new IrChange(IrChangeKind.FoldersChanged, "", path + IrPath.Key(folder), Flag(then), Flag(later)));
        }

        static IEnumerable<string> Read(IrSource source) => source.Paths.Count > 0 ? source.Paths : source.Path is { } one ? [one] : [];
    }

    /// <summary>
    /// Each package declared a build in one source and not in the other (0.31), by its name. Its keys are claimed on that declaration,
    /// as some values' nullability is on a declared session, so a change of it is reported even where no claim the document shows
    /// changes.
    /// </summary>
    private static void Builds(IrSource before, IrSource after, string path, List<IrChange> changes)
    {
        foreach (var name in before.Builds.Union(after.Builds, StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var was = before.Builds.Contains(name, StringComparer.Ordinal);
            var now = after.Builds.Contains(name, StringComparer.Ordinal);
            if (was != now)
                changes.Add(new IrChange(IrChangeKind.BuildsChanged, "", path + IrPath.Key(name), Flag(was), Flag(now)));
        }
    }

    private static void Folds(IrDocument before, IrDocument after, List<IrChange> changes)
    {
        var (beforeFolds, afterFolds) = (IrDocumentFolds.Of(before), IrDocumentFolds.Of(after));
        foreach (var name in beforeFolds.Keys.Union(afterFolds.Keys).Order(StringComparer.Ordinal))
        {
            var was = beforeFolds.GetValueOrDefault(name);
            var now = afterFolds.GetValueOrDefault(name);
            if (was != now)
                changes.Add(new IrChange(IrChangeKind.FoldChanged, "", "folds" + IrPath.Key(name), IrClaimText.Fold(was), IrClaimText.Fold(now)));
        }
    }

    /// <summary>
    /// The columns declared to hold JSON of a schema (0.28). A declaration is a claim made in a schema file, so a file whose text
    /// changed is a change though no type the document holds changed: the next value read from the column is held to the new text.
    /// </summary>
    private static void Columns(IrDocument before, IrDocument after, List<IrChange> changes)
    {
        var earlier = before.Declarations.Columns.ToDictionary(c => c.Column, StringComparer.Ordinal);
        var later = after.Declarations.Columns.ToDictionary(c => c.Column, StringComparer.Ordinal);
        foreach (var column in earlier.Keys.Union(later.Keys).Order(StringComparer.Ordinal))
        {
            var was = earlier.GetValueOrDefault(column);
            var now = later.GetValueOrDefault(column);
            if (was != now)
                changes.Add(new IrChange(IrChangeKind.ColumnDeclarationChanged, "", "columns" + IrPath.Key(column), IrClaimText.Declaration(was), IrClaimText.Declaration(now)));
        }
    }

    /// <summary>
    /// The endpoints declared to send a response of a schema (0.36), compared as the columns are (<see cref="Columns"/>): a schema
    /// file whose text changed is a change, since the next reply read is held to the new text.
    /// </summary>
    private static void Endpoints(IrDocument before, IrDocument after, List<IrChange> changes)
    {
        var earlier = before.Declarations.Endpoints.ToDictionary(e => e.Endpoint, StringComparer.Ordinal);
        var later = after.Declarations.Endpoints.ToDictionary(e => e.Endpoint, StringComparer.Ordinal);
        foreach (var endpoint in earlier.Keys.Union(later.Keys).Order(StringComparer.Ordinal))
        {
            var was = earlier.GetValueOrDefault(endpoint);
            var now = later.GetValueOrDefault(endpoint);
            if (was != now)
                changes.Add(new IrChange(IrChangeKind.EndpointDeclarationChanged, "", "endpoints" + IrPath.Key(endpoint), IrClaimText.Declaration(was), IrClaimText.Declaration(now)));
        }
    }

    /// <summary>
    /// The parameters declared to hold JSON of a schema (0.37), compared as the columns are (<see cref="Columns"/>): a schema file
    /// whose text changed is a change, since the body's reads of the parameter, and what a caller may send, are held to the new text.
    /// </summary>
    private static void Parameters(IrDocument before, IrDocument after, List<IrChange> changes)
    {
        var earlier = before.Declarations.Parameters.ToDictionary(p => p.Parameter, StringComparer.Ordinal);
        var later = after.Declarations.Parameters.ToDictionary(p => p.Parameter, StringComparer.Ordinal);
        foreach (var parameter in earlier.Keys.Union(later.Keys).Order(StringComparer.Ordinal))
        {
            var was = earlier.GetValueOrDefault(parameter);
            var now = later.GetValueOrDefault(parameter);
            if (was != now)
                changes.Add(new IrChange(IrChangeKind.ParameterDeclarationChanged, "", "parameters" + IrPath.Key(parameter), IrClaimText.Declaration(was), IrClaimText.Declaration(now)));
        }
    }

    /// <summary>
    /// The CLR functions' values and columns declared to return JSON of a schema (0.40), compared as the columns are
    /// (<see cref="Columns"/>): a schema file whose text changed is a change, since what a caller reads of the function is held to the
    /// new text.
    /// </summary>
    private static void Functions(IrDocument before, IrDocument after, List<IrChange> changes)
    {
        var earlier = before.Declarations.Functions.ToDictionary(f => f.Declared, StringComparer.Ordinal);
        var later = after.Declarations.Functions.ToDictionary(f => f.Declared, StringComparer.Ordinal);
        foreach (var function in earlier.Keys.Union(later.Keys).Order(StringComparer.Ordinal))
        {
            var was = earlier.GetValueOrDefault(function);
            var now = later.GetValueOrDefault(function);
            if (was != now)
                changes.Add(new IrChange(IrChangeKind.FunctionDeclarationChanged, "", "functions" + IrPath.Key(function), IrClaimText.Declaration(was), IrClaimText.Declaration(now)));
        }
    }

    /// <summary>
    /// The walk over one object present in both documents. It holds the changes it finds and the pairs of type names it has
    /// followed, which is what ends the walk at a recursive type; both live only as long as the walk.
    /// </summary>
    private sealed class ObjectWalk(IrDocument before, IrDocument after, string id, List<IrChange> changes)
    {
        private IrDocument Before => before;

        private IrDocument After => after;

        /// <summary>
        /// An <c>xml</c> schema collection or CLR type that both documents define and that changed (0.48). One that only one document
        /// defines makes no claim to compare: the other names the type but doesn't say what it is, as a document before 0.48 doesn't.
        /// </summary>
        private void UserTypes(IrPathSegment[] path, string? collectionBefore, string? collectionAfter, string? clrBefore, string? clrAfter)
        {
            if (collectionBefore is not null && collectionAfter is not null
                && Before.XmlSchemaCollections.TryGetValue(collectionBefore, out var was) && After.XmlSchemaCollections.TryGetValue(collectionAfter, out var now)
                && !was.Defines(now))
            {
                Add(IrChangeKind.XmlSchemaCollectionChanged, path, IrClaimText.XmlSchemaCollection(was), IrClaimText.XmlSchemaCollection(now));
            }

            if (clrBefore is not null && clrAfter is not null
                && Before.ClrTypes.TryGetValue(clrBefore, out var wasType) && After.ClrTypes.TryGetValue(clrAfter, out var nowType)
                && !IrClrTypes.Same(Before, wasType, After, nowType))
            {
                Add(IrChangeKind.ClrTypeChanged, path, IrClaimText.ClrType(wasType, Before), IrClaimText.ClrType(nowType, After));
            }
        }

        /// <summary>The definition of a table-valued parameter's type in <paramref name="document"/>, or null for any other parameter.</summary>
        private static IrTableType? TableTypeOf(IrDocument document, IrParameter parameter) =>
            parameter.TableType is { } key && document.TableTypes.TryGetValue(key, out var type) ? type : null;

        private readonly HashSet<(string Before, string After)> followed = [];

        public void Object(IrObject was, IrObject now)
        {
            if (was.Name != now.Name)
                Add(IrChangeKind.ObjectRenamed, [], was.Name, now.Name);
            if (was.Kind != now.Kind)
                Add(IrChangeKind.ObjectKindChanged, [], IrWireNames.Of(was.Kind), IrWireNames.Of(now.Kind));

            // What a query sends is part of its contract: an edited file the committed module doesn't run is a change.
            if (was.Text != now.Text)
                Add(IrChangeKind.TextChanged, []);

            // Whether a code comes back decides the shape of the object's function.
            if (was.ReturnsCode != now.ReturnsCode)
                Add(IrChangeKind.ReturnsCodeChanged, [], Flag(was.ReturnsCode), Flag(now.ReturnsCode));
            Parameters(was.Parameters, now.Parameters);
            Results(was.Results, now.Results);
        }

        private void Parameters(EquatableArray<IrParameter> was, EquatableArray<IrParameter> now)
        {
            IrPathSegment[] parameters = [new IrPathKey("parameters")];
            Named(parameters, was, now, (p, _) => new IrPathKey(p.Name), IrChangeKind.ParameterRemoved, IrChangeKind.ParameterAdded, IrChangeKind.ParametersReordered, p => IrClaimText.Value(p.Type, nullable: false), Parameter);

            void Parameter(IrPathSegment[] path, IrParameter before, IrParameter after)
            {
                Type(path, before.Type, after.Type);

                // What a caller may send as JSON, inferred from the body's reads (0.49), is a claim like the type that bounds its text.
                switch (before.InferredContent, after.InferredContent)
                {
                    case ({ } old, { } inferred):
                        Type([.. path, new IrPathJson()], old, inferred);
                        break;
                    case (null, null):
                        break;
                    case var (old, inferred):
                        Add(IrChangeKind.TypeChanged, [.. path, new IrPathJson()], old is null ? "no JSON inferred" : IrClaimText.Type(old), inferred is null ? "no JSON inferred" : IrClaimText.Type(inferred));
                        break;
                }

                if (TableTypeOf(Before, before) is var was && TableTypeOf(After, after) is var now && !(was is null ? now is null : now is not null && was.Defines(now)))
                    Add(IrChangeKind.TableTypeChanged, path, was is null ? null : IrClaimText.TableType(was), now is null ? null : IrClaimText.TableType(now));
                UserTypes(path, before.XmlSchemaCollection, after.XmlSchemaCollection, before.ClrType, after.ClrType);

                // A table type defined alike may hold a column whose collection or CLR type changed under its name.
                if (was is not null && now is not null && was.Defines(now))
                {
                    foreach (var (a, b) in was.Columns.Zip(now.Columns))
                        UserTypes([.. path, new IrPathItems(), new IrPathKey(b.Name)], a.XmlSchemaCollection, b.XmlSchemaCollection, a.ClrType, b.ClrType);
                }
                if (before.HasDefault != after.HasDefault)
                    Add(IrChangeKind.ParameterDefaultChanged, path, Flag(before.HasDefault), Flag(after.HasDefault));
                if (before.IsOutput != after.IsOutput)
                    Add(IrChangeKind.ParameterDirectionChanged, path, Flag(before.IsOutput), Flag(after.IsOutput));

                // Only whether it is refused is a claim: where the errors are, and the reason one isn't, are for people, as a field's reasons are.
                if (before.RefusesNull != after.RefusesNull)
                    Add(IrChangeKind.ParameterRefusesNullChanged, path, Flag(before.RefusesNull), Flag(after.RefusesNull));

                // A default that is now a NULL the parameter refuses, or no longer is (0.45); a default gained or lost is said above.
                if (before.HasDefault == after.HasDefault && before.MayBeLeftOut != after.MayBeLeftOut)
                    Add(IrChangeKind.ParameterLeftOutChanged, path, Flag(before.MayBeLeftOut), Flag(after.MayBeLeftOut));
            }
        }

        private void Results(EquatableArray<IrResult>? was, EquatableArray<IrResult>? now)
        {
            IrPathSegment[] results = [new IrPathKey("results")];
            switch (was, now)
            {
                case (null, null):
                    return;
                case (not null, null):
                    Add(IrChangeKind.ResultsBecameUnknown, results);
                    return;
                case (null, { } known):
                    Add(IrChangeKind.ResultsBecameKnown, results, after: IrClaimText.ResultSets(known.Count));
                    return;
                case ({ } before, { } after):
                    for (var i = 0; i < Math.Max(before.Count, after.Count); i++)
                    {
                        IrPathSegment[] path = [.. results, new IrPathIndex(i)];
                        if (i >= after.Count)
                            Add(IrChangeKind.ResultRemoved, path);
                        else if (i >= before.Count)
                            Add(IrChangeKind.ResultAdded, path);
                        else
                            Result(path, before[i], after[i]);
                    }

                    return;
            }
        }

        private void Result(IrPathSegment[] path, IrResult was, IrResult now)
        {
            // A set's name is the key its function returns it under, so a renamed set breaks its callers.
            if (was.Name != now.Name)
                Add(IrChangeKind.ResultRenamed, path, was.Name, now.Name);
            if (was.Encoding != now.Encoding)
                Add(IrChangeKind.EncodingChanged, path, IrWireNames.Of(was.Encoding), IrWireNames.Of(now.Encoding));
            if (was.Cardinality != now.Cardinality)
                Add(IrChangeKind.CardinalityChanged, path, IrWireNames.Of(was.Cardinality), IrWireNames.Of(now.Cardinality));
            if (was.MayBeAbsent != now.MayBeAbsent)
                Add(now.MayBeAbsent ? IrChangeKind.BecameMayBeAbsent : IrChangeKind.BecameAlwaysPresent, path);
            if (was.MayBeMissing != now.MayBeMissing)
                Add(now.MayBeMissing ? IrChangeKind.BecameMayBeMissing : IrChangeKind.BecameAlwaysReturned, path);
            Type(path, was.Type, now.Type);
        }

        /// <summary>
        /// Two type nodes at one place. A node of another kind is one change, said in the terms of an unknown when either side
        /// is one; otherwise the node's own claims, then what is inside it.
        /// </summary>
        private void Type(IrPathSegment[] path, IrType was, IrType now)
        {
            if (was.GetType() != now.GetType())
            {
                switch (was, now)
                {
                    case (_, IrUnknownType unknown):
                        Add(IrChangeKind.BecameUnknown, path, IrClaimText.Type(was), IrWireNames.Of(unknown.Reason));
                        break;
                    case (IrUnknownType, _):
                        Add(IrChangeKind.BecameKnown, path, after: IrClaimText.Type(now));
                        break;
                    default:
                        Add(IrChangeKind.TypeChanged, path, IrClaimText.Type(was), IrClaimText.Type(now));
                        break;
                }

                return;
            }

            switch (was)
            {
                case IrScalar scalar:
                    Scalar(path, scalar, (IrScalar)now);
                    break;
                case IrArray array:
                    Array(path, array, (IrArray)now);
                    break;
                case IrTuple tuple:
                    Tuple(path, tuple, (IrTuple)now);
                    break;
                case IrRecord record:
                    var values = (IrRecord)now;
                    IrPathSegment[] inside = [.. path, new IrPathValues()];
                    Nullability(inside, record.ValuesNullableBecause, values.ValuesNullableBecause);
                    Type(inside, record.Values, values.Values);
                    break;
                case IrUnion union:
                    // Variants have no names to match by. As many on each side are compared position by position, at the union's
                    // own path, which its variants share (as their unknowns do); a variant more or fewer is the union changed whole.
                    var variants = ((IrUnion)now).Variants;
                    if (union.Variants.Count != variants.Count)
                    {
                        Add(IrChangeKind.TypeChanged, path, IrClaimText.Type(was), IrClaimText.Type(now));
                        break;
                    }

                    foreach (var (one, other) in union.Variants.Zip(variants))
                        Type(path, one, other);
                    break;
                case IrRef reference:
                    Reference(path, reference.Name, ((IrRef)now).Name);
                    break;
                case IrJsonText text:
                    JsonText(path, text, (IrJsonText)now);
                    break;
                case IrImport or IrAnyJson:
                    if (was != now)
                        Add(IrChangeKind.TypeChanged, path, IrClaimText.Type(was), IrClaimText.Type(now));
                    break;
                case IrUnknownType:
                    // Unknown on both sides: why it is unknown is a reason, not a claim.
                    break;
            }
        }

        private void Scalar(IrPathSegment[] path, IrScalar was, IrScalar now)
        {
            if (was.Kind != now.Kind)
            {
                // Facets of a string and of a number aren't comparable: the change of kind says it all.
                Add(IrChangeKind.TypeChanged, path, IrClaimText.Type(was), IrClaimText.Type(now));
                return;
            }

            if (was.Format != now.Format)
                Add(IrChangeKind.TypeChanged, path, IrClaimText.Type(was), IrClaimText.Type(now));
            if (was.Sql != now.Sql)
                Add(IrChangeKind.SqlTypeChanged, path, was.Sql ?? "none", now.Sql ?? "none");
            Facets(path, was.Facets ?? new IrFacets(), now.Facets ?? new IrFacets());
        }

        /// <summary>Each fact compared without its source, which says where the fact came from and is not part of it.</summary>
        private void Facets(IrPathSegment[] path, IrFacets was, IrFacets now)
        {
            if ((was.Length?.Value, was.Length?.IsFixed, was.Length?.Unit, was.Length?.Encoding) != (now.Length?.Value, now.Length?.IsFixed, now.Length?.Unit, now.Length?.Encoding))
                Add(IrChangeKind.LengthChanged, path, IrClaimText.Length(was.Length), IrClaimText.Length(now.Length));
            if ((was.MinLength?.Value, was.MinLength?.Unit) != (now.MinLength?.Value, now.MinLength?.Unit))
                Add(IrChangeKind.MinLengthChanged, path, IrClaimText.MinLength(was.MinLength), IrClaimText.MinLength(now.MinLength));
            if ((was.Digits?.Precision, was.Digits?.Scale) != (now.Digits?.Precision, now.Digits?.Scale))
                Add(IrChangeKind.DigitsChanged, path, IrClaimText.Digits(was.Digits), IrClaimText.Digits(now.Digits));
            if ((was.Min?.Value, was.Min?.Inclusive) != (now.Min?.Value, now.Min?.Inclusive))
                Add(IrChangeKind.MinChanged, path, IrClaimText.Min(was.Min), IrClaimText.Min(now.Min));
            if ((was.Max?.Value, was.Max?.Inclusive) != (now.Max?.Value, now.Max?.Inclusive))
                Add(IrChangeKind.MaxChanged, path, IrClaimText.Max(was.Max), IrClaimText.Max(now.Max));
            if ((was.Whole is null) != (now.Whole is null))
                Add(IrChangeKind.WholeChanged, path, IrClaimText.Whole(was.Whole), IrClaimText.Whole(now.Whole));
            if (was.Step?.Value != now.Step?.Value)
                Add(IrChangeKind.StepChanged, path, IrClaimText.Step(was.Step), IrClaimText.Step(now.Step));
            Values(path, was.Values, now.Values);
        }

        private void Values(IrPathSegment[] path, IrValueSet? was, IrValueSet? now)
        {
            switch (was, now)
            {
                case (null, null):
                    return;
                case (null, { } set):
                    Add(IrChangeKind.ValueSetAdded, path, after: IrClaimText.Items(set.Items));
                    return;
                case ({ } set, null):
                    Add(IrChangeKind.ValueSetRemoved, path, IrClaimText.Items(set.Items));
                    return;
                case ({ } before, { } after):
                    // The match and the fold's name, not the fold's content: a fold changed under one name is a change to the
                    // document's folds, said once (FoldChanged), not again at each set that carries it.
                    if (Match(before) != Match(after))
                        Add(IrChangeKind.ValueMatchChanged, path, Match(before), Match(after));
                    var removed = before.Items.Except(after.Items).ToList();
                    var added = after.Items.Except(before.Items).ToList();
                    if (added.Count > 0)
                        Add(IrChangeKind.ValuesAdded, path, after: IrClaimText.Items(added));
                    if (removed.Count > 0)
                        Add(IrChangeKind.ValuesRemoved, path, IrClaimText.Items(removed));
                    return;
            }

            static string Match(IrValueSet set) => IrWireNames.Of(set.Match) + (set.Match is IrCanonicalMatch canonical ? $" ({canonical.FoldName})" : "");
        }

        private void Array(IrPathSegment[] path, IrArray was, IrArray now)
        {
            IrPathSegment[] items = [.. path, new IrPathItems()];
            if ((was.MinItems, was.MaxItems) != (now.MinItems, now.MaxItems))
                Add(IrChangeKind.ItemsBoundsChanged, path, IrClaimText.Items(was.MinItems, was.MaxItems), IrClaimText.Items(now.MinItems, now.MaxItems));
            Nullability(items, was.ItemsNullableBecause, now.ItemsNullableBecause);
            if (was.ItemsNullable && now.ItemsNullable && was.ItemsMayBeNonNull != now.ItemsMayBeNonNull)
                Add(IrChangeKind.ItemsMayBeNonNullChanged, items, Flag(was.ItemsMayBeNonNull), Flag(now.ItemsMayBeNonNull));
            Type(items, was.Items, now.Items);
        }

        private void Tuple(IrPathSegment[] path, IrTuple was, IrTuple now)
        {
            if (was.Items.Count != now.Items.Count)
            {
                Add(IrChangeKind.TypeChanged, path, IrClaimText.Type(was), IrClaimText.Type(now));
                return;
            }

            for (var i = 0; i < was.Items.Count; i++)
            {
                IrPathSegment[] element = [.. path, new IrPathIndex(i)];
                Nullability(element, was.Items[i].NullableBecause, now.Items[i].NullableBecause);
                Type(element, was.Items[i].Type, now.Items[i].Type);
            }
        }

        private void JsonText(IrPathSegment[] path, IrJsonText was, IrJsonText now)
        {
            switch (was.Content, now.Content)
            {
                case ({ } before, { } after):
                    Type([.. path, new IrPathJson()], before, after);
                    break;
                case (null, null):
                    break;
                default:
                    Add(IrChangeKind.TypeChanged, path, IrClaimText.Type(was), IrClaimText.Type(now));
                    break;
            }
        }

        /// <summary>
        /// A reference on each side: a change of name is said, and the two types are compared field by field, once for each
        /// pair of names, so that a type that reaches itself ends the walk.
        /// </summary>

        private void Reference(IrPathSegment[] path, string was, string now)
        {
            if (was != now)
                Add(IrChangeKind.TypeRenamed, path, was, now);
            if (!followed.Add((was, now)))
                return;

            // Whether its values may hold keys it doesn't list decides what a strict schema of it refuses.
            if (before.Types[was].Open != after.Types[now].Open)
                Add(IrChangeKind.TypeChanged, path, IrClaimText.Openness(before.Types[was]), IrClaimText.Openness(after.Types[now]));
            var fields = (Before: before.Types[was].Fields, After: after.Types[now].Fields);
            Named(path, fields.Before, fields.After, IrPath.Field, IrChangeKind.FieldRemoved, IrChangeKind.FieldAdded, IrChangeKind.FieldsReordered, f => IrClaimText.Value(f.Type, f.Nullable), Field, Renamed(fields.Before, fields.After));

            void Field(IrPathSegment[] field, IrField before, IrField after)
            {
                Nullability(field, before.NullableBecause, after.NullableBecause);
                if (before.Presence != after.Presence)
                    Add(IrChangeKind.PresenceChanged, field, IrWireNames.Of(before.Presence), IrWireNames.Of(after.Presence));
                else if (before.MayBeRequired != after.MayBeRequired)
                    Add(IrChangeKind.MayBeRequiredChanged, field, Flag(before.MayBeRequired), Flag(after.MayBeRequired));
                var found = changes.Count;
                Type(field, before.Type, after.Type);
                if (changes.Count == found && (IrClaimText.Reads(before.Reads), IrClaimText.Reads(after.Reads)) is var (was, now) && was != now)
                    Add(IrChangeKind.ReadsChanged, field, was, now);
            }
        }

        /// <summary>
        /// The columns given a name or left without one (<see cref="IrChangeKind.ColumnNamed"/>): at one place, a column without a
        /// name on one side and, on the other, one with a name the first side's row doesn't have. Each pair by its places, earlier
        /// and later. Why: docs/decisions/0159-an-unnamed-column-is-typed-in-its-place.md.
        /// </summary>
        private static List<(int Was, int Now)> Renamed(EquatableArray<IrField> was, EquatableArray<IrField> now)
        {
            var earlier = was.Select(f => f.Name).OfType<string>().ToHashSet(StringComparer.Ordinal);
            var later = now.Select(f => f.Name).OfType<string>().ToHashSet(StringComparer.Ordinal);
            return [.. Enumerable.Range(0, Math.Min(was.Count, now.Count)).Where(i => (was[i].Name, now[i].Name) switch
            {
                (null, { } named) => !earlier.Contains(named),
                ({ } named, null) => !later.Contains(named),
                _ => false,
            }).Select(i => (i, i))];
        }

        /// <summary>
        /// Members matched by their segment (fields by name, or by place when they have none; parameters by name): those only one
        /// side has, then those both have in another order, then each both have, in the earlier order. Only the relative order of the
        /// members both have is an order change: a member replaced by another in its place is a removal and an addition, not a
        /// reordering. A pair in <paramref name="renamed"/> is a column given a name or left without one, said as such and then
        /// compared at its later segment.
        /// </summary>
        private void Named<T>(
            IrPathSegment[] path,
            EquatableArray<T> was,
            EquatableArray<T> now,
            Func<T, int, IrPathSegment> segment,
            IrChangeKind removed,
            IrChangeKind added,
            IrChangeKind reordered,
            Func<T, string> text,
            Action<IrPathSegment[], T, T> compare,
            List<(int Was, int Now)>? renamed = null)
        {
            renamed ??= [];
            var earlier = was.Select((m, i) => segment(m, i)).ToList();
            var later = now.Select((m, i) => segment(m, i)).ToList();
            var inLater = later.Select((s, i) => (s, i)).ToDictionary(p => p.s, p => p.i);
            var inEarlier = earlier.ToHashSet();
            var renamedWas = renamed.Select(p => p.Was).ToHashSet();
            var renamedNow = renamed.Select(p => p.Now).ToHashSet();
            for (var i = 0; i < was.Count; i++)
            {
                if (!inLater.ContainsKey(earlier[i]) && !renamedWas.Contains(i))
                    Add(removed, [.. path, earlier[i]], text(was[i]));
            }

            for (var i = 0; i < now.Count; i++)
            {
                if (!inEarlier.Contains(later[i]) && !renamedNow.Contains(i))
                    Add(added, [.. path, later[i]], after: text(now[i]));
            }

            var kept = earlier.Where(inLater.ContainsKey).ToList();
            if (!kept.SequenceEqual(later.Where(inEarlier.Contains)))
                Add(reordered, path, string.Join(", ", earlier.Select(Text)), string.Join(", ", later.Select(Text)));

            foreach (var (w, n) in renamed)
            {
                Add(IrChangeKind.ColumnNamed, [.. path, later[n]], (earlier[w] as IrPathKey)?.Key, (later[n] as IrPathKey)?.Key);
                compare([.. path, later[n]], was[w], now[n]);
            }

            for (var i = 0; i < was.Count; i++)
            {
                if (inLater.TryGetValue(earlier[i], out var n))
                    compare([.. path, earlier[i]], was[i], now[n]);
            }

            // A column without a name reads as its place, which is how a person names it on the command line.
            static string Text(IrPathSegment member) => member is IrPathKey key ? key.Key : IrPath.Render([member]);
        }

        /// <summary>A value that became nullable, with the reasons it now may be; or one that became non-null.</summary>
        private void Nullability(IrPathSegment[] path, EquatableArray<IrNullReason> was, EquatableArray<IrNullReason> now)
        {
            if (was.Count == 0 && now.Count > 0)
                changes.Add(new IrChange(IrChangeKind.BecameNullable, id, IrPath.Render(path)) { NullableBecause = now });
            else if (was.Count > 0 && now.Count == 0)
                Add(IrChangeKind.BecameNonNull, path);
        }

        private void Add(IrChangeKind kind, IrPathSegment[] path, string? before = null, string? after = null) =>
            changes.Add(new IrChange(kind, id, IrPath.Render(path), before, after));
    }

    private static string Flag(bool value) => value ? "true" : "false";
}
