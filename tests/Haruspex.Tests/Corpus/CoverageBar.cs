using System.Globalization;
using System.Text.Json;

namespace Haruspex.Tests.Corpus;

/// <summary>
/// The coverage bar, <c>tests/corpus/coverage-bar.json</c>: what 1.0 promises haruspex types across the public corpora, and a
/// floor for each corpus that a fall below fails (<c>docs/decisions/0172-a-coverage-bar-that-can-t-fall-unnoticed.md</c>). The
/// file holds its own history, each entry after the first in each list appended, never edited, so a test can tell a lowered bar
/// from a raised one without the history of the repository: CI checks out one commit.
/// </summary>
/// <param name="Promises">The promise over the corpora written as applications' databases, oldest first; the last holds.</param>
/// <param name="Corpora">Each corpus's floors by its name, oldest first; the last holds.</param>
internal sealed record CoverageBar(IReadOnlyList<CoverageBar.Promise> Promises, IReadOnlyDictionary<string, IReadOnlyList<CoverageBar.Floor>> Corpora)
{
    /// <summary>The file, relative to the repository's root.</summary>
    public const string Path = "tests/corpus/coverage-bar.json";

    /// <summary>The bar as committed.</summary>
    public static CoverageBar Current { get; } = Read(File.ReadAllText(System.IO.Path.Combine(RepositoryPaths.Root, Path)));

    /// <summary>The promise in force.</summary>
    public Promise Promised => Promises[^1];

    /// <summary>
    /// The promise over the corpora written as applications' databases, summed: at least this share of fields typed and of
    /// procedures described, in per cent.
    /// </summary>
    /// <param name="Date">When it was set, as <c>yyyy-mm-dd</c>.</param>
    /// <param name="FieldsTyped">The least share of fields typed.</param>
    /// <param name="ProceduresDescribed">The least share of procedures described.</param>
    /// <param name="Decision">The decision that set it, by its number.</param>
    /// <param name="Reason">Why it is lower than the promise before it, when it is; a lowering needs a decision of its own too.</param>
    internal sealed record Promise(string Date, decimal FieldsTyped, decimal ProceduresDescribed, string Decision, string? Reason);

    /// <summary>
    /// One corpus's floors at its pinned commit, as counts that may not rise: the fields in it haruspex doesn't type, the
    /// procedures it doesn't describe, and those that return fields not fully typed.
    /// </summary>
    /// <param name="Date">When it was set, as <c>yyyy-mm-dd</c>.</param>
    /// <param name="Commit">The corpus's commit it was measured at, in full.</param>
    /// <param name="FieldsNotTyped">The most fields not typed.</param>
    /// <param name="ProceduresNotDescribed">The most procedures not described.</param>
    /// <param name="ProceduresNotFullyTyped">The most procedures that return fields and are not fully typed.</param>
    /// <param name="Reason">Why any of the three is higher than the entry before it, when one is.</param>
    internal sealed record Floor(string Date, string Commit, int FieldsNotTyped, int ProceduresNotDescribed, int ProceduresNotFullyTyped, string? Reason)
    {
        /// <summary>What a corpus's figures give for each floor.</summary>
        public static Floor Of(string date, string commit, CorpusFigures figures)
        {
            ArgumentNullException.ThrowIfNull(figures);
            return new(date, commit, figures.Fields - figures.FieldsTyped, figures.ProceduresNotDescribed, figures.ProceduresReturningFields - figures.ProceduresFullyTyped, null);
        }

        /// <summary>The three measures, by the name the file and the messages give each, with their counts.</summary>
        public IEnumerable<(string Measure, int Count)> Measures =>
            [("fields not typed", FieldsNotTyped), ("procedures not described", ProceduresNotDescribed), ("procedures that return fields not fully typed", ProceduresNotFullyTyped)];
    }

    /// <summary>What the corpora give today, for the bar: a corpus's name, its pinned commit, whether the promise covers it, and its figures.</summary>
    internal sealed record Today(string Name, string Commit, bool IsApplication, CorpusFigures Figures);

