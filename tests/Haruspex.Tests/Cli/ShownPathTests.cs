using Haruspex.Cli;
using Haruspex.Cli.Output;
using Haruspex.Diagnostics;

namespace Haruspex.Tests.Cli;

/// <summary>
/// The paths a refusal names: from the working directory where they are below it, and whole elsewhere (docs/command-line.md). What is printed is compared as it is, since
/// <see cref="CliOutput.Shown"/> would hide a whole path.
/// </summary>
public class ShownPathTests
{
    private const string Module = """{ "source": "../db", "out": "../gen", "schemas": { "dbo": { "include": ["*"] } } }""";

    /// <summary>A project whose module's config file is in <c>module</c>, and what a run in <paramref name="from"/> of its folder prints as errors.</summary>
    private static (string Error, string Root) Run(string from, string config, Action<TempDirectory>? arrange, params string[] args)
    {
        using var folder = new TempDirectory();
        folder.File("db/p.sql", "CREATE PROCEDURE dbo.p AS SELECT 1 AS one;");
        folder.File("module/haruspex.json", config);
        folder.File("other/haruspex.json", Module);
        Directory.CreateDirectory(Path.Combine(folder.Path, "elsewhere"));
        arrange?.Invoke(folder);
        using var output = new StringWriter();
        using var error = new StringWriter();
        HaruspexCli.Run(args, output, error, Path.GetFullPath(Path.Combine(folder.Path, from)));
        return (error.ToString(), DiagnosticFormatter.PathAsShown(Path.GetFullPath(folder.Path)));
    }

    public static TheoryData<string, string, string[]> Refusals => new()
    {
        { "{}", "\"source\" in {0}module/haruspex.json.", ["check", "--config", "{0}module/haruspex.json"] },
        { "{}", "\"out\" in {0}module/haruspex.json.", ["check", "--config", "{0}module/haruspex.json"] },
        { "{}", "\"queries\" in {0}module/haruspex.json, such as", ["check", "--config", "{0}module/haruspex.json"] },
        { """{ "source": "nowhere" }""", "directory not found: {0}module/nowhere\n", ["check", "--config", "{0}module/haruspex.json"] },
        { """{ "source": "no.dacpac" }""", "file not found: {0}module/no.dacpac\n", ["check", "--config", "{0}module/haruspex.json"] },
        { """{ "source": "../db/p.sql" }""", "{0}db/p.sql is a file. A source is a folder of .sql files, a .sqlproj or a .dacpac: name its folder, {0}db.", ["check", "--config", "{0}module/haruspex.json"] },
        { """{ "source": ["../db", "nowhere"] }""", "directory not found: {0}module/nowhere\n", ["check", "--config", "{0}module/haruspex.json"] },
        { """{ "source": ["../db", "../db/p.sql"] }""", "{0}db/p.sql is a file. A source is a folder of .sql files, a .sqlproj or a .dacpac: name its folder, {0}db.", ["check", "--config", "{0}module/haruspex.json"] },
        { Module, "nothing to compare with: {0}gen/haruspex.ir.json, {0}gen/haruspex.zod.ts and {0}gen/haruspex.files.json aren't there.", ["check", "--config", "{0}module/haruspex.json"] },
        { Module, " both write to {0}gen, so one module", ["generate", "--config", "{0}module/haruspex.json", "--config", "{0}other/haruspex.json"] },
        { Module, "error HAR6008: cannot write to {0}gen: ", ["generate", "--config", "{0}module/haruspex.json"] },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public void A_path_in_a_refusal_is_from_the_working_directory_or_whole(string config, string expected, string[] args)
    {
        // A file where the output folder would be is what can't be written to.
        void Arrange(TempDirectory folder)
        {
            if (expected.Contains("HAR6008", StringComparison.Ordinal))
                folder.File("gen", "a file");
        }

        var (below, _) = Run(".", config, Arrange, [.. args.Select(a => a.Replace("{0}", "", StringComparison.Ordinal))]);
        var (elsewhere, root) = Run("elsewhere", config, Arrange, [.. args.Select(a => a.Replace("{0}", "../", StringComparison.Ordinal))]);

        Assert.Contains(expected.Replace("{0}", "", StringComparison.Ordinal), below, StringComparison.Ordinal);
        Assert.Contains(expected.Replace("{0}", root + "/", StringComparison.Ordinal), elsewhere, StringComparison.Ordinal);
    }

    [Fact]
    public void The_files_to_read_after_an_upgrade_are_named_from_the_working_directory()
    {
        var (error, _) = Run(".", Module, folder =>
        {
            using var output = new StringWriter();
            HaruspexCli.Run(["generate", "--config", "module/haruspex.json"], output, output, folder.Path);
            var ir = Path.Combine(folder.Path, "gen", "haruspex.ir.json");
            File.WriteAllText(ir, System.Text.RegularExpressions.Regex.Replace(File.ReadAllText(ir), "\"irVersion\": \"[^\"]*\"", "\"irVersion\": \"0.9\""));
        }, "check", "--config", "module/haruspex.json");

        Assert.Contains("error HAR6012: ", error, StringComparison.Ordinal);
        Assert.Contains(" read the change to gen/haruspex.zod.ts before committing it", error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_path_on_another_drive_is_whole()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Drives are Windows's: elsewhere every path is below one root.");

        Assert.Equal("D:/shop/out", DisplayPath.From(@"C:\work", @"D:\shop\out"));
        Assert.Equal("//server/shop/out", DisplayPath.From(@"C:\work", @"\\server\shop\out"));
        Assert.Equal("shop/out", DisplayPath.From(@"C:\work", @"C:\work\shop\out"));
    }
}
