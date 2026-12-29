using Haruspex.Cli;
using Haruspex.Tests.Sources;

namespace Haruspex.Tests.Cli;

/// <summary>
/// Folders whose links lead back to one another, given to each command that looks through folders. Followed at every turn, two links back
/// to one folder double the folders to look in at each level, and a system stops following only after some tens of links, so the
/// command wouldn't end. Each run here has a time limit, and fails when it passes it.
/// </summary>
public class LinkedFolderTests
{
    /// <summary>Far longer than any of these runs takes, and far shorter than following the links at every turn.</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(1);

    /// <summary>Each way for links to lead back: the links to make below <c>db</c>, each as its place and its target.</summary>
    public static TheoryData<FolderLinkKind, string[]> Loops()
    {
        string[][] loops =
        [
            // To the source itself, by one link and by two.
            ["one", ""],
            ["one", "", "two", ""],
            // To a parent, and to the folder that holds the link.
            ["a/up", "", "a/same", "a"],
            // To a sibling, and back.
            ["a/one", "b", "a/two", "b", "b/one", "a", "b/two", "a"],
        ];
        var data = new TheoryData<FolderLinkKind, string[]>();
        foreach (var kind in Enum.GetValues<FolderLinkKind>())
        {
            foreach (var loop in loops)
                data.Add(kind, loop);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Loops))]
    public void A_source_with_no_script_is_said_to_have_none(FolderLinkKind kind, string[] links)
    {
        using var folder = Looped(kind, links);

        Assert.Equal(
            (2, "haruspex: error HAR4005: --include '*.*' matches no procedure: no .sql file was found under db. Correct the source.\n"),
            Refused(folder, "generate", "db", "--include", "*.*", "--out", "out"));
    }

    [Theory]
    [MemberData(nameof(Loops))]
    public void Init_says_that_a_source_has_no_script(FolderLinkKind kind, string[] links)
    {
        using var folder = Looped(kind, links);

        Assert.Contains("where no .sql file was found", Run(folder, "init", "db").Output, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Loops))]
    public void Query_files_and_modules_are_found_past_the_links(FolderLinkKind kind, string[] links)
    {
        using var folder = Looped(kind, links);
        folder.File("tables/t.sql", "CREATE TABLE dbo.ingot (id int NOT NULL);");
        folder.File("db/get_ingots.sql", "SELECT i.id FROM dbo.ingot AS i;");
        folder.File("db/haruspex.json", """{ "source": "../tables", "out": "../out", "queries": ["."] }""");

        var (exitCode, _, error) = Run(folder, "generate", "--all");

        Assert.True(exitCode == 0, error);
        Assert.Contains("get_ingots", File.ReadAllText(Path.Combine(folder.Path, "out", "haruspex.ir.json")), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(FolderLinkKind.Symbolic)]
    [InlineData(FolderLinkKind.Junction)]
    public void A_script_in_a_folder_elsewhere_that_a_link_reaches_is_one_of_the_source_s(FolderLinkKind kind)
    {
        using var folder = new TempDirectory();
        folder.File("shared/t.sql", "CREATE TABLE dbo.ingot (id int NOT NULL);");
        Directory.CreateDirectory(Path.Combine(folder.Path, "db"));
        FolderLink.Make(kind, Path.Combine(folder.Path, "db", "shared"), Path.Combine(folder.Path, "shared"));

        Assert.Contains("the source has no procedure", Refused(folder, "generate", "db", "--include", "*.*", "--out", "out").Error, StringComparison.Ordinal);
    }

    private static TempDirectory Looped(FolderLinkKind kind, string[] links)
    {
        var folder = new TempDirectory();
        var source = Path.Combine(folder.Path, "db");
        foreach (var target in links.Where((_, i) => i % 2 == 1))
            Directory.CreateDirectory(Path.Combine(source, target));
        foreach (var link in links.Chunk(2))
            FolderLink.Make(kind, Path.Combine(source, link[0]), Path.Combine(source, link[1]));
        return folder;
    }

    private static (int ExitCode, string Error) Refused(TempDirectory folder, params string[] args)
    {
        var (exitCode, _, error) = Run(folder, args);
        return (exitCode, error);
    }

    /// <summary>
    /// Runs a command on a thread of its own, which a run past the limit doesn't hold up: the test fails, and removing its folder, links
    /// and all, ends the search.
    /// </summary>
    private static (int ExitCode, string Output, string Error) Run(TempDirectory folder, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var run = Task.Factory.StartNew(() => HaruspexCli.Run(args, output, error, folder.Path), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Assert.True(run.Wait(Limit), $"haruspex {string.Join(' ', args)} was still running after {Limit.TotalSeconds} s");
        return (run.Result, output.ToString().ReplaceLineEndings("\n"), error.ToString().ReplaceLineEndings("\n"));
    }
}
