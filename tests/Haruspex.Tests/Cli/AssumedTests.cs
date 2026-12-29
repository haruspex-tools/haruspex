using System.Text.Json.Nodes;
using Haruspex.Cli;

namespace Haruspex.Tests.Cli;

/// <summary>
/// The config file's <c>assume</c>, end to end: the IR names what is assumed and each generated file's header says it, only where it is declared; <c>check</c> reports it changing, and
/// says so against a baseline that was read under another. What it gives back is in <c>AssumedScansTests</c>.
/// Why: docs/decisions/0245-a-team-can-accept-a-rare-race-by-name.md.
/// </summary>
public class AssumedTests
{
    private const string Once = "\"assume\": { \"scansFindEachKeyOnce\": true }, ";
    private const string Off = "\"assume\": { \"scansFindEachKeyOnce\": false }, ";

    private const string Tables = "CREATE TABLE dbo.stock (id int NOT NULL PRIMARY KEY, code int NOT NULL UNIQUE, qty int NOT NULL);\nCREATE TABLE dbo.link (id int NOT NULL PRIMARY KEY, ref int NOT NULL);";
    private const string Joined = "CREATE PROCEDURE dbo.p @id int AS SELECT l.id, s.qty FROM dbo.link AS l JOIN dbo.stock AS s ON s.code = l.ref WHERE l.id = @id;";
    private const string Plain = "CREATE PROCEDURE dbo.p @id int AS SELECT l.id FROM dbo.link AS l WHERE l.id = @id;";

    private static string Config(string assume, string library = "zod") =>
        $$"""{ "source": "db", {{assume}}"emit": ["{{library}}", "json-schema", "mssql"], "out": "out", "schemas": { "dbo": { "include": ["*"] } } }""";

    private static TempDirectory Folder(string assume, string procedure = Joined)
    {
        var folder = new TempDirectory();
        folder.File("db/tables.sql", Tables);
        folder.File("db/p.sql", procedure);
        folder.File("haruspex.json", Config(assume));
        return folder;
    }

    private static (int ExitCode, string Error) Run(TempDirectory folder, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = HaruspexCli.Run(args, output, error, folder.Path);
        return (exitCode, CliOutput.Shown(error.ToString(), folder.Path));
    }

    private static string Written(TempDirectory folder, string file) => File.ReadAllText(Path.Combine(folder.Path, "out", file)).ReplaceLineEndings("\n");

    private static string Generated(TempDirectory folder)
    {
        var (exitCode, error) = Run(folder, "generate");
        Assert.True(exitCode == 0, error);
        return Written(folder, HaruspexCli.IrFileName);
    }

    [Fact]
    public void The_ir_names_what_is_assumed_and_false_is_as_nothing()
    {
        using var none = Folder("");
        using var off = Folder(Off);
        using var on = Folder(Once);

        var without = Generated(none);
        Assert.Equal(without, Generated(off));
        Assert.Null(JsonNode.Parse(without)!["source"]!["assumptions"]);

        var ir = JsonNode.Parse(Generated(on))!;
        Assert.Equal("""["scansFindEachKeyOnce"]""", ir["source"]!["assumptions"]!.ToJsonString());
        Assert.Equal("0.49", ir["irVersion"]!.GetValue<string>());
        Assert.Equal("at-most-one", ir["objects"]![0]!["results"]![0]!["cardinality"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("zod", HaruspexCli.ZodFileName)]
    [InlineData("valibot", HaruspexCli.ValibotFileName)]
    [InlineData("types", HaruspexCli.TypesFileName)]
    public void Each_file_s_header_says_what_is_assumed_only_where_something_is(string library, string module)
    {
        const string Sentence = "Its types assume that a scan finds each key once, as the config file declares. While another session changes a row, a result may have two rows for one key, or lack it.";
        using var folder = Folder("");
        string[] files = library == "types" ? [module, HaruspexCli.JsonSchemaFileName] : [module, HaruspexCli.MssqlFileName, HaruspexCli.JsonSchemaFileName];
        foreach (var assumed in (bool[])[true, false])
        {
            var config = Config(assumed ? Once : "", library);
            folder.File("haruspex.json", library == "types" ? config.Replace(", \"mssql\"", "", StringComparison.Ordinal) : config);
            Generated(folder);
            foreach (var file in files)
            {
                var text = Written(folder, file).Replace("\n// ", " ", StringComparison.Ordinal);
                Assert.True(assumed == text.Contains(Sentence, StringComparison.Ordinal), $"{file}: {text[..Math.Min(text.Length, 1500)]}");
            }
        }
    }

    [Theory]
    [InlineData("", Once, "none declared to scansFindEachKeyOnce")]
    [InlineData(Once, Off, "scansFindEachKeyOnce to none declared")]
    public void Check_fails_when_what_is_assumed_changes_though_no_claim_does(string first, string second, string change)
    {
        using var folder = Folder(first, Plain);
        Generated(folder);
        folder.File("haruspex.json", Config(second));

        var (exitCode, error) = Run(folder, "check");

        Assert.Equal(1, exitCode);
        Assert.Contains($"source.assumptions: changed from {change}", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Check_says_that_what_fits_rests_on_what_the_baseline_did_not_assume()
    {
        // The release proved one row at most, by TOP (1); now it is one only by what is assumed.
        using var folder = Folder("", Joined.Replace("SELECT", "SELECT TOP (1)", StringComparison.Ordinal));
        folder.File("release.ir.json", Generated(folder));
        folder.File("db/p.sql", Joined);
        folder.File("haruspex.json", Config(Once));
        Assert.Equal(0, Run(folder, "generate", "--baseline", "release.ir.json").ExitCode);

        var (exitCode, error) = Run(folder, "check", "--baseline", "release.ir.json");

        Assert.True(exitCode == 0, error);
        Assert.Contains("warning HAR6027: source.assumptions: changed from none declared to scansFindEachKeyOnce, and what fits may rest on what the baseline didn't assume.", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Check_says_that_the_baseline_assumed_what_is_not_assumed_now()
    {
        using var folder = Folder(Once);
        folder.File("release.ir.json", Generated(folder));
        folder.File("haruspex.json", Config(""));
        Run(folder, "generate", "--baseline", "release.ir.json");

        var (exitCode, error) = Run(folder, "check", "--baseline", "release.ir.json");

        Assert.Equal(1, exitCode);
        Assert.Contains("warning HAR6027: source.assumptions: changed from scansFindEachKeyOnce to none declared, and what the baseline claimed may rest on what isn't assumed now.", error, StringComparison.Ordinal);
        Assert.Contains("error HAR6026: dbo.p results[0]", error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_baseline_read_from_its_source_is_read_under_the_same_setting()
    {
        using var folder = Folder(Once);
        folder.File("release/tables.sql", Tables);
        folder.File("release/p.sql", Joined);
        Assert.Equal(0, Run(folder, "generate", "--baseline", "release").ExitCode);

        var ir = JsonNode.Parse(Written(folder, HaruspexCli.IrFileName))!;
        Assert.Equal("""["scansFindEachKeyOnce"]""", ir["source"]!["baseline"]!["assumptions"]!.ToJsonString());
        var (exitCode, error) = Run(folder, "check", "--baseline", "release");
        Assert.True(exitCode == 0, error);
        Assert.DoesNotContain("source.assumptions", error, StringComparison.Ordinal);
    }
}
