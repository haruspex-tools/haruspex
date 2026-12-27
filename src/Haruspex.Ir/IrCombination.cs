using Haruspex.Collections;

namespace Haruspex.Ir;

/// <summary>
/// Two documents combined into one whose types hold against both databases: the types an application is generated with while
/// it may meet the database before a change is deployed (the baseline) or after it (the candidate). <c>haruspex generate</c>
/// with a baseline writes it, and every emitter writes its code from it as from any document.
/// </summary>
/// <remarks>
/// <para>
/// Values flow two ways, and each is combined in its own direction, as <see cref="IrFit"/> judges them. <b>Results</b> flow from
/// the database, so they <b>widen</b>: each takes the widest type both allow, merged rather than given as alternatives, so
/// that one object type covers both. A key only one returns may be left out (<see cref="IrPresence.Optional"/>), a value is
/// nullable if either's is, a length, a range and a value set are the larger, a trailing result set only one returns may be
/// missing (<see cref="IrNullRule.NotInBoth"/>), and a value of another kind is a union of both. <b>Parameters</b> flow to the
/// database, so they <b>narrow</b>: the combined function sends only what both procedures take. A parameter only one has is
/// left out while it has a default there; a type is the narrower of the two; one either database refuses NULL is refused
/// (0.43); an <c>OUTPUT</c> parameter's value comes back too, so one in both is bridged only when its type is the same in both.
/// </para>
/// <para>
/// What no one function bridges is reported (<see cref="IrCombinationKind.Unbridgeable"/>) and its object left out, so that
/// one stuck procedure doesn't stop the rest: a new required parameter, a removed one the baseline requires, types with no
/// value in common, an <c>OUTPUT</c> parameter of another type, a result read another way, a query file whose text changed or
/// names what the baseline's database lacks. So is an object only one document has, which the other database can't run. A key gone and another appeared in the same object type is reported as a possible rename.
/// </para>
/// <para>
/// The combined document is then held to the fits-within operation itself: an application built against it must meet each
/// database with nothing refused. Whatever is (a case the combining rules don't foresee) is reported as unbridgeable and its
/// object left out too, so the document never claims a fit the operation can't show. A parameter the combined document has as
/// unknown is the one exception: it claims nothing, as in a document of one database. Why each rule is as it is:
/// docs/decisions/0073-generate-with-a-baseline-writes-types-that-hold-against-both-databases.md.
/// </para>
/// </remarks>
public static partial class IrCombination
{
    /// <summary>
    /// <paramref name="baseline"/> and <paramref name="candidate"/> combined, with what combining them found. The combined
    /// document is the candidate's but for its types: its objects' names, places and texts, its overrides (but none on results it
    /// can't list, and none its combined value no longer rests on), and its source, which names the baseline's.
    /// </summary>
    /// <param name="baseline">The database the application may meet before the change is deployed.</param>
    /// <param name="candidate">The database it may meet after.</param>
    /// <param name="options">How the application's generated code reacts to what it doesn't know, as the fits-within check of the result asks.</param>
    public static IrCombined Of(IrDocument baseline, IrDocument candidate, IrFitOptions options)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(candidate);
        if (baseline.Source.Baseline is not null)
            throw new ArgumentException("A baseline is a document of one database: a combined document describes an application, not a database.", nameof(baseline));
        if (candidate.Source.Baseline is not null)
            throw new ArgumentException("A candidate is a document of one database.", nameof(candidate));

