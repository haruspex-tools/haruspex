using Haruspex.Ir;
using Haruspex.Tests.Corpus;

namespace Haruspex.Tests.Ir;

/// <summary>
/// Every unknown carries its reason, a sentence saying why and where in the source it arose
/// (<c>docs/decisions/0002-unknown-with-a-reason-never-a-guess.md</c>). An unknown value's reason is part of its type; the sentence
/// and the place are its entry in the document's <c>unknowns</c>, for its object, with that reason. A procedure whose results can't
/// be listed is unknown as a whole, and its entry is at the path <c>results</c>. Held here on every document haruspex writes for the
/// fixtures and the corpora, as it is and in the combinations <c>generate</c> makes of it with a baseline.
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
    /// later haruspex, makes), and the other way round; and as the baseline of a candidate that types every field it leaves
    /// unknown. In the last two only the baseline can say why.
    /// </summary>
    private static void AssertEveryUnknownHasItsEntry(IrDocument document) => AssertEveryUnknownHasItsEntry(document, combine: true);

    private static void AssertEveryUnknownHasItsEntry(IrDocument document, bool combine)
    {
        Assert.Empty(WithoutEntry(document));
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
        foreach (var (baseline, candidate) in new[] { (document, document), (document, listed), (listed, document), (document, typed) })
            Assert.Empty(WithoutEntry(IrCombination.Of(baseline, candidate, new IrFitOptions()).Document));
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
