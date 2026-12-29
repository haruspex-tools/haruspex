namespace Haruspex.Ir;

public static partial class IrFit
{
    private sealed partial class ObjectWalk
    {
        /// <summary>
        /// The pairs of type names followed so far, accepting first, which ends the walk at a recursive type. A pair met in JSON and out of it is
        /// followed in each, since a date is written otherwise in the two; so is one met beside other variants of a union, which refuse keys.
        /// </summary>
        private readonly HashSet<Followed> followed = [];

        /// <summary>A pair of type names, and what about its place changes the answer.</summary>
        private sealed record Followed(string Accepting, string Given, bool InJson, Collections.EquatableArray<IrType> Beside);

        /// <summary>
        /// The walk over two types at one place: whether every value of the one given (<c>given</c>) is one the other
        /// (<c>accepting</c>) accepts. Which document each is from depends on the flow: for a result the application's type
        /// accepts, for a parameter the procedure's does. A finding always has the application's claim before and the database's
        /// after, whichever accepts.
        /// </summary>
        /// <remarks>
        /// A union is tried variant by variant: a value fits it when it fits one variant whole. A trial walks into findings of its
        /// own, with a copy of the pairs followed, so a variant that doesn't fit leaves nothing behind: had a pair it followed
        /// been kept, a later walk would take that pair as fitting.
        /// </remarks>
        private sealed partial class Values(
            ObjectWalk walk, Flow flow, List<IrFitFinding> findings, HashSet<Followed>? trial = null, bool json = false)
        {
            private readonly HashSet<Followed> followed = trial ?? walk.followed;

            /// <summary>Whether the values flow from the database to the application.</summary>
            private bool Returned => flow != Flow.Parameters;

            /// <summary>Whether a place's values arrive as JSON writes them: a JSON result's, or those in JSON text a column holds.</summary>
            private bool InJson(IrPathSegment[] path) => json || path.Any(s => s is IrPathJson);

            private IrDocument Accepting => Returned ? walk.Application : walk.Database;

            private IrDocument Given => Returned ? walk.Database : walk.Application;

            /// <summary>Why a value that doesn't fit is refused, in the application's terms.</summary>
            private string Refusal => Returned
                ? "the application's schema refuses some of what the procedure may now return"
                : "the application may send what the procedure no longer takes";

            /// <summary>Whether every value of the type given is one the accepting type takes, beside the types a value at the place may have instead (<see cref="AtKey"/>).</summary>
            public void Type(IrPathSegment[] path, IrType accepting, IrType given, IReadOnlyList<IrType>? beside = null)
            {
                beside ??= [];
                switch (accepting, given)
                {
                    // In a result, an unknown is written as a schema that accepts anything (z.unknown(), {}). For a parameter it is
                    // the procedure's type that accepts, and nothing is known of what that takes.
                    case (IrUnknownType, _) when Returned:
                        return;
                    case (IrUnknownType, _):
                        Refuse(IrChangeKind.TypeChanged, path, "the procedure's type of it isn't known, so it can't be shown to take what the application may send", IrClaimText.Type(accepting), IrClaimText.Type(given));
                        return;
                    case (_, IrUnknownType unknown):
                        if (Returned)
                            Refuse(IrChangeKind.BecameUnknown, path, "the application's schema can't be shown to accept it", IrClaimText.Type(accepting), IrWireNames.Of(unknown.Reason));
                        else
                            Refuse(IrChangeKind.TypeChanged, path, Refusal, IrClaimText.Type(accepting), IrClaimText.Type(given));
                        return;
                    case (IrUnion union, IrUnion variants):
                        foreach (var variant in variants.Variants)
                            OneOf(path, union, variant, beside);
                        return;
                    case (IrUnion union, _):
                        OneOf(path, union, given, beside);
                        return;
                    case (_, IrUnion variants):
                        foreach (var variant in variants.Variants)
                            Type(path, accepting, variant, beside);
                        return;
                }

                // Any JSON (0.28) is held only where JSON is, so it accepts whatever is given there; narrowed to an object or an array,
                // it accepts only what is one.
                if (accepting is IrAnyJson any)
                {
                    if (any.ObjectOrArray && given is not (IrArray or IrTuple or IrRecord or IrRef or IrAnyJson { ObjectOrArray: true }))
                        Refuse(IrChangeKind.TypeChanged, path, Refusal, IrClaimText.Type(accepting), IrClaimText.Type(given));
                    return;
                }

                if (accepting.GetType() != given.GetType())
                {
                    Refuse(IrChangeKind.TypeChanged, path, Refusal, IrClaimText.Type(accepting), IrClaimText.Type(given));
                    return;
                }

                switch (accepting)
                {
                    case IrScalar scalar:
                        Scalar(path, scalar, (IrScalar)given);
                        break;
                    case IrArray array:
                        Array(path, array, (IrArray)given, beside);
                        break;
                    case IrTuple tuple:
                        Tuple(path, tuple, (IrTuple)given, beside);
                        break;
                    case IrRecord record:
                        var values = (IrRecord)given;
                        IrPathSegment[] inside = [.. path, new IrPathValues()];
                        Nullability(inside, record.ValuesNullableBecause, values.ValuesNullableBecause);
                        Type(inside, record.Values, values.Values, [.. beside.SelectMany(ValuesOf)]);
                        break;
                    case IrRef reference:
                        Reference(path, reference.Name, ((IrRef)given).Name, beside);
                        break;
                    case IrJsonText text:
                        JsonText(path, text, (IrJsonText)given, beside);
                        break;
                    case IrImport:
                        // The application's own type, named in its config file: only the same one is known to accept the same values.
                        if (accepting != given)
                            Refuse(IrChangeKind.TypeChanged, path, Refusal, IrClaimText.Type(accepting), IrClaimText.Type(given));
                        break;
                    case IrUnion or IrUnknownType or IrAnyJson:
                        // Each is decided above, before the kinds are compared.
                        break;
                }
            }

            /// <summary>
            /// A value that must fit one of a union's variants whole: each is tried beside the others. When none fits, the union is refused whole, or,
            /// where a key its schema refuses is all that keeps the value out of one, for what keeps it out of the nearest.
            /// </summary>
            private void OneOf(IrPathSegment[] path, IrUnion union, IrType given, IReadOnlyList<IrType> beside)
            {
                var trials = new List<List<IrFitFinding>>();
                List<IrType> outer = [.. beside.Except(union.Variants)];
                foreach (var variant in union.Variants)
                {
                    var trial = new List<IrFitFinding>();
                    new Values(walk, flow, trial, [.. followed], json).Type(path, variant, given, Returned ? [.. union.Variants.Where(v => v != variant), .. outer] : []);
                    if (trial.All(f => f.Verdict == IrFitVerdict.Ignored))
                    {
                        findings.AddRange(trial);
                        return;
                    }

                    trials.Add([.. trial.Where(f => f.Verdict == IrFitVerdict.Refused)]);
                }

                // The nearest is the one with the fewest changes, and of those one that has every key: its own key widened, say, rather than another's added.
                // One changed at its own place is another kind of value, and not near.
                var at = IrPath.Render(path);
                if (trials.Any(t => t.All(OfKey)))
                    findings.AddRange(trials.Where(t => t.All(f => OfKey(f) || f.Change.Path != at)).OrderBy(t => t.Count).ThenBy(t => t.Any(OfKey)).First());
                else
                    Refuse(IrChangeKind.TypeChanged, path, Refusal, IrClaimText.Type(union), IrClaimText.Type(given));

                static bool OfKey(IrFitFinding finding) => finding.Why is ListedBeside or MayBeBeside or StrictRefuses;
            }

            private void Scalar(IrPathSegment[] path, IrScalar accepting, IrScalar given)
            {
                if (accepting.Kind != given.Kind)
                {
                    Refuse(IrChangeKind.TypeChanged, path, Refusal, IrClaimText.Type(accepting), IrClaimText.Type(given));
                    return;
                }

                var was = accepting.Facets ?? new IrFacets();
                var now = given.Facets ?? new IrFacets();
                if (accepting.Format != given.Format)
                {
                    // Integers of another size are numbers alike, checked by the range each format allows; any other format is
                    // another form of value (a bigint in a row arrives as a string, a decimal as a number of another precision).
                    if (Range(accepting) is not { } wide || Range(given) is not { } narrow || !Within(Lower(was.Min, wide.Min), Upper(was.Max, wide.Max), Lower(now.Min, narrow.Min), Upper(now.Max, narrow.Max), now.Values))
                    {
                        Refuse(IrChangeKind.TypeChanged, path, Refusal, IrClaimText.Type(accepting), IrClaimText.Type(given));
                        return;
                    }
                }
                else
                {
                    if (was.Min is { } least && !AtLeast(least, now.Min, now.Values))
                        Refuse(IrChangeKind.MinChanged, path, Refusal, IrClaimText.Min(was.Min), IrClaimText.Min(now.Min));
                    if (was.Max is { } most && !AtMost(most, now.Max, now.Values))
                        Refuse(IrChangeKind.MaxChanged, path, Refusal, IrClaimText.Max(was.Max), IrClaimText.Max(now.Max));
                }

                // A whole number (0.49) is met by one of an integer format or a decimal of no places, or another whole number.
                if (was.Whole is not null && now.Whole is null && !IrIntegers.IsInteger(given.Format) && now.Digits is not { Scale: 0 })
                    Refuse(IrChangeKind.WholeChanged, path, Refusal, IrClaimText.Whole(was.Whole), IrClaimText.Whole(now.Whole));

                // A step (0.49) is never refused here. It is only in a parameter's declared content, which the content judge weighs
                // with a witness; where a result shares the type, the application's schema has it only as a note and takes any number
                // (docs/decisions/0194-a-declared-step-is-checked-before-it-is-sent.md), so a result's step dropped breaks nothing.

                // An xml parameter typed by a schema collection, which the IR names but doesn't hold: one that narrows an element fails
                // the old call under the same name (observed: 6926). Untyped xml takes any well-formed XML, whatever was sent before.
                if (flow == Flow.Parameters && accepting.Kind == IrScalarKind.Xml && !string.Equals(accepting.Sql, "xml", StringComparison.OrdinalIgnoreCase))
                {
                    Refuse(IrChangeKind.TypeUnproven, path, "the IR doesn't hold its definition (an xml schema collection), which may have changed under its name", accepting.Sql, given.Sql);
                    return;
                }

                if (Loss(path, accepting, given) is { } loss)
                    Refuse(IrChangeKind.SqlTypeChanged, path, loss, accepting.Sql, given.Sql);

                Length(path, was, now);
                if (was.Digits is { } digits && !(now.Digits is { } fewer && fewer.Scale <= digits.Scale && fewer.Precision - fewer.Scale <= digits.Precision - digits.Scale))
                    Refuse(IrChangeKind.DigitsChanged, path, Refusal, IrClaimText.Digits(was.Digits), IrClaimText.Digits(now.Digits));
                ValueSet(path, was.Values, now.Values);
            }

            /// <summary>
            /// What a value may lose where only the SQL types tell the two apart; null where nothing. A row's value is the driver's own, whatever its
            /// type is called, but a date in JSON is text its schema holds to the type's own form. A string whose
            /// length is limited is judged by it, which is counted in another unit in a code page and out of one.
            /// </summary>
            private string? Loss(IrPathSegment[] path, IrScalar accepting, IrScalar given)
            {
                var dated = accepting.Kind is IrScalarKind.Date or IrScalarKind.Time or IrScalarKind.Datetime;
                if (flow == Flow.Results)
                {
                    return dated && InJson(path) && !IrDateTimes.TakesWritten(accepting.Sql, given.Sql)
                        ? "the server writes it in JSON with seconds the application's schema refuses, such as another number of digits after the point"
                        : null;
                }

                if (accepting.Kind == IrScalarKind.String && accepting.Facets?.Length is not null)
                    return null;
                if (flow == Flow.Parameters)
                    return IrSqlTypes.Loss(accepting, given) is { } sent ? $"the procedure's type {sent}" : null;
                return IrSqlTypes.Loss(accepting, given) is { } back ? $"it comes back as the type the application declares, which {back}"
                    : dated && !IrDateTimes.TakesBack(accepting.Sql, given.Sql) ? "it comes back as the type the application declares, which gives a datetime's .997 as .9966667"
                    : null;
            }

            /// <summary>
            /// The lengths: what is given may be no longer than what accepts, in the same unit, and exactly as long when that is
            /// fixed; and no shorter than its minimum, in UTF-16 code units, of which a fixed length given in bytes may hold fewer
            /// (<see cref="IrLength.FewestUtf16Units"/>). A length counted in another unit can't be compared, so it doesn't fit.
            /// </summary>
            private void Length(IrPathSegment[] path, IrFacets was, IrFacets now)
            {
                if (was.Length is { } length && !(now.Length is { } given
                    && (given.Unit, given.Encoding) == (length.Unit, length.Encoding)
                    && (length.IsFixed ? given.IsFixed && given.Value == length.Value : given.Value <= length.Value)))
                {
                    Refuse(IrChangeKind.LengthChanged, path, Refusal, IrClaimText.Length(was.Length), IrClaimText.Length(now.Length));
                }

                // What the value now guarantees, its minimum or a fixed length's fewest code units, must imply the minimum accepted.
                if (was.MinLength is { } minimum && now.MinLength?.Implies(minimum) != true
                    && !(now.Length is { IsFixed: true } filled && new IrMinLength(filled.FewestUtf16Units, filled.From).Implies(minimum)))
                {
                    Refuse(IrChangeKind.MinLengthChanged, path, Refusal, IrClaimText.MinLength(was.MinLength), IrClaimText.MinLength(now.MinLength));
                }
            }

            /// <summary>
            /// The value sets: every value given must be one of the accepting set's, matched as that set matches. A value of an exact
            /// set is matched by any set that lists it, a padded one listing it without its trailing spaces; a set matched otherwise fits
            /// only one matched the same way, by the same fold.
            /// </summary>
            private void ValueSet(IrPathSegment[] path, IrValueSet? was, IrValueSet? now)
            {
                if (was is null)
                    return;
                if (now is null)
                {
                    Refuse(IrChangeKind.ValueSetRemoved, path, Refusal, IrClaimText.Items(was.Items), null);
                    return;
                }

                // An exact item is one of a padded set's when it is but for its trailing spaces.
                var padded = was.Match is IrPaddedMatch && now.Match is IrExactMatch;
                var added = now.Items.Where(i => !was.Items.Contains(i) && !(padded && i.IsString && was.Items.Contains(i with { Text = i.Text.TrimEnd(' ') }))).ToList();
                if (added.Count > 0)
                {
                    Refuse(IrChangeKind.ValuesAdded, path, Refusal, null, IrClaimText.Items(added));
                    return;
                }

                // A canonical match carries its fold, so two are equal only where the fold means the same in both documents. Two folds
                // of one name that differ are said as that, by the name alone on both sides (IrChange), not as a match that changed.
                if (was.Match is IrCanonicalMatch { FoldName: var before } wasCanonical && now.Match is IrCanonicalMatch { FoldName: var after } nowCanonical && before == after && wasCanonical.Fold != nowCanonical.Fold)
                    Refuse(IrChangeKind.ValueMatchChanged, path, Refusal, before, after);
                else if (now.Match is not IrExactMatch && now.Match != was.Match)
                    Refuse(IrChangeKind.ValueMatchChanged, path, Refusal, Match(was), Match(now));

                static string Match(IrValueSet set) => IrWireNames.Of(set.Match) + (set.Match is IrCanonicalMatch canonical ? $" ({canonical.FoldName})" : "");
            }

            private void Array(IrPathSegment[] path, IrArray accepting, IrArray given, IReadOnlyList<IrType> beside)
            {
                if ((given.MinItems ?? 0) < (accepting.MinItems ?? 0) || (accepting.MaxItems is { } most && !(given.MaxItems <= most)))
                    Refuse(IrChangeKind.ItemsBoundsChanged, path, Refusal, IrClaimText.Items(accepting.MinItems, accepting.MaxItems), IrClaimText.Items(given.MinItems, given.MaxItems));

                IrPathSegment[] items = [.. path, new IrPathItems()];
                Nullability(items, accepting.ItemsNullableBecause, given.ItemsNullableBecause);
                Type(items, accepting.Items, given.Items, [.. beside.SelectMany(ItemsOf)]);
            }

            private void Tuple(IrPathSegment[] path, IrTuple accepting, IrTuple given, IReadOnlyList<IrType> beside)
            {
                if (accepting.Items.Count != given.Items.Count)
                {
                    Refuse(IrChangeKind.TypeChanged, path, Refusal, IrClaimText.Type(accepting), IrClaimText.Type(given));
                    return;
                }

                for (var i = 0; i < accepting.Items.Count; i++)
                {
                    IrPathSegment[] element = [.. path, new IrPathIndex(i)];
                    Nullability(element, accepting.Items[i].NullableBecause, given.Items[i].NullableBecause);
                    Type(element, accepting.Items[i].Type, given.Items[i].Type, [.. beside.SelectMany(b => ItemsOf(b, i, accepting.Items.Count))]);
                }
            }

            private void JsonText(IrPathSegment[] path, IrJsonText accepting, IrJsonText given, IReadOnlyList<IrType> beside)
            {
                // JSON text whose content isn't typed is checked as a string, which any JSON text is.
                if (accepting.Content is not { } content)
                    return;
                if (given.Content is { } inside)
                    Type([.. path, new IrPathJson()], content, inside, [.. beside.OfType<IrJsonText>().Select(t => t.Content).OfType<IrType>()]);
                else
                    Refuse(IrChangeKind.TypeChanged, path, Refusal, IrClaimText.Type(accepting), IrClaimText.Type(given));
            }

            /// <summary>A keyed field's key (<see cref="IrKeyedRow.Fields"/> names every one).</summary>
            private static string KeyOf(IrField field) => field.Name ?? IrKeyedRow.Key;

            /// <summary>
            /// An object type on each side, compared field by field, once for each pair of names. A key the accepting type doesn't
            /// list is set aside, or refused under <c>"objects": "strict"</c> or where another variant of a union may have it
            /// (<see cref="Listed"/>); a key it lists must arrive whenever it requires it. An open type (<see cref="IrObjectType.Open"/>) takes any key,
            /// and one given may hold any, of any JSON value.
            /// A key's order is no matter: an object is read by its keys' names.
            /// </summary>
            private void Reference(IrPathSegment[] path, string accepting, string given, IReadOnlyList<IrType> beside)
            {
                beside = [.. beside.Where(b => b is not IrRef same || same.Name != accepting).SelectMany(Flat).Distinct()];
                if (!followed.Add(new Followed(accepting, given, InJson(path), [.. beside])))
                    return;

                // The application reads a row by its keys, so columns without a name are compared as the key "" it finds them
                // under (IrKeyedRow): a column given a name is a key gone and a key added.
                var accepted = IrKeyedRow.Fields(Accepting.Types[accepting]);
                var sent = IrKeyedRow.Fields(Given.Types[given]);
                var fields = sent.ToDictionary(KeyOf, StringComparer.Ordinal);
                var known = accepted.ToDictionary(KeyOf, StringComparer.Ordinal);
                var (takesAny, mayHoldAny) = (Accepting.Types[accepting].Open, Given.Types[given].Open);
                foreach (var field in accepted)
                {
                    IrPathSegment[] at = [.. path, new IrPathKey(KeyOf(field))];
                    if (!fields.TryGetValue(KeyOf(field), out var arrives))
                    {
                        // A key the schema already allows to be left out may go: it then never arrives, which it accepts.
                        if (field.Presence == IrPresence.Always)
                            Refuse(IrChangeKind.FieldRemoved, at, "the application's schema requires the key", IrClaimText.Value(field.Type, field.Nullable), null);
                        else if (Returned && mayHoldAny && !TakesAnyValue(field))
                            Refuse(IrChangeKind.FieldRemoved, at, "the object may now hold any key, so this one may arrive with a value of any type", IrClaimText.Value(field.Type, field.Nullable), null);
                        continue;
                    }

                    // A key left out when null never arrives as null: its null reasons are why it may be left out, which a schema that
                    // lets the key be left out whatever its value accepts. A schema that requires the key is still refused it here:
                    // the key may be missing, which the IR says as nullable.
                    if (!(arrives.Presence == IrPresence.OmittedWhenNull && field.Presence == IrPresence.Optional))
                        Nullability(at, field.NullableBecause, arrives.NullableBecause);
                    if (field.Presence == IrPresence.Always && arrives.Presence != IrPresence.Always)
                        Refuse(IrChangeKind.PresenceChanged, at, "the application's schema requires the key", IrWireNames.Of(field.Presence), IrWireNames.Of(arrives.Presence));

                    // A key left out when null that is never null is always there, so the schemas require it too. One that may now be
                    // left out when null is refused above, as nullable; one that may be left out whatever its value, here, unless it may
                    // also be null, which the null-sent rule below refuses as the same presence change.
                    if (field.Presence == IrPresence.OmittedWhenNull && !field.Nullable && arrives.Presence == IrPresence.Optional && !arrives.Nullable)
                        Refuse(IrChangeKind.PresenceChanged, at, "the application's schema requires the key", IrWireNames.Of(field.Presence), IrWireNames.Of(arrives.Presence));

                    // A key left out when null is written as optional and never null: it may now come as null.
                    if (field.Presence == IrPresence.OmittedWhenNull && arrives.Presence != IrPresence.OmittedWhenNull && arrives.NullableBecause.Count > 0)
                        Refuse(IrChangeKind.PresenceChanged, at, "the application's schema has the key left out when null, and refuses a null", IrWireNames.Of(field.Presence), IrWireNames.Of(arrives.Presence));
                    Type(at, field.Type, arrives.Type, [.. beside.SelectMany(b => AtKey(b, KeyOf(field)))]);
                }

                // An open type's schema keeps a key it doesn't list, whatever its value.
                if (Returned && takesAny)
                    return;

                var strict = walk.Options.StrictObjects;
                if (Returned && mayHoldAny)
                {
                    var listed = beside.Any(b => Listed(b).Any(k => !known.ContainsKey(k))) || Closed(path, beside);
                    Report(
                        IrChangeKind.TypeChanged,
                        path,
                        strict || listed ? IrFitVerdict.Refused : IrFitVerdict.Ignored,
                        listed ? MayBeBeside : strict ? StrictRefuses : "the application's schema strips a key it doesn't list",
                        IrClaimText.Openness(Accepting.Types[accepting]),
                        IrClaimText.Openness(Given.Types[given]));
                }

                foreach (var field in sent.Where(f => !known.ContainsKey(KeyOf(f))))
                {
                    var why = !Returned ? null : beside.Any(b => Listed(b).Contains(KeyOf(field))) ? ListedBeside : Closed(path, beside) ? MayBeBeside : null;
                    Report(
                        IrChangeKind.FieldAdded,
                        [.. path, new IrPathKey(KeyOf(field))],
                        strict || why is not null ? IrFitVerdict.Refused : IrFitVerdict.Ignored,
                        why ?? (strict ? StrictRefuses : "the application's schema strips a key it doesn't list"),
                        null,
                        IrClaimText.Value(field.Type, field.Nullable));
                }
            }

            /// <summary>A value given that may be null, where the accepting one never is.</summary>
            private void Nullability(IrPathSegment[] path, Collections.EquatableArray<IrNullReason> accepting, Collections.EquatableArray<IrNullReason> given)
            {
                if (accepting.Count == 0 && given.Count > 0)
                    Refuse(IrChangeKind.BecameNullable, path, "the application's schema refuses null", null, null);
            }

            private void Refuse(IrChangeKind kind, IrPathSegment[] path, string why, string? accepting, string? given) =>
                Report(kind, path, IrFitVerdict.Refused, why, accepting, given);

            /// <summary>A finding, with the application's claim before and the database's after, whichever of the two accepts.</summary>
            private void Report(IrChangeKind kind, IrPathSegment[] path, IrFitVerdict verdict, string why, string? accepting, string? given)
            {
                var (before, after) = Returned ? (accepting, given) : (given, accepting);
                walk.Add(findings, kind, path, verdict, why, before, after);
            }

            /// <summary>
            /// The range of values an integer format allows, where formats of other sizes are compared by range: in a result, the
            /// formats a row and JSON both deliver as a number; for a parameter, every integer, since the server converts what is
            /// sent to the type it declares. Null for any other format.
            /// </summary>
            private (string Min, string Max)? Range(IrScalar scalar) => scalar.Format switch
            {
                IrFormat.Uint8 => ("0", "255"),
                IrFormat.Int16 => ("-32768", "32767"),
                IrFormat.Int32 => ("-2147483648", "2147483647"),
                IrFormat.Int64 when flow == Flow.Parameters => ("-9223372036854775808", "9223372036854775807"),
                _ => null,
            };

            private static IrBound Lower(IrBound? own, string range) => own ?? new IrBound(range, true, new IrFactSource(IrFactSourceKind.Type, ""));

            private static IrBound Upper(IrBound? own, string range) => own ?? new IrBound(range, true, new IrFactSource(IrFactSourceKind.Type, ""));

            /// <summary>Whether a range given lies within one that accepts.</summary>
            private static bool Within(IrBound min, IrBound max, IrBound givenMin, IrBound givenMax, IrValueSet? values) =>
                AtLeast(min, givenMin, values) && AtMost(max, givenMax, values);

            /// <summary>
            /// Whether every value given is at least <paramref name="least"/>: its own lower bound is as high, or every value of its
            /// exact set is (a set of a type's values keeps the type's own range as its bounds, which may be wider).
            /// </summary>
            private static bool AtLeast(IrBound least, IrBound? given, IrValueSet? values) =>
                (given is { } bound && IrNumbers.Compare(bound.Value, least.Value) is var order && (order > 0 || (order == 0 && (least.Inclusive || !bound.Inclusive))))
                || (Numbers(values) is { } items && items.All(v => IrNumbers.Compare(v, least.Value) is var each && (each > 0 || (each == 0 && least.Inclusive))));

            /// <summary>Whether every value given is at most <paramref name="most"/>, as <see cref="AtLeast"/> is for a lower bound.</summary>
            private static bool AtMost(IrBound most, IrBound? given, IrValueSet? values) =>
                (given is { } bound && IrNumbers.Compare(bound.Value, most.Value) is var order && (order < 0 || (order == 0 && (most.Inclusive || !bound.Inclusive))))
                || (Numbers(values) is { } items && items.All(v => IrNumbers.Compare(v, most.Value) is var each && (each < 0 || (each == 0 && most.Inclusive))));

            /// <summary>The numbers of an exact set of numbers, or null.</summary>
            private static List<string>? Numbers(IrValueSet? values) =>
                values is { Match: IrExactMatch } set && set.Items.All(i => !i.IsString) ? [.. set.Items.Select(i => i.Text)] : null;
        }
    }
}
