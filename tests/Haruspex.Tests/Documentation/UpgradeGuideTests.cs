using System.Text.RegularExpressions;
using Haruspex.Cli;
using Haruspex.Ir;
using Haruspex.Tests.Surface;

namespace Haruspex.Tests.Documentation;

/// <summary>
/// The upgrade guide, <c>docs/upgrading.md</c>: its commands, run in order on an invented project as a reader runs them, do what it
/// says of them, and its table has a row for every release, the one to come included, whose IR versions are the code's.
/// </summary>
/// <remarks>
/// The page marks each command that is run with <c>haruspex-upgrade</c> and the step's name after a fenced block's language. One
/// build of haruspex stands in for both versions: output an older one wrote is made by generating from a database that bears out the
/// older one's claim, and then putting the real database back.
/// </remarks>
public partial class UpgradeGuideTests
{
    private const string Page = "docs/upgrading.md";
    private const string Mark = "haruspex-upgrade";
    private const string Command = "npx haruspex ";

    private static string Markdown => File.ReadAllText(Path.Combine(RepositoryPaths.Root, Page)).ReplaceLineEndings("\n");

    private static IEnumerable<(string Step, string[] Arguments)> Steps =>
        MarkdownText.FencedBlocks(Markdown).Where(b => b.Words.Count == 3 && b.Words[1] == Mark).Select(b =>
        {
            var command = b.Text.Trim();
            Assert.StartsWith(Command, command, StringComparison.Ordinal);
            return (b.Words[2], command[Command.Length..].Split(' '));
        });

    [Fact]
    public void The_steps_show_a_corrected_claim_and_whether_the_running_application_fits_it_and_then_pass()
    {
        // The older version claimed weight never NULL, and the database declares it nullable.
        using var project = Project("weight decimal(6,2) NOT NULL");
        Assert.Equal(0, Run(project, ["generate"]).Exit);

        var runs = new Dictionary<string, (int Exit, string Printed)>(StringComparer.Ordinal);
        foreach (var (step, arguments) in Steps)
        {
            runs[step] = Run(project, arguments);
            if (step == "before")
                project.File("db/shop.sql", Sql("weight decimal(6,2) NULL"));
        }

        Assert.Equal(["before 0", "changes 1", "fit 1", "generate 0", "after 0"], runs.Select(r => $"{r.Key} {r.Value.Exit}"));
        Assert.Contains("HAR6014: shop.list_parcels results[0][].weight: became nullable", runs["changes"].Printed, StringComparison.Ordinal);
        Assert.Contains("HAR6026: shop.list_parcels results[0][].weight: became nullable", runs["fit"].Printed, StringComparison.Ordinal);
        Assert.Contains("~ shop.list_parcels results[0][].weight: became nullable", runs["generate"].Printed, StringComparison.Ordinal);
    }

    [Fact]
    public void The_steps_show_a_change_to_the_text_alone_and_say_the_running_application_fits()
    {
        using var project = Project("weight decimal(6,2) NULL");
        Assert.Equal(0, Run(project, ["generate"]).Exit);

        var runs = new Dictionary<string, (int Exit, string Printed)>(StringComparer.Ordinal);
        foreach (var (step, arguments) in Steps)
        {
            runs[step] = Run(project, arguments);
            if (step == "before")
            {
                var module = Path.Combine(project.Path, "src", "db", HaruspexCli.ZodFileName);
                File.WriteAllText(module, File.ReadAllText(module).Replace("Do not edit.", "Not to be edited.", StringComparison.Ordinal));
            }
        }

        Assert.Equal(["before 0", "changes 1", "fit 0", "generate 0", "after 0"], runs.Select(r => $"{r.Key} {r.Value.Exit}"));
        Assert.Contains("HAR6015", runs["changes"].Printed, StringComparison.Ordinal);
    }

    [Fact]
    public void An_IR_the_new_version_cannot_read_is_said_by_check_and_by_a_baseline_and_generate_writes_it_again()
    {
        using var project = Project("weight decimal(6,2) NULL");
        Assert.Equal(0, Run(project, ["generate"]).Exit);
        var ir = Path.Combine(project.Path, "src", "db", "haruspex.ir.json");
        File.WriteAllText(ir, IrVersion().Replace(File.ReadAllText(ir), "\"irVersion\": \"0.1\"", 1));

        var runs = Steps.Where(s => s.Step != "before").ToDictionary(s => s.Step, s => Run(project, s.Arguments), StringComparer.Ordinal);

        Assert.Equal(["changes 1", "fit 1", "generate 0", "after 0"], runs.Select(r => $"{r.Key} {r.Value.Exit}"));
        Assert.Contains("HAR6012", runs["changes"].Printed, StringComparison.Ordinal);
        Assert.Contains("HAR6030", runs["fit"].Printed, StringComparison.Ordinal);
    }

