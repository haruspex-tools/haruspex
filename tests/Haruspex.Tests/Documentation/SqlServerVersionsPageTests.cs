using System.Globalization;
using System.Text.RegularExpressions;
using Haruspex.Cli;
using Haruspex.Ir;

namespace Haruspex.Tests.Documentation;

/// <summary>
/// The page that says which SQL Server haruspex's rules were observed on, <c>docs/sql-server-versions.md</c>: the server it names is
/// the one the differential tests pin, and its tables are <see cref="LevelDifferences"/>, which
/// <c>LevelDifferenceObservationTests</c> runs on that server at every level, beside what haruspex infers of the same procedures.
/// </summary>
public partial class SqlServerVersionsPageTests
{
    private const string Page = "docs/sql-server-versions.md";

    private static string Markdown => Read("docs", "sql-server-versions.md");

    [Fact]
    public void The_page_names_the_server_the_differential_tests_pin()
    {
        var update = Image().Match(Read("tests", "Haruspex.DifferentialTests", "Server", "SqlServerFixture.cs"));
        var dockerfile = Read("tests", "Haruspex.DifferentialTests", "Server", "FullText", "Dockerfile");
        var build = Build().Match(dockerfile);
        Assert.True(update.Success && build.Success, "SqlServerFixture.Image or the full-text Dockerfile's FTS_VERSION isn't written as it was.");

        var named = $"SQL Server {update.Groups["version"].Value} {update.Groups["update"].Value}, build {build.Groups["build"].Value}";
        Assert.True(Markdown.Contains(named, StringComparison.Ordinal), $"{Page} must name the server the tests pin as \"{named}\". When it moves, observe the page's other statements on the new one too.");
        Assert.Contains($"@{update.Groups["digest"].Value}", dockerfile, StringComparison.Ordinal);
    }

    [Fact]
    public void The_page_s_table_of_what_a_level_lacks_is_what_was_observed_and_what_haruspex_infers()
    {
        var levels = HaruspexConfig.CompatibilityLevels;
        foreach (var difference in LevelDifferences.Lacking)
            Assert.Equal("typed", Assert.Single(levels.Where(l => l >= difference.From).Select(l => Typed(difference, l)).Append(Typed(difference, null)).Distinct()));

        Holds(Table(
            LevelDifferences.Lacking,
            (d, l) => l < d.From ? d.Below.Short : "yes",
            [("Below, in haruspex", d => Assert.Single(levels.Where(l => l < d.From).Select(l => Typed(d, l)).Distinct()))]));
    }

    [Fact]
    public void The_page_s_table_of_what_answers_differently_is_what_was_observed() =>
        Holds(Table(LevelDifferences.Answering, (d, l) => d.At(l).Short, []));

    [Fact]
    public void The_page_s_table_of_claims_is_what_haruspex_infers_at_each_level()
    {
        var rows = new List<string> { "| Construct | Known, below the change | Known, from the change | Not known |", "|---|---|---|---|" };
        foreach (var difference in LevelDifferences.Answering)
        {
            // Each side says one thing, at every level of it, or the table couldn't say it in one cell.
            var below = HaruspexConfig.CompatibilityLevels.Where(l => l < difference.From).Select(l => Claim(difference, l)).Distinct().ToList();
            var from = HaruspexConfig.CompatibilityLevels.Where(l => l >= difference.From).Select(l => Claim(difference, l)).Distinct().ToList();
            rows.Add($"| {difference.Construct} | {Assert.Single(below)} | {Assert.Single(from)} | {Claim(difference, null)} |");
        }

        Holds(string.Join('\n', rows));
    }

    private static string Table(IReadOnlyList<LevelDifference> differences, Func<LevelDifference, int, string> cell, IReadOnlyList<(string Head, Func<LevelDifference, string> Cell)> more)
    {
        var levels = HaruspexConfig.CompatibilityLevels;
        return string.Join('\n',
            [
                $"| {string.Join(" | ", ["Construct", .. levels.Select(l => l.ToString(CultureInfo.InvariantCulture)), .. more.Select(m => m.Head)])} |",
                $"|{string.Concat(Enumerable.Repeat("---|", 1 + levels.Count + more.Count))}",
                .. differences.Select(d => $"| {string.Join(" | ", [d.Construct, .. levels.Select(l => cell(d, l)), .. more.Select(m => m.Cell(d))])} |"),
            ]);
    }

    private static void Holds(string table) =>
        Assert.True(Markdown.Contains($"\n\n{table}\n\n", StringComparison.Ordinal), $"{Page} must hold this table, from LevelDifferences (tests/Shared):\n\n{table}\n");

    /// <summary>What haruspex infers of the procedure in a folder of scripts declared at <paramref name="level"/>, or at none.</summary>
    private static IrDocument Infer(LevelDifference difference, int? level)
    {
        using var folder = new TempDirectory();
        folder.File("part.sql", LevelDifferences.Table);
        folder.File("difference.sql", difference.Procedure);
        var project = SqlProject.Load(folder.Path, compatibilityLevel: level);
        Assert.True(project.Diagnostics.Count == 0, string.Join("\n", project.Diagnostics));
        return project.Infer(project.Procedures).Expected();
    }

    /// <summary>
    /// What haruspex gives the procedure: unknown, typed, or no result set, as where every call fails at a statement that reads a
    /// rowset function the level doesn't find (decision 0232).
    /// </summary>
    private static string Typed(LevelDifference difference, int? level) => Infer(difference, level) switch
    {
        { Unknowns.Count: > 0 } => "unknown",
        { Objects: [{ Results: [] }] } => "fails when run",
        _ => "typed",
    };

    /// <summary>
    /// What haruspex claims of the procedure's one value, in a few words. Where the value is a document, that is of the key
    /// <c>j</c> in it: whether it holds JSON or a string of it.
    /// </summary>
    private static string Claim(LevelDifference difference, int? level)
    {
        var document = Infer(difference, level);
        if (document.Unknowns.Count > 0)
            return "unknown";

        var value = IrNavigation.Field(document, "a");
        return value.Type switch
        {
            IrJsonText { Content: IrRef content } => IrNavigation.Fields(document, content).Single(f => f.Name == "j").Type is IrJsonText ? "text" : "JSON",
            IrScalar { Sql: { } sql } => $"`{sql}`, {(value.NullableBecause.Count > 0 ? "may be NULL" : "never NULL")}",
            var other => throw new InvalidOperationException($"Unexpected type {other}."),
        };
    }

    private static string Read(params string[] path) => File.ReadAllText(Path.Combine([RepositoryPaths.Root, .. path])).ReplaceLineEndings("\n");

    [GeneratedRegex("mssql/server:(?<version>[0-9]{4})-(?<update>CU[0-9]+)-[^@\"]*@(?<digest>sha256:[0-9a-f]+)")]
    private static partial Regex Image();

    [GeneratedRegex(@"^ARG FTS_VERSION=(?<build>[0-9.]+)-", RegexOptions.Multiline)]
    private static partial Regex Build();
}
