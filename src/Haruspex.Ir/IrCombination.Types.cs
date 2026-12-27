using Haruspex.Collections;

namespace Haruspex.Ir;

public static partial class IrCombination
{
    private sealed partial class Combiner
    {
        /// <summary>
        /// For each object type of the combined document, by name, the baseline's types it must also accept: one met at the same
        /// place as it in some result. A name the candidate has keeps its name; the combined type accepts every value of its own
        /// and of each of these. So a type the candidate shares between places that the baseline typed apart is wider than each
        /// place needs, which is sound, and the names the config file settled are kept.
        /// </summary>
        private readonly Dictionary<string, List<string>> partners = new(StringComparer.Ordinal);

        /// <summary>
        /// The baseline's types the combined document takes as they are, by name, with nothing of the candidate's to widen: a
        /// type only a key or a set only the baseline returns refers to. The candidate has no type of the name.
        /// </summary>
        private readonly HashSet<string> adopted = new(StringComparer.Ordinal);

        /// <summary>
        /// Where a combined type holds each column of a type of the baseline's that it takes, both counted from one: columns without a name are
        /// paired in order, so one may be at another place, and one only the baseline has is put after the rest.
        /// </summary>
        private readonly Dictionary<(string Combined, string Was), Dictionary<int, int>> positions = [];

        /// <summary>Where each pair of a combined type and a baseline's type was first met, for a possible rename found between them.</summary>
        private readonly Dictionary<(string Combined, string Baseline), (string Object, IrPathSegment[] Path)> met = [];

        /// <summary>
        /// Whether the types being joined are in JSON, where a date or time is text in its own type's form. An object type met both in JSON and in a
        /// row is joined as in JSON, whose claim is the wider.
        /// </summary>
        private bool inJson;

        /// <summary>The object types each document has in JSON, by the names it gives them: those a <c>FOR JSON</c> result or JSON text reaches.</summary>
        private readonly IReadOnlySet<string> baselineJson = InJson(baseline);

        private readonly IReadOnlySet<string> candidateJson = InJson(candidate);

        /// <summary>The folds each document's sets carry, by name, gathered once (<see cref="SameFold"/>).</summary>
        private readonly EquatableMap<string, IrFold> baselineFolds = IrDocumentFolds.Of(baseline);

        private readonly EquatableMap<string, IrFold> candidateFolds = IrDocumentFolds.Of(candidate);

        /// <summary>
        /// The widest type of both at one place in a result: a value of either is a value of it. Two object types are merged into
        /// the candidate's, by name; two of another kind become a union of both; one unknown in either is unknown.
        /// </summary>
        /// <param name="id">The object, for a possible rename found inside.</param>
        /// <param name="path">Where in it.</param>
        /// <param name="was">The baseline's type, whose references name the baseline's types.</param>
        /// <param name="now">The other type, whose references name the combined document's: the candidate's, or one merged already.</param>
        private IrType Join(string id, IrPathSegment[] path, IrType was, IrType now)
        {
            switch (was, now)
            {
                // An unknown is written as a schema that accepts anything, so it accepts every value of the other too.
                case (_, IrUnknownType):
                    return now;
                case (IrUnknownType, _):
                    return was;
                case (IrUnion, _) or (_, IrUnion):
                    return Union(id, path, was, now);
                case (IrRef before, IrRef after):
                    Pair(after.Name, before.Name, id, path);
                    return now;
                case (IrScalar before, IrScalar after) when Widest(before, after) is { } scalar:
                    return scalar;
                case (IrArray before, IrArray after):
                    return after with
                    {
                        Items = Join(id, [.. path, new IrPathItems()], before.Items, after.Items),
                        ItemsNullableBecause = Reasons(before.ItemsNullableBecause, after.ItemsNullableBecause),
                        MinItems = before.MinItems is { } fewest && after.MinItems is { } least ? Math.Min(fewest, least) : null,
                        MaxItems = before.MaxItems is { } most && after.MaxItems is { } largest ? Math.Max(most, largest) : null,
                    };
                case (IrTuple before, IrTuple after) when before.Items.Count == after.Items.Count:
                    return new IrTuple([.. before.Items.Zip(after.Items, (b, a) => new IrElement(Join(id, path, b.Type, a.Type), Reasons(b.NullableBecause, a.NullableBecause)))]);
                case (IrRecord before, IrRecord after):
                    return new IrRecord(Join(id, [.. path, new IrPathValues()], before.Values, after.Values), Reasons(before.ValuesNullableBecause, after.ValuesNullableBecause));
                case (IrJsonText before, IrJsonText after):
                    // JSON text whose content isn't typed is checked as a string, which any JSON text is.
                    if (before.Content is not { } old || after.Content is not { } content)
                        return new IrJsonText();
                    var outer = inJson;
                    inJson = true;
                    var held = Join(id, [.. path, new IrPathJson()], old, content);
                    inJson = outer;
                    return new IrJsonText(held);
                case (IrAnyJson before, IrAnyJson after):
                    return new IrAnyJson(before.ObjectOrArray && after.ObjectOrArray);
                case (IrImport, IrImport) when was == now:
                    return now;
                default:
                    return Union(id, path, was, now);
            }
        }

