using System.Text.RegularExpressions;

namespace Haruspex.Tests.Documentation;

/// <summary>
/// The index of decisions, <c>docs/decisions/README.md</c>, lists every record in that folder once, in the order of their
/// numbers, so a record added later can't be left out of it or listed twice.
/// </summary>
public partial class DecisionIndexTests
{
    private static readonly string Folder = Path.Combine(RepositoryPaths.Root, "docs", "decisions");

    [Fact]
    public void Every_decision_is_listed_in_the_index_once_in_the_order_of_their_numbers()
    {
        var rows = Row().Matches(File.ReadAllText(Path.Combine(Folder, "README.md")));
        var records = Directory.EnumerateFiles(Folder, "*.md").Select(f => Path.GetFileName(f)).Where(f => f != "README.md").Order(StringComparer.Ordinal).ToList();
        var listed = rows.Select(r => r.Groups["file"].Value).ToList();

        Assert.NotEmpty(records);
        var missing = records.Except(listed, StringComparer.Ordinal).Select(f => $"{f} has no row.");
        var gone = listed.Except(records, StringComparer.Ordinal).Select(f => $"{f} has a row, and there is no such record.");
        var repeated = listed.GroupBy(f => f, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => $"{g.Key} has {g.Count()} rows.");
        var misnamed = rows.Where(r => !r.Groups["file"].Value.StartsWith(r.Groups["number"].Value + "-", StringComparison.Ordinal)).Select(r => $"{r.Value} gives the record another number.");
        Assert.Empty(missing.Concat(gone).Concat(repeated).Concat(misnamed));
        Assert.Equal(records, listed);
    }

    /// <summary>A row of the index's table: its record's number, and the file it links to.</summary>
    [GeneratedRegex(@"^\| \[(?<number>[^\]]*)\]\((?<file>[^)]*)\)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex Row();
}
