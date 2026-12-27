using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json;
using Haruspex.Collections;

namespace Haruspex.Ir;

public static partial class IrFit
{
    private sealed partial class ObjectWalk
    {
        /// <summary>The findings this walk adds to.</summary>
        private List<IrFitFinding> Found => findings;

        /// <summary>
        /// A parameter's JSON content, judged only under <see cref="IrFitOptions.Content"/>: what the application may send, the
        /// baseline's content, against what the procedure now takes, the candidate's. A refusal has a witness, a value the one
        /// admits and the other refuses; what can't be decided either way is a finding the application sets aside, never a refusal.
        /// Why: docs/decisions/0185-a-baseline-s-json-content-is-judged-by-a-witness.md.
        /// </summary>
        private void Content(IrPathSegment[] path, IrParameter sent, IrParameter taken)
        {
            IrPathSegment[] json = [.. path, new IrPathJson()];
            var plain = sent.JsonContent is null && sent.ContentNotInferred is null && sent.Type is IrScalar { Kind: IrScalarKind.String };
            switch (sent.JsonContent, taken.JsonContent)
            {
                case ({ } was, { } now):
                    new ContentWalk(this, json, (was, Application), (now, Database), sent.Content is not null && taken.Content is null, taken.Content is not null, sent.Type, taken.Type).Judge();
                    break;
                case (null, not null) when plain && !Options.BaselineInferred:
                    Add(findings, IrChangeKind.ContentUndecided, json, IrFitVerdict.Ignored,
                        "the baseline is an IR file, where a string parameter doesn't say whether its procedure reads it as JSON (a combined document leaves it a string where the two databases read it otherwise), so what the application may send isn't known");
                    break;
                case (null, { } now) when plain:
                    new ContentWalk(this, json, (new IrAnyJson(), Application), (now, Database), false, taken.Content is not null, sent.Type, taken.Type).Judge();
                    break;
                case (null, not null) when sent.ContentNotInferred is { } stopped:
                    Add(findings, IrChangeKind.ContentUndecided, json, IrFitVerdict.Ignored,
                        $"the baseline's procedure reads it in a way haruspex doesn't follow ({IrWireNames.Of(stopped.Because)}), so what the application may send isn't known");
                    break;
                case ({ }, null) when taken.ContentNotInferred is { } stopped:
                    Add(findings, IrChangeKind.ContentUndecided, json, IrFitVerdict.Ignored,
                        $"the procedure now reads it in a way haruspex doesn't follow ({IrWireNames.Of(stopped.Because)}), so what it takes isn't known");
                    break;
            }
        }