        /// <summary>
        /// A union of both's variants, where each variant of the baseline's is joined with the other's that corresponds to it
        /// (<see cref="Pairs"/>), so that two object types are still merged into one, and one alike to none of the other's is
        /// added as it is.
        /// </summary>
        private IrType Union(string id, IrPathSegment[] path, IrType was, IrType now)
        {
            var variants = now is IrUnion union ? union.Variants.ToList() : [now];
            var old = (was as IrUnion)?.Variants ?? [was];
            var pairs = Pairs(old, variants);
            for (var i = 0; i < old.Count; i++)
            {
                if (pairs[i] >= 0)
                    variants[pairs[i]] = Join(id, path, old[i], variants[pairs[i]]);
                else
                    variants.Add(Adopt(old[i]));
            }

            var distinct = variants.Distinct().ToList();
            return distinct.Count == 1 ? distinct[0] : new IrUnion([.. distinct]);
        }

        /// <summary>
        /// For each of the baseline's variants, the index of the other's it joins, or -1 where none is alike: one to one, so that
        /// a procedure combined with itself pairs each branch with its own, and only a real change widens a variant by another.
        /// Each pass takes only a variant of the other's not yet taken, and goes through every one of the baseline's, in order,
        /// before the next pass begins, so that none takes by a weaker pass a variant a later one would take by a stronger: one
        /// alike that names the same type with the same keys (an unchanged branch); then one with the same keys under another name
        /// (a branch whose number moved, since a union's types are numbered in the order its branches are written); then one of
        /// the same name; then any. Only where every alike one is taken does one take a second: the one that shares most of its
        /// keys, the first of those that share as many. Every variant of both is in the union either way, so the pairing decides
        /// how exact the union is, never whether it accepts both.
        /// <see cref="UnnamedCounts"/> replays it, so both pair alike.
        /// Why: docs/decisions/0167-a-union-s-variants-pair-one-to-one.md.
        /// </summary>
        /// <param name="was">The baseline's variants, whose references name the baseline's types.</param>
        /// <param name="now">The other's, whose references name the combined document's.</param>
        private int[] Pairs(EquatableArray<IrType> was, IReadOnlyList<IrType> now)
        {
            var pairs = Enumerable.Repeat(-1, was.Count).ToArray();
            var taken = new bool[now.Count];
            Func<IrType, IrType, bool>[] passes = [(b, c) => SameName(b, c) && SameKeys(b, c), SameKeys, SameName, (_, _) => true];
            foreach (var pass in passes)
            {
                for (var i = 0; i < was.Count; i++)
                {
                    if (pairs[i] >= 0)
                        continue;
                    var free = Enumerable.Range(0, now.Count).FirstOrDefault(j => !taken[j] && Alike(was[i], now[j]) && pass(was[i], now[j]), -1);
                    if (free >= 0)
                        (pairs[i], taken[free]) = (free, true);
                }
            }

            for (var i = 0; i < was.Count; i++)
            {
                // Every alike one is taken: the one that shares most of its keys, the first of those that share as many.
                if (pairs[i] < 0)
                    pairs[i] = Enumerable.Range(0, now.Count).Where(j => Alike(was[i], now[j])).DefaultIfEmpty(-1).MaxBy(j => j < 0 ? 0 : Shared(was[i], now[j]));
            }

            return pairs;

            static bool SameName(IrType before, IrType after) => Named(before) is { } name && name == Named(after);
        }

