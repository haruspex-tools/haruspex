using System.Text.Json;
using Haruspex.Cli;
using Haruspex.Tests.Cli;

namespace Haruspex.Tests.Surface;

/// <summary>
/// A command, an option, a short alias or an environment variable used under a name the table of deprecations replaces works as
/// the new name does, warns (HAR6047) in every format without changing the exit code, and is never shown by <c>--help</c>. Proved
/// on <see cref="InventedDeprecations"/>, each run compared with a run that writes the new name.
/// </summary>
public class CommandLineDeprecationTests
{
    private const string Tables = "CREATE TABLE lib.book (id int NOT NULL PRIMARY KEY, title nvarchar(100) NOT NULL);";

    private const string GetBook = "CREATE PROCEDURE lib.get_book AS SELECT b.id, b.title FROM lib.book AS b;";

    private const string Config = """{ "source": "db", "out": "out", "schemas": { "lib": { "include": ["*"] } } }""";

    private static Terminal Invented(params (string Name, string Value)[] variables) =>
        new() { Version = FixedBuild.Version, Deprecations = InventedDeprecations.Table, Environment = variables.ToDictionary(v => v.Name, v => v.Value) };

    /// <summary>A run in a new project of one procedure: its exit code, what it printed, and every file it wrote, by path.</summary>
    private static Run In(string[] args, Terminal? terminal = null, string config = Config)
    {
        using var folder = new TempDirectory();
        folder.File("db/tables.sql", Tables);
        folder.File("db/get_book.sql", GetBook);
        folder.File("haruspex.json", config);
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = HaruspexCli.Run(args, output, error, folder.Path, terminal ?? Invented());
        var files = Directory.GetFiles(folder.Path, "*", SearchOption.AllDirectories)
            .Where(f => !f.EndsWith(".sql", StringComparison.Ordinal) && Path.GetFileName(f) != "haruspex.json")
            .ToDictionary(f => Path.GetRelativePath(folder.Path, f).Replace('\\', '/'), File.ReadAllText, StringComparer.Ordinal);
        return new Run(exitCode, CliOutput.Shown(output.ToString(), folder.Path), CliOutput.Shown(error.ToString(), folder.Path), files);
    }

    private sealed record Run(int ExitCode, string Output, string Error, Dictionary<string, string> Files);

    /// <summary>What the run with the old name printed on standard error, its warning taken out: what the new name's run printed.</summary>
    private static string Without(string error, string warning)
    {
        Assert.Contains(warning + "\n", error, StringComparison.Ordinal);
        return error.Replace(warning + "\n", "", StringComparison.Ordinal);
    }

    private static void SameRun(Run old, Run current, string warning)
    {
        Assert.Equal(current.ExitCode, old.ExitCode);
        Assert.Equal(current.Output, old.Output);
        Assert.Equal(current.Error, Without(old.Error, warning));
        Assert.Equal(current.Files.Keys.Order(StringComparer.Ordinal), old.Files.Keys.Order(StringComparer.Ordinal));
        Assert.All(current.Files, f => Assert.Equal(f.Value, old.Files[f.Key]));
    }

    [Theory]
    [InlineData("--output", "--out", "--output is deprecated: write --out instead.")]
    [InlineData("-d", "-o", "-d is deprecated: write -o instead.")]
    public void An_option_under_its_old_name_writes_what_the_new_one_writes_and_warns(string old, string current, string message)
    {
        var warning = $"haruspex: warning HAR6047: {message} haruspex 0.2.0 removes it.";

        SameRun(In(["generate", old, "elsewhere"]), In(["generate", current, "elsewhere"]), warning);
        SameRun(In(["generate", $"{old}=elsewhere"]), In(["generate", $"{current}=elsewhere"]), warning);
    }

