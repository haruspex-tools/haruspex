using Haruspex.Collections;

namespace Haruspex.Ir;

public static partial class IrFit
{
    private sealed partial class ObjectWalk
    {
        private sealed partial class ContentWalk
        {
            /// <summary>Whether the reads of a key are compared: declared content has none, on either side, and is judged by its types alone.</summary>
            private bool ComparesReads => !declared && !notShown;

            private IrCodePages CodePages => new(walk.Options.CodePage);

            /// <summary>
            /// Whether nothing the baseline's reads of a key keep is lost by the reads the procedure now makes of it, proved from their types
            /// (<see cref="IrSqlTypes.ReadTakes"/>), or neither side says how the key is read. What a change of the database's own collation loses is said once
            /// for the database (<see cref="DatabaseCollation"/>), so two reads in it are alike here.
            /// </summary>
            private bool ReadsIncluded(IrField sent, IrField takes)
            {
                if (!ComparesReads || (sent.Reads.Count == 0 && takes.Reads.Count == 0))
                    return true;
                if (sent.Reads.Count == 0 || takes.Reads.Count == 0)
                    return !(HasScalar(sent.Type) && HasScalar(takes.Type));
                if (sent.Reads.Concat(takes.Reads).Any(NotKnown))
                    return false;
                if (IsWholeToReal(sent, takes))
                    return true;
                return takes.Reads.All(now => sent.Reads.Any(was => SameRead(was, now) && (was.Certain || !now.Certain)) || sent.Reads.All(was => ReadTakes(now, was)))
                    && sent.Reads.All(was => takes.Reads.Any(now => ReadTakes(now, was)));
            }

            /// <summary>
            /// Whether whole numbers a <c>real</c> holds, each within 2^24 of 0, are now read as one. The table of types doesn't say so for <c>"-"</c> alone, which an integer
            /// reads as 0 and a <c>real</c> fails on (observed), and which is no number.
            /// </summary>
            private static bool IsWholeToReal(IrField sent, IrField takes) =>
                takes.Reads.All(r => r is { By: IrKeyReadBy.WithColumn, Type: { } type } && IsReal(type))
                && sent.Reads.All(r => r is { By: IrKeyReadBy.WithColumn, Type: { Kind: IrScalarKind.Number } type } && (IrIntegers.IsInteger(type.Format) || type.Facets?.Digits is { Scale: 0 }))
                && Flatten(sent.Type).OfType<IrScalar>().Where(t => t.Kind == IrScalarKind.Number).All(WholeToReal);

            private static bool HasScalar(IrType type) => Flatten(type).Any(t => t is IrScalar);

            private static bool NotKnown(IrKeyRead read) => read is { By: not IrKeyReadBy.Object, Type: null };

            /// <summary>Whether two reads do the same with every value, whether or not each is certain to run.</summary>
            private bool SameRead(IrKeyRead was, IrKeyRead now) => was.By == now.By && ReadTakes(now, was) && ReadTakes(was, now);

            /// <summary>Whether one read keeps every value of the other. <c>JSON_VALUE</c> and a column part past 4,000 characters, so neither is said to take the other.</summary>
            private bool ReadTakes(IrKeyRead now, IrKeyRead was) => (now, was) switch
            {
                ({ By: IrKeyReadBy.Object }, _) => true,
                (_, { By: IrKeyReadBy.Object }) => false,
                ({ Type: { } wide }, { Type: { } narrow }) => now.By == was.By
                    && (wide == narrow || IrSqlTypes.ReadTakes(wide, narrow) || (AlreadyInCodePage(wide, narrow, now.Collation) && IrSqlTypes.ReadTakes(wide, IrSqlTypes.WithoutUnicode(narrow))))
                    && KeepsCharacters(was, now),
                _ => false,
            };

            /// <summary>Whether Unicode text now read into a code page came through a parameter that itself holds one, which lost already what this one would.</summary>
            private bool AlreadyInCodePage(IrScalar wide, IrScalar narrow, string? collation) =>
                IrSqlTypes.InCodePage(wide) == true && IrSqlTypes.InCodePage(narrow) == false && CameThroughCodePage(collation, wide.Facets?.Length is null);

            /// <summary>
            /// Whether the parameter the application sends holds a code page, and a read of the collation <paramref name="collation"/>, or of the database's where it writes none, keeps all that is left.
            /// A collation that isn't known on either side isn't shown to.
            /// </summary>
            private bool CameThroughCodePage(string? collation, bool unlimited) =>
                givenSql is IrScalar parameter && IrSqlTypes.InCodePage(parameter) == true
                && CodePages.KeepsWhatCameThrough(b.Source.Collation, collation ?? c.Source.Collation, unlimited);

            private bool KeepsCharacters(IrKeyRead was, IrKeyRead now) =>
                (was.Collation is null && now.Collation is null)
                || was.Type is not { } narrow || now.Type is not { } wide || IrSqlTypes.InCodePage(narrow) != true || IrSqlTypes.InCodePage(wide) != true
                || CodePages.Keeps(was.Collation ?? b.Source.Collation, now.Collation ?? c.Source.Collation, wide.Facets?.Length is null) == true;