        /// <summary>
        /// Whether two variants are values of object types with the same keys: the same names, and as many columns without a
        /// name.
        /// </summary>
        /// <param name="was">The baseline's, whose references name the baseline's types.</param>
        /// <param name="now">The other's, whose references name the combined document's.</param>
        private bool SameKeys(IrType was, IrType now) =>
            Named(was) is { } before && baseline.Types.GetValueOrDefault(before) is { } old
            && Named(now) is { } after && Combined(after) is { } type
            && old.Fields.Count(f => f.Unnamed) == type.Fields.Count(f => f.Unnamed)
            && old.Fields.Select(f => f.Name).OfType<string>().ToHashSet(StringComparer.Ordinal).SetEquals(type.Fields.Select(f => f.Name).OfType<string>());

        /// <summary>How many keys of the baseline's variant's object type the other's has too; 0 where either isn't one.</summary>
        /// <param name="was">The baseline's, whose references name the baseline's types.</param>
        /// <param name="now">The other's, whose references name the combined document's.</param>
        private int Shared(IrType was, IrType now) =>
            Named(was) is { } before && baseline.Types.GetValueOrDefault(before) is { } old && Named(now) is { } after && Combined(after) is { } type
                ? old.Fields.Select(f => f.Name).OfType<string>().Intersect(type.Fields.Select(f => f.Name).OfType<string>(), StringComparer.Ordinal).Count()
                : 0;

        /// <summary>The object type a variant's values are, or hold as items, JSON or a record's values; null where it isn't one.</summary>
        private static string? Named(IrType variant) => variant switch
        {
            IrRef reference => reference.Name,
            IrArray array => Named(array.Items),
            IrJsonText { Content: { } content } => Named(content),
            IrRecord record => Named(record.Values),
            _ => null,
        };

        /// <summary>The object types a document has in JSON: those its <c>FOR JSON</c> results reach, and what its JSON text holds.</summary>
        private static IReadOnlySet<string> InJson(IrDocument document)
        {
            var results = document.Objects.SelectMany(o => o.Results ?? []).ToList();
            var held = results.Select(r => r.Type).Concat(document.Types.Values.SelectMany(t => t.Fields).Select(f => f.Type)).SelectMany(Texts);
            return IrTypeGraph.Of(document).ReachableFrom([.. results.Where(r => r.Encoding == IrEncoding.Json).Select(r => r.Type), .. held]);

            static IEnumerable<IrType> Texts(IrType type) => type switch
            {
                IrJsonText { Content: { } content } => [content],
                IrArray array => Texts(array.Items),
                IrTuple tuple => tuple.Items.SelectMany(i => Texts(i.Type)),
                IrRecord record => Texts(record.Values),
                IrUnion union => union.Variants.SelectMany(Texts),
                _ => [],
            };
        }

        /// <summary>Whether two variants join into one rather than standing side by side in a union.</summary>
        private bool Alike(IrType was, IrType now) => (was, now) switch
        {
            (IrArray, IrArray) => !UnnamedApart(was, now),
            (IrRef, IrRef) or (IrRecord, IrRecord) or (IrJsonText, IrJsonText) or (IrAnyJson, IrAnyJson) => true,
            (IrScalar before, IrScalar after) => Widest(before, after) is not null,
            (IrTuple before, IrTuple after) => before.Items.Count == after.Items.Count,
            _ => was == now,
        };

