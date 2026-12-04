using Haruspex.Cli;
using Haruspex.Ir;
using Haruspex.Schemas;

namespace Haruspex.Tests.Cli;

/// <summary>
/// Every file haruspex writes is checked against its schema first, and one that breaks it is never written, not even in part: the
/// IR, the list of files <c>generate</c> wrote, the config file <c>init</c> writes, the JSON report, and what <c>explain --json</c>
/// writes. Each test plants a schema
/// the correct file breaks in the writer's place, as a fault in haruspex would make a file break the real one, and sees the file
/// refused with HAR6045 and exit code 3 (docs/decisions/0164-every-file-haruspex-writes-is-checked-against-its-schema.md).
/// </summary>
public class OwnSchemasTests
{
    private const string Procedure = "CREATE PROCEDURE sales.list_orders AS SELECT 1 AS one;";

    /// <summary>The committed schema <paramref name="real"/>, with <paramref name="rule"/> made <paramref name="planted"/>, which a correct file breaks.</summary>
    private static HaruspexSchema Planted(HaruspexSchema real, string rule, string planted, bool comments = false)
    {
        Assert.Contains(rule, real.Text, StringComparison.Ordinal);
        return HaruspexSchema.FromText(real.Path, real.Text.Replace(rule, planted, StringComparison.Ordinal), comments);
    }

    private static Terminal With(OwnSchemas schemas) => new() { Schemas = schemas };

    private static (int ExitCode, string Output, string Error) Run(TempDirectory folder, Terminal terminal, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = HaruspexCli.Run(args, output, error, folder.Path, terminal);
        return (exitCode, CliOutput.Shown(output.ToString(), folder.Path), CliOutput.Shown(error.ToString(), folder.Path));
    }