            /// <summary>
            /// Judges the reads of a key both sides have, where its types say no more than that they are alike. It is refused only with a value the
            /// baseline's procedure kept and this one loses or fails on, and is undecided otherwise.
            /// Why: docs/decisions/0185-a-baseline-s-json-content-is-judged-by-a-witness.md.
            /// </summary>
            private void Reads(IrField sent, IrField takes, Place place, Findings into)
            {
                if (ReadsIncluded(sent, takes) || into.Witnessed.Any(f => f.Path == place.Path))
                    return;
                if (sent.Reads.Count == 0 || takes.Reads.Count == 0)
                {
                    into.Undecided.Add((place.Path, $"the IR doesn't say which type {(sent.Reads.Count == 0 ? "read the key in the baseline" : "reads the key now")}, so it can't be shown to keep what the other kept"));
                    return;
                }

                var (before, after) = (IrClaimText.Reads(sent.Reads), IrClaimText.Reads(takes.Reads));
                var changed = before == after ? "a type that reads the key isn't known" : $"the key is now read as {after}, where it was read as {before}";
                var types = takes.Reads.Select(r => r.Type).OfType<IrScalar>().ToList();
                string? risky = null;
                foreach (var value in IrReadWitnesses.For(types))
                {
                    if (Sent(value, sent, place) is not { } whole)
                        continue;
                    var (was, now) = (Outcomes(sent.Reads, value), Outcomes(takes.Reads, value));
                    if (!IsKept(was))
                        continue;
                    if (now.Any(r => r is { Read.Certain: true, Outcome: IrReadOutcome.Fails }) || now.All(r => r.Outcome is IrReadOutcome.Changes or IrReadOutcome.Loses or IrReadOutcome.MakesUp or IrReadOutcome.Fails))
                    {
                        into.Undecided.RemoveAll(u => u.Path == place.Path);
                        into.Witnessed.Add(new Found(Cause.Narrowed, IrChangeKind.ReadsChanged, place.Path, before, after, whole));
                        return;
                    }

                    if (now.Any(r => r.Outcome is IrReadOutcome.Changes or IrReadOutcome.Loses or IrReadOutcome.Fails && !sent.Reads.Any(w => SameRead(w, r.Read))))
                        risky ??= whole;
                }

                // The types say less of it than the reads do.
                into.Undecided.RemoveAll(u => u.Path == place.Path && u.Why == Undecided);
                if (into.Undecided.Any(u => u.Path == place.Path))
                    return;
                var why = risky is not null ? $"; one read of it may change or fail on {risky}, which another still keeps"
                    : Sent(IrReadWitnesses.Nothing, sent, place) is { } nothing && FailsOnNothing(sent.Reads, takes.Reads) ? $"; a call that sends {nothing} fails now, and gave a value before, though its text isn't written as one"
                    : "";
                into.Undecided.Add((place.Path, $"{changed}, so it can't be shown to keep every value it kept{why}"));
            }

            /// <summary>Whether some read keeps a value, and none that is certain to run fails on it, or may.</summary>
            private static bool IsKept(List<(IrKeyRead Read, IrReadOutcome Outcome)> reads) =>
                reads.Any(r => r.Outcome == IrReadOutcome.Keeps)
                && !reads.Any(r => r is { Read.Certain: true, Outcome: IrReadOutcome.Fails or IrReadOutcome.Loses or IrReadOutcome.CantSay });

            /// <summary>Whether the reads of a key, where they are given, keep a number, a boolean or text. An object or an array isn't theirs to say, and is taken to be kept.</summary>
            private static bool IsKept(EquatableArray<IrKeyRead> reads, string value) => reads.Count == 0 || !IsScalar(value) || IsKept(Outcomes(reads, value));

            private static bool IsScalar(string value) => value[0] is not ('{' or '[') && value != "null";

            /// <summary>
            /// Whether a value the types alone say is lost at the key being judged is one the baseline's reads kept, where both sides give reads. The types say a <c>bit</c> takes any
            /// number, and it fails on 0.5.
            /// </summary>
            private bool WasKept(string value) => !ComparesReads || nowRead.Count == 0 || IsKept(wasRead, value);

            /// <summary>The reads of the key being judged, the baseline's and the procedure's now; none at a place that is no key.</summary>
            private EquatableArray<IrKeyRead> wasRead = [], nowRead = [];

            /// <summary>Whether text that is no value was read as one, and now fails: <c>""</c>, which an <c>int</c> takes as 0 and a <c>decimal</c> doesn't.</summary>
            private static bool FailsOnNothing(EquatableArray<IrKeyRead> sent, EquatableArray<IrKeyRead> takes) =>
                Outcomes(sent, IrReadWitnesses.Nothing) is var was && was.Any(r => r.Outcome == IrReadOutcome.MakesUp) && was.All(r => r.Outcome is IrReadOutcome.MakesUp or IrReadOutcome.Keeps)
                && Outcomes(takes, IrReadWitnesses.Nothing).Any(r => r is { Read.Certain: true, Outcome: IrReadOutcome.Fails });

            /// <summary>The whole value the application sends with <paramref name="value"/> at the key; null where the baseline doesn't let it.</summary>
            private string? Sent(string value, IrField sent, Place place) =>
                Admits(value, sent.Type, b) == IrJsonAnswer.Yes && place.Embed(value) is { } whole && Fits(whole) && Admits(whole, given.Type, b) == IrJsonAnswer.Yes ? whole : null;

            private static List<(IrKeyRead Read, IrReadOutcome Outcome)> Outcomes(EquatableArray<IrKeyRead> reads, string value) =>
                [.. reads.Select(r => (r, r switch
                {
                    { By: IrKeyReadBy.Object } => IrReadOutcome.Keeps,
                    { Type: { } type } => (IrSqlTypes.Reading(type, value), r.By) switch
                    {
                        // Text past its 4,000 characters is NULL, or an error under a strict path (13625), and never cut.
                        (IrReadOutcome.Changes, IrKeyReadBy.JsonValue) => IrReadOutcome.Loses,
                        var (outcome, _) => outcome,
                    },
                    _ => IrReadOutcome.CantSay,
                }))];
        }
    }
}