        /// <summary>
        /// Whether two arrays are rows with different numbers of columns without a name, each some: a reader by name finds them
        /// under one key, a value for one and an array for several (<see cref="IrKeyedRow"/>), so no one row type is both. A union's
        /// variant joins one of the same number, or of none, so a procedure whose branches differ so meets its own branches; rows
        /// that could meet only one of another number are refused before this (<see cref="UnnamedCounts"/>).
        /// Why: docs/decisions/0159-an-unnamed-column-is-typed-in-its-place.md.
        /// </summary>
        /// <param name="was">The baseline's array, whose references name the baseline's types.</param>
        /// <param name="now">The other, whose references name the combined document's: the candidate's, or one the baseline's adopted.</param>
        private bool UnnamedApart(IrType was, IrType now) =>
            Unnamed(was, baseline.Types) is var before and > 0 && Unnamed(now, Combined) is var after and > 0 && before != after;

        /// <summary>The type a name in the combined document names: the candidate's, or else the baseline's it adopted.</summary>
        private IrObjectType? Combined(string name) =>
            candidate.Types.TryGetValue(name, out var own) ? own : baseline.Types.GetValueOrDefault(name);

        /// <summary>How many columns without a name the rows of <paramref name="array"/> have; 0 for any other type.</summary>
        private static int Unnamed(IrType array, IReadOnlyDictionary<string, IrObjectType> types) =>
            Unnamed(array, name => types.GetValueOrDefault(name));

        /// <summary>How many columns without a name the rows of <paramref name="array"/> have, its types found by <paramref name="typeOf"/>.</summary>
        private static int Unnamed(IrType array, Func<string, IrObjectType?> typeOf) =>
            array is IrArray { Items: IrRef row } && typeOf(row.Name) is { } type ? type.Fields.Count(f => f.Unnamed) : 0;

        /// <summary>
        /// Where a rowset result's rows of the baseline would have to meet rows of another number of columns without a name, each
        /// some: the result's position, or null when none would. It pairs the variants as <see cref="Union"/> does
        /// (<see cref="Pairs"/>, whose test of alike is <see cref="UnnamedApart"/>'s for rows), so a variant of the baseline's that
        /// meets none is refused, and so is a variant of the candidate's that would meet two numbers of them, its own included: one
        /// without any that every other is taken from meets every baseline variant, and would take both 1 and 2.
        /// </summary>
        private string? UnnamedCounts(EquatableArray<IrResult> before, EquatableArray<IrResult> after)
        {
            for (var i = 0; i < Math.Min(before.Count, after.Count); i++)
            {
                if (before[i].Encoding != IrEncoding.Rowset)
                    continue;

                // Each of the candidate's variants: every number it meets, its own included.
                var was = Variants(before[i].Type);
                var now = Variants(after[i].Type);
                var met = now.Select(t => new HashSet<int> { Unnamed(t, candidate.Types) }).ToList();
                var pairs = Pairs(was, now);
                for (var j = 0; j < was.Count; j++)
                {
                    var count = Unnamed(was[j], baseline.Types);
                    if (pairs[j] < 0 && count > 0)
                        return Position(i);
                    if (pairs[j] >= 0)
                        met[pairs[j]].Add(count);
                }

                if (met.Any(m => m.Count(c => c > 0) > 1))
                    return Position(i);
            }

            return null;

            static string Position(int i) => IrPath.Render([new IrPathKey("results"), new IrPathIndex(i)]);

            static EquatableArray<IrType> Variants(IrType type) => type is IrUnion union ? union.Variants : [type];
        }

        /// <summary>Records that the combined type <paramref name="combined"/> must also accept the baseline's <paramref name="was"/>.</summary>
        private void Pair(string combined, string was, string id, IrPathSegment[] path)
        {
            if (adopted.Contains(combined) && combined == was)
                return;
            var list = partners.TryGetValue(combined, out var found) ? found : partners[combined] = [];
            if (list.Contains(was, StringComparer.Ordinal))
                return;
            list.Add(was);
            met.TryAdd((combined, was), (id, path));
        }