        /// <summary>
        /// The walk over one parameter's content: the baseline's type (<c>b</c>, what the application may send) against the
        /// candidate's (<c>c</c>, what the procedure takes), place by place. Where inclusion can't be proved, it builds a witness
        /// whole, the value at that place inside fillers both admit, and keeps it only where the evaluator says the baseline admits
        /// it, the candidate refuses it, and the candidate admits it once that one place is repaired: the repair says what the
        /// difference is. Where the baseline's content is declared and the candidate's inferred (<c>notShown</c>), no witness is shown
        /// to run on the baseline, so each is said as undecided, not refused.
        /// </summary>
        private sealed partial class ContentWalk(
            ObjectWalk walk, IrPathSegment[] root, (IrType Type, IrDocument Document) given, (IrType Type, IrDocument Document) taken,
            bool notShown, bool declared, IrType givenSql, IrType takenSql)
        {
            /// <summary>How deep into the content the walk goes before it calls a place undecided.</summary>
            private const int Deepest = 12;

            /// <summary>A null reason for the places of a type that stands for any JSON, which may each be null.</summary>
            private static readonly IrNullReason AnyNull = new(IrNullRule.Parameter, "");

            private readonly IrDocument b = given.Document;

            private readonly IrDocument c = taken.Document;

            private readonly HashSet<(string Path, IrChangeKind Kind, Form Sent)> said = [];

            private readonly HashSet<(IrType Given, IrType Taken)> proving = [];

            private readonly HashSet<(string Given, string Taken)> paired = [];

            private readonly Dictionary<string, JsonElement?> parsed = new(StringComparer.Ordinal);

            /// <summary>What a witness shows once repaired.</summary>
            private enum Cause
            {
                /// <summary>A key the procedure requires, left out.</summary>
                Required,

                /// <summary>A value the procedure takes otherwise, or not at all, at a place it reads.</summary>
                Narrowed,

                /// <summary>A key the procedure no longer reads.</summary>
                Lost,
            }

            /// <summary>A finding found under a place, kept until the place's alternatives are weighed.</summary>
            /// <remarks>
            /// <see cref="Sent"/> is the form of the value sent where a kind is no longer taken: an object, an array or, for any
            /// scalar, <see cref="Form.Other"/>, so that an object and an array sent where the procedure now takes neither are each
            /// said, and a string, a number and a boolean once.
            /// </remarks>
            private sealed record Found(Cause Cause, IrChangeKind Kind, EquatableArray<IrPathSegment> Path, string? Before, string? After, string Witness, Form Sent = Form.Other);

            /// <summary>What a place found: findings with witnesses, and places that couldn't be decided.</summary>
            private sealed class Findings
            {
                public List<Found> Witnessed { get; } = [];

                public List<(EquatableArray<IrPathSegment> Path, string Why)> Undecided { get; } = [];
            }

            /// <summary>A place in the content: its path below the parameter's JSON, how a value there is put into a whole value, and its depth.</summary>
            private sealed record Place(EquatableArray<IrPathSegment> Path, Func<string, string?> Embed, int Depth);

            public void Judge()
            {
                var found = new Findings();
                Judge(given.Type, taken.Type, new Place([], v => v, 0), found, [], []);
                foreach (var f in found.Witnessed)
                    Say(f);
                foreach (var (path, why) in found.Undecided)
                {
                    if (said.Add((IrPath.Render(path), IrChangeKind.ContentUndecided, Form.Other)))
                        walk.Add(walk.Found, IrChangeKind.ContentUndecided, [.. root, .. path], IrFitVerdict.Ignored, why);
                }
            }

            private void Say(Found f)
            {
                IrPathSegment[] path = [.. root, .. f.Path];
                if (!said.Add((IrPath.Render(path), f.Kind, f.Sent)))
                    return;
                if (notShown && f.Cause != Cause.Lost)
                {
                    // A declared baseline against inferred content: the declaration says what the application sends, not what the
                    // baseline's procedure took, and the IR keeps no inferred content beside it, so the witness isn't shown to run on
                    // the baseline, and a refusal must be (0185's known gaps).
                    if (said.Add((IrPath.Render(path), IrChangeKind.ContentUndecided, Form.Other)))
                    {
                        walk.Add(walk.Found, IrChangeKind.ContentUndecided, path, IrFitVerdict.Ignored,
                            $"the application may send {f.Witness}, which the procedure now fails on or loses, but the baseline's content is declared, so it isn't shown that the baseline's procedure took it");
                    }

                    return;
                }

                var (verdict, why) = f.Cause switch
                {
                    Cause.Lost => (IrFitVerdict.Ignored, $"the application may send {f.Witness}, and the procedure no longer reads the key, which it sets aside"),
                    _ when declared => (IrFitVerdict.Refused, $"the application may send {f.Witness}, which the procedure's declared schema no longer allows"),
                    Cause.Required => (IrFitVerdict.Refused, $"the application may send {f.Witness}, which the procedure now fails on: a strict read certain to run requires the key"),
                    _ => (IrFitVerdict.Refused, $"the application may send {f.Witness}, which the procedure now fails on or loses"),
                };
                walk.Add(walk.Found, f.Kind, path, verdict, why, f.Before, f.After);
            }

            // ---- the walk --------------------------------------------------------------------------------------------------

            private void Judge(IrType sent, IrType takes, Place place, Findings into, EquatableArray<IrKeyRead> readsBefore, EquatableArray<IrKeyRead> reads)
            {
                var outer = (converting, wasRead, nowRead);
                (wasRead, nowRead) = (readsBefore, reads);
                converting = Flatten(sent).Any(v => v is IrScalar { Kind: IrScalarKind.Number }) && !Flatten(sent).Any(v => v is IrScalar { Kind: IrScalarKind.Boolean });
                foreach (var variant in Expand(sent))
                    One(variant, takes, place, into, reads);
                (converting, wasRead, nowRead) = outer;
            }

            /// <summary>
            /// Whether the place being judged may hold a number and a string, but no boolean, in the baseline: inferred, that is a
            /// numeric column, which converts text, so a string sent there is written as digits, which it takes ("0001" at int), not
            /// as "x", which it refuses (245). A string column keeps a boolean too.
            /// </summary>
            private bool converting;

            /// <summary>One variant of what is sent against everything the procedure takes at the place, whose value it reads as <paramref name="reads"/> say, where they are given.</summary>
            private void One(IrType sent, IrType takes, Place place, Findings into, EquatableArray<IrKeyRead> reads)
            {
                proving.Clear();
                if (Included(sent, takes, reads))
                    return;
                if (place.Depth > Deepest)
                {
                    into.Undecided.Add((place.Path, "the content nests deeper than the check follows, so it can't be shown either way that the procedure takes what the application may send there"));
                    return;
                }

                var shape = Shape(sent);
                var alike = Flatten(takes).Where(t => Shape(t) == shape && t is not IrAnyJson).ToList();
                if (alike.Count == 0)
                {
                    if (!Kind(sent, takes, place, into))
                        into.Undecided.Add((place.Path, Undecided));
                    return;
                }

                // The keys any object the procedure takes here lists: one of them is read at this place, so not lost, whichever
                // variant a witness falls outside of.
                var read = alike.Where(t => t is IrRef or IrRecord).SelectMany(t => KeysOf(t, c) is var k && k.Other is null ? k.Fields.Select(Named) : ["*"]).ToHashSet(StringComparer.Ordinal);
                var trials = alike.Select(t =>
                {
                    var trial = new Findings();
                    Pair(sent, t, takes, place, trial, read, reads);
                    return trial;
                }).ToList();
                if (trials.Any(t => t.Witnessed.Count > 0))
                {
                    into.Witnessed.AddRange(trials.SelectMany(t => t.Witnessed));

                    // Another place's is said beside it; at the refusal's own place it would only say the same less surely.
                    if (trials is [var only])
                        into.Undecided.AddRange(only.Undecided.Where(u => !only.Witnessed.Any(w => w.Path == u.Path)));
                    return;
                }

                if (alike.Count == 1 && trials[0].Undecided.Count > 0)
                    into.Undecided.AddRange(trials[0].Undecided);
                else
                    into.Undecided.Add((place.Path, Undecided));
            }

            private const string Undecided = "it can't be shown either way that the procedure takes everything the application may send there";

            /// <summary>A kind of value the procedure no longer takes at the place at all.</summary>
            private bool Kind(IrType sent, IrType takes, Place place, Findings into)
            {
                var repair = Filler(takes, c);
                foreach (var w in Candidates(sent, b).Where(w => Admits(w, sent, b) == IrJsonAnswer.Yes && Admits(w, takes, c) == IrJsonAnswer.No && WasKept(w)))
                {
                    if (Offer(into, Cause.Narrowed, IrChangeKind.TypeChanged, place.Path, Claim(sent), Claim(takes), place.Embed(w), repair is null ? null : place.Embed(repair), Shape(sent) is Form.Object or Form.Array ? Shape(sent) : Form.Other))
                        return true;
                }

                return false;
            }

            private void Pair(IrType sent, IrType takes, IrType all, Place place, Findings into, IReadOnlySet<string> read, EquatableArray<IrKeyRead> reads)
            {
                switch (sent, takes)
                {
                    case (IrArray s, IrArray t):
                        Arrays(s, t, place, into);
                        break;
                    case (IrScalar s, IrScalar t):
                        Scalars(s, t, all, place, into, reads);
                        break;
                    case (IrRef or IrRecord, IrRef or IrRecord):
                        Objects(sent, takes, place, into, read);
                        break;
                    default:
                        into.Undecided.Add((place.Path, Undecided));
                        break;
                }
            }

            /// <summary>An object, its keys as the type lists them, and what it holds under any other key, if it may hold one.</summary>
            private sealed record Keys(EquatableArray<IrField> Fields, IrType? Other, bool OtherNullable)
            {
                public IrField? this[string key] => Fields.FirstOrDefault(f => f.Name == key);
            }

            private static Keys KeysOf(IrType type, IrDocument document) => type switch
            {
                IrRef reference => document.Types[reference.Name] is var o
                    ? new Keys([.. o.Fields.Where(f => f.Name is not null)], o.Open ? new IrAnyJson() : null, o.Open)
                    : throw new InvalidOperationException(),
                IrRecord record => new Keys([], record.Values, record.ValuesNullable),
                _ => throw new InvalidOperationException("not an object"),
            };

            private void Objects(IrType sent, IrType takes, Place place, Findings into, IReadOnlySet<string> read)
            {
                if (sent is IrRef s && takes is IrRef t && !paired.Add((s.Name, t.Name)))
                    return;
                var bk = KeysOf(sent, b);
                var ck = KeysOf(takes, c);

                // A base both admit, so far as filling it goes: every key either requires.
                var entries = new List<(string Key, string Value)>();
                foreach (var key in bk.Fields.Where(f => f.Presence == IrPresence.Always).Select(Named)
                    .Concat(ck.Fields.Where(f => f.Presence == IrPresence.Always).Select(Named)).Distinct(StringComparer.Ordinal))
                {
                    if (Both(bk, ck, key) is { } value)
                        entries.Add((key, value));
                }

                // A key the procedure requires that the application may leave out: the base without it, and with each other key the
                // procedure reads, so that no variant that takes an object without keys admits it.
                foreach (var required in ck.Fields.Where(f => f.Presence == IrPresence.Always))
                {
                    var key = Named(required);
                    var held = bk[key];
                    if (held is { Presence: IrPresence.Always })
                        continue;

                    // A strict read of the baseline's would require it where none is certain to run (under a WHERE, a branch): its
                    // procedure may have failed on a value without it too, so a refusal isn't shown (0185's known gaps).
                    if (held is { MayBeRequired: true })
                    {
                        into.Undecided.Add(([.. place.Path, new IrPathKey(key)], "a strict read the baseline's procedure makes would require the key, where none is certain to run, so it isn't shown that it took a value without it"));
                        continue;
                    }

                    var without = entries.Where(e => e.Key != key).ToList();
                    var repair = Both(bk, ck, key) ?? Filler(required.Type, c);
                    var kind = held is null ? IrChangeKind.FieldAdded : IrChangeKind.PresenceChanged;
                    var before = held is null ? null : IrWireNames.Of(held.Presence);
                    var after = held is null ? IrClaimText.Value(required.Type, required.Nullable) : IrWireNames.Of(IrPresence.Always);
                    var tries = new List<List<(string, string)>> { without };
                    foreach (var other in ck.Fields.Where(f => f.Name != key && without.All(e => e.Key != f.Name)))
                    {
                        if (Both(bk, ck, Named(other)) is { } value)
                            tries.Add([.. without, (Named(other), value)]);
                    }

                    foreach (var attempt in tries)
                    {
                        var witness = place.Embed(Object(attempt));
                        var repaired = repair is null ? null : place.Embed(Object([.. attempt, (key, repair)]));
                        if (Offer(into, Cause.Required, kind, [.. place.Path, new IrPathKey(key)], before, after, witness, repaired))
                            break;
                    }
                }

                // A key the application may send as null that the procedure takes only with a value.
                foreach (var field in ck.Fields.Where(f => !f.Nullable))
                {
                    var key = Named(field);
                    var nullable = bk[key] is { } h ? h.Nullable : bk.Other is not null && bk.OtherNullable;
                    if (!nullable)
                        continue;

                    // A strict read of the baseline's may have failed on null too, where none is certain to run: any WITH column's of a json parameter, and
                    // from a string one that goes on below the key or reads it as rows. A string's strict read of a plain value gives NULL (0181).
                    if (bk[key] is { MayBeRequired: true } may && (givenSql is IrJsonText { Content: null } or IrScalar { Sql: "json" } || !(may.Type is IrScalar || (may.Type is IrUnion union && union.Variants.All(v => v is IrScalar)))))
                    {
                        into.Undecided.Add(([.. place.Path, new IrPathKey(key)], "a strict read the baseline's procedure makes may fail on null at the key, where none is certain to run, so it isn't shown that it took null"));
                        continue;
                    }

                    var others = entries.Where(e => e.Key != key).ToList();
                    var repair = Both(bk, ck, key);
                    Offer(into, Cause.Narrowed, IrChangeKind.BecameNonNull, [.. place.Path, new IrPathKey(key)], null, null,
                        place.Embed(Object([.. others, (key, "null")])), repair is null ? null : place.Embed(Object([.. others, (key, repair)])));
                }

                // A key the application may send that no read names any more.
                if (ck.Other is null && !read.Contains("*"))
                {
                    foreach (var field in bk.Fields.Where(f => !read.Contains(Named(f))))
                    {
                        var key = Named(field);
                        var others = entries.Where(e => e.Key != key).ToList();
                        if (Filler(field.Type, b) is { } value)
                        {
                            Offer(into, Cause.Lost, IrChangeKind.FieldRemoved, [.. place.Path, new IrPathKey(key)], IrClaimText.Value(field.Type, field.Nullable), null,
                                place.Embed(Object([.. others, (key, value)])), place.Embed(Object(others)));
                        }
                    }
                }

                // Each key both may hold, judged in turn inside the base.
                foreach (var key in bk.Fields.Select(Named).Concat(ck.Fields.Select(Named)).Distinct(StringComparer.Ordinal))
                {
                    var (sentThere, takenThere) = (bk[key]?.Type ?? bk.Other, ck[key]?.Type ?? ck.Other);
                    if (sentThere is null || takenThere is null)
                        continue;
                    var others = entries.Where(e => e.Key != key).ToList();
                    var inside = Inside(place, new IrPathKey(key), v => Object([.. others, (key, v)]));
                    Judge(sentThere, takenThere, inside, into, bk[key]?.Reads ?? [], ck[key]?.Reads ?? []);
                    if (bk[key] is { } was && ck[key] is { } now)
                        Reads(was, now, inside, into);
                }

                if (bk.Other is { } anyOther && ck.Other is { } takenOther)
                {
                    var key = Unused(bk, ck);
                    Judge(anyOther, takenOther, Inside(place, new IrPathValues(), v => Object([.. entries, (key, v)])), into, [], []);
                }
            }

            private static Place Inside(Place place, IrPathSegment segment, Func<string, string> wrap) =>
                new([.. place.Path, segment], v => place.Embed(wrap(v)), place.Depth + 1);

            private static string Unused(Keys bk, Keys ck)
            {
                for (var i = 0; ; i++)
                {
                    var key = i == 0 ? "k" : $"k{i}";
                    if (bk[key] is null && ck[key] is null)
                        return key;
                }
            }

            /// <summary>A value both sides admit at a key of an object, as each types it there, and one the reads of both keep where there is one; null where there is none.</summary>
            private string? Both(Keys bk, Keys ck, string key)
            {
                var (sent, sentNull) = bk[key] is { } h ? (h.Type, h.Nullable) : (bk.Other, bk.OtherNullable);
                var (takes, takesNull) = ck[key] is { } t ? (t.Type, t.Nullable) : (ck.Other, ck.OtherNullable);
                if (sent is null || takes is null)
                    return null;
                var (was, now) = (bk[key]?.Reads ?? [], ck[key]?.Reads ?? []);
                return Candidates(sent, b).Concat(Candidates(takes, c)).Concat(was.Count + now.Count == 0 ? [] : IrReadWitnesses.For([]))
                        .FirstOrDefault(w => IsKept(was, w) && IsKept(now, w) && Admits(w, sent, b) == IrJsonAnswer.Yes && Admits(w, takes, c) == IrJsonAnswer.Yes)
                    ?? Common(sent, takes) ?? (sentNull && takesNull ? "null" : null);
            }

            private void Arrays(IrArray sent, IrArray takes, Place place, Findings into)
            {
                var count = Math.Max(1, Math.Max(sent.MinItems ?? 0, takes.MinItems ?? 0));
                var item = Common(sent.Items, takes.Items) ?? (sent.ItemsNullable && takes.ItemsNullable ? "null" : null);
                string Of(int n, string? first = null) =>
                    "[" + string.Join(",", Enumerable.Range(0, n).Select(i => i == 0 && first is not null ? first : item)) + "]";
                var fits = takes.MaxItems is { } m ? Math.Min(count, m) : count;
                var repair = item is null ? null : place.Embed(Of(fits));

                var (fewest, most) = (sent.MinItems ?? 0, sent.MaxItems);
                if (item is not null || fewest == 0)
                {
                    var bounds = (IrClaimText.Items(sent.MinItems, sent.MaxItems), IrClaimText.Items(takes.MinItems, takes.MaxItems));
                    if (fewest < (takes.MinItems ?? 0))
                        Offer(into, Cause.Narrowed, IrChangeKind.ItemsBoundsChanged, place.Path, bounds.Item1, bounds.Item2, place.Embed(Of(fewest)), repair);
                    if (takes.MaxItems is { } limit && limit < 1000 && (most is null || most > limit) && item is not null)
                        Offer(into, Cause.Narrowed, IrChangeKind.ItemsBoundsChanged, place.Path, bounds.Item1, bounds.Item2, place.Embed(Of(limit + 1)), repair);
                }

                // A strict read of the baseline's would fail on a null item where none is certain to run: its procedure may have
                // failed on one too, so a refusal isn't shown (0185's known gaps).
                if (sent.ItemsNullable && !takes.ItemsNullable && sent.ItemsMayBeNonNull)
                    into.Undecided.Add(([.. place.Path, new IrPathItems()], "a strict read the baseline's procedure makes would fail on a null item, where none is certain to run, so it isn't shown that it took one"));
                else if (sent.ItemsNullable && !takes.ItemsNullable && (count == 1 || item is not null))
                    Offer(into, Cause.Narrowed, IrChangeKind.BecameNonNull, [.. place.Path, new IrPathItems()], null, null, place.Embed(Of(count, "null")), repair);

                if (most is null || most >= count)
                    Judge(sent.Items, takes.Items, Inside(place, new IrPathItems(), v => Of(count, v)), into, [], []);
            }

            private void Scalars(IrScalar sent, IrScalar takes, IrType all, Place place, Findings into, EquatableArray<IrKeyRead> reads)
            {
                if (Unkept(sent, takes, reads) is { } why)
                    Unkept(why, sent, takes, all, place, into);
                if (Cut(sent, all, reads) is { } cut)
                    into.Undecided.Add((place.Path, cut));

                var repair = Common(sent, all) ?? Filler(all, c);
                foreach (var w in Targets(sent, takes, converting).Concat(Candidates(sent, b)).Distinct(StringComparer.Ordinal))
                {
                    if (Admits(w, sent, b) != IrJsonAnswer.Yes || Admits(w, all, c) != IrJsonAnswer.No || !WasKept(w))
                        continue;
                    var (kind, before, after) = Reason(w, sent, takes);
                    if (into.Witnessed.Any(f => f.Kind == kind && IrPath.Render(f.Path) == IrPath.Render(place.Path)))
                        continue;
                    Offer(into, Cause.Narrowed, kind, place.Path, before, after, place.Embed(w), repair is null ? null : place.Embed(repair));
                }
            }

            /// <summary>
            /// Why the type the procedure now reads a value into may keep it as another, where the two are alike in kind and in what their
            /// facets say; null where it can't. Text sent through a parameter that itself holds
            /// a code page has lost already what the same one would lose (<see cref="CameThroughCodePage"/>).
            /// </summary>
            private string? Unkept(IrScalar sent, IrScalar takes, EquatableArray<IrKeyRead> reads)
            {
                if (sent.Kind != takes.Kind || declared)
                    return null;
                if (takes.Kind == IrScalarKind.String)
                {
                    return IrSqlTypes.InCodePage(takes) == true && IrSqlTypes.InCodePage(sent) != true
                        && !(reads.Count == 0 ? CameThroughCodePage(null, takes.Facets?.Length is null) : reads.All(r => CameThroughCodePage(r.Collation, takes.Facets?.Length is null)))
                        && !(sent.Facets?.Values is { Match: IrExactMatch } values && values.Items.All(v => v.Text.All(char.IsAscii)))
                        ? "the procedure now reads it into a type that holds text in a code page, where a character outside it is changed without an error"
                        : null;
                }

                if (takes.Kind != IrScalarKind.Number)
                    return null;
                if (IsReal(takes))
                    return IsReal(sent) || WholeToReal(sent) ? null : "the procedure now reads it into a real, which rounds most numbers without an error";
                // Where the reads are given, they name it (Reads).
                return !(ComparesReads && reads.Count > 0) && sent.Sql is not null && takes is { Sql: null, Format: null, Facets: null }
                    ? "the procedure now reads it into a type the IR doesn't name, which may keep a number as another"
                    : null;
            }

            /// <summary>
            /// Why the text the procedure reads at a place may be a number or a boolean cut short (<see cref="IrTextLimit"/>); null where it can't be, or
            /// where the baseline's content is inferred too, whose reads then say whether the limit is new.
            /// </summary>
            private string? Cut(IrType sent, IrType takes, EquatableArray<IrKeyRead> reads) =>
                notShown && takes is IrUnion union && IrTextLimit.Of(union, reads) is { } limit && sent is IrScalar scalar && scalar.Kind switch
                {
                    IrScalarKind.Number => limit.CutsANumber && LongestText(scalar) > limit.Most && !limit.Numbers.Any(n => ScalarIncluded(scalar, n, reads)),
                    IrScalarKind.Boolean => !limit.Keeps(true) || !limit.Keeps(false),
                    _ => false,
                }
                    ? $"the procedure now reads it as text of at most {limit.Most.ToString(CultureInfo.InvariantCulture)}, which cuts a longer number or boolean without an error"
                    : null;

            /// <summary>The most characters of a number's text: a whole number's between its bounds, else those of any.</summary>
            private static int LongestText(IrScalar number) =>
                (IrIntegers.IsInteger(number.Format) || number.Facets?.Whole is not null) && Bounds(number) is ({ } least, { } most)
                    ? Math.Min(Math.Max(least.Value.Length, most.Value.Length), IrTextLimit.LongestNumber)
                    : IrTextLimit.LongestNumber;

            /// <summary>Numbers a <c>real</c> keeps as another: a fraction it rounds, and a whole number past those it counts one by one.</summary>
            private static readonly string[] Rounded = ["0.1", "16777217"];

            private static bool IsReal(IrScalar scalar) => scalar.Kind == IrScalarKind.Number && string.Equals(scalar.Sql, "real", StringComparison.OrdinalIgnoreCase);

            /// <summary>Whether a number is always whole and within 2^24 of 0, each of which a <c>real</c> holds.</summary>
            private static bool WholeToReal(IrScalar sent) =>
                (IrIntegers.IsInteger(sent.Format) || sent.Facets?.Whole is not null || sent.Facets?.Digits is { Scale: 0 })
                && Bounds(sent) is ({ } least, { } most) && IrNumbers.Compare(least.Value, "-16777216") >= 0 && IrNumbers.Compare(most.Value, "16777216") <= 0;

            /// <summary>
            /// Says a value the procedure keeps as another. Its new type admits every value, so no value is one the candidate's content refuses:
            /// for a <c>real</c>, the only number the place takes, the witness is one the server is known to round; any other is undecided.
            /// </summary>
            private void Unkept(string why, IrScalar sent, IrScalar takes, IrType all, Place place, Findings into)
            {
                if (IsReal(takes) && Flatten(all).OfType<IrScalar>().Where(t => t.Kind == IrScalarKind.Number).All(IsReal)
                    && Rounded.FirstOrDefault(w => Admits(w, sent, b) == IrJsonAnswer.Yes && WasKept(w)) is { } rounded
                    && place.Embed(rounded) is { } witness && Fits(witness) && Admits(witness, given.Type, b) == IrJsonAnswer.Yes)
                {
                    into.Witnessed.Add(new Found(Cause.Narrowed, IrChangeKind.SqlTypeChanged, place.Path, sent.Sql ?? "any number", takes.Sql, witness));
                    return;
                }

                into.Undecided.Add((place.Path, why));
            }

            /// <summary>Which of the procedure's facets a value refuses, as the change it shows, the application's claim before and the procedure's after.</summary>
            private static (IrChangeKind Kind, string? Before, string? After) Reason(string text, IrScalar sent, IrScalar takes)
            {
                var was = sent.Facets ?? new IrFacets();
                var now = takes.Facets ?? new IrFacets();
                var type = (IrChangeKind.TypeChanged, Claim(sent), Claim(takes));
                if (sent.Kind != takes.Kind)
                    return type;
                if (takes.Kind == IrScalarKind.Number)
                {
                    var fraction = text.Contains('.', StringComparison.Ordinal);
                    if (IrIntegers.IsInteger(takes.Format) && fraction)
                        return type;
                    if (now.Whole is not null && WithFraction(text))
                        return (IrChangeKind.WholeChanged, IrClaimText.Whole(was.Whole), IrClaimText.Whole(now.Whole));
                    if (now.Step is { } step && !text.Contains('e', StringComparison.OrdinalIgnoreCase) && !IrNumbers.IsMultipleOf(text, step.Value))
                        return (IrChangeKind.StepChanged, IrClaimText.Step(was.Step), IrClaimText.Step(now.Step));
                    if (now.Digits is { } digits && !WithinDigits(text, digits))
                        return (IrChangeKind.DigitsChanged, IrClaimText.Digits(was.Digits), IrClaimText.Digits(now.Digits));
                    var (min, max) = Bounds(takes);
                    if (min is not null && IrNumbers.Compare(text, min.Value) is var low && (low < 0 || (low == 0 && !min.Inclusive)))
                        return (IrChangeKind.MinChanged, IrClaimText.Min(was.Min), IrClaimText.Min(min));
                    if (max is not null && IrNumbers.Compare(text, max.Value) is var high && (high > 0 || (high == 0 && !max.Inclusive)))
                        return (IrChangeKind.MaxChanged, IrClaimText.Max(was.Max), IrClaimText.Max(max));
                }

                if (takes.Kind is IrScalarKind.String or IrScalarKind.Date or IrScalarKind.Time or IrScalarKind.Datetime or IrScalarKind.Uuid)
                {
                    var length = (JsonDocument.Parse(text).RootElement.GetString() ?? throw new InvalidOperationException("a JSON string is a string")).Length;
                    if (now.Length is { } most && length > most.Value)
                        return (IrChangeKind.LengthChanged, IrClaimText.Length(was.Length), IrClaimText.Length(now.Length));
                    if (now.MinLength is { } least && length < least.Value)
                        return (IrChangeKind.MinLengthChanged, IrClaimText.MinLength(was.MinLength), IrClaimText.MinLength(now.MinLength));
                }

                if (now.Values is { } values)
                {
                    return was.Values is { } own
                        ? (IrChangeKind.ValuesAdded, null, IrClaimText.Items(own.Items.Except(values.Items)))
                        : (IrChangeKind.ValueSetAdded, null, IrClaimText.Items(values.Items));
                }

                return type;
            }

            private static bool WithinDigits(string text, IrDigits digits)
            {
                var point = text.IndexOf('.', StringComparison.Ordinal);
                var fraction = point < 0 ? "" : text[(point + 1)..].TrimEnd('0');
                var whole = (point < 0 ? text : text[..point]).TrimStart('-').TrimStart('0');
                return fraction.Length <= digits.Scale && whole.Length <= digits.Precision - digits.Scale;
            }

            // ---- the witness --------------------------------------------------------------------------------------------

            /// <summary>
            /// Keeps a witness only where the baseline admits it whole, the candidate refuses it whole, and the candidate admits it
            /// once repaired at the one place; and where its text is one the application sends and the procedure reads as sent: no
            /// longer than either parameter's type, and ASCII at a <c>char</c> or <c>varchar</c> one, whose code page could change it.
            /// </summary>
            private bool Offer(Findings into, Cause cause, IrChangeKind kind, EquatableArray<IrPathSegment> path, string? before, string? after, string? witness, string? repaired, Form sent = Form.Other)
            {
                if (witness is null || repaired is null || !Fits(witness))
                    return false;
                if (Admits(witness, given.Type, b) != IrJsonAnswer.Yes || Admits(witness, taken.Type, c) != IrJsonAnswer.No || Admits(repaired, taken.Type, c) != IrJsonAnswer.Yes)
                    return false;
                into.Witnessed.Add(new Found(cause, kind, path, before, after, witness, sent));
                return true;
            }

            private bool Fits(string text) => Fits(text, givenSql) && Fits(text, takenSql);

            private static bool Fits(string text, IrType sql) => sql is not IrScalar scalar
                || ((scalar.Facets?.Length is not { } length || text.Length <= length.Value)
                    && (text.All(char.IsAscii) || IrSqlTypes.InCodePage(scalar) != true));

            private IrJsonAnswer Admits(string text, IrType type, IrDocument document)
            {
                if (!parsed.TryGetValue(text, out var element))
                {
                    try
                    {
                        using var parsedDocument = JsonDocument.Parse(text);
                        element = parsedDocument.RootElement.Clone();
                    }
                    catch (JsonException)
                    {
                        element = null;
                    }

                    parsed[text] = element;
                }

                return element is { } value ? IrJsonValues.Admits(value, type, document) : IrJsonAnswer.No;
            }

            /// <summary>A value both types admit, from either's candidates; null where none is found.</summary>
            private string? Common(IrType sent, IrType takes) =>
                Candidates(sent, b).Concat(Candidates(takes, c))
                    .FirstOrDefault(w => Admits(w, sent, b) == IrJsonAnswer.Yes && Admits(w, takes, c) == IrJsonAnswer.Yes);

            /// <summary>A value <paramref name="type"/> admits, from its candidates; null where none is found.</summary>
            private string? Filler(IrType type, IrDocument document) =>
                Candidates(type, document).FirstOrDefault(w => Admits(w, type, document) == IrJsonAnswer.Yes);

            /// <summary>Values a type is likely to admit, smallest first, each written as the generated function's <c>JSON.stringify</c> writes it.</summary>
            private IEnumerable<string> Candidates(IrType type, IrDocument document, int depth = 0)
            {
                switch (type)
                {
                    case IrUnion union:
                        // A number first: an inferred key that keeps a string and a number is read into a column that converts the
                        // text, and every such column takes a small integer where it may refuse "x" (245 at int, 8169 at a GUID), so a
                        // filler the baseline's procedure also takes is found first.
                        foreach (var v in union.Variants.OrderBy(v => v is IrScalar { Kind: IrScalarKind.Number } ? 0 : 1).SelectMany(v => Candidates(v, document, depth)))
                            yield return v;
                        break;
                    case IrAnyJson any:
                        yield return "{}";
                        yield return "[]";
                        if (!any.ObjectOrArray)
                        {
                            yield return "\"x\"";
                            yield return "0";
                            yield return "true";
                        }

                        break;
                    case IrRef reference when depth < 6 && document.Types.TryGetValue(reference.Name, out var named):
                        var entries = new List<(string, string)>();
                        foreach (var field in named.Fields.Where(f => f.Name is not null && f.Presence == IrPresence.Always))
                        {
                            var value = Candidates(field.Type, document, depth + 1).Concat(field.Reads.Count == 0 ? [] : IrReadWitnesses.For([]))
                                    .FirstOrDefault(w => IsKept(field.Reads, w) && Admits(w, field.Type, document) == IrJsonAnswer.Yes)
                                ?? Candidates(field.Type, document, depth + 1).FirstOrDefault(w => Admits(w, field.Type, document) == IrJsonAnswer.Yes)
                                ?? (field.Nullable ? "null" : null);
                            if (value is null)
                                yield break;
                            entries.Add((Named(field), value));
                        }

                        yield return Object(entries);
                        break;
                    case IrRecord:
                        yield return "{}";
                        break;
                    case IrArray array:
                        if ((array.MinItems ?? 0) == 0)
                            yield return "[]";
                        var item = Candidates(array.Items, document, depth + 1).FirstOrDefault(w => Admits(w, array.Items, document) == IrJsonAnswer.Yes)
                            ?? (array.ItemsNullable ? "null" : null);
                        if (item is not null)
                            yield return "[" + string.Join(",", Enumerable.Repeat(item, Math.Max(1, array.MinItems ?? 0))) + "]";
                        break;
                    case IrScalar scalar:
                        foreach (var v in Scalar(scalar))
                            yield return v;
                        break;
                    default:
                        // A tuple, JSON text, an import or an unknown: no value is offered, so no witness is built through it.
                        break;
                }
            }

            private static IEnumerable<string> Scalar(IrScalar scalar)
            {
                var facets = scalar.Facets ?? new IrFacets();
                foreach (var value in facets.Values?.Items ?? [])
                    yield return value.IsString ? Quote(value.Text) : value.Text;
                switch (scalar.Kind)
                {
                    case IrScalarKind.String:
                        yield return Quote(new string('x', Math.Max(1, facets.MinLength?.Value ?? 0)));
                        yield return "\"\"";
                        break;
                    case IrScalarKind.Date:
                        yield return "\"2024-01-31\"";
                        break;
                    case IrScalarKind.Uuid:
                        yield return "\"6f9619ff-8b86-4011-b42d-00c04fd430c8\"";
                        break;
                    case IrScalarKind.Number:
                        yield return "0";
                        yield return "1";
                        if (facets.Min is { Inclusive: true } min && Canonical(min.Value) is { } least)
                            yield return least;
                        if (facets.Max is { Inclusive: true } max && Canonical(max.Value) is { } most)
                            yield return most;

                        // A step's multiple nearest each bound, inside it (0.49), where 0 and the bounds may be none.
                        if (facets.Step is not null && StepOf(scalar) is { } step)
                        {
                            foreach (var (bound, up) in new[] { (facets.Min, true), (facets.Max, false) })
                            {
                                var multiple = IrNumbers.MultipleFrom(bound?.Value ?? "0", step, up);
                                if (bound is { Inclusive: false } && IrNumbers.Compare(multiple, bound.Value) == 0)
                                    multiple = IrNumbers.Add(multiple, step, up);
                                if (Canonical(multiple) is { } text)
                                    yield return text;
                            }
                        }

                        break;
                    case IrScalarKind.Boolean:
                        yield return "true";
                        yield return "false";
                        break;
                }
            }

            /// <summary>Values that may lie past what the procedure takes at a scalar place, each from a facet of either side.</summary>
            /// <remarks>
            /// The baseline's procedure may convert a string it keeps, which the IR doesn't say. A string of a length is written in
            /// the form most columns take: digits where the place may hold a number but no boolean (a numeric column), otherwise a GUID first
            /// where it is long enough (a <c>uniqueidentifier</c> takes one braced, 38 characters, and refuses <c>x</c>, 8169), and
            /// <c>x</c> repeated otherwise, which every string type takes.
            /// </remarks>
            private static IEnumerable<string> Targets(IrScalar sent, IrScalar takes, bool converting)
            {
                var was = sent.Facets ?? new IrFacets();
                var now = takes.Facets ?? new IrFacets();
                switch (sent.Kind)
                {
                    case IrScalarKind.String:
                        int?[] lengths = [now.Length?.Value + 1, now.MinLength?.Value - 1, was.Length?.Value, was.MinLength?.Value, 0, 1];
                        foreach (var length in lengths.OfType<int>().Where(n => n is >= 0 and <= 8000))
                        {
                            if (converting && length > 0)
                                yield return Quote(new string('0', length - 1) + "1");
                            else if (!converting && length is > 36 and <= 38)
                                yield return Quote(BracedGuid);
                            else if (!converting && length == 36)
                                yield return Quote(BracedGuid[1..^1]);
                            yield return Quote(new string('x', length));
                        }
                        break;
                    case IrScalarKind.Number:
                        var numbers = new List<string?> { "0.5", "-1", "0", "1" };
                        if (now.Max is { } max)
                            numbers.AddRange([Step(max.Value, 1), max.Inclusive ? null : max.Value]);
                        if (now.Min is { } min)
                            numbers.AddRange([Step(min.Value, -1), min.Inclusive ? null : min.Value]);
                        if (IrIntegers.IsInteger(takes.Format))
                        {
                            var (least, most) = IrIntegers.Range(takes.Format ?? throw new InvalidOperationException("an integer has its format"));
                            numbers.AddRange([Step(most, 1), Step(least, -1)]);
                        }

                        if (now.Digits is { } digits)
                        {
                            numbers.Add("1" + new string('0', Math.Max(0, digits.Precision - digits.Scale)));
                            numbers.Add("0." + new string('0', digits.Scale) + "1");
                        }

                        numbers.AddRange([was.Max?.Value, was.Min?.Value]);

                        // A fraction the application's bounds allow, which a whole number refuses (0.49): a half past the least whole
                        // number at or above its minimum, or before the greatest at or below its maximum.
                        if (now.Whole is not null)
                            numbers.AddRange([Half(was.Min?.Value ?? "0", up: true), Half(was.Max?.Value ?? "0", up: false)]);
                        if (now.Step is { } step)
                            numbers.AddRange(OffStep(sent, step.Value));
                        foreach (var number in numbers.OfType<string>().Select(Canonical).OfType<string>())
                            yield return number;
                        break;
                    case IrScalarKind.Boolean:
                        yield return "true";
                        yield return "false";
                        break;
                }
            }

            private const string BracedGuid = "{6f9619ff-8b86-4011-b42d-00c04fd430c8}";

            /// <summary>
            /// Numbers the application's facets allow that may be no multiple of the procedure's <paramref name="step"/> (0.49). Where the
            /// application's numbers are multiples of a step of their own, two of them next to each other inside its bounds, from each
            /// side: of two such multiples one isn't a multiple of <paramref name="step"/>, or that step would be. Where they may be any
            /// number, half a step past the first multiple of <paramref name="step"/> inside each bound, which no multiple is. The caller
            /// keeps only those the application's facets allow and the procedure's refuse.
            /// </summary>
            private static IEnumerable<string> OffStep(IrScalar sent, string step)
            {
                var facets = sent.Facets ?? new IrFacets();
                var (least, most) = (facets.Min?.Value ?? "0", facets.Max?.Value ?? "0");
                if (StepOf(sent) is { } own)
                {
                    foreach (var up in (bool[])[true, false])
                    {
                        var start = IrNumbers.MultipleFrom(up ? least : most, own, up);
                        yield return start;
                        yield return IrNumbers.Add(start, own, up);
                    }

                    yield return own;
                    yield break;
                }

                var half = IrNumbers.Half(step);
                yield return IrNumbers.Add(IrNumbers.MultipleFrom(least, step, up: true), half, up: true);
                yield return IrNumbers.Add(IrNumbers.MultipleFrom(most, step, up: false), half, up: false);
                yield return half;
            }

            /// <summary>
            /// Half past the least whole number at or above <paramref name="value"/> (<paramref name="up"/>), or half before the greatest at
            /// or below it, where it is written without an exponent; null otherwise.
            /// </summary>
            private static string? Half(string value, bool up)
            {
                if (value.Contains('e', StringComparison.OrdinalIgnoreCase))
                    return null;
                var point = value.IndexOf('.', StringComparison.Ordinal);
                var whole = BigInteger.Parse(point < 0 ? value : value[..point], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
                var fractional = point >= 0 && value[(point + 1)..].Any(d => d != '0');
                var negative = value.StartsWith('-');

                // Truncation moves a fractional value toward zero, so up from a positive one or down from a negative one is a step on.
                var floor = fractional && negative ? whole - 1 : whole;
                var ceiling = fractional && !negative ? whole + 1 : whole;
                var half = up ? (ceiling * 2) + 1 : (floor * 2) - 1;
                var text = BigInteger.Abs(half / 2).ToString(CultureInfo.InvariantCulture) + ".5";
                return half < 0 ? "-" + text : text;
            }

            /// <summary>
            /// Whether a JSON number's text, written without an exponent as every witness is, has a fractional part that isn't zero:
            /// <c>1.5</c>, not <c>1.0</c>.
            /// </summary>
            private static bool WithFraction(string text)
            {
                var point = text.IndexOf('.', StringComparison.Ordinal);
                return point >= 0 && !text.Contains('e', StringComparison.OrdinalIgnoreCase) && text[(point + 1)..].Any(d => d != '0');
            }

            /// <summary>A number moved by a whole step, where it is written without an exponent; null otherwise.</summary>
            private static string? Step(string value, int by)
            {
                if (value.Contains('e', StringComparison.OrdinalIgnoreCase))
                    return null;
                var point = value.IndexOf('.', StringComparison.Ordinal);
                var whole = BigInteger.Parse(point < 0 ? value : value[..point], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
                return (whole + by).ToString(CultureInfo.InvariantCulture) + (point < 0 ? "" : value[point..]);
            }

            /// <summary>
            /// A number as <c>JSON.stringify</c> writes it, or null where it can't be sent exactly: one written with an exponent, or of
            /// more than 15 significant digits, which a JavaScript number may not hold.
            /// </summary>
            private static string? Canonical(string number)
            {
                if (number.Contains('e', StringComparison.OrdinalIgnoreCase))
                    return null;
                var negative = number.StartsWith('-');
                var body = negative ? number[1..] : number;
                var point = body.IndexOf('.', StringComparison.Ordinal);
                var whole = (point < 0 ? body : body[..point]).TrimStart('0');
                var fraction = point < 0 ? "" : body[(point + 1)..].TrimEnd('0');
                if ((whole + fraction).TrimStart('0').Length > 15)
                    return null;
                var text = (whole.Length == 0 ? "0" : whole) + (fraction.Length > 0 ? "." + fraction : "");
                return negative && text != "0" ? "-" + text : text;
            }

            private static string Object(IEnumerable<(string Key, string Value)> entries) =>
                "{" + string.Join(",", entries.Select(e => Quote(e.Key) + ":" + e.Value)) + "}";

            private static string Quote(string text)
            {
                var builder = new StringBuilder("\"");
                foreach (var ch in text)
                {
                    _ = ch switch
                    {
                        '"' => builder.Append("\\\""),
                        '\\' => builder.Append("\\\\"),
                        < ' ' => builder.Append(CultureInfo.InvariantCulture, $"\\u{(int)ch:x4}"),
                        _ => builder.Append(ch),
                    };
                }

                return builder.Append('"').ToString();
            }

            // ---- inclusion ------------------------------------------------------------------------------------------------

            /// <summary>A key's name: an object's keys are named; only a row's unnamed columns aren't, and they are never keys here.</summary>
            private static string Named(IrField field) => field.Name ?? throw new InvalidOperationException("an object's key has a name");

            /// <summary>The variants a type sent stands for: a union's, and JSON of any kind as each kind of it.</summary>
            private static IEnumerable<IrType> Expand(IrType type) => type switch
            {
                IrUnion union => union.Variants.SelectMany(Expand),
                IrAnyJson any => any.ObjectOrArray ? [AnyObject, AnyArray] : [AnyObject, AnyArray, new IrScalar(IrScalarKind.String, null, null), new IrScalar(IrScalarKind.Number, null, null), new IrScalar(IrScalarKind.Boolean, null, null)],
                _ => [type],
            };

            private static readonly IrRecord AnyObject = new(new IrAnyJson(), [AnyNull]);

            private static readonly IrArray AnyArray = new(new IrAnyJson()) { ItemsNullableBecause = [AnyNull] };

            /// <summary>A type as a claim in words, saying of the kinds any JSON stands for which kind each is.</summary>
            private static string Claim(IrType type) =>
                ReferenceEquals(type, AnyObject) ? "any JSON object" : ReferenceEquals(type, AnyArray) ? "any JSON array" : IrClaimText.Type(type);

            private static IEnumerable<IrType> Flatten(IrType type) => type is IrUnion union ? union.Variants.SelectMany(Flatten) : [type];

            private enum Form
            {
                Object,
                Array,
                String,
                Number,
                Boolean,
                Other,
            }

            private static Form Shape(IrType type) => type switch
            {
                IrRef or IrRecord => Form.Object,
                IrArray or IrTuple => Form.Array,
                IrScalar { Kind: IrScalarKind.String or IrScalarKind.Date or IrScalarKind.Time or IrScalarKind.Datetime or IrScalarKind.Uuid } => Form.String,
                IrScalar { Kind: IrScalarKind.Number } => Form.Number,
                IrScalar { Kind: IrScalarKind.Boolean } => Form.Boolean,
                _ => Form.Other,
            };

            /// <summary>
            /// Whether every value <paramref name="sent"/> admits is one <paramref name="takes"/> admits, shown from the types alone: a
            /// variant sent within one variant taken. False where it can't be shown, which the witness then decides.
            /// </summary>
            private bool Included(IrType sent, IrType takes, EquatableArray<IrKeyRead> reads)
            {
                if (sent is IrUnion or IrAnyJson)
                    return Expand(sent).All(v => Included(v, takes, reads));
                if (takes is IrUnion union)
                    return Cut(sent, union, reads) is null && union.Variants.Any(v => Included(sent, v, reads));
                if (takes is IrAnyJson any)
                    return !any.ObjectOrArray || Shape(sent) is Form.Object or Form.Array;
                if (Shape(sent) != Shape(takes))
                    return false;
                switch (sent, takes)
                {
                    case (IrRef or IrRecord, IrRef or IrRecord):
                        if (!proving.Add((sent, takes)))
                            return true;
                        return ObjectIncluded(KeysOf(sent, b), KeysOf(takes, c));
                    case (IrArray s, IrArray t):
                        return (s.MinItems ?? 0) >= (t.MinItems ?? 0) && (t.MaxItems is not { } most || s.MaxItems <= most)
                            && (!s.ItemsNullable || t.ItemsNullable) && Included(s.Items, t.Items, []);
                    case (IrScalar s, IrScalar t):
                        return ScalarIncluded(s, t, reads);
                    default:
                        return sent == takes;
                }
            }

            private bool ObjectIncluded(Keys sent, Keys takes)
            {
                foreach (var field in takes.Fields)
                {
                    var held = sent[Named(field)];
                    if (field.Presence == IrPresence.Always && held is not { Presence: IrPresence.Always })
                        return false;
                    if (held is null && sent.Other is { } other && !(Included(other, field.Type, field.Reads) && (!sent.OtherNullable || field.Nullable)))
                        return false;
                }

                foreach (var field in sent.Fields)
                {
                    var (there, nullable, reads) = takes[Named(field)] is { } t ? (t.Type, t.Nullable, t.Reads) : (takes.Other, takes.OtherNullable, []);
                    if (there is null || !Included(field.Type, there, reads) || (field.Nullable && !nullable) || (takes[Named(field)] is { } now && !ReadsIncluded(field, now)))
                        return false;
                }

                // A key the application sends that neither type lists is lost where the procedure's object is closed: no read names
                // it, and none did, so nothing the application relied on is set aside.
                return sent.Other is not { } anyOther || takes.Other is not { } takenOther || (Included(anyOther, takenOther, []) && (!sent.OtherNullable || takes.OtherNullable));
            }

            private bool ScalarIncluded(IrScalar sent, IrScalar takes, EquatableArray<IrKeyRead> reads)
            {
                if (Unkept(sent, takes, reads) is not null)
                    return false;
                var was = sent.Facets ?? new IrFacets();
                var now = takes.Facets ?? new IrFacets();
                if (sent.Kind != takes.Kind)
                    return takes.Kind == IrScalarKind.String && now.IsEmpty;
                if (now.Length is { } length && !(was.Length is { } held && LengthWithin(held, length)))
                    return false;
                if (now.MinLength is { } least && was.MinLength?.Implies(least) != true)
                    return false;
                if (now.Values is { } values && !(was.Values is { Match: IrExactMatch } own
                    && own.Items.All(i => values.Items.Any(v => v.IsString == i.IsString && (i.IsString ? v.Text == i.Text : IrNumbers.Compare(v.Text, i.Text) == 0)))))
                {
                    return false;
                }

                if (sent.Kind != IrScalarKind.Number)
                    return true;
                if (IrIntegers.IsInteger(takes.Format) && !IrIntegers.IsInteger(sent.Format) && was.Whole is null)
                    return false;
                if (now.Whole is not null && was.Whole is null && !IrIntegers.IsInteger(sent.Format) && was.Digits is not { Scale: 0 })
                    return false;
                if (now.Step is { } step && !(StepOf(sent) is { } sentStep && IrNumbers.IsMultipleOf(sentStep, step.Value)))
                    return false;
                if (now.Digits is { } digits && !(was.Digits is { } own2 && own2.Scale <= digits.Scale && own2.Precision - own2.Scale <= digits.Precision - digits.Scale))
                    return false;
                var (sentMin, sentMax) = Bounds(sent);
                var (takenMin, takenMax) = Bounds(takes);
                return (takenMin is null || (sentMin is { } low && !Below(low, takenMin)))
                    && (takenMax is null || (sentMax is { } high && !Above(high, takenMax)));

                static bool Below(IrBound value, IrBound least) => IrNumbers.Compare(value.Value, least.Value) is var order && (order < 0 || (order == 0 && !least.Inclusive && value.Inclusive));

                static bool Above(IrBound value, IrBound most) => IrNumbers.Compare(value.Value, most.Value) is var order && (order > 0 || (order == 0 && !most.Inclusive && value.Inclusive));
            }

            /// <summary>A number type's bounds, its own or its integer format's, the tighter of the two.</summary>
            private static (IrBound? Min, IrBound? Max) Bounds(IrScalar scalar)
            {
                var facets = scalar.Facets ?? new IrFacets();
                if (!IrIntegers.IsInteger(scalar.Format))
                    return (facets.Min, facets.Max);
                var (least, most) = IrIntegers.Range(scalar.Format ?? throw new InvalidOperationException("an integer has its format"));
                var source = new IrFactSource(IrFactSourceKind.Type, "");
                var min = facets.Min is { } m && IrNumbers.Compare(m.Value, least) >= 0 ? m : new IrBound(least, true, source);
                var max = facets.Max is { } n && IrNumbers.Compare(n.Value, most) <= 0 ? n : new IrBound(most, true, source);
                return (min, max);
            }

            /// <summary>
            /// Whether every string of at most <paramref name="held"/> is of at most <paramref name="length"/>: in the same unit, by
            /// number; at most n UTF-16 units are at most n code points; at most n code points are at most 2n UTF-16 units.
            /// </summary>
            private static bool LengthWithin(IrLength held, IrLength length)
            {
                if (length.IsFixed)
                    return held.IsFixed && held.Value == length.Value && (held.Unit, held.Encoding) == (length.Unit, length.Encoding);
                return (held.Unit, length.Unit) switch
                {
                    var (x, y) when x == y && held.Encoding == length.Encoding => held.Value <= length.Value,
                    (IrLengthUnit.Utf16, IrLengthUnit.CodePoints) => held.Value <= length.Value,
                    (IrLengthUnit.CodePoints, IrLengthUnit.Utf16) => 2L * held.Value <= length.Value,
                    _ => false,
                };
            }
        }
    }
}
