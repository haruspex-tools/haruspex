using System.Text.Json;
using Haruspex.Cli;

namespace Haruspex.Tests.Cli;

/// <summary>
/// Results that rest on one statement are said once, with what they reach and the procedure to declare, and each one apart with
/// <c>--verbose</c> and in the machine formats (docs/decisions/0064-the-command-line-s-output-is-designed.md).
/// </summary>
public class OneStatementTests
{
    private const string Procedures = """
        CREATE PROCEDURE kit.run_it @s nvarchar(200) AS
        EXEC (@s);
        GO
        CREATE PROCEDURE kit.outer_one AS EXEC kit.run_it N'SELECT 1 AS n';
        GO
        CREATE PROCEDURE kit.outer_two AS EXEC kit.outer_one;
        GO
        CREATE PROCEDURE kit.apart @s nvarchar(200) AS EXEC (@s);
        """;

    private const string Statement = "the result sets of 3 procedures are unknown: EXEC (@s) runs dynamic SQL, a string built when the procedure runs, so its result sets are not known. (kit.sql:4:1) It is in kit.run_it, which kit.outer_one and kit.outer_two reach through a call.";

    private const string Everything = """{ "source": "db", "out": "out", "schemas": { "kit": { "include": ["*"] } } }""";

    private static TempDirectory Project(string procedures = Procedures, string config = Everything)
    {
        var folder = new TempDirectory();
        folder.File("db/kit.sql", "CREATE SCHEMA kit;\nGO\n" + procedures);
        folder.File("haruspex.json", config);
        return folder;
    }