        /// <summary>
        /// A type of the baseline's, taken into the combined document where nothing of the candidate's meets it: each reference
        /// names a combined type, the candidate's of the same name (which then accepts the baseline's too) or the baseline's own,
        /// adopted; and a value set matched by a fold the candidate defines otherwise is dropped, claiming less.
        /// </summary>
        private IrType Adopt(IrType was) => Folded(IrTypeTree.RenameReferences(was, name =>
        {
            if (candidate.Types.ContainsKey(name))
                Pair(name, name, "", []);
            else
                adopted.Add(name);
            return name;
        }));

        /// <summary>The type with each scalar's value set dropped where its fold isn't the same in both documents.</summary>
        private IrType Folded(IrType type) => type switch
        {
            IrScalar { Facets.Values.Match: IrCanonicalMatch { FoldName: var fold } } scalar when !SameFold(fold) => scalar with { Facets = scalar.Facets with { Values = null } },
            IrArray array => array with { Items = Folded(array.Items) },
            IrTuple tuple => new IrTuple([.. tuple.Items.Select(e => e with { Type = Folded(e.Type) })]),
            IrRecord record => record with { Values = Folded(record.Values) },
            IrUnion union => new IrUnion([.. union.Variants.Select(Folded)]),
            IrJsonText { Content: { } content } => new IrJsonText(Folded(content)),
            _ => type,
        };

        /// <summary>Whether a fold of the baseline's means what the candidate's of the same name means, or the candidate has none.</summary>
        private bool SameFold(string fold) =>
            !candidateFolds.TryGetValue(fold, out var now) || (baselineFolds.TryGetValue(fold, out var was) && was == now);

        /// <summary>
        /// The reasons a value may be null or a result missing, of either: the other's, and each of the baseline's for a rule the
        /// other doesn't give. A rule decides how a reader treats it (a result missing for want of rows still arrives as JSON), so
        /// none is lost; where both give one, the other's place is kept. A reason only the baseline gives places it in the
        /// baseline's source.
        /// </summary>
        private static EquatableArray<IrNullReason> Reasons(EquatableArray<IrNullReason> was, EquatableArray<IrNullReason> now) =>
            [.. now, .. was.Where(r => !now.Any(n => n.Rule == r.Rule))];

        /// <summary>The types each of <paramref name="objects"/> starts from: its parameters' and its results'.</summary>
        private static List<IrType> Roots(IEnumerable<IrObject> objects) =>
            [.. objects.SelectMany(o => o.Parameters.Select(p => p.Type).Concat(o.Parameters.Select(p => p.JsonContent).OfType<IrType>()).Concat(o.Results?.Select(r => r.Type) ?? []))];

        /// <summary>
        /// The object types of the combined document: each reachable from its objects, the candidate's widened by the baseline's
        /// each must also accept, and the baseline's adopted. Widening one can pair others, so they are worked out until nothing
        /// new is paired; each is then marked recursive exactly when it can reach itself.
        /// </summary>
        private Dictionary<string, IrObjectType> Types(List<IrObject> objects)
        {
            var types = new Dictionary<string, IrObjectType>(StringComparer.Ordinal);
            var widenedBy = new Dictionary<string, int>(StringComparer.Ordinal);
            var roots = Roots(objects);
            var pending = new Queue<string>(roots.SelectMany(IrTypeTree.References).Distinct(StringComparer.Ordinal));
            while (pending.Count > 0 || Stale().FirstOrDefault() is not null)
            {
                foreach (var name in Stale())
                    pending.Enqueue(name);
                var next = pending.Dequeue();

                // A table type's row is sent, so it is narrowed with its parameter (TableValued), never widened.
                if (rows.TryGetValue(next, out var row))
                {
                    types[next] = row;
                    widenedBy[next] = 0;
                    continue;
                }

                if (types.ContainsKey(next) && widenedBy[next] == Partners(next).Count)
                    continue;

                var type = Widened(next);
                types[next] = type;
                foreach (var name in type.Fields.SelectMany(f => IrTypeTree.References(f.Type)).Where(n => !types.ContainsKey(n)))
                    pending.Enqueue(name);
            }

            // Only the types the objects reach are kept: a type of the candidate's that only a procedure left out used isn't.
            var document = new IrDocument(candidate.Source, [.. objects], types, []);
            var graph = IrTypeGraph.Of(document);
            var reached = graph.ReachableFrom(roots);
            return types.Where(t => reached.Contains(t.Key)).ToDictionary(t => t.Key, t => t.Value with { Recursive = graph.IsRecursive(t.Key) }, StringComparer.Ordinal);

            List<string> Stale() => [.. types.Keys.Where(n => widenedBy[n] != Partners(n).Count)];

            IrObjectType Widened(string name)
            {
                // Those paired so far: widening the type can pair another with it, a function's that calls this one's, and it is
                // then stale and worked out again.
                List<string> partnered = [.. Partners(name)];
                widenedBy[name] = partnered.Count;
                var mine = candidate.Types.TryGetValue(name, out var found);
                var own = found ?? Adopted(name);
                if (partnered.Count == 0)
                    return mine && baseline.Types.TryGetValue(name, out var theirs) ? SaidByBoth(own, theirs) : own;

                // Open in either, open combined: it must accept the keys either's values may hold.
                return own with { Fields = [.. Fields(name, own, mine, partnered)], Open = own.Open || partnered.Any(was => baseline.Types[was].Open) };
            }
        }