    /// <summary>The bar in this text, refusing any name the file doesn't define, so a misspelt reason isn't read as none.</summary>
    public static CoverageBar Read(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Only(root, "$", "promise", "corpora");
        var promises = root.GetProperty("promise").EnumerateArray().Select((p, i) =>
        {
            Only(p, $"$.promise[{i}]", "date", "fieldsTyped", "proceduresDescribed", "decision", "reason");
            return new Promise(Text(p, "date"), p.GetProperty("fieldsTyped").GetDecimal(), p.GetProperty("proceduresDescribed").GetDecimal(), Text(p, "decision"), Optional(p, "reason"));
        }).ToList();
        var corpora = new Dictionary<string, IReadOnlyList<Floor>>(StringComparer.Ordinal);
        foreach (var corpus in root.GetProperty("corpora").EnumerateObject())
        {
            corpora[corpus.Name] = [.. corpus.Value.EnumerateArray().Select((f, i) =>
            {
                Only(f, $"$.corpora[\"{corpus.Name}\"][{i}]", "date", "commit", "fieldsNotTyped", "proceduresNotDescribed", "proceduresNotFullyTyped", "reason");
                return new Floor(Text(f, "date"), Text(f, "commit"), f.GetProperty("fieldsNotTyped").GetInt32(), f.GetProperty("proceduresNotDescribed").GetInt32(), f.GetProperty("proceduresNotFullyTyped").GetInt32(), Optional(f, "reason"));
            })];
        }

        return new CoverageBar(promises, corpora);
    }

    /// <summary>
    /// What is wrong with the bar's own history: a list with no entry, a date out of order, a floor that rises or a promise that
    /// falls with no reason, and a lower promise that names no new decision, or a decision with no record.
    /// </summary>
    public IReadOnlyList<string> History(Func<string, bool> decisionExists)
    {
        ArgumentNullException.ThrowIfNull(decisionExists);
        var problems = new List<string>();
        if (Promises.Count == 0)
            problems.Add("The promise has no entry.");
        for (var i = 0; i < Promises.Count; i++)
        {
            var now = Promises[i];
            if (!decisionExists(now.Decision))
                problems.Add($"The promise of {now.Date} names decision {now.Decision}, which has no record in docs/decisions.");
            if (i == 0)
                continue;
            var was = Promises[i - 1];
            Dated(problems, "the promise", was.Date, now.Date);
            if (now.FieldsTyped >= was.FieldsTyped && now.ProceduresDescribed >= was.ProceduresDescribed)
                continue;
            if (string.IsNullOrWhiteSpace(now.Reason))
                problems.Add($"The promise of {now.Date} is lower than the promise of {was.Date} and gives no reason: a lower promise says why.");
            if (now.Decision == was.Decision)
                problems.Add($"The promise of {now.Date} is lower than the promise of {was.Date} and names the same decision, {now.Decision}: a lower promise needs a decision of its own.");
        }

        foreach (var (name, floors) in Corpora)
        {
            if (floors.Count == 0)
                problems.Add($"{name} has no entry.");
            for (var i = 1; i < floors.Count; i++)
            {
                var (was, now) = (floors[i - 1], floors[i]);
                Dated(problems, name, was.Date, now.Date);
                var risen = now.Measures.Zip(was.Measures).Where(m => m.First.Count > m.Second.Count).Select(m => $"{m.First.Measure} from {m.Second.Count} to {m.First.Count}").ToList();
                if (risen.Count > 0 && string.IsNullOrWhiteSpace(now.Reason))
                    problems.Add($"{name}'s entry of {now.Date} lowers its bar ({string.Join(", ", risen)}) and gives no reason: a lowered bar says why, with the slice or decision.");
            }
        }

        return problems;
    }

    /// <summary>
    /// What is wrong with the corpora the bar names: a corpus read with no entry, an entry for no corpus read, and a last entry
    /// measured at another commit than the corpus is pinned to, which a refresh must restate.
    /// </summary>
    public IReadOnlyList<string> Pinned(IReadOnlyDictionary<string, string> commits)
    {
        ArgumentNullException.ThrowIfNull(commits);
        var problems = new List<string>();
        foreach (var (name, commit) in commits.OrderBy(c => c.Key, StringComparer.Ordinal))
        {
            if (!Corpora.TryGetValue(name, out var floors) || floors.Count == 0)
                problems.Add($"{name} has no bar: a corpus is added with its first entry, its figures today.");
            else if (floors[^1].Commit != commit)
                problems.Add($"{name}'s bar was set at commit {floors[^1].Commit}, and the corpus is pinned to {commit}: a refreshed corpus gets an entry of its own at the new commit, and a reason where it is lower.");
        }

        foreach (var name in Corpora.Keys.Where(n => !commits.ContainsKey(n)).Order(StringComparer.Ordinal))
            problems.Add($"{name} has a bar but no corpus of that name is read.");
        return problems;
    }

