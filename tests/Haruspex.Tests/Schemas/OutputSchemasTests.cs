using Haruspex.Cli;
using Haruspex.Schemas;
using Haruspex.Tests.Cli;

namespace Haruspex.Tests.Schemas;

/// <summary>
/// The schemas of the two files the command writes for tools rather than for the module, the JSON report
/// (<c>schemas/haruspex.output.schema.json</c>) and the list of files <c>generate</c> wrote (<c>schemas/haruspex.files.schema.json</c>):
/// each compiles strictly, its examples and what its writer writes pass, and an invented broken document fails, in the validator
/// the writers use and in Ajv alike. The config file's and the IR's are held so by <c>ConfigSchemaTests</c> and
/// <c>IrJsonSchemaTests</c>.
/// </summary>
public class OutputSchemasTests
{
    /// <summary>The commands that write a report: a generate, then a check of what it wrote.</summary>
    private static readonly string[] Commands = ["generate", "check"];

    private static string ReportSchema => Path.Combine(RepositoryPaths.Root, "schemas", "haruspex.output.schema.json");

    private static string FilesSchema => Path.Combine(RepositoryPaths.Root, "schemas", "haruspex.files.schema.json");

    /// <summary>The reports the report's format tests hold, as written: its examples.</summary>
    private static Dictionary<string, string> Reports() =>
        Directory.GetFiles(Path.Combine(RepositoryPaths.Root, "tests", "Haruspex.Tests", "Snapshots"), "ReportFormatTests.json.*.verified.json")
            .ToDictionary(f => Path.GetFileName(f) ?? f, File.ReadAllText, StringComparer.Ordinal);

    /// <summary>The reports the command writes now, each checked before it was written.</summary>
    private static Dictionary<string, string> Written()
    {
        using var folder = OutputTests.Kennel();
        return Commands.ToDictionary(command => $"written by {command}", command =>
        {
            using var output = new StringWriter();
            // Whatever the run found, the report is written, not refused (which would exit with 3 and write nothing).
            Assert.NotEqual(HaruspexCli.ExitCodes.Internal, HaruspexCli.Run([command, "--format", "json"], output, TextWriter.Null, folder.Path, FixedBuild.Terminal));
            Assert.NotEmpty(output.ToString());
            return output.ToString();
        }, StringComparer.Ordinal);
    }