        /// <summary>
        /// A type of a parameter's inferred content, which is kept only where both databases have it (<c>SameInferred</c>) and so is never
        /// widened, without the reads of a key that the two read differently.
        /// </summary>
        private static IrObjectType SaidByBoth(IrObjectType own, IrObjectType theirs) =>
            own with { Fields = [.. own.Fields.Select(f => theirs.Fields.Any(t => t.Name == f.Name && t.Reads == f.Reads) ? f : f with { Reads = [] })] };

        private List<string> Partners(string name) => partners.TryGetValue(name, out var found) ? found : [];

        /// <summary>A type of the baseline's taken as it is, its fields' types adopted.</summary>
        private IrObjectType Adopted(string name)
        {
            var type = baseline.Types[name];
            return type with { Fields = [.. type.Fields.Select(f => f with { Type = Adopt(f.Type) })] };
        }

        /// <summary>
        /// A field of a combined type as it is being widened: what it claims so far, and the fields of each database it is made
        /// from, from which its sides are said once every type it must accept has widened it. A side is one database's own field,
        /// so it is never read from a claim, which may be a combination already.
        /// </summary>
        private sealed class Widening(IrField claim, IrField? candidate, (string Type, IrField Field)? baseline)
        {
            public IrField Claim { get; set; } = claim;

            /// <summary>The candidate's own field; null where the candidate doesn't return the key.</summary>
            public IrField? Candidate { get; } = candidate;

            /// <summary>The field of each of the baseline's types that returns the key, with that type's name.</summary>
            public List<(string Type, IrField Field)> Baseline { get; } = baseline is { } one ? [one] : [];
        }

        /// <summary>
        /// The fields of a combined type, widened to accept each of the baseline's types <paramref name="partnered"/> too: a key
        /// both have is joined, and a key only one has may be left out. Each of the baseline's types widens what the others left,
        /// so that the type accepts every one of them, and each field's sides are said from the fields it was made from: the
        /// candidate's own, and each baseline type's that returns the key.
        /// </summary>
        /// <param name="name">The combined type.</param>
        /// <param name="own">The candidate's type of the name, or the baseline's adopted where the candidate has none.</param>
        /// <param name="mine">Whether <paramref name="own"/> is the candidate's.</param>
        /// <param name="partnered">The baseline's types the combined type must also accept.</param>
        private List<IrField> Fields(string name, IrObjectType own, bool mine, List<string> partnered)
        {
            var fields = own.Fields.Select(f => mine ? new Widening(f, f, null) : new Widening(f, null, (name, f))).ToList();
            var open = own.Open;
            foreach (var was in partnered)
            {
                inJson = candidateJson.Contains(name) || baselineJson.Contains(was);
                Widen(name, was, fields, mine ? own : null, open);
                open |= baseline.Types[was].Open;
            }

            return [.. fields.Select(Sided)];
        }