    /// <summary>
    /// Each corpus's figures against its floors: a count above its floor is a fall, and one below it is a rise the bar doesn't
    /// yet hold, so the floor is raised to it. Corpora without a bar are <see cref="Pinned"/>'s to report.
    /// </summary>
    public IReadOnlyList<string> Floors(IReadOnlyList<Today> today)
    {
        ArgumentNullException.ThrowIfNull(today);
        var problems = new List<string>();
        foreach (var corpus in today)
        {
            if (!Corpora.TryGetValue(corpus.Name, out var floors) || floors.Count == 0)
                continue;
            var bar = floors[^1];
            var now = Floor.Of(bar.Date, corpus.Commit, corpus.Figures);
            foreach (var ((measure, count), (_, floor)) in now.Measures.Zip(bar.Measures))
            {
                if (count > floor)
                    problems.Add($"{corpus.Name}, {measure}: {N(count)}, more than its bar of {N(floor)} (set {bar.Date}). The corpus is typed less than the bar allows: find what changed, or lower the bar with an entry that says why.");
                else if (count < floor)
                    problems.Add($"{corpus.Name}, {measure}: {N(count)}, fewer than its bar of {N(floor)} (set {bar.Date}). Raise the bar to today's figures with a new entry, so a later fall back can't go unnoticed.");
            }
        }

        return problems;
    }

    /// <summary>The figures of the corpora the promise covers, summed, against the promise.</summary>
    public IReadOnlyList<string> Kept(IReadOnlyList<Today> today)
    {
        ArgumentNullException.ThrowIfNull(today);
        var sum = Covered(today);
        var promise = Promised;
        var problems = new List<string>();
        if (sum.FieldsTyped * 100m < promise.FieldsTyped * sum.Fields)
            problems.Add($"Across the corpora the promise covers, haruspex types {N(sum.FieldsTyped)} of {N(sum.Fields)} fields ({Share(sum.FieldsTyped, sum.Fields)}), below the promise of {promise.FieldsTyped.ToString(CultureInfo.InvariantCulture)}% (decision {promise.Decision}), whatever the corpora's own bars say.");
        var described = sum.Procedures - sum.ProceduresNotDescribed;
        if (described * 100m < promise.ProceduresDescribed * sum.Procedures)
            problems.Add($"Across the corpora the promise covers, haruspex describes {N(described)} of {N(sum.Procedures)} procedures ({Share(described, sum.Procedures)}), below the promise of {promise.ProceduresDescribed.ToString(CultureInfo.InvariantCulture)}% (decision {promise.Decision}), whatever the corpora's own bars say.");
        return problems;
    }

    /// <summary>The figures of the corpora the promise covers, summed.</summary>
    public static CorpusFigures Covered(IReadOnlyList<Today> today)
    {
        ArgumentNullException.ThrowIfNull(today);
        return CorpusFigures.Sum([.. today.Where(t => t.IsApplication).Select(t => t.Figures)]);
    }

    /// <summary>
    /// What is wrong with this bar as the successor of <paramref name="before"/>: each list must begin with every entry the earlier
    /// one had, unchanged, so the history is only ever appended to.
    /// </summary>
    public IReadOnlyList<string> Keeps(CoverageBar before)
    {
        ArgumentNullException.ThrowIfNull(before);
        var problems = new List<string>();
        if (Promises.Count < before.Promises.Count || !Promises.Take(before.Promises.Count).SequenceEqual(before.Promises))
            problems.Add("The promise's history was changed rather than appended to.");
        foreach (var (name, floors) in before.Corpora)
        {
            if (Corpora.TryGetValue(name, out var now) && (now.Count < floors.Count || !now.Take(floors.Count).SequenceEqual(floors)))
                problems.Add($"{name}'s history was changed rather than appended to.");
        }

        return problems;
    }

    /// <summary>A share in per cent to one place, rounded down, so it never reads as more than it is.</summary>
    public static string Share(int part, int whole) =>
        string.Create(CultureInfo.InvariantCulture, $"{Math.Floor(part * 1000m / whole) / 10m:0.0}%");

    private static string N(int n) => n.ToString("N0", CultureInfo.InvariantCulture);

    private static void Dated(List<string> problems, string what, string was, string now)
    {
        if (!DateOnly.TryParseExact(now, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            problems.Add($"An entry of {what} is dated {now}, which is not yyyy-mm-dd.");
        else if (DateOnly.TryParseExact(was, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var before) && date < before)
            problems.Add($"An entry of {what} is dated {now}, before the entry before it ({was}): entries are appended.");
    }

    private static void Only(JsonElement element, string at, params string[] names)
    {
        foreach (var property in element.EnumerateObject().Where(p => !names.Contains(p.Name, StringComparer.Ordinal)))
            throw new InvalidOperationException($"{Path}: {at} has \"{property.Name}\", which the bar doesn't define.");
    }

    private static string Text(JsonElement element, string name) => element.GetProperty(name).GetString()
        ?? throw new InvalidOperationException($"{Path}: {name} is null.");

    private static string? Optional(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) ? value.GetString() : null;
}
