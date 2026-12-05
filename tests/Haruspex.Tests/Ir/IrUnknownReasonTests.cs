using Haruspex.Ir;
using Haruspex.Tests.Corpus;

namespace Haruspex.Tests.Ir;

/// <summary>
/// Every unknown carries its reason, a sentence saying why and where in the source it arose
/// (<c>docs/decisions/0002-unknown-with-a-reason-never-a-guess.md</c>). An unknown value's reason is part of its type; the sentence
/// and the place are its entry in the document's <c>unknowns</c>, for its object, with that reason. A procedure whose results can't
/// be listed is unknown as a whole, and its entry is at the path <c>results</c>, with nothing else of the document pointing into
/// them: no unknown and no claim a person made (an override) below or at results that aren't there. Held here on every document
/// haruspex writes for the fixtures and the corpora, as it is and in the combinations <c>generate</c> makes of it with a baseline.
/// </summary>
public class IrUnknownReasonTests
{
    public static TheoryData<string> Snapshots { get; } =
        [.. Fixture.All.SelectMany(f => f.Snapshots).Select(s => Path.GetRelativePath(RepositoryPaths.Fixtures, s.Ir))];

    public static TheoryData<string> FetchedIds { get; } = [.. FetchedCorpus.All.Select(c => c.Id)];

    [Theory]
    [MemberData(nameof(Snapshots))]
    public void Every_committed_ir_file_says_why_each_thing_in_it_is_unknown(string snapshot) =>
        AssertEveryUnknownHasItsEntry(IrJsonReader.Read(File.ReadAllText(Path.Combine(RepositoryPaths.Fixtures, snapshot))));

    [Fact]
    public void Every_fixture_s_ir_says_why_each_thing_in_it_is_unknown()
    {
        foreach (var fixture in Fixture.All)
            AssertEveryUnknownHasItsEntry(fixture.Ir);
    }

    [Fact]
    public void Both_vendored_corpora_say_why_each_thing_in_them_is_unknown()
    {
        foreach (var run in Corpus.Corpus.Runs)
            AssertEveryUnknownHasItsEntry(run.Document);
    }

    [Theory]
    [MemberData(nameof(FetchedIds))]
    public void Every_fetched_corpus_says_why_each_thing_in_it_is_unknown(string id)
    {
        var corpus = FetchedCorpus.All.Single(c => c.Id == id);
        corpus.Require();
        foreach (var document in corpus.Run().Documents)
            AssertEveryUnknownHasItsEntry(document);
    }

    [Fact]
    public void The_combined_samples_say_why_each_thing_in_them_is_unknown()
    {
        foreach (var sample in new[] { IrSamples.Combined, IrSamples.Derived })
            AssertEveryUnknownHasItsEntry(sample, combine: false);
    }

    /// <summary>
    /// The document says why each thing in it is unknown, and so does every combination <c>generate</c> may make of it with a
    /// baseline: with itself; as the baseline of a candidate that lists the results it can't (the change a later database, or a
    /// later haruspex, makes), and the other way round; as the baseline of a candidate that types every field it leaves
    /// unknown; as the candidate of a baseline whose results can't be listed anywhere (dynamic SQL in every procedure), and
    /// the other way round; and as the baseline of a candidate that returns only each procedure's first set, named so that the
    /// others are cut off, and the other way round. Where only the baseline can say why, its entry is the one there; where the
    /// combined results can't be listed, nothing of the document's own points into them, nor into a set cut off.
    /// </summary>
    private static void AssertEveryUnknownHasItsEntry(IrDocument document) => AssertEveryUnknownHasItsEntry(document, combine: true);

    private static void AssertEveryUnknownHasItsEntry(IrDocument document, bool combine)
    {
        Assert.Empty(WithoutEntry(document));
        Assert.Empty(PointingAtNothing(document));
        if (!combine || document.Source.Baseline is not null)
            return;

        var listed = document with
        {
            Objects = [.. document.Objects.Select(o => o.Results is null ? o with { Results = [] } : o)],
            Unknowns = [.. document.Unknowns.Where(u => !(u.Path == "results" && document.Objects.Any(o => o.Id == u.Object && o.Results is null)))],
        };
        var typed = document with
        {
            Types = document.Types.ToDictionary(t => t.Key, t => t.Value with { Fields = [.. t.Value.Fields.Select(f => f with { Type = Typed(f.Type) })] }, StringComparer.Ordinal),
            Objects = [.. document.Objects.Select(o => o.Results is { } results ? o with { Results = [.. results.Select(r => r with { Type = Typed(r.Type) })] } : o)],
            Unknowns = [.. document.Unknowns.Where(u => !u.Path.StartsWith("results[", StringComparison.Ordinal))],
        };
        var unlisted = Unlisted(document);
        var fewer = Fewer(document);
        foreach (var (baseline, candidate) in new[] { (document, document), (document, listed), (listed, document), (document, typed), (unlisted, document), (document, unlisted), (document, fewer), (fewer, document) })
        {
            var combined = IrCombination.Of(baseline, candidate, new IrFitOptions()).Document;
            Assert.Empty(WithoutEntry(combined));
            Assert.Empty(PointingAtNothing(combined));
        }
    }

    /// <summary>
    /// The document as a database whose procedures all run dynamic SQL would give it: every object's results can't be listed, with
    /// its entry at <c>results</c> and nothing else in them, as a plain document has it.
    /// </summary>
    private static IrDocument Unlisted(IrDocument document) => document with
    {
        Objects = [.. document.Objects.Select(o => o with { Results = null })],
        Unknowns =
        [
            .. document.Unknowns.Where(u => !InResults(u.Path)),
            .. document.Objects.Select(o => new IrUnknown(o.Id, "results", IrUnknownReason.DynamicSql, "EXEC (@sql) runs dynamic SQL, a string built when the procedure runs, so its result sets are not known.", o.At)),
        ],
        Overrides = [.. document.Overrides.Where(o => !InResults(o.Path))],
    };