        /// <summary>
        /// Widens <paramref name="fields"/> to accept the baseline's type <paramref name="was"/>: a key both have is joined, and a
        /// key only one has may be left out. A key that went with another that appeared is said as a possible rename.
        /// </summary>
        /// <param name="name">The combined type.</param>
        /// <param name="was">The baseline's type it must also accept.</param>
        /// <param name="fields">The combined type's fields so far, widened in place.</param>
        /// <param name="own">The candidate's type, whose keys say what went and what appeared; null where it has none.</param>
        /// <param name="open">Whether a type the fields already accept may hold keys it doesn't list, so that a key only this one lists may be any value there.</param>
        private void Widen(string name, string was, List<Widening> fields, IrObjectType? own, bool open)
        {
            var before = baseline.Types[was].Fields;
            var had = IrKeyedRow.Named(before).ToDictionary(p => p.Name, p => p.Field, StringComparer.Ordinal);
            var has = fields.Select(f => f.Claim.Name).OfType<string>().ToHashSet(StringComparer.Ordinal);
            var (id, path) = met.TryGetValue((name, was), out var at) ? at : ("", []);

            // Columns without a name are paired in order. Rows with different numbers of them, each some, are never paired
            // (UnnamedApart), so they pair up, or only one side has any, and those may be left out.
            var oldUnnamed = new Queue<(IrField Field, int Position)>(before.Select((f, i) => (f, i + 1)).Where(f => f.f.Unnamed));
            var held = positions[(name, was)] = [];
            var paired = fields.Count(f => f.Claim.Unnamed) == oldUnnamed.Count;
            foreach (var (field, i) in fields.Select((f, i) => (f, i)))
            {
                IrField? old = null;
                IrPathSegment place = new IrPathColumn(i + 1);
                if (field.Claim.Name is { } key)
                {
                    (old, place) = (had.GetValueOrDefault(key), new IrPathKey(key));
                }
                else if (paired)
                {
                    (old, var position) = oldUnnamed.Dequeue();
                    held[position] = i + 1;
                }

                if (old is null)
                {
                    field.Claim = OneSided(field.Claim, baseline.Types[was].Open);
                    continue;
                }

                field.Claim = Field(id, [.. path, place], old, field.Claim);
                field.Baseline.Add((was, old));
            }

            foreach (var (f, i) in before.Select((f, i) => (f, i)).Where(f => f.f.Name is { } key ? !has.Contains(key) : !paired))
            {
                fields.Add(new Widening(OneSided(f with { Type = Adopt(f.Type) }, open), null, (was, f)));
                if (f.Unnamed)
                    held[i + 1] = fields.Count;
            }

            // What went and appeared is the candidate's own type against this one of the baseline's, not against the others.
            var mine = own?.Fields.Select(f => f.Name).OfType<string>().ToHashSet(StringComparer.Ordinal) ?? [];
            var gone = before.Select(f => f.Name).OfType<string>().Where(n => !mine.Contains(n)).ToList();
            var appeared = mine.Where(n => !had.ContainsKey(n)).ToList();
            if (gone.Count > 0 && appeared.Count > 0 && id.Length > 0)
            {
                findings.Add(new IrCombinationFinding(IrCombinationKind.PossibleRename, id, IrPath.Render(path),
                    $"{EnglishList(gone)} went and {EnglishList(appeared)} appeared; if {(gone.Count == 1 && appeared.Count == 1 ? "it was" : "one was")} renamed, read both until the baseline moves on"));
            }

            static string EnglishList(List<string> names) => names.Count == 1 ? names[0] : string.Join(", ", names[..^1]) + " and " + names[^1];
        }