    private static (int ExitCode, string Output, string[] Errors) Run(TempDirectory folder, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = HaruspexCli.Run(args, output, error, folder.Path);
        return (exitCode, output.ToString(), error.ToString().ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries));
    }

    private static string[] Of(string[] lines, string code) => [.. lines.Where(l => l.Contains(code + ":", StringComparison.Ordinal))];

    [Fact]
    public void One_warning_names_the_statement_the_procedure_it_is_in_and_those_that_call_it()
    {
        using var folder = Project();

        var warnings = Of(Run(folder, "generate").Errors, "HAR4204");

        Assert.Equal(2, warnings.Length);
        Assert.StartsWith("haruspex.json: warning HAR4204: kit.apart: its result sets are unknown:", warnings[0], StringComparison.Ordinal);
        Assert.Equal($"haruspex.json: warning HAR4204: {Statement} Declare procedures[\"kit.run_it\"].results in haruspex.json, as \"none\" or a JSON Schema.", warnings[1]);
    }

    [Fact]
    public void The_one_procedure_it_says_to_declare_makes_each_of_them_known()
    {
        using var folder = Project(config: Everything[..^2] + """, "procedures": { "kit.run_it": { "results": "none", "why": "it runs updates" } } }""");

        var said = Run(folder, "generate").Errors;

        Assert.Equal("kit.apart", Assert.Single(Of(said, "HAR4204")).Split("HAR4204: ")[1].Split(':')[0]);
    }

    [Fact]
    public void Verbose_and_the_json_give_each_one()
    {
        using var folder = Project();

        Assert.Equal(4, Of(Run(folder, "generate", "--verbose").Errors, "HAR4204").Length);
        using var json = JsonDocument.Parse(Run(folder, "generate", "--format", "json").Output);
        Assert.Equal(4, json.RootElement.GetRawText().Split("\"HAR4204\"").Length - 1);
        Assert.Equal(1, Run(folder, "check", "--verbose").ExitCode);
        Assert.Equal(4, Of(Run(folder, "check", "--verbose").Errors, "HAR6016").Length);
    }

    [Fact]
    public void A_run_that_changes_nothing_counts_them_and_says_how_to_see_them()
    {
        using var folder = Project();
        Run(folder, "generate");

        var (exitCode, output, errors) = Run(folder, "generate");

        Assert.Equal(0, exitCode);
        Assert.Empty(errors);
        Assert.EndsWith("haruspex check fails on 4 procedures, whose results are still unknown: kit.apart, kit.outer_one, kit.outer_two and kit.run_it (--verbose says why).", output.TrimEnd(), StringComparison.Ordinal);

        // One more is said in full, with the rest, since it changes the module.
        folder.File("db/more.sql", "CREATE PROCEDURE kit.more @s nvarchar(200) AS EXEC (@s);");
        Assert.Contains(Of(Run(folder, "generate").Errors, "HAR4204"), w => w.Contains("kit.more", StringComparison.Ordinal));
    }

    [Fact]
    public void A_failed_check_says_each_procedure_once_with_the_statement()
    {
        using var folder = Project();
        Run(folder, "generate");

        var (exitCode, _, errors) = Run(folder, "check");

        Assert.Equal(1, exitCode);
        Assert.Empty(Of(errors, "HAR4204"));
        var failed = Of(errors, "HAR6016");
        Assert.Equal(2, failed.Length);
        Assert.Contains(
            $"db/kit.sql:3:1: error HAR6016: {Statement} The check passes a selected procedure only when they are known or declared. Declare procedures[\"kit.run_it\"].results in haruspex.json, as \"none\" or a JSON Schema, or leave them out of the selection.",
            failed);
        Assert.StartsWith("haruspex: the results of 4 procedures are unknown", errors[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void The_procedure_to_declare_is_named_where_only_its_callers_are_selected()
    {
        using var folder = Project(config: """{ "source": "db", "out": "out", "schemas": { "kit": { "include": ["outer_*"] } } }""");

        Assert.Contains(
            "It is in kit.run_it, which kit.outer_one and kit.outer_two reach through a call. Declare procedures[\"kit.run_it\"].results",
            Assert.Single(Of(Run(folder, "generate").Errors, "HAR4204")),
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_loop_reached_by_several_is_to_be_changed_where_it_is()
    {
        using var folder = Project("CREATE PROCEDURE kit.twice AS\nDECLARE @i int = 0;\nWHILE @i < 2\nBEGIN\n    SELECT @i AS i;\n    SET @i += 1;\nEND;\nGO\nCREATE PROCEDURE kit.calls AS EXEC kit.twice;");
        Run(folder, "generate");

        Assert.EndsWith(
            "It is in kit.twice, which kit.calls reaches through a call. The check passes a selected procedure only when they are known. Return the same result sets on every path, or leave them out of the selection.",
            Assert.Single(Of(Run(folder, "check").Errors, "HAR6016")),
            StringComparison.Ordinal);
    }

    [Fact]
    public void Callers_that_share_no_call_are_said_with_the_statement_alone()
    {
        using var folder = Project(
            "CREATE PROCEDURE kit.run_it @s nvarchar(200) AS EXEC (@s);\nGO\nCREATE PROCEDURE kit.outer_one AS EXEC kit.run_it N'';\nGO\nCREATE PROCEDURE kit.outer_two AS\nEXEC kit.run_it N'';",
            """{ "source": "db", "out": "out", "schemas": { "kit": { "include": ["outer_*"] } } }""");

        Assert.Contains("the result sets of 2 procedures are unknown: EXEC (@s) runs dynamic SQL,", Assert.Single(Of(Run(folder, "generate").Errors, "HAR4204")), StringComparison.Ordinal);
    }

    [Fact]
    public void Past_five_the_rest_are_counted()
    {
        using var folder = Project(string.Join("\nGO\n", ["CREATE PROCEDURE kit.run_it @s nvarchar(200) AS EXEC (@s);", .. Enumerable.Range(1, 7).Select(i => $"CREATE PROCEDURE kit.o{i} AS EXEC kit.run_it N'';")]));

        Assert.Contains("which kit.o1, kit.o2, kit.o3, kit.o4, kit.o5 and 2 more (--verbose lists them) reach through a call.", Assert.Single(Of(Run(folder, "generate").Errors, "HAR4204")), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("alone", "CREATE PROCEDURE kit.alone @s nvarchar(200) AS EXEC (@s);", null, null)]
    [InlineData("calls", "CREATE PROCEDURE kit.calls AS EXEC kit.run_it N'SELECT 1 AS n';", "kit.run_it, which holds the statement", "kit.run_it")]
    [InlineData("missing", "CREATE PROCEDURE kit.missing AS EXEC kit.not_here;", null, "kit.not_here")]
    [InlineData("system", "CREATE PROCEDURE kit.system AS EXEC sp_who;", null, "sys.sp_who")]
    [InlineData("elsewhere", "CREATE PROCEDURE kit.elsewhere AS EXEC other.kit.run_it;", null, null)]
    [InlineData("linked", "CREATE PROCEDURE kit.linked AS EXEC srv.other.kit.run_it;", null, null)]
    public void Another_procedure_is_offered_to_declare_only_where_that_settles_the_results(string name, string procedure, string? offered, string? declared)
    {
        const string Holder = "CREATE PROCEDURE kit.run_it @s nvarchar(200) AS EXEC (@s);\nGO\n";
        var config = """{ "source": "db", "out": "out", "schemas": { "kit": { "include": ["NAME"] } } }""".Replace("NAME", name, StringComparison.Ordinal);
        using (var folder = Project(Holder + procedure, config))
        {
            var warning = Assert.Single(Of(Run(folder, "generate").Errors, "HAR4204"));
            Assert.EndsWith($"as \"none\" or a JSON Schema{(offered is null ? "" : $", or declare the results of {offered}")}.", warning, StringComparison.Ordinal);
        }

        if (declared is null)
            return;
        using var followed = Project(Holder + procedure, config[..^2] + $$""", "procedures": { "{{declared}}": { "results": "none", "why": "it runs updates" } } }""");
        var (exitCode, output, errors) = Run(followed, "generate");
        Assert.Equal((0, 0), (exitCode, errors.Length));
        Assert.Contains("no unknowns", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("generate")]
    [InlineData("check")]
    public void A_run_that_fails_says_its_error_and_counts_the_warnings(string command)
    {
        using var folder = Project(config: Everything[..^2] + """, "baseline": "db/kit.sql" }""");

        var (exitCode, _, errors) = Run(folder, command);

        Assert.Equal(2, exitCode);
        Assert.Empty(Of(errors, "HAR4204"));
        Assert.Single(Of(errors, "HAR6004"));
        Assert.Equal("haruspex: 4 warnings that results can only be declared left out, since this run failed (--verbose gives them).", errors[^1]);
        var verbose = Run(folder, command, "--verbose").Errors;
        Assert.Equal(4, Of(verbose, "HAR4204").Length);
        Assert.DoesNotContain(verbose, l => l.Contains("left out", StringComparison.Ordinal));
        Assert.DoesNotContain(Run(folder, command, "--quiet").Errors, l => l.Contains("left out", StringComparison.Ordinal));
    }

    [Fact]
    public void A_failed_check_gives_the_change_to_the_sql_and_the_declaration_in_one_sentence()
    {
        using var folder = Project("CREATE PROCEDURE kit.one AS\nCREATE TABLE #t (a int);\nALTER TABLE #t ADD b int;\nSELECT * FROM #t;\nGO\nCREATE PROCEDURE kit.two AS\nDECLARE @c CURSOR;\nFETCH NEXT FROM @c;");
        Run(folder, "generate");

        var failed = Of(Run(folder, "check").Errors, "HAR6016");
        Assert.NotEmpty(failed);
        Assert.All(failed, e => Assert.Matches(@"\. [A-Z][^.]*, or declare them in haruspex\.json", e));
    }

    [Fact]
    public void A_warning_that_nothing_else_says_is_kept()
    {
        // The baseline lacks kit.added, so the module leaves it out: neither the check's errors nor the count of an unchanged run names it.
        using var folder = Project("CREATE PROCEDURE kit.kept AS SELECT 1 AS n;\nGO\nCREATE PROCEDURE kit.added @s nvarchar(200) AS EXEC (@s);", Everything[..^2] + """, "baseline": "before" }""");
        folder.File("before/kit.sql", "CREATE SCHEMA kit;\nGO\nCREATE PROCEDURE kit.kept AS SELECT 1 AS n;");
        Assert.Single(Of(Run(folder, "generate").Errors, "HAR4204"));

        var (_, output, unchanged) = Run(folder, "generate");
        var (exitCode, _, check) = Run(folder, "check");

        Assert.Contains("nothing changed since the last run", output, StringComparison.Ordinal);
        Assert.Contains("kit.added", Assert.Single(Of(unchanged, "HAR4204")), StringComparison.Ordinal);
        Assert.Equal(0, exitCode);
        Assert.Contains("kit.added", Assert.Single(Of(check, "HAR4204")), StringComparison.Ordinal);
    }

    [Fact]
    public void The_entry_a_message_names_is_taken_for_a_name_with_a_star_in_it()
    {
        const string Procedure = "CREATE PROCEDURE kit.[run*it] @s nvarchar(200) AS EXEC (@s);";
        const string Place = "procedures[\"kit.[run*it]\"].results";
        using var folder = Project(Procedure);
        Assert.Contains(Place, Assert.Single(Of(Run(folder, "generate").Errors, "HAR4204")), StringComparison.Ordinal);
        Assert.Contains(Place, Assert.Single(Of(Run(folder, "check").Errors, "HAR6016")), StringComparison.Ordinal);

        using var followed = Project(Procedure, Everything[..^2] + """, "procedures": { "kit.[run*it]": { "name": "RunIt", "results": "none", "why": "it runs updates" } } }""");
        var (exitCode, output, _) = Run(followed, "generate");

        Assert.Equal(0, exitCode);
        Assert.Contains("no unknowns", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Github_annotates_one_statement_once_and_each_when_verbose()
    {
        using var folder = Project();
        static int Annotated(string output) => output.Split('\n').Count(l => l.StartsWith("::warning ", StringComparison.Ordinal) && l.Contains("HAR4204", StringComparison.Ordinal));

        Assert.Equal(2, Annotated(Run(folder, "generate", "--format", "github").Output));
        folder.File("db/more.sql", "CREATE PROCEDURE kit.more AS SELECT 1 AS n;");
        Assert.Equal(4, Annotated(Run(folder, "generate", "--format", "github", "--verbose").Output));
    }
}