    [Fact]
    public void An_option_is_renamed_only_on_the_command_the_table_names()
    {
        var check = In(["check", "--output", "out"]);
        var explain = In(["explain", "lib.get_book", "--output", "x"]);

        Assert.Contains("haruspex: warning HAR6047: --output is deprecated", check.Error, StringComparison.Ordinal);
        Assert.Equal(2, explain.ExitCode);
        Assert.Contains("error HAR6001: --output is not an option of haruspex explain", explain.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_command_under_its_old_name_writes_what_the_new_one_writes_and_warns() =>
        SameRun(In(["build"]), In(["generate"]), "haruspex: warning HAR6047: the command build is deprecated: run haruspex generate instead. haruspex 0.2.0 removes it.");

    [Fact]
    public void An_option_under_both_its_names_is_an_error_not_a_choice()
    {
        var run = In(["generate", "--output", "a", "--out", "b"]);

        Assert.Equal(2, run.ExitCode);
        // The parser, given both as one option, counts two values where one is taken: that error would point at the wrong fault.
        Assert.Equal("haruspex: error HAR6019: --output and --out are one option, --output its old name, so one of the two would be dropped: give --out alone.\nRun 'haruspex --help' for usage.\n", run.Error);
        Assert.DoesNotContain(run.Files.Keys, f => f.StartsWith("a/", StringComparison.Ordinal) || f.StartsWith("b/", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData]
    [InlineData("--json")]
    public void Explain_reads_an_old_key_of_the_config_file_and_warns_of_it_first(params string[] format)
    {
        using var folder = new TempDirectory();
        folder.File("db/tables.sql", Tables);
        folder.File("db/get_book.sql", GetBook);
        folder.File("haruspex.json", Config.Replace("\"out\": ", "\"outFolder\": ", StringComparison.Ordinal));
        Assert.Equal(0, HaruspexCli.Run(["generate"], TextWriter.Null, TextWriter.Null, folder.Path, Invented()));
        using var output = new StringWriter();
        using var error = new StringWriter();

        // The IR is found through the old key, as through the new.
        Assert.Equal(0, HaruspexCli.Run(["explain", "lib.get_book", .. format], output, error, folder.Path, Invented()));
        Assert.StartsWith("haruspex.json:1:19: warning HAR3026: outFolder: \"outFolder\" is deprecated: write \"out\" instead. haruspex 0.2.0 removes it.\n", CliOutput.Shown(error.ToString(), folder.Path), StringComparison.Ordinal);
        Assert.NotEqual("", output.ToString());
    }

    [Fact]
    public void An_old_name_after_a_double_dash_is_an_argument_not_an_old_name()
    {
        var run = In(["generate", "--", "--output"]);

        Assert.DoesNotContain("HAR6047", run.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("--help")]
    [InlineData("generate", "--help")]
    [InlineData("check", "--help")]
    public void Help_shows_no_old_name_and_is_what_it_is_without_the_table(params string[] args)
    {
        var invented = In(args);
        var shipped = In(args, FixedBuild.Terminal);

        Assert.Equal(shipped.Output, invented.Output);
        Assert.Equal("", invented.Error);
        Assert.All(InventedDeprecations.Table.Entries.Where(e => e.Kind is DeprecatedKind.Option or DeprecatedKind.Command), e => Assert.DoesNotContain(e.Old + " ", invented.Output, StringComparison.Ordinal));
    }

    [Fact]
    public void Help_asked_for_under_an_old_command_still_warns()
    {
        var run = In(["build", "--help"]);

        Assert.Equal(0, run.ExitCode);
        Assert.StartsWith("haruspex: warning HAR6047: the command build is deprecated", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unknown_option_is_never_told_of_an_old_name_as_the_nearest()
    {
        // One edit from the old name, four from the new: told of nothing, since the old name isn't there to be told of.
        var run = In(["generate", "--output1", "x"]);

        Assert.Contains("--output1 is not an option of haruspex generate.\n", run.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_variable_under_its_old_name_is_read_as_the_new_one_and_warns()
    {
        var old = In(["generate"], Invented(("HARUSPEX_GITHUB_ACTIONS", "true")));
        var current = In(["generate"], Invented(("GITHUB_ACTIONS", "true")));
        const string Warning = "the variable HARUSPEX_GITHUB_ACTIONS is deprecated: set GITHUB_ACTIONS instead. haruspex 0.2.0 removes it.";

        Assert.Equal(current.Output, old.Output.Replace($"::warning title=HAR6047 A deprecated name on the command line::{Warning}\n", "", StringComparison.Ordinal));
        Assert.Contains("::warning title=HAR6047", old.Output, StringComparison.Ordinal);
        SameRun(old with { Output = current.Output }, current, $"haruspex: warning HAR6047: {Warning}");
    }

    [Fact]
    public void A_variable_under_both_its_names_reads_the_new_one_and_says_the_old_one_is_ignored()
    {
        var both = In(["generate"], Invented(("HARUSPEX_GITHUB_ACTIONS", "true"), ("GITHUB_ACTIONS", "false")));

        Assert.Equal(0, both.ExitCode);
        Assert.DoesNotContain("::", both.Output, StringComparison.Ordinal);
        Assert.Contains("haruspex: warning HAR6047: the variable HARUSPEX_GITHUB_ACTIONS is deprecated, and ignored since GITHUB_ACTIONS is set: unset HARUSPEX_GITHUB_ACTIONS. haruspex 0.2.0 removes it.\n", both.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("text")]
    [InlineData("json")]
    [InlineData("sarif")]
    [InlineData("github")]
    public void The_warnings_are_in_every_format_and_leave_the_exit_code_as_it_is(string format)
    {
        var config = Config.Replace("\"out\": ", "\"outFolder\": ", StringComparison.Ordinal);
        foreach (var command in new[] { "generate", "check" })
        {
            var old = In([command, "--output", "out", "--format", format], config: config);
            var current = In([command, "--out", "out", "--format", format], config: Config, terminal: FixedBuild.Terminal);

            Assert.Equal(current.ExitCode, old.ExitCode);
            var said = format is "json" or "sarif" or "github" ? old.Output : old.Error;
            Assert.Contains("HAR6047", said, StringComparison.Ordinal);
            Assert.Contains("HAR3026", said, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void The_json_report_holds_the_command_line_s_warnings_apart_from_any_module_s()
    {
        using var report = JsonDocument.Parse(In(["generate", "--output", "out", "--format", "json"]).Output);

        var warning = Assert.Single(report.RootElement.GetProperty("warnings").EnumerateArray());
        Assert.Equal("HAR6047", warning.GetProperty("code").GetString());
        Assert.Equal(0, report.RootElement.GetProperty("exitCode").GetInt32());
    }

    [Fact]
    public void A_json_report_with_no_deprecated_name_has_no_warnings_property()
    {
        using var report = JsonDocument.Parse(In(["generate", "--format", "json"]).Output);

        Assert.False(report.RootElement.TryGetProperty("warnings", out _));
    }

    [Fact]
    public void Init_and_explain_write_the_warnings_first_on_standard_error()
    {
        var terminal = Invented(("HARUSPEX_GITHUB_ACTIONS", "true"));
        var explain = In(["explain", "lib.get_book"], terminal);
        var init = In(["init"], terminal);

        Assert.StartsWith("haruspex: warning HAR6047: the variable HARUSPEX_GITHUB_ACTIONS is deprecated", explain.Error, StringComparison.Ordinal);
        Assert.StartsWith("haruspex: warning HAR6047: the variable HARUSPEX_GITHUB_ACTIONS is deprecated", init.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_terminal_given_other_variables_keeps_everything_else()
    {
        var terminal = new Terminal { OutputIsTerminal = true, ErrorIsTerminal = true, OutputShowsEscapes = false, ErrorShowsEscapes = false, Width = 132, Clock = new ManualClock(), Version = "9.9.9", IsRelease = true, Deprecations = InventedDeprecations.Table };
        var variables = new Dictionary<string, string> { ["GITHUB_ACTIONS"] = "true" };

        var settled = terminal.WithEnvironment(variables);

        Assert.Same(variables, settled.Environment);
        Assert.All(
            typeof(Terminal).GetProperties().Where(p => p.SetMethod is not null && p.Name != nameof(Terminal.Environment)),
            p => Assert.Equal(p.GetValue(terminal), p.GetValue(settled)));
    }

    [Fact]
    public void A_config_key_under_its_old_name_writes_what_the_new_one_writes_and_warns()
    {
        var old = In(["generate"], config: Config.Replace("\"out\": ", "\"outFolder\": ", StringComparison.Ordinal));

        SameRun(old, In(["generate"]), "haruspex.json:1:19: warning HAR3026: outFolder: \"outFolder\" is deprecated: write \"out\" instead. haruspex 0.2.0 removes it.");
    }
}