    /// <summary>A list of files the command wrote now, and the one the configuration page shows.</summary>
    private static Dictionary<string, string> Lists()
    {
        using var folder = OutputTests.Kennel();
        Assert.Equal(0, HaruspexCli.Run(["generate"], TextWriter.Null, TextWriter.Null, folder.Path, FixedBuild.Terminal));
        var written = Directory.GetFiles(folder.Path, OutputList.FileName, SearchOption.AllDirectories).Single();
        var page = File.ReadAllText(Path.Combine(RepositoryPaths.Root, "docs", "configuration.md"));
        var start = page.IndexOf("```json\n{\n  \"about\": \"The files haruspex generate wrote", StringComparison.Ordinal);
        Assert.True(start >= 0, "docs/configuration.md no longer shows a list of files under \"The files generate removes\".");
        start += "```json\n".Length;
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["written"] = File.ReadAllText(written),
            ["the configuration page's"] = page[start..page.IndexOf("```", start, StringComparison.Ordinal)],
        };
    }

    /// <summary>Reports broken one way each, by name.</summary>
    private static Dictionary<string, string> BrokenReports()
    {
        var report = Reports()["ReportFormatTests.json.first.verified.json"];
        var broken = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["an exit code that is a string"] = report.Replace("\"exitCode\": 0,", "\"exitCode\": \"0\",", StringComparison.Ordinal),
            ["a key the format lacks"] = report.Replace("\"version\": 1,", "\"version\": 1,\n  \"planted\": true,", StringComparison.Ordinal),
            ["another version"] = report.Replace("\"version\": 1,", "\"version\": 2,", StringComparison.Ordinal),
            ["no modules"] = """{ "version": 1, "command": "generate", "exitCode": 0, "refused": [] }""",
        };

        // Each was broken: a replacement that found nothing to replace would test the example again.
        Assert.All(broken, b => Assert.NotEqual(report, b.Value));
        return broken;
    }

    /// <summary>Lists broken one way each, by name.</summary>
    private static Dictionary<string, string> BrokenLists() => new(StringComparer.Ordinal)
    {
        ["no files"] = """{ "about": "x" }""",
        ["no about"] = """{ "files": [] }""",
        ["a file named twice"] = """{ "about": "x", "files": ["a.ts", "a.ts"] }""",
        ["a file with no name"] = """{ "about": "x", "files": [""] }""",
        ["files that aren't a list"] = """{ "about": "x", "files": "a.ts" }""",
        ["a key the format lacks"] = """{ "about": "x", "files": [], "planted": true }""",
        ["a path that climbs out"] = """{ "about": "x", "files": ["sub/../../a.ts"] }""",
        ["an absolute path"] = """{ "about": "x", "files": ["/a.ts"] }""",
        ["a path with a name of a dot"] = """{ "about": "x", "files": ["./a.ts"] }""",
        ["a path with an empty name"] = """{ "about": "x", "files": ["a//b.ts"] }""",
        ["a path with a backslash"] = """{ "about": "x", "files": ["a\\b.ts"] }""",
        ["a path with a letter generate never writes"] = """{ "about": "x", "files": ["café.ts"] }""",
        ["a path ending in a line break"] = """{ "about": "x", "files": ["a.ts\n"] }""",
    };

    [Theory]
    [InlineData("haruspex.output.schema.json")]
    [InlineData("haruspex.files.schema.json")]
    [InlineData("haruspex.explain.schema.json")]
    public void The_schema_is_a_valid_2020_12_schema_that_compiles_strictly(string schema)
    {
        EmitCheckPackage.RequireNode(RepositoryPaths.EmitCheck, $"{schema} was not checked against the meta-schema");
        EmitCheckPackage.EnsureInstalled(RepositoryPaths.EmitCheck);

        Assert.True(
            EmitCheckPackage.TryRun("node", [Path.Combine("src", "meta-schema.mjs"), Path.Combine(RepositoryPaths.Root, "schemas", schema)], RepositoryPaths.EmitCheck, out var output, out var why),
            $"schemas/{schema} is not a valid schema ({why}):\n{output}");
        Assert.Contains("1 document(s), 0 failed", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_report_example_and_report_written_passes_the_schema() =>
        Assert.All(
            Reports().Concat(Written()),
            r => Assert.True(SchemaErrors.Of(HaruspexSchema.Report, r.Value).Count == 0, $"{r.Key}: {string.Join("; ", SchemaErrors.Of(HaruspexSchema.Report, r.Value))}"));

    [Fact]
    public void Every_list_of_files_shown_and_written_passes_the_schema() =>
        Assert.All(Lists(), l => Assert.True(SchemaErrors.Of(HaruspexSchema.FileList, l.Value).Count == 0, $"{l.Key}: {string.Join("; ", SchemaErrors.Of(HaruspexSchema.FileList, l.Value))}"));

    [Fact]
    public void A_broken_report_fails_the_schema() =>
        Assert.All(BrokenReports(), r => Assert.True(SchemaErrors.Of(HaruspexSchema.Report, r.Value).Count > 0, $"{r.Key} passes the report's schema."));

    [Fact]
    public void A_broken_list_of_files_fails_the_schema() =>
        Assert.All(BrokenLists(), l => Assert.True(SchemaErrors.Of(HaruspexSchema.FileList, l.Value).Count > 0, $"{l.Key} passes the list's schema."));

    /// <summary>Ajv gives every report and list above the verdict the writers' validator gives, so the two, written apart, agree.</summary>
    [Fact]
    public void Ajv_gives_every_report_and_list_the_verdict_the_writers_validator_gives()
    {
        foreach (var (schema, ours, documents) in new[]
        {
            (ReportSchema, HaruspexSchema.Report, Reports().Concat(BrokenReports()).ToDictionary(StringComparer.Ordinal)),
            (FilesSchema, HaruspexSchema.FileList, Lists().Concat(BrokenLists()).ToDictionary(StringComparer.Ordinal)),
        })
        {
            var verdicts = AjvVerdicts.Of(schema, documents);
            Assert.All(documents, d => Assert.True(
                SchemaErrors.Of(ours, d.Value).Count == 0 == (verdicts[d.Key].Count == 0),
                $"{Path.GetFileName(schema)}, {d.Key}: Ajv says {(verdicts[d.Key].Count == 0 ? "valid" : string.Join("; ", verdicts[d.Key]))}, the writers' validator {(SchemaErrors.Of(ours, d.Value) is { Count: > 0 } e ? string.Join("; ", e) : "valid")}."));
        }
    }
}