        /// <summary>
        /// A key both have, joined. It is always there only where both always send it; left out when null where one leaves it
        /// out when null and the other never sends null; and otherwise it may be left out, and is null where either may send null.
        /// </summary>
        /// <param name="id">The object, for a possible rename found inside.</param>
        /// <param name="path">Where in it.</param>
        /// <param name="was">The baseline's field.</param>
        /// <param name="now">The combined field so far, whose sides are said once it is widened (<see cref="Sided"/>).</param>
        private IrField Field(string id, IrPathSegment[] path, IrField was, IrField now)
        {
            var type = Join(id, path, was.Type, now.Type);
            // A description is the database's text for one column; kept only where both give the same, so that it never describes
            // a value one database reads from elsewhere (docs/decisions/0128-a-column-s-description-reaches-the-fields-that-are-that-column.md).
            var joined = (was.Presence, now.Presence) switch
            {
                (IrPresence.Always, IrPresence.Always) or (IrPresence.OmittedWhenNull, IrPresence.OmittedWhenNull) =>
                    now with { Type = type, NullableBecause = Reasons(was.NullableBecause, now.NullableBecause) },
                (IrPresence.Always, IrPresence.OmittedWhenNull) when !was.Nullable => now with { Type = type },
                (IrPresence.OmittedWhenNull, IrPresence.Always) when !now.Nullable => now with { Type = type, Presence = IrPresence.OmittedWhenNull, NullableBecause = was.NullableBecause },
                _ => now with { Type = type, Presence = IrPresence.Optional, NullableBecause = Reasons(SentNull(was), SentNull(now)) },
            };
            return joined with { From = [.. was.From.Concat(now.From).Distinct()], Sides = null, Description = Same(was.Description, now.Description) };

            // The reasons a key's value may arrive as null: none where a null leaves the key out.
            static EquatableArray<IrNullReason> SentNull(IrField field) => field.Presence == IrPresence.OmittedWhenNull ? [] : field.NullableBecause;
        }

        /// <summary>
        /// A key one of the two doesn't return, which may be left out; null where the other may send null. With <see cref="Field"/>,
        /// the only way combining makes a key optional: <c>IrFieldText.LeftOutWhateverItsValue</c> deduces from it that a key whose
        /// sides both send it is optional because another of the baseline's types lacks it, so a new way needs a cause there too
        /// (<c>IrLeftOutCauseTests</c>). Where the one that doesn't list it may hold any key, it may still have this one, with any value.
        /// </summary>
        private static IrField OneSided(IrField field, bool open) => field with
        {
            Type = open ? new IrAnyJson() : field.Type,
            Presence = IrPresence.Optional,
            NullableBecause = field.Presence == IrPresence.OmittedWhenNull ? [] : field.NullableBecause,
        };

        /// <summary>
        /// A widened field with its sides: the candidate's own field, and the baseline's (<see cref="BaselineSide"/>). Where both
        /// databases give the field exactly as combined, the sides would only repeat it, so they are left out.
        /// </summary>
        private static IrField Sided(Widening field)
        {
            var claim = field.Claim;

            if (field.Candidate is { } mine && field.Baseline.Count > 0 && Alike(mine, claim) && field.Baseline.All(b => Alike(b.Field, mine)))
                return claim;

            var after = field.Candidate is { } own ? IrFieldSide.Of(own) : null;
            var before = field.Baseline.Count > 0 ? BaselineSide(field) : null;
            IrFieldSides sides = (before, after) switch
            {
                ({ } b, { } c) => new IrBothSides(b, c),
                ({ } b, null) => new IrBaselineOnly(b),
                (null, { } c) => new IrCandidateOnly(c),
                (null, null) => throw new InvalidOperationException("A combined field is made from at least one database's field."),
            };
            return claim with { Sides = sides };

            // Whether two fields are the same as a side says a field: presence, reasons, SQL type and columns.
            static bool Alike(IrField one, IrField other) =>
                one.Presence == other.Presence && one.NullableBecause == other.NullableBecause && (one.Type as IrScalar)?.Sql == (other.Type as IrScalar)?.Sql && one.From == other.From;
        }

        /// <summary>
        /// The baseline's side of a field: the side that stands for the field of each of its types that returns the key
        /// (<see cref="IrFieldSide.Joined"/>).
        /// </summary>
        private static IrFieldSide BaselineSide(Widening field) => IrFieldSide.Joined([.. field.Baseline.Select(b => b.Field)]);
    }
}
