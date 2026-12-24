namespace Haruspex.Tests.Corpus;

/// <summary>
/// The coverage bar (<see cref="CoverageBar"/>): today's figures meet every corpus's floor and the promise across the corpora
/// written as applications' databases, and the bar is only lowered with a reason. These read the bar and the corpora, never the
/// pages, so a fall fails here even when the pages are rewritten in the same commit
/// (<c>docs/decisions/0172-a-coverage-bar-that-can-t-fall-unnoticed.md</c>).
/// </summary>
public class CoverageBarTests
{
    [Fact]
    public void Every_corpus_is_at_its_bar()
    {
        var problems = CoverageBar.Current.Floors(TodayAll());

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void The_corpora_written_as_applications_databases_keep_the_promise()
    {
        var problems = CoverageBar.Current.Kept(TodayAll());

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void The_bar_is_lowered_only_with_a_reason()
    {
        var problems = CoverageBar.Current.History(DecisionExists);

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void The_bar_names_every_corpus_at_the_commit_it_is_pinned_to()
    {
        var commits = Corpus.All.ToDictionary(c => c.Name, _ => CorpusManifest.Current.Commit, StringComparer.Ordinal);
        foreach (var corpus in FetchedCorpus.All)
            commits.Add(corpus.Name, corpus.Commit);

        var problems = CoverageBar.Current.Pinned(commits);

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void The_bar_on_main_is_only_appended_to()
    {
        // The file holds its own history, so the tests above tell a lowered bar from a raised one in a checkout of one commit, as
        // CI's is. What they can't see is an entry edited in place: this compares with the bar where the branch left main, where
        // that history is here, and is skipped where it isn't (CI, a copy without .git).
        var root = RepositoryPaths.Root;
        if (!Git(root, ["merge-base", "HEAD", "main"], out var merged))
            Assert.Skip($"No merge base with main here, so the bar can't be compared with main's: {merged.Trim()}");
        if (!Git(root, ["show", $"{merged.Trim()}:{CoverageBar.Path}"], out var before))
            Assert.Skip($"Main has no {CoverageBar.Path} where this branch left it.");

        var problems = CoverageBar.Current.Keeps(CoverageBar.Read(before));

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    /// <summary>Every corpus's figures today, with its pinned commit; the fetched corpora must be there.</summary>
    internal static IReadOnlyList<CoverageBar.Today> TodayAll()
    {
        FetchedCorpus.RequireAll(FetchedCorpus.All);
        return
        [
            .. Corpus.Runs.Select(r => new CoverageBar.Today(r.Corpus.Name, CorpusManifest.Current.Commit, IsApplication: true, CorpusFigures.Count(r.Document))),
            .. FetchedCorpus.All.Select(c => new CoverageBar.Today(c.Name, c.Commit, c.Kind == FetchedCorpusKind.Coverage, CorpusHarvestTests.Runs[c.Id].Value.Figures)),
        ];
    }

    private static bool DecisionExists(string number) =>
        Directory.EnumerateFiles(Path.Combine(RepositoryPaths.Root, "docs", "decisions"), $"{number}-*.md").Any();

    private static bool Git(string folder, string[] args, out string output)
    {
        var none = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        var environment = new Dictionary<string, string> { ["GIT_CONFIG_GLOBAL"] = none, ["GIT_CONFIG_SYSTEM"] = none };
        if (EmitCheckPackage.TryRun("git", ["-c", $"safe.directory={folder}", .. args], folder, environment, out output, out var why))
            return true;
        output = $"{why}\n{output}";
        return false;
    }

    // The checks, on bars and figures built by hand.

    private const string Pin = "1111111111111111111111111111111111111111";
    private const string Moved = "2222222222222222222222222222222222222222";

    private static readonly CoverageBar.Promise Promise = new("2026-12-04", 99.5m, 95m, "0172", null);

    private static CoverageBar Bar(params (string Name, CoverageBar.Floor[] Floors)[] corpora) =>
        new([Promise], corpora.ToDictionary(c => c.Name, c => (IReadOnlyList<CoverageBar.Floor>)c.Floors, StringComparer.Ordinal));

    /// <summary>A floor of these counts: fields and how many are typed, procedures and how many are described.</summary>
    private static CoverageBar.Floor Floor(int fields, int typed, int procedures, int described, int returningFields = 1, int fullyTyped = 1, string? reason = null, string commit = Pin, string date = "2026-12-04") =>
        new(date, commit, fields, typed, procedures, described, returningFields, fullyTyped, reason);

    /// <summary>Figures with these counts: fields and how many are typed, procedures and how many can't be described.</summary>
    private static CorpusFigures Figures(int fields, int typed, int procedures, int notDescribed, int returningFields = 1, int fullyTyped = 1) =>
        new(procedures, procedures - notDescribed - returningFields, notDescribed, 0, 0, returningFields, fullyTyped, fields, typed, 0, 0, 0, 0, returningFields, 0, []);

    private static CoverageBar.Today Today(string name, CorpusFigures figures, bool application = true, string commit = Pin) => new(name, commit, application, figures);

    private const string Fall = "That is a fall: find what changed, or lower the bar with an entry that says why.";

    [Fact]
    public void A_fall_in_a_small_corpus_fails_its_floor_while_the_sum_keeps_the_promise()
    {
        var bar = Bar(("Small", [Floor(34, 32, 10, 10)]), ("Large", [Floor(5205, 5201, 625, 624)]));
        var today = new[] { Today("Small", Figures(34, 31, 10, 0)), Today("Large", Figures(5205, 5201, 625, 1)) };

        Assert.Empty(bar.Kept(today));
        Assert.Equal(
            [
                $"Small, fields typed: 31, where its bar holds 32 (set 2026-12-04). {Fall}",
                $"Small, fields not typed: 3, where its bar holds 2 (set 2026-12-04). {Fall}",
            ],
            bar.Floors(today));
    }

    [Fact]
    public void A_fall_that_takes_procedures_and_fields_away_fails_though_nothing_more_is_unknown()
    {
        // Procedures no longer read, with their typed fields: nothing more is unknown, and the sum may well keep the promise.
        var bar = Bar(("Large", [Floor(5205, 5201, 625, 624, 360, 359)]));

        Assert.Equal(
            [
                $"Large, fields: 4,693, where its bar holds 5,205 (set 2026-12-04). {Fall}",
                $"Large, fields typed: 4,689, where its bar holds 5,201 (set 2026-12-04). {Fall}",
                $"Large, procedures: 596, where its bar holds 625 (set 2026-12-04). {Fall}",
                $"Large, procedures described: 595, where its bar holds 624 (set 2026-12-04). {Fall}",
                $"Large, procedures that return fields: 331, where its bar holds 360 (set 2026-12-04). {Fall}",
                $"Large, procedures fully typed: 330, where its bar holds 359 (set 2026-12-04). {Fall}",
            ],
            bar.Floors([Today("Large", Figures(4693, 4689, 596, 1, 331, 330))]));
    }

    [Fact]
    public void A_figure_better_than_its_floor_asks_for_the_bar_to_be_raised()
    {
        var bar = Bar(("Small", [Floor(34, 32, 10, 10)]));

        Assert.Equal(
            [
                "Small, fields typed: 33, where its bar holds 32 (set 2026-12-04). That is a rise: raise the bar to today's figures with a new entry, so a later fall back can't go unnoticed.",
                "Small, fields not typed: 1, where its bar holds 2 (set 2026-12-04). That is a rise: raise the bar to today's figures with a new entry, so a later fall back can't go unnoticed.",
            ],
            bar.Floors([Today("Small", Figures(34, 33, 10, 0))]));
    }

    [Fact]
    public void The_sum_below_the_promise_fails_even_when_every_floor_was_lowered_with_a_reason()
    {
        var bar = Bar(("A", [Floor(100, 100, 100, 100), Floor(100, 90, 100, 90, reason: "Planted.")]));
        var today = new[] { Today("A", Figures(100, 90, 100, 10)), Today("Tool", Figures(1000, 1000, 1000, 0), application: false) };

        Assert.Empty(bar.Floors(today));
        Assert.Empty(bar.History(_ => true));
        Assert.Equal(
            [
                "Across the corpora the promise covers, haruspex types 90 of 100 fields (90.0%), below the promise of 99.5% (decision 0172), whatever the corpora's own bars say.",
                "Across the corpora the promise covers, haruspex describes 90 of 100 procedures (90.0%), below the promise of 95% (decision 0172), whatever the corpora's own bars say.",
            ],
            bar.Kept(today));
    }

    [Fact]
    public void The_promise_is_held_exactly_and_a_share_is_rounded_down()
    {
        var bar = Bar();

        // 995 of 1,000 is 99.5% exactly, and 1,989 of 2,000 is 99.45%: below, though it would round to 99.5%.
        Assert.Empty(bar.Kept([Today("A", Figures(1000, 995, 20, 1))]));
        Assert.Single(bar.Kept([Today("A", Figures(2000, 1989, 20, 1))]));
        Assert.Equal("99.4%", CoverageBar.Share(1989, 2000));
        Assert.Equal("99.7%", CoverageBar.Share(7066, 7084));
    }

    [Fact]
    public void A_floor_lowered_with_no_reason_fails_and_with_one_passes()
    {
        var lowered = Bar(("A", [Floor(34, 32, 10, 10), Floor(34, 31, 10, 10, date: "2026-12-05")]));
        var said = Bar(("A", [Floor(34, 32, 10, 10), Floor(34, 31, 10, 10, reason: "This change makes FORMAT unknown where its culture is a parameter.", date: "2026-12-05")]));

        Assert.Equal(
            ["A's entry of 2026-12-05 lowers its bar (fields typed from 32 to 31, fields not typed from 2 to 3) and gives no reason: a lowered bar says why, with the decision or the change."],
            lowered.History(_ => true));
        Assert.Empty(said.History(_ => true));
    }

    [Fact]
    public void A_floor_with_fewer_procedures_is_lower_even_when_those_it_lost_were_not_described()
    {
        var lowered = Bar(("A", [Floor(34, 32, 10, 8), Floor(34, 32, 9, 8, date: "2026-12-05")]));

        Assert.Equal(
            ["A's entry of 2026-12-05 lowers its bar (procedures from 10 to 9) and gives no reason: a lowered bar says why, with the decision or the change."],
            lowered.History(_ => true));
    }

    [Fact]
    public void A_floor_raised_needs_no_reason()
    {
        var raised = Bar(("A", [Floor(34, 32, 10, 7, 5, 3), Floor(36, 36, 11, 8, 6, 6, date: "2026-12-05")]));

        Assert.Empty(raised.History(_ => true));
    }

    [Fact]
    public void A_lower_promise_needs_a_reason_and_a_newer_decision_of_its_own()
    {
        var lower = Promise with { Date = "2027-01-04", FieldsTyped = 99m };
        static CoverageBar With(CoverageBar.Promise promise) => Bar() with { Promises = [Promise, promise] };

        Assert.Equal(
            [
                "The promise of 2027-01-04 is lower than the promise of 2026-12-04 and gives no reason: a lower promise says why.",
                "The promise of 2027-01-04 is lower than the promise of 2026-12-04 and names decision 0172, no newer than 0172: a lower promise needs a decision of its own, made after the one it lowers.",
            ],
            With(lower).History(_ => true));
        Assert.Equal(
            ["The promise of 2027-01-04 is lower than the promise of 2026-12-04 and names decision 0020, no newer than 0172: a lower promise needs a decision of its own, made after the one it lowers."],
            With(lower with { Reason = "Planted.", Decision = "0020" }).History(_ => true));
        Assert.Empty(With(lower with { Reason = "Planted.", Decision = "0180" }).History(_ => true));
        Assert.Equal(
            ["The promise of 2027-01-04 names decision 0180, which has no record in docs/decisions."],
            With(lower with { Reason = "Planted.", Decision = "0180" }).History(d => d == "0172"));
    }

    [Fact]
    public void A_refreshed_corpus_fails_until_its_bar_names_the_new_commit()
    {
        var bar = Bar(("A", [Floor(34, 32, 10, 10)]));
        var restated = Bar(("A", [Floor(34, 32, 10, 10), Floor(34, 32, 11, 10, reason: "Refreshed to 2222222: the new commit adds a procedure built on dynamic SQL.", commit: Moved)]));
        var pinned = new Dictionary<string, string> { ["A"] = Moved };

        Assert.Equal(
            [$"A's bar was set at commit {Pin}, and the corpus is pinned to {Moved}: a refreshed corpus gets an entry of its own at the new commit, and a reason where it is lower."],
            bar.Pinned(pinned));
        Assert.Empty(restated.Pinned(pinned));
        Assert.Empty(restated.History(_ => true));
    }

    [Fact]
    public void A_new_corpus_fails_until_it_has_a_bar_and_a_bar_names_only_corpora_read()
    {
        var bar = Bar(("Gone", [Floor(0, 0, 0, 0)]));

        Assert.Equal(
            ["New has no bar: a corpus is added with its first entry, its figures today.", "Gone has a bar but no corpus of that name is read."],
            bar.Pinned(new Dictionary<string, string> { ["New"] = Pin }));
    }

    [Fact]
    public void A_history_edited_in_place_is_not_kept()
    {
        var before = Bar(("A", [Floor(34, 32, 10, 10)]));

        Assert.Empty(Bar(("A", [Floor(34, 32, 10, 10), Floor(34, 33, 10, 10, date: "2026-12-05")])).Keeps(before));
        Assert.Equal(["A's history was changed rather than appended to."], Bar(("A", [Floor(34, 31, 10, 10)])).Keeps(before));
        Assert.Equal(["The promise's history was changed rather than appended to."], (before with { Promises = [Promise with { FieldsTyped = 99m }] }).Keeps(before));
    }

    [Fact]
    public void A_name_outside_the_bar_s_fields_is_refused_so_a_misspelt_reason_is_never_read_as_none()
    {
        const string Json = """
            {
              "promise": [{ "date": "2026-12-04", "fieldsTyped": 99.5, "proceduresDescribed": 95, "decision": "0172" }],
              "corpora": { "A": [{ "date": "2026-12-04", "commit": "1111111111111111111111111111111111111111", "fields": 3, "fieldsTyped": 3, "procedures": 1, "proceduresDescribed": 1, "proceduresReturningFields": 1, "proceduresFullyTyped": 1, "reasons": "Planted." }] }
            }
            """;

        var refused = Assert.Throws<InvalidOperationException>(() => CoverageBar.Read(Json));

        Assert.Equal("tests/corpus/coverage-bar.json: $.corpora[\"A\"][0] has \"reasons\", which the bar doesn't define.", refused.Message);
    }
}