        var combined = new Combiner(baseline, candidate, options, []).Combined();
        var unproven = Unproven(combined.Document, baseline, candidate, options);
        return unproven.Count == 0 ? combined : new Combiner(baseline, candidate, options, unproven).Combined();
    }

    /// <summary>
    /// What the fits-within operation refuses of an application built against the combined document meeting either database:
    /// each said as unbridgeable, so that its object is left out. Empty whenever the combining rules hold, as the tests require.
    /// </summary>
    /// <remarks>
    /// A value whose <c>xml</c> schema collection or CLR type the two databases define otherwise is combined without a definition
    /// (<see cref="Combiner.UserTypes"/>), so the fit can only call it unproven. Where both define it, the finding says instead what
    /// changed between them, as the fit of the baseline to the candidate words it, so that it names the change as <c>check</c> does.
    /// Why: docs/decisions/0170-the-ir-carries-an-xml-schema-collection-s-and-a-clr-type-s-definition.md.
    /// </remarks>
    private static List<IrCombinationFinding> Unproven(IrDocument combined, IrDocument baseline, IrDocument candidate, IrFitOptions options)
    {
        var unknownParameters = combined.Objects
            .SelectMany(o => o.Parameters.Where(p => p.Type is IrUnknownType).Select(p => (o.Id, IrPath.Render([new IrPathKey("parameters"), new IrPathKey(p.Name)]))))
            .ToHashSet();
        var definitionsChanged = IrFit.Of(baseline, candidate, options)
            .Where(f => f.Change.Kind is IrChangeKind.XmlSchemaCollectionChanged or IrChangeKind.ClrTypeChanged)
            .GroupBy(f => (f.Change.Object, f.Change.Path))
            .ToDictionary(g => g.Key, g => g.First());
        return
        [
            .. new[] { (Database: baseline, Which: "the baseline's"), (Database: candidate, Which: "the candidate's") }
                .SelectMany(side => IrFit.Of(combined, side.Database, options)
                    .Where(f => f.Verdict == IrFitVerdict.Refused && !unknownParameters.Contains((f.Change.Object, f.Change.Path)))
                    .Select(f => new IrCombinationFinding(IrCombinationKind.Unbridgeable, f.Change.Object, f.Change.Path,
                        f.Change.Kind == IrChangeKind.TypeUnproven && definitionsChanged.TryGetValue((f.Change.Object, f.Change.Path), out var changed)
                            ? $"its type is defined otherwise in the two databases ({changed.Change.Description}, and {changed.Why}): ship the change in two releases"
                            : $"its combined types can't be shown to work against {side.Which} database ({f.Change.Description}, and {f.Why}): ship the change in two releases"))),
        ];
    }

    /// <summary>
    /// One combining of the two documents, leaving out the objects <paramref name="unproven"/> names. It holds what is built up as
    /// the objects are combined: the findings, and for each object type of the combined document, the baseline's types it must
    /// also accept (decision 0073); both live only as long as the combining.
    /// </summary>
    private sealed partial class Combiner(IrDocument baseline, IrDocument candidate, IrFitOptions options, IReadOnlyList<IrCombinationFinding> unproven)
    {
        /// <summary>A description both databases give alike; null where they differ or either has none.</summary>
        private static string? Same(string? was, string? now) => string.Equals(was, now, StringComparison.Ordinal) ? now : null;

        private readonly List<IrCombinationFinding> findings = [];

        /// <summary>The combined document and its findings.</summary>
        public IrCombined Combined()
        {
            var before = baseline.Objects.ToDictionary(o => o.Id, StringComparer.Ordinal);
            var leftOut = unproven.Select(f => f.Object).ToHashSet(StringComparer.Ordinal);
            var objects = new List<IrObject>();
            foreach (var now in candidate.Objects.OrderBy(o => o.Id, StringComparer.Ordinal))
            {
                if (leftOut.Contains(now.Id))
                {
                    findings.AddRange(unproven.Where(f => f.Object == now.Id).Distinct());
                    continue;
                }

                if (!before.TryGetValue(now.Id, out var was))
                {
                    // A query file is the application's own SQL, so it is never missing from the baseline's database; what isn't
                    // known is what its text returns from it, which only a baseline read with that text says.
                    if (now.Kind == IrObjectKind.Query)
                        Unbridgeable(now.Id, "", "isn't in the baseline, so what it returns from the baseline's database isn't known: give the baseline as a source, so that this text is read against it");
                    else
                        findings.Add(new IrCombinationFinding(IrCombinationKind.OnlyInCandidate, now.Id, "", "the baseline's database doesn't have it, so the application can't call it until the change is deployed"));
                    continue;
                }

                if (Object(was, now) is { } combined)
                {
                    objects.Add(combined);
                    if (combined.Results is null && now.Results is not null)
                        OutOfEffect(was, now);
                }
            }

            // A query file only the baseline has is gone from the application, which no longer sends it.
            foreach (var gone in baseline.Objects.Where(o => o.Kind == IrObjectKind.Procedure && !candidate.Objects.Any(n => n.Id == o.Id)).OrderBy(o => o.Id, StringComparer.Ordinal))
                findings.Add(new IrCombinationFinding(IrCombinationKind.OnlyInBaseline, gone.Id, "", "the candidate's database doesn't have it, so the application can't call it once the change is deployed"));

            var types = Types(objects);
            var kept = objects.ToDictionary(o => o.Id, StringComparer.Ordinal);
            var widenedAway = ClaimsWidenedAway(objects, types);
            var document = new IrDocument(
                candidate.Source with { Baseline = baseline.Source },
                [.. objects],
                types,
                Unknowns(objects, types))
            {
                // A claim on results the combined object can't list claims nothing, as in a document of one database, which never
                // has one: a declaration lists the results it claims, inference claims nothing on results it can't list, and a
                // path into them is refused (HAR4104). Nor is a claim kept that the combined value no longer rests on (ClaimsWidenedAway).
                Overrides = [.. candidate.Overrides.Where(o => kept.TryGetValue(o.Object, out var obj) && (obj.Results is not null || !IrUnknownPlaces.InResults(o.Path)) && !widenedAway.Contains(o))],
                TableTypes = TableTypes(objects),

                // Both documents are read with one config file, so the candidate's declarations are the application's.
                Declarations = candidate.Declarations,
            };
            document = UserTypes(document);
            return new IrCombined(document, [.. findings.Distinct().OrderBy(f => f.Object, StringComparer.Ordinal)]);
        }

        /// <summary>
        /// The claims declared of the candidate's results, said to be out of effect where only the baseline's results can't be
        /// listed, once for the object; where there are none, the results themselves, said to be unlisted, so that the combined
        /// object's unknown at <c>results</c> is never silent and never said twice. The baseline's procedure can't list them (its SQL lacks a
        /// declaration the release's has, or a path override, which lists nothing, is all that is declared), or the baseline is an
        /// IR file written before a declaration that would. The claims inference makes rest on what the candidate's procedure reads
        /// or calls, which the baseline's doesn't share, so dropping them takes nothing declared of this procedure
        /// (docs/decisions/0073-generate-with-a-baseline-writes-types-that-hold-against-both-databases.md).
        /// </summary>
        private void OutOfEffect(IrObject was, IrObject now)
        {
            var claims = candidate.Overrides
                .Where(o => o.Object == now.Id && o.Via is null && IrUnknownPlaces.InResults(o.Path) && o.Setting is IrOverrideSetting.Results or IrOverrideSetting.NotNull or IrOverrideSetting.Type or IrOverrideSetting.ExactValues)
                .Select(o => o.Setting switch
                {
                    IrOverrideSetting.Results => "its declared results",
                    IrOverrideSetting.NotNull => $"{o.Path} not null",
                    IrOverrideSetting.Type => $"{o.Path} of a declared type",
                    _ => $"{o.Path} with exact values",
                })
                .Distinct(StringComparer.Ordinal)
                .ToList();

            // Names the config file gives the sets, which the combined object, whose sets can't be listed, has none of to name.
            if (now.SetNames is not null)
                claims.Add("its set names");

            var why = baseline.Unknowns.FirstOrDefault(u => u.Object == was.Id && u.Path == "results") is { } unknown
                ? $" ({IrWireNames.Of(unknown.Reason)} at {unknown.At}: {unknown.Detail.TrimEnd('.')})"
                : "";

            // Where nothing declared says so, the results are said themselves: once, as the claims would have said them.
            findings.Add(claims.Count == 0
                ? new IrCombinationFinding(IrCombinationKind.ResultsUnlisted, now.Id, "results",
                    $"its result sets can't be listed, since the baseline's can't{why}, so the combined function hands over every result set as it arrives, unchecked")
                : new IrCombinationFinding(IrCombinationKind.ClaimsOutOfEffect, now.Id, "results",
                    $"the claims declared of its results aren't in effect ({string.Join("; ", claims)}), since the baseline's result sets can't be listed{why}"));
        }

        /// <summary>One object both documents have, combined; null when a change can't be bridged, which is reported.</summary>
        private IrObject? Object(IrObject was, IrObject now)
        {
            if (was.Kind != now.Kind)
                return Unbridgeable(now.Id, "", $"changed from a {IrWireNames.Of(was.Kind)} to a {IrWireNames.Of(now.Kind)}: ship the change in two releases");

            // The baseline holds what the old text returned, and the application sends the new text: neither says what the new
            // text returns from the old database. A baseline read from a source is read with the text as it is now.
            if (now.Kind == IrObjectKind.Query && was.Text != now.Text)
                return Unbridgeable(now.Id, "", "its text changed since the baseline, which says what the old text returns, not the new: give the baseline as a source, so that this text is read against it");

            // A query file's text runs against both databases, and one that names what the baseline's database doesn't have (a
            // table, a column, a procedure) fails there with an error (207, 208, 2812) before it returns anything. Its unknown,
            // which accepts any value, would otherwise pass as a value both may return.
            if (now.Kind == IrObjectKind.Query && Unbound(was, now) is { } unbound)
                return Unbridgeable(now.Id, unbound.Path, $"its text doesn't run against the baseline's database ({unbound.Detail.TrimEnd('.')}): ship the change to the database first, or the query in a later release");

            var parameters = Parameters(now.Id, was.Parameters, now.Parameters);
            var (bridged, results) = Results(now.Id, was, now);
            if (parameters is null || !bridged)
                return null;
            return now with { Parameters = [.. parameters], Results = results, ReturnsCode = was.ReturnsCode || now.ReturnsCode, Description = Same(was.Description, now.Description) };
        }

        /// <summary>
        /// An unknown of the baseline's for a name its reading of the query file couldn't bind, where the candidate's reading
        /// could; null when there is none.
        /// </summary>
        private IrUnknown? Unbound(IrObject was, IrObject now)
        {
            var own = candidate.Unknowns.Where(u => u.Object == now.Id).Select(u => (u.Path, u.Reason)).ToHashSet();
            return baseline.Unknowns.FirstOrDefault(u => u.Object == was.Id
                && u.Reason is IrUnknownReason.UnresolvedTable or IrUnknownReason.UnresolvedColumn or IrUnknownReason.MissingProcedure
                && !own.Contains((u.Path, u.Reason)));
        }

        /// <summary>A type as its SQL type spells it where it has one (<c>decimal(9,3)</c>), as the IR says it otherwise.</summary>
        private static string Spelt(IrType type) => type is IrScalar { Sql: { } sql } ? sql : IrClaimText.Type(type);

        /// <summary>A change that can't be bridged, reported; null, for the object it leaves out.</summary>
        private IrObject? Unbridgeable(string id, string path, string what)
        {
            findings.Add(new IrCombinationFinding(IrCombinationKind.Unbridgeable, id, path, what));
            return null;
        }

        /// <summary>
        /// Whether both procedures read a parameter's JSON alike: the same inferred content (0.49), reaching types the same in both
        /// documents. Only then is it kept. Inferred, it refuses only values that procedure is certain to fail on or to lose, and the
        /// combined function talks to either, so a value only one of them refuses may be one the other handles; without it, the
        /// parameter is the string it was before 0.49, which refuses nothing more. Why:
        /// docs/decisions/0181-a-parameter-s-json-is-inferred-from-what-the-procedure-reads.md. Where only the reads of a key differ, the
        /// content is kept and the key's reads aren't said (<see cref="IrField.Reads"/>). Where a null reason's place or words alone differ,
        /// it is kept with the candidate's.
        /// </summary>
        private bool SameInferred(IrParameter was, IrParameter now) =>
            now.InferredContent is { } content && was.InferredContent is { } before && ByClaim(content) == ByClaim(before)
            && IrTypeGraph.Of(candidate).ReachableFrom([content]).All(name => baseline.Types.TryGetValue(name, out var type) && ByClaim(type) == ByClaim(candidate.Types[name]));

        /// <summary>A type of inferred content by what it claims alone, without how its keys are read or where and why a value may be null.</summary>
        private static IrObjectType ByClaim(IrObjectType type) =>
            type with { Fields = [.. type.Fields.Select(f => f with { Type = ByClaim(f.Type), NullableBecause = Rules(f.NullableBecause), Reads = [] })] };

        private static IrType ByClaim(IrType type) => IrTypeTree.MapReasons(type, Rules);

        /// <summary>The rules by which a value may be null, each once, without the place or the words: a line that moves changes both.</summary>
        private static EquatableArray<IrNullReason> Rules(EquatableArray<IrNullReason> reasons) =>
            [.. reasons.Select(r => r.Rule).Distinct().Order().Select(rule => new IrNullReason(rule, ""))];

        /// <summary>
        /// The parameters the combined function sends: those both procedures have, each of the narrower type and with a default
        /// only where both have one; null when one can't be bridged, which is reported. One only one procedure has is left out
        /// when it has a default there, since the other procedure refuses it (error 8144) and this one fills it in; without a
        /// default the procedure that has it refuses a call that leaves it out (error 201).
        /// </summary>
        private List<IrParameter>? Parameters(string id, EquatableArray<IrParameter> was, EquatableArray<IrParameter> now)
        {
            var before = was.ToDictionary(p => p.Name, StringComparer.Ordinal);
            var after = now.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
            var combined = new List<IrParameter>();
            var changedIn = new Dictionary<IrDocument, List<string>>(ReferenceEqualityComparer.Instance);
            var bridged = true;
            foreach (var parameter in now)
            {
                var path = IrPath.Render([new IrPathKey("parameters"), new IrPathKey(parameter.Name)]);
                if (!before.TryGetValue(parameter.Name, out var old))
                {
                    if (!parameter.HasDefault)
                        bridged = Unbridgeable(id, path, $"gained the required parameter {parameter.Name}, which the baseline's procedure doesn't take: give it a default first, or ship the change in two releases") is not null;
                    continue;
                }

                // A type that only one of the two leaves out, since a script there changes the procedure after its CREATE, is unknown, as it is
                // in a document of that database alone. A table type goes with it, and so does an OUTPUT parameter's own.
                var changed = Changed(old.Type, parameter.Type);
                if (changed is not null)
                    changedIn[changed] = [.. changedIn.GetValueOrDefault(changed) ?? [], parameter.Name];

                if (changed is null && (old.TableType is not null || parameter.TableType is not null))
                {
                    if (TableValued(id, path, old, parameter) is { } tableValued)
                        combined.Add(tableValued with { HasDefault = old.HasDefault && parameter.HasDefault, Description = Same(old.Description, parameter.Description) });
                    else
                        bridged = false;
                    continue;
                }

                var (type, why) = changed is null ? Narrower(old.Type, parameter.Type) : (new IrUnknownType(IrUnknownReason.Redefined), null);
                if (type is null)
                {
                    if (Undecided(id, parameter.Name, old.Type, parameter.Type) is { } undecided)
                    {
                        bridged = Unbridgeable(id, path, undecided) is not null;
                        continue;
                    }

                    bridged = Unbridgeable(id, path, $"changed type from {Spelt(old.Type)} to {Spelt(parameter.Type)}, {why}: ship the change in two releases") is not null;
                    continue;
                }

                // An OUTPUT parameter is declared once, as one type, and its value both goes and comes back: sent, the narrower
                // type is taken by both, but returned, the server converts each procedure's value to it, failing on one past its
                // range (8114) and cutting a longer string short without an error. So only one of the same type in both is bridged. One of
                // no known type is neither: no function receives it (HAR5206).
                if (type is not IrUnknownType && old.IsOutput && parameter.IsOutput && old.Type != parameter.Type)
                {
                    bridged = Unbridgeable(id, path, $"changed the type of the OUTPUT parameter {parameter.Name} from {Spelt(old.Type)} to {Spelt(parameter.Type)}: it is declared as one type, which can't both send only what both take and hold what both give back, so ship the change in two releases") is not null;
                    continue;
                }

                // Sent as OUTPUT, a parameter not declared so fails the call (error 8162); sent plain, an OUTPUT one takes the value. So
                // it is OUTPUT only where both are, and otherwise sent plain, as input. A NULL either database refuses (0.43) fails the
                // call there, so it is refused, with the errors of the database that refuses it, the candidate's where both do; otherwise
                // it is the candidate's NULL argument. An OUTPUT parameter's is untested, since inference never walks one, so where one
                // database's is OUTPUT and the other's input, the input one's refusal is kept, and nothing else of the OUTPUT one claims
                // anything. Left out only where both may be (0.45): an application that leaves it out fails against a database whose
                // default is a NULL it refuses, so either such database makes it required, as either refusing NULL makes it refused.
                var defaultRefused = old.HasDefault && parameter.HasDefault && (old.DefaultRefused || parameter.DefaultRefused);
                combined.Add(parameter with
                {
                    Type = type,
                    XmlSchemaCollection = KeptCollection(old.XmlSchemaCollection, parameter.XmlSchemaCollection, type),
                    ClrType = type is IrUnknownType ? KeptClrType(old.ClrType, parameter.ClrType) : null,
                    HasDefault = old.HasDefault && parameter.HasDefault,
                    Description = Same(old.Description, parameter.Description),
                    InferredContent = SameInferred(old, parameter) ? parameter.InferredContent : null,
                    ContentNotInferred = old.InferredContent is null && parameter.InferredContent is null ? parameter.ContentNotInferred : null,
                    Passing = old.IsOutput && parameter.IsOutput
                        ? new IrPassedOut()
                        : new IrPassedIn((parameter.Null, old.Null) switch
                        {
                            (IrNullRefused candidate, _) => new IrNullRefused(candidate.By, defaultRefused),
                            (_, IrNullRefused baseline) => new IrNullRefused(baseline.By, defaultRefused),
                            (var candidate, _) => candidate,
                        }),
                });
            }

            foreach (var gone in was.Where(p => !after.Contains(p.Name) && !p.HasDefault))
            {
                var path = IrPath.Render([new IrPathKey("parameters"), new IrPathKey(gone.Name)]);
                bridged = Unbridgeable(id, path, $"lost the parameter {gone.Name}, which the baseline's procedure requires: give it a default first, or ship the change in two releases") is not null;
            }

            if (!bridged)
                return null;
            foreach (var (database, names) in changedIn)
            {
                var ofBaseline = ReferenceEquals(database, baseline);
                findings.Add(new IrCombinationFinding(
                    ofBaseline ? IrCombinationKind.ParametersChangedInBaseline : IrCombinationKind.ParametersChangedInCandidate, id,
                    string.Join(", ", names.Select(n => IrPath.Render([new IrPathKey("parameters"), new IrPathKey(n)]))),
                    $"{(names.Count == 1 ? "its type isn't" : "their types aren't")} known, since a script of {(ofBaseline ? "the baseline's" : "the release's")} changes the procedure after its CREATE ({Why(database, id, names[0])})"));
            }

            return combined;
        }

        /// <summary>
        /// The one of the two databases whose script changes the procedure after its <c>CREATE</c>, so that only that one leaves the type of a
        /// parameter unknown; null where neither or both do, or the other's isn't known for another reason.
        /// Why: docs/decisions/0261-a-changed-procedure-s-parameters-have-no-type.md.
        /// </summary>
        private IrDocument? Changed(IrType was, IrType now) => (was, now) switch
        {
            (IrUnknownType, IrUnknownType) => null,
            (IrUnknownType { Reason: IrUnknownReason.Redefined }, _) => baseline,
            (_, IrUnknownType { Reason: IrUnknownReason.Redefined }) => candidate,
            _ => null,
        };

        /// <summary>
        /// What to say of a query file's parameter whose type its uses decide against only one of the two databases; null for any other. It isn't
        /// combined as unknown, as a procedure's is, since its text can't be sent without a type.
        /// </summary>
        private string? Undecided(string id, string name, IrType was, IrType now) => (was, now) switch
        {
            (IrUnknownType { Reason: IrUnknownReason.UndecidedParameter }, _) => $"its type isn't decided against the baseline's database: {Why(baseline, id, name)}",
            (_, IrUnknownType { Reason: IrUnknownReason.UndecidedParameter }) => $"its type isn't decided against the release's database: {Why(candidate, id, name)}",
            _ => null,
        };

        /// <summary>Why a document says that a parameter's type is unknown, without its full stop.</summary>
        private static string Why(IrDocument document, string id, string parameter) =>
            document.Unknowns.FirstOrDefault(u => u.Object == id && u.Path == $"parameters.{parameter}")?.Detail.TrimEnd('.') ?? "it doesn't say why";

        /// <summary>
        /// The result sets, matched by position as the functions read them, each widened; a trailing set only one database returns
        /// may be missing against the other. Not bridged, and reported, when a set is read another way (rows against JSON) or when
        /// the sets can't all be named; null results when either can't be listed.
        /// </summary>
        private (bool Bridged, EquatableArray<IrResult>? Results) Results(string id, IrObject was, IrObject now)
        {
            // Results that can't be listed are handed over as they arrive, whatever they are: so are both's.
            if (was.Results is not { } before || now.Results is not { } after)
                return (true, null);

            for (var i = 0; i < Math.Min(before.Count, after.Count); i++)
            {
                if (before[i].Encoding != after[i].Encoding)
                {
                    Unbridgeable(id, IrPath.Render([new IrPathKey("results"), new IrPathIndex(i)]),
                        $"changed from {Encoding(before[i].Encoding)} to {Encoding(after[i].Encoding)}, which one function can't read both ways: ship the change in two releases");
                    return (false, null);
                }
            }

            // A reader by name finds a row's columns without a name under one key, a value for one and an array for several
            // (IrKeyedRow), so rows of one database can't meet rows of the other with another number of them.
            if (UnnamedCounts(before, after) is { } apart)
            {
                Unbridgeable(id, apart, "returns rows with a number of columns without a name that the other database's rows don't have, which a reader by name finds under one key, as a value or an array of as many, so one function can't read both: give the columns names, or ship the change in two releases");
                return (false, null);
            }

            // Sets are named all or none (decision 0070), by the config file, so a set only the baseline returns needs a name of
            // its own there, which none of the candidate's has. Without one it can't be read under a name; the function then
            // sets it aside, as it does any set after those it knows (decision 0063), but under "objects": "strict" it refuses it.
            var named = now.SetNames is not null;
            if (named && before.Count > after.Count && (was.SetNames is not { } old || old.Skip(after.Count).Intersect(now.SetNames ?? []).Any()))
            {
                if (options.StrictObjects)
                {
                    Unbridgeable(id, "results", "returns fewer result sets than the baseline, whose others have no names of their own beside the ones the config file gives now, and the function, with \"objects\": \"strict\", refuses a set it doesn't know: ship the change in two releases");
                    return (false, null);
                }

                before = [.. before.Take(after.Count)];
            }

            var at = now.At;
            var results = new List<IrResult>();
            for (var i = 0; i < Math.Max(before.Count, after.Count); i++)
            {
                IrPathSegment[] path = [new IrPathKey("results"), new IrPathIndex(i)];
                var result = (i < before.Count, i < after.Count) switch
                {
                    (true, true) => Result(id, path, before[i], after[i]),
                    (false, _) => Missing(after[i], at),
                    (_, false) => Missing(before[i] with { Type = Adopt(before[i].Type) }, at),
                };
                results.Add(named ? result with { Name = result.Name ?? before[i].Name } : result with { Name = null });
            }

            return (true, [.. results]);

            static string Encoding(IrEncoding encoding) => encoding == IrEncoding.Rowset ? "rows" : "JSON";

            // A set the other database doesn't return is missing against it, and its function doesn't count on it.
            static IrResult Missing(IrResult result, string at) =>
                result with { MissingBecause = [.. result.MissingBecause, new IrNullReason(IrNullRule.NotInBoth, at)] };
        }

        /// <summary>A result set both return, widened: its type, its reasons to be missing, and how many rows it has.</summary>
        private IrResult Result(string id, IrPathSegment[] path, IrResult was, IrResult now)
        {
            inJson = now.Encoding == IrEncoding.Json;
            return now with
            {
                Type = Join(id, path, was.Type, now.Type),
                AbsentBecause = Reasons(was.AbsentBecause, now.AbsentBecause),
                MissingBecause = Reasons(was.MissingBecause, now.MissingBecause),
                Cardinality = was.Cardinality == now.Cardinality ? now.Cardinality
                    : was.Cardinality == IrCardinality.Many || now.Cardinality == IrCardinality.Many ? IrCardinality.Many
                    : IrCardinality.AtMostOne,
            };
        }

        /// <summary>
        /// The unknowns of the objects kept: the candidate's, and the baseline's in results at a place the candidate has none,
        /// since a value unknown in either is unknown in the combined result. A parameter unknown in one only can't be bridged, and
        /// results that can't be listed in either are the combined object's whole unknown, which the candidate's says when
        /// its results can't be listed and the baseline's otherwise. An unknown only the baseline has places it in the baseline's source.
        /// The baseline's in a set cut off (one only it returns, which the config file's names leave no name for) are left out with
        /// the set: a value the combined object doesn't return needs no reason (decision 0002).
        /// </summary>
        /// <remarks>
        /// A recursive function's type is one that every object whose results reach it shares, and a combined object may reach one
        /// that it doesn't in either document: the baseline's type takes in the candidate's of the same name, and the candidate's is
        /// widened by a type another object met there. So an unknown in such a type is that of each combined object that reaches it,
        /// whichever objects its own document lists it for.
        /// </remarks>
        private EquatableArray<IrUnknown> Unknowns(List<IrObject> objects, Dictionary<string, IrObjectType> types)
        {
            var kept = objects.ToDictionary(o => o.Id, StringComparer.Ordinal);
            var reached = objects.Where(o => o.Results is not null).Select(o => (o.Id, Types: Reached(o.Results ?? [], types))).ToList();

            // Results that can't be listed are unknown as a whole, and an unknown always says why (decision 0002): where only the
            // baseline's can't be listed, the combined object's can't either, and only the baseline's unknown says why. Either's
            // unknowns inside a result have no result to sit in then, so only the whole one is kept. A parameter only the baseline
            // leaves unknown is unknown for the baseline's reason too.
            var own = Each(candidate, [], (name, holding) => holding.Contains(name),
                (u, obj) => obj.Results is not null || u.Path == "results" || !IrUnknownPlaces.InResults(u.Path));
            var theirs = Each(baseline, own, (name, holding) => (adopted.Contains(name) && holding.Contains(name)) || Partners(name).Any(holding.Contains),
                (u, obj) => obj.Parameters.Any(p => p.Type is IrUnknownType && u.Path == $"parameters.{p.Name}")
                    || (obj.Results is { } results ? IrUnknownPlaces.InResults(u.Path) && !Past(results, u.Path) : u.Path == "results"));
            return [.. own, .. theirs];

            // The unknowns of one document in the combined one, but for those at a place already said: each in the combined types that
            // take the type it is in, for every object that reaches one, or else where it is, if its object still holds it there.
            List<IrUnknown> Each(IrDocument of, List<IrUnknown> said, Func<string, HashSet<string>, bool> takes, Func<IrUnknown, IrObject, bool> holds)
            {
                var holders = of.Types.Where(t => t.Value.Identity is not null).ToLookup(t => t.Value.Identity?.Path ?? "", StringComparer.Ordinal);
                var placed = of.Unknowns.SelectMany(u => Placed(u).Select(p => (Unknown: p, Listed: p.Object == u.Object))).ToList();

                // An object that lists the unknown itself says it in its own words, before one that another object lists.
                var at = said.Select(u => (u.Object, u.Path)).ToHashSet();
                var listed = placed.Where(p => p.Listed && !at.Contains((p.Unknown.Object, p.Unknown.Path))).Select(p => p.Unknown).Distinct().ToList();
                at.UnionWith(listed.Select(u => (u.Object, u.Path)));
                return [.. listed, .. placed.Where(p => !p.Listed && !at.Contains((p.Unknown.Object, p.Unknown.Path))).Select(p => p.Unknown).Distinct()];

                List<IrUnknown> Placed(IrUnknown unknown)
                {
                    var shared = IrUnknownPlaces.IsShared(unknown.Path);
                    var moved = IrUnknownPlaces.InResults(unknown.Path) && IrPath.TryParse(unknown.Path, out var path, out _) ? Moved(unknown, path) : [];
                    return shared || moved.Count > 0 ? moved
                        : kept.TryGetValue(unknown.Object, out var obj) && holds(unknown, obj) ? [.. Remaining(unknown, obj).Select(at => unknown with { Path = at })]
                        : [];
                }

                // The unknown's place in the combined results, if it is still there and rests on one: where the other database's value is unknown as
                // a whole, nothing is left inside it. Results that can't be listed, and a parameter, have no place to look at.
                List<string> Remaining(IrUnknown unknown, IrObject obj)
                {
                    if (obj.Results is not { } results
                        || !IrPath.TryParse(unknown.Path, out var path, out _)
                        || path is not [IrPathKey { Key: "results" }, IrPathIndex { Index: var set }, ..])
                    {
                        return [unknown.Path];
                    }

                    return set < results.Count ? [.. Places(results[set].Type, Before(of, unknown.Object, set), [.. path.Skip(2)]).Select(rest => IrPath.Render([.. path.Take(2), .. rest]))] : [];
                }

                static List<IrType> Before(IrDocument document, string id, int set) =>
                    document.Objects.FirstOrDefault(o => o.Id == id)?.Results is { } before && set < before.Count ? [before[set].Type] : [];

                // Where the combined type holds the place that the path reaches in the unknown's own, if it rests on an unknown there. Where
                // none of the unknown's own types says at that place that it does, what the combined one says isn't known to be complete, so being
                // there is enough.
                List<IReadOnlyList<IrPathSegment>> Places(IrType type, List<IrType> before, IReadOnlyList<IrPathSegment> path)
                {
                    var told = before.Any(b => IrUnknownPlaces.RestsOnUnknown(of.Types, b, path));
                    return
                    [
                        .. Follow(of, types, type, [], before, path, [])
                            .Where(p => !told || p.Type is IrUnknownType || p.NullableBecause.Any(b => b.Rule == IrNullRule.Unknown))
                            .Select(p => p.Path)
                            .DistinctBy(IrPath.Render),
                    ];
                }

                // Where the renamed function's type, or the results' own, takes the unknown's, the place is in that type.
                List<IrUnknown> Moved(IrUnknown unknown, IReadOnlyList<IrPathSegment> path)
                {
                    // The object type that holds the place: the one whose own path is the longest start of it. A union's variants
                    // share a path, so it may be several, of which a combined type may take one that doesn't have the unknown.
                    var length = path.Count;
                    while (length > 0 && !Holding(length).Any())
                        length--;
                    var holding = Holding(length).ToHashSet(StringComparer.Ordinal);
                    IrPathSegment[] rest = [.. path.Skip(length)];
                    var starts = types
                        .Where(t => takes(t.Key, holding))
                        .SelectMany(t => Places(new IrRef(t.Key), [.. holding.Select(name => new IrRef(name))], rest).Select(place => (t.Key, Start: Start(t.Key), Place: place)))
                        .ToList();
                    return
                    [
                        .. from obj in reached
                           from start in starts
                           where start.Start is not null && obj.Types.Contains(start.Key)
                           select unknown with { Object = obj.Id, Path = IrPath.Render([.. start.Start, .. start.Place]) },
                    ];

                    // Where a combined type is. One taken from the baseline as it is says where it is there, and what is on the way may have moved.
                    IReadOnlyList<IrPathSegment>? Start(string name)
                    {
                        if (types[name].Identity is not { } identity || !IrPath.TryParse(identity.Path, out var at, out _))
                            return null;
                        return adopted.Contains(name) && at.OfType<IrPathColumn>().Any() && at is [IrPathKey { Key: "results" }, IrPathIndex { Index: var set }, ..]
                            && identity.Object is { } owner && kept.TryGetValue(owner, out var obj) && obj.Results is { } results && set < results.Count
                            && Follow(baseline, types, results[set].Type, [], Before(baseline, owner, set), [.. at.Skip(2)], []).FirstOrDefault().Path is { } moved
                            ? [.. at.Take(2), .. moved]
                            : at;
                    }

                    // A recursive function's type is every object's, and another is its own object's alone.
                    IEnumerable<string> Holding(int first) =>
                        holders[IrPath.Render([.. path.Take(first)])].Where(t => t.Value.Identity is { } identity && (identity.Owner == IrTypeOwner.Function || identity.Object == unknown.Object)).Select(t => t.Key);
                }
            }
        }

        /// <summary>
        /// What a path of one database's document reaches in the combined types, from a combined type and the types that database has there: as
        /// <see cref="IrUnknownPlaces.At"/> follows it, but for a column without a name, which is followed to where the combined row holds it.
        /// </summary>
        private IEnumerable<(IReadOnlyList<IrPathSegment> Path, IrType Type, EquatableArray<IrNullReason> NullableBecause)> Follow(
            IrDocument of, Dictionary<string, IrObjectType> types, IrType type, EquatableArray<IrNullReason> because, List<IrType> before, IReadOnlyList<IrPathSegment> rest, IReadOnlyList<IrPathSegment> done)
        {
            if (type is IrUnion union)
                return union.Variants.SelectMany(v => Follow(of, types, v, because, before, rest, done));
            if (rest.Count == 0)
                return [(done, type, because)];

            // A path that names a column by its place is of the variants whose column there has no name.
            before = [.. before.SelectMany(b => b is IrUnion several ? several.Variants : [b])];
            List<(IrPathSegment To, IrType? From)> steps = [(rest[0], null)];
            if (rest[0] is IrPathColumn { Position: var position } && type is IrRef { Name: var name })
            {
                var rows = before.OfType<IrRef>().Where(b => of.Types.TryGetValue(b.Name, out var row) && position <= row.Fields.Count && row.Fields[position - 1].Unnamed).ToList();
                if (rows.Count > 0)
                    steps = [.. rows.SelectMany(b => Held(name, b.Name, position).Select(p => ((IrPathSegment)new IrPathColumn(p), (IrType?)b)))];
            }

            return
                from step in steps
                let next = (step.From is { } one ? [one] : before).SelectMany(b => IrUnknownPlaces.Step(of.Types, b, [], rest[0])).Select(p => p.Type).ToList()
                from place in IrUnknownPlaces.Step(types, type, because, step.To)
                from found in Follow(of, types, place.Type, place.NullableBecause, next, [.. rest.Skip(1)], [.. done, step.To])
                select found;

            // The candidate's types, and the baseline's taken as they are, hold their columns where they had them.
            IEnumerable<int> Held(string combined, string was, int position) =>
                !ReferenceEquals(of, candidate) && positions.TryGetValue((combined, was), out var held) ? held.TryGetValue(position, out var now) ? [now] : []
                : combined == was ? [position]
                : [];
        }

        /// <summary>The names of the combined object types <paramref name="results"/> reach, at any depth.</summary>
        private static HashSet<string> Reached(EquatableArray<IrResult> results, Dictionary<string, IrObjectType> types)
        {
            var reached = new HashSet<string>(StringComparer.Ordinal);
            var pending = new Stack<string>(results.SelectMany(r => IrTypeTree.References(r.Type)));
            while (pending.TryPop(out var name))
            {
                if (reached.Add(name))
                {
                    foreach (var next in types[name].Fields.SelectMany(f => IrTypeTree.References(f.Type)))
                        pending.Push(next);
                }
            }

            return reached;
        }

        /// <summary>
        /// Whether a path is in a result set past <paramref name="results"/>, at <c>results[k]</c> or inside it. The candidate's never
        /// are, since the combined object returns every set the candidate does; only the baseline's sets are cut.
        /// </summary>
        private static bool Past(EquatableArray<IrResult> results, string path) =>
            IrPath.TryParse(path, out var segments, out _) && segments is [IrPathKey { Key: "results" }, IrPathIndex { Index: var index }, ..] && index >= results.Count;
    }
}
