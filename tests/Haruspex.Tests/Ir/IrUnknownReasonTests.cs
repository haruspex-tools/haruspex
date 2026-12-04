using Haruspex.Ir;
using Haruspex.Tests.Corpus;

namespace Haruspex.Tests.Ir;

/// <summary>
/// Every unknown carries its reason (<c>docs/decisions/0002-unknown-with-a-reason-never-a-guess.md</c>). An unknown value's reason
/// is part of its type, so it can't be left out; a procedure whose results can't be listed is unknown as a whole, and says why in
/// the document's <c>unknowns</c>, at the path <c>results</c>. Held here on every document haruspex writes for the fixtures and
/// the corpora, as it is and combined with itself, as <c>generate</c> combines a document with its baseline.
/// </summary>
public class IrUnknownReasonTests
{
    public static TheoryData<string> Snapshots { get; } =
        [.. Fixture.All.SelectMany(f => f.Snapshots).Select(s => Path.GetRelativePath(RepositoryPaths.Fixtures, s.Ir))];

    public static TheoryData<string> FetchedIds { get; } = [.. FetchedCorpus.All.Select(c => c.Id)];

    [Theory]
    [MemberData(nameof(Snapshots))]
    public void Every_committed_ir_file_says_why_each_object_s_results_can_t_be_listed(string snapshot) =>
        AssertEveryUnlistedResultHasAReason(IrJsonReader.Read(File.ReadAllText(Path.Combine(RepositoryPaths.Fixtures, snapshot))));

    [Fact]
    public void Every_fixture_s_ir_says_why_each_object_s_results_can_t_be_listed()
    {
        foreach (var fixture in Fixture.All)
            AssertEveryUnlistedResultHasAReason(fixture.Ir);
    }

    [Fact]
    public void Both_vendored_corpora_say_why_each_procedure_s_results_can_t_be_listed()
    {
        foreach (var run in Corpus.Corpus.Runs)
            AssertEveryUnlistedResultHasAReason(run.Document);
    }

    [Theory]
    [MemberData(nameof(FetchedIds))]
    public void Every_fetched_corpus_says_why_each_procedure_s_results_can_t_be_listed(string id)
    {
        var corpus = FetchedCorpus.All.Single(c => c.Id == id);
        corpus.Require();
        foreach (var document in corpus.Run().Documents)
            AssertEveryUnlistedResultHasAReason(document);
    }

    [Fact]
    public void The_combined_samples_say_why_each_object_s_results_can_t_be_listed()
    {
        foreach (var sample in new[] { IrSamples.Combined, IrSamples.Derived })
            AssertEveryUnlistedResultHasAReason(sample, combine: false);
    }

    /// <summary>
    /// The document gives each object whose results can't be listed at least one unknown at <c>results</c>, and so does every
    /// combination <c>generate</c> may make of it with a baseline: with itself, and as the baseline of a candidate that lists
    /// those results (the change a later database, or a later haruspex, makes), where only the baseline can say why.
    /// </summary>
    private static void AssertEveryUnlistedResultHasAReason(IrDocument document) => AssertEveryUnlistedResultHasAReason(document, combine: true);

    private static void AssertEveryUnlistedResultHasAReason(IrDocument document, bool combine)
    {
        Assert.Empty(Reasonless(document));
        if (!combine || document.Source.Baseline is not null)
            return;

        var listed = document with
        {
            Objects = [.. document.Objects.Select(o => o.Results is null ? o with { Results = [] } : o)],
            Unknowns = [.. document.Unknowns.Where(u => !(u.Path == "results" && document.Objects.Any(o => o.Id == u.Object && o.Results is null)))],
        };
        foreach (var (baseline, candidate) in new[] { (document, document), (document, listed), (listed, document) })
            Assert.Empty(Reasonless(IrCombination.Of(baseline, candidate, new IrFitOptions()).Document));
    }

    private static List<string> Reasonless(IrDocument document) =>
        [.. document.Objects
            .Where(o => o.Results is null && !document.Unknowns.Any(u => u.Object == o.Id && u.Path == "results"))
            .Select(o => o.Id)];
}