    [Fact]
    public void An_ir_that_breaks_its_schema_is_refused_and_nothing_is_written_not_even_the_folder()
    {
        using var folder = new TempDirectory();
        folder.File("db/orders.sql", Procedure);
        // The procedure's IR holds no side that says optional, so it is labelled 0.46 and checked against 0.46's schema.
        var reset = HaruspexSchema.IrByVersion[IrDocument.ResetVersion];
        var schemas = new OwnSchemas { Ir = new Dictionary<string, HaruspexSchema> { [IrDocument.ResetVersion] = Planted(reset, $"\"const\": \"{IrDocument.ResetVersion}\"", "\"const\": \"planted\"") } };

        var (exitCode, _, error) = Run(folder, With(schemas), "generate", "db", "--include", "sales.*", "--out", "generated");

        Assert.Equal(HaruspexCli.ExitCodes.Internal, exitCode);
        Assert.Contains("error HAR6045: it would break its schema, schemas/ir/0.46.schema.json, at /irVersion (the rule at /properties/irVersion/const)", error, StringComparison.Ordinal);
        Assert.Contains("Nothing is written. This is a fault in haruspex, not in its input: please report it", error, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(folder.Path, "generated")));
    }

    [Fact]
    public void An_ir_whose_check_cannot_finish_is_refused_as_one_that_breaks_its_schema()
    {
        using var folder = new TempDirectory();
        folder.File("db/orders.sql", Procedure);
        var schemas = new OwnSchemas
        {
            Ir = new Dictionary<string, HaruspexSchema>
            {
                [IrDocument.ResetVersion] = HaruspexSchema.FromText("schemas/ir/0.46.schema.json", """{"$id": "https://example.invalid/refers.json", "$ref": "https://example.invalid/elsewhere.json"}"""),
            },
        };

        var (exitCode, _, error) = Run(folder, With(schemas), "generate", "db", "--include", "sales.*", "--out", "generated");

        Assert.Equal(HaruspexCli.ExitCodes.Internal, exitCode);
        Assert.Contains("error HAR6045: the check against its schema, schemas/ir/0.46.schema.json, couldn't finish (JsonSchemaCompilationException:", error, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(folder.Path, "generated")));
    }

    [Fact]
    public void A_list_of_files_that_breaks_its_schema_is_refused_and_the_last_run_s_list_is_kept()
    {
        using var folder = new TempDirectory();
        folder.File("db/orders.sql", Procedure);
        Assert.Equal(0, Run(folder, new Terminal(), "generate", "db", "--include", "sales.*", "--out", "generated").ExitCode);
        var list = Path.Combine(folder.Path, "generated", "haruspex.files.json");
        var before = File.ReadAllText(list);
        folder.File("db/orders.sql", Procedure.Replace("1 AS one", "2 AS two", StringComparison.Ordinal));
        var schemas = new OwnSchemas { FileList = Planted(HaruspexSchema.FileList, "\"uniqueItems\": true", "\"maxItems\": 0") };

        var (exitCode, _, error) = Run(folder, With(schemas), "generate", "db", "--include", "sales.*", "--out", "generated");

        Assert.Equal(HaruspexCli.ExitCodes.Internal, exitCode);
        Assert.Contains("generated/haruspex.files.json: error HAR6045: it would break its schema, schemas/haruspex.files.schema.json, at /files (the rule at /properties/files/maxItems)", error, StringComparison.Ordinal);
        Assert.Contains("The module is written, but the list isn't", error, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllText(list));
        Assert.Contains("\"two\"", File.ReadAllText(Path.Combine(folder.Path, "generated", HaruspexCli.IrFileName)), StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(Path.Combine(folder.Path, "generated"), ".*"));
    }

    [Fact]
    public void A_config_file_that_breaks_its_schema_is_refused_by_init_and_not_written()
    {
        using var folder = new TempDirectory();
        folder.File("database/orders.sql", Procedure);
        var schemas = new OwnSchemas
        {
            Config = Planted(HaruspexSchema.Config, "\"description\": \"This schema, for editors.\",\n      \"type\": \"string\"", "\"description\": \"This schema, for editors.\",\n      \"type\": \"integer\"", comments: true),
        };

        var (exitCode, output, error) = Run(folder, With(schemas), "init");

        Assert.Equal((HaruspexCli.ExitCodes.Internal, ""), (exitCode, output));
        Assert.Contains("haruspex.json: error HAR6045: it would break its schema, schemas/haruspex.schema.json, at /$schema (the rule at /properties/$schema/type)", error, StringComparison.Ordinal);
        Assert.Contains("It isn't written.", error, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(folder.Path, "haruspex.json")));
    }

    [Fact]
    public void A_report_that_breaks_its_schema_is_refused_and_nothing_is_written_to_standard_output()
    {
        using var folder = new TempDirectory();
        folder.File("db/orders.sql", Procedure);
        var schemas = new OwnSchemas
        {
            Report = Planted(HaruspexSchema.Report, "3 an internal fault.\", \"type\": \"integer\"", "3 an internal fault.\", \"type\": \"string\""),
        };

        var (exitCode, output, error) = Run(folder, With(schemas), "generate", "db", "--include", "sales.*", "--out", "generated", "--format", "json");

        Assert.Equal((HaruspexCli.ExitCodes.Internal, ""), (exitCode, output));
        Assert.Contains("the JSON report: error HAR6045: it would break its schema, schemas/haruspex.output.schema.json, at /exitCode (the rule at /properties/exitCode/type)", error, StringComparison.Ordinal);
        Assert.Contains("Nothing is written to standard output.", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Explain_s_json_that_breaks_its_schema_is_refused_and_nothing_is_written_to_standard_output()
    {
        using var folder = new TempDirectory();
        folder.File("db/orders.sql", Procedure);
        Assert.Equal(0, Run(folder, new Terminal(), "generate", "db", "--include", "sales.*", "--out", "generated").ExitCode);
        var schemas = new OwnSchemas
        {
            Explain = Planted(HaruspexSchema.Explain, "\"version\": { \"description\": \"The version of this format.\", \"const\": 1 }", "\"version\": { \"description\": \"The version of this format.\", \"const\": 2 }"),
        };

        var (exitCode, output, error) = Run(folder, With(schemas), "explain", "sales.list_orders", "one", "--ir", "generated/haruspex.ir.json", "--json");
        var (textCode, _, _) = Run(folder, With(schemas), "explain", "sales.list_orders", "one", "--ir", "generated/haruspex.ir.json");

        Assert.Equal((HaruspexCli.ExitCodes.Internal, ""), (exitCode, output));
        Assert.Contains("explain's JSON: error HAR6045: it would break its schema, schemas/haruspex.explain.schema.json, at /version (the rule at /properties/version/const)", error, StringComparison.Ordinal);
        Assert.Contains("Nothing is written to standard output.", error, StringComparison.Ordinal);
        Assert.Equal(0, textCode);
    }

    [Fact]
    public void Each_file_haruspex_writes_conforms_to_its_schema_and_is_written()
    {
        using var folder = new TempDirectory();
        folder.File("database/orders.sql", Procedure);

        Assert.Equal(0, Run(folder, new Terminal(), "init").ExitCode);
        var (exitCode, output, error) = Run(folder, new Terminal(), "generate", "--format", "json");

        Assert.Equal((0, ""), (exitCode, error));
        Assert.IsType<Conformant>(HaruspexSchema.Config.Check(File.ReadAllText(Path.Combine(folder.Path, "haruspex.json"))));
        Assert.IsType<Conformant>(HaruspexSchema.Report.Check(output));
        Assert.IsType<Conformant>(HaruspexSchema.Ir.Check(File.ReadAllText(Path.Combine(folder.Path, "generated", HaruspexCli.IrFileName))));
        Assert.IsType<Conformant>(HaruspexSchema.FileList.Check(File.ReadAllText(Path.Combine(folder.Path, "generated", "haruspex.files.json"))));
        var (explainCode, explained, explainError) = Run(folder, new Terminal(), "explain", "sales.list_orders", "one", "--json");
        Assert.Equal((0, ""), (explainCode, explainError));
        Assert.IsType<Conformant>(HaruspexSchema.Explain.Check(explained));
    }
}