    [Fact]
    public void The_table_has_a_row_for_each_release_and_the_one_to_come_newest_first()
    {
        var noted = Directory.EnumerateFiles(Path.Combine(RepositoryPaths.Root, "docs", "releases"), "*.md")
            .Select(f => Path.GetFileNameWithoutExtension(f))
            .Where(n => n != "README");
        var expected = noted.Append(PublicSurface.Upcoming).Distinct(StringComparer.Ordinal).OrderByDescending(Version.Parse).ToList();

        Assert.True(
            expected.SequenceEqual(Rows.Keys),
            $"{Page}, \"What each release changes\", must have a row for each of {string.Join(", ", expected)}, newest first, and has {string.Join(", ", Rows.Keys)}. The first is HaruspexUpcomingVersion (Directory.Build.props): its row says what a project must do to move to it, and \"Nothing to do\" where a column has nothing yet.");
    }

    [Fact]
    public void The_row_of_the_release_to_come_names_the_IR_versions_it_writes_and_reads()
    {
        Assert.True(Rows.TryGetValue(PublicSurface.Upcoming, out var row), $"{Page} has no row for {PublicSurface.Upcoming}.");
        var cell = row[3];
        var missing = IrDocument.ReadableVersions.Where(v => !cell.Contains(v, StringComparison.Ordinal)).ToList();

        Assert.True(
            cell.StartsWith($"Writes {IrDocument.CurrentVersion}", StringComparison.Ordinal) && missing.Count == 0,
            $"{Page}, the IR column of {PublicSurface.Upcoming}'s row, must start \"Writes {IrDocument.CurrentVersion}\" (IrDocument.CurrentVersion) and name every version read, {string.Join(", ", IrDocument.ReadableVersions)} (IrDocument.ReadableVersions). It says \"{cell}\". If {PublicSurface.Upcoming} is released already, move HaruspexUpcomingVersion on in Directory.Build.props, and add the next release's row.");
    }

    /// <summary>The table's rows by release, each with its cells: the release, the config file, the command line, the IR and the generated code.</summary>
    private static Dictionary<string, string[]> Rows
    {
        get
        {
            var lines = Markdown.Split('\n').SkipWhile(l => l != "## What each release changes").SkipWhile(l => !l.StartsWith('|')).TakeWhile(l => l.StartsWith('|')).ToList();
            Assert.True(lines.Count > 2 && lines[0] == "| Release | Config file | Command line | IR | Generated code |", $"{Page} has no table under \"What each release changes\".");
            return lines.Skip(2).Select(l => l.Trim('|').Split('|', StringSplitOptions.TrimEntries)).ToDictionary(c => Release().Match(c[0]).Groups["version"].Value, StringComparer.Ordinal);
        }
    }

    private static string Sql(string weight) => $"""
        CREATE SCHEMA shop;
        GO
        CREATE TABLE shop.parcel (id int NOT NULL PRIMARY KEY, {weight});
        GO
        CREATE PROCEDURE shop.list_parcels AS SELECT p.id, p.weight FROM shop.parcel AS p;
        """;

    private static TempDirectory Project(string weight)
    {
        var folder = new TempDirectory();
        folder.File("db/shop.sql", Sql(weight));
        folder.File("haruspex.json", """{ "source": "db", "out": "src/db", "schemas": { "shop": { "include": ["*"] } } }""");
        return folder;
    }

    private static (int Exit, string Printed) Run(TempDirectory project, string[] arguments)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = HaruspexCli.Run(arguments, output, error, project.Path);
        return (exit, output.ToString() + error);
    }

    [GeneratedRegex(@"^\[?(?<version>[0-9]+\.[0-9]+\.[0-9]+)")]
    private static partial Regex Release();

    [GeneratedRegex("\"irVersion\": \"[^\"]*\"")]
    private static partial Regex IrVersion();
}