    /// <summary>
    /// The document as a later database whose procedures each return only their first set would give it, where the config file
    /// names it: as the candidate of the document, that set is named as the document's second is (or <c>set1</c>), so every set
    /// the baseline returns past the first is cut off (as with a set named <c>["lines"]</c> where they were <c>["head",
    /// "lines"]</c>). Nothing of it points at the sets it drops.
    /// </summary>
    private static IrDocument Fewer(IrDocument document)
    {
        var objects = document.Objects.Select(o => o.Results is { Count: > 1 } results
            ? o with { Results = [results[0] with { Name = o.SetNames is { } names ? names[1] : "set1" }] }
            : o).ToList();
        var kept = objects.ToDictionary(o => o.Id, StringComparer.Ordinal);
        return document with
        {
            Objects = [.. objects],
            Unknowns = [.. document.Unknowns.Where(u => !kept.TryGetValue(u.Object, out var obj) || !PastResults(obj, u.Path))],
            Overrides = [.. document.Overrides.Where(o => !kept.TryGetValue(o.Object, out var obj) || !PastResults(obj, o.Path))],
        };
    }

    /// <summary>
    /// Whether a path is in a result set the object doesn't return, at <c>results[k]</c> or anywhere inside it, past the sets it
    /// lists.
    /// </summary>
    private static bool PastResults(IrObject obj, string path) =>
        obj.Results is { } results && IrPath.TryParse(path, out var segments, out _)
            && segments is [IrPathKey { Key: "results" }, IrPathIndex { Index: var index }, ..] && index >= results.Count;

    /// <summary>Whether a path is an object's results or a place in them.</summary>
    private static bool InResults(string path) => path == "results" || path.StartsWith("results[", StringComparison.Ordinal);

    /// <summary>
    /// What points at results that aren't there. On an object whose results can't be listed: an unknown inside them (only the
    /// whole one, at <c>results</c>, says anything there) and a claim at or inside them, which the plain path never makes (a
    /// declaration lists the results it claims, inference claims nothing on results it can't list, and a path override into
    /// them is refused, HAR4104). On an object whose results are listed: an unknown or a claim at or in a set past the ones it
    /// returns, such as one a combination cut off.
    /// </summary>
    private static List<string> PointingAtNothing(IrDocument document)
    {
        var objects = document.Objects.ToDictionary(o => o.Id, StringComparer.Ordinal);
        bool Nowhere(string id, string path, bool atResults) =>
            objects.TryGetValue(id, out var obj) && (obj.Results is null ? InResults(path) && !atResults : PastResults(obj, path));
        return
        [
            .. document.Unknowns.Where(u => Nowhere(u.Object, u.Path, u.Path == "results")).Select(u => $"unknown {u.Object} {u.Path}"),
            .. document.Overrides.Where(o => Nowhere(o.Object, o.Path, false)).Select(o => $"override {o.Object} {o.Path}"),
        ];
    }

    /// <summary>A value of the same shape with every unknown in it a string, as a later haruspex that typed it would give.</summary>
    private static IrType Typed(IrType type) => type switch
    {
        IrUnknownType => new IrScalar(IrScalarKind.String, null, "nvarchar(max)"),
        IrRef or IrScalar or IrImport or IrAnyJson => type,
        IrArray array => array with { Items = Typed(array.Items) },
        IrTuple tuple => new IrTuple([.. tuple.Items.Select(e => e with { Type = Typed(e.Type) })]),
        IrRecord record => record with { Values = Typed(record.Values) },
        IrUnion union => new IrUnion([.. union.Variants.Select(Typed)]),
        IrJsonText text => text.Content is { } content ? new IrJsonText(Typed(content)) : type,
    };

    /// <summary>
    /// What is unknown in the document with no entry in <c>unknowns</c> to say why: an object whose results can't be listed with
    /// none at <c>results</c>, and each reason of an unknown value its parameters or results reach, through named types, with no
    /// entry for that object and reason.
    /// </summary>
    private static List<string> WithoutEntry(IrDocument document)
    {
        var missing = new List<string>();
        foreach (var obj in document.Objects)
        {
            var entries = document.Unknowns.Where(u => u.Object == obj.Id).ToList();
            if (obj.Results is null && !entries.Any(u => u.Path == "results"))
                missing.Add($"{obj.Id} results");

            var roots = obj.Parameters.Select(p => p.Type)
                .Concat(obj.Parameters.Select(p => p.Content).OfType<IrType>())
                .Concat((obj.Results ?? []).Select(r => r.Type));
            foreach (var reason in Reached(document, roots).Except(entries.Select(u => u.Reason)))
                missing.Add($"{obj.Id} {IrWireNames.Of(reason)}");
        }

        return missing;
    }

    private static HashSet<IrUnknownReason> Reached(IrDocument document, IEnumerable<IrType> roots)
    {
        var reasons = new HashSet<IrUnknownReason>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<IrType>(roots);
        while (pending.TryPop(out var type))
        {
            foreach (var inner in IrTypeTree.Within(type))
            {
                if (inner is IrUnknownType unknown)
                {
                    reasons.Add(unknown.Reason);
                }
                else if (inner is IrRef reference && document.Types.TryGetValue(reference.Name, out var named) && seen.Add(reference.Name))
                {
                    foreach (var field in named.Fields)
                        pending.Push(field.Type);
                }
            }
        }

        return reasons;
    }
}
