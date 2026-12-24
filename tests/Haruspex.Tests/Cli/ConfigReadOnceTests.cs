using Haruspex.Cli;
using Haruspex.Diagnostics;
using Haruspex.Tests.Config;

namespace Haruspex.Tests.Cli;

/// <summary>
/// A run reads its config file once (<see cref="ConfigOnce"/>), so a service's OpenAPI document is fetched once by each command that
/// needs it, and both sides of a baseline given as its source are typed by one text of it. <c>explain</c> needs none, and says what is
/// wrong with a config file rather than that there is no IR.
/// </summary>
public class ConfigReadOnceTests
{
    private const string Document = """{ "openapi": "3.0.3", "info": { "title": "t", "version": "1" }, "paths": { "/rates": { "get": { "responses": { "200": { "description": "d", "content": { "application/json": { "schema": { "type": "object" } } } } } } } } }""";

    private const string Tables = "CREATE TABLE shop.orders (order_id int NOT NULL PRIMARY KEY);";

    private const string Procedure = "CREATE PROCEDURE shop.get_orders AS SELECT order_id FROM shop.orders;";

    private static string Config(string openApi, string more = "") => $$"""
        { "source": "db", "out": "generated", "schemas": { "shop": { "include": ["*"] } }, "services": [{ "url": "https://rates.example.com", "openapi": "{{openApi}}" }]{{more}} }
        """;

    private static TempDirectory Project(string config)
    {
        var folder = new TempDirectory();
        folder.File("haruspex.json", config);
        folder.File("db/tables.sql", Tables);
        folder.File("db/procedures.sql", Procedure);
        return folder;
    }

    private static (int ExitCode, string Output, string Error) Run(TempDirectory folder, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = HaruspexCli.Run(args, output, error, folder.Path, FixedBuild.Terminal);
        return (exitCode, CliOutput.Shown(output.ToString(), folder.Path), CliOutput.Shown(error.ToString(), folder.Path));
    }

    [Fact]
    public void Each_command_fetches_a_service_s_document_once_and_explain_never()
    {
        using var server = new LocalServer(_ => (200, Document));
        using var folder = Project(Config(server.Url + "openapi.json"));
        folder.File("release/tables.sql", Tables);
        folder.File("release/procedures.sql", Procedure);

        Assert.Equal((0, 1), Counted("generate"));
        Assert.Equal((0, 1), Counted("check"));
        Assert.Equal((0, 1), Counted("generate", "--baseline", "release"));
        Assert.Equal((0, 0), Counted("explain", "shop.get_orders"));
        Assert.Equal((0, 0), Counted("explain", "shop.get_orders", "--ir", "generated/haruspex.ir.json"));

        (int ExitCode, int Fetches) Counted(params string[] args)
        {
            var before = server.Paths.Count;
            var exitCode = Run(folder, args).ExitCode;
            return (exitCode, server.Paths.Count - before);
        }
    }

    [Fact]
    public void Each_module_of_a_run_fetches_its_document_once_though_their_folders_are_compared_first()
    {
        using var server = new LocalServer(_ => (200, Document));
        using var folder = new TempDirectory();
        foreach (var module in (string[])["one", "two"])
        {
            folder.File($"{module}/haruspex.json", Config(server.Url + module + ".json"));
            folder.File($"{module}/db/tables.sql", Tables);
            folder.File($"{module}/db/procedures.sql", Procedure);
        }

        Assert.Equal(0, Run(folder, "generate", "--all").ExitCode);
        Assert.Equal(["/one.json", "/two.json"], server.Paths.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Explain_answers_with_its_lines_of_sql_while_the_service_is_stopped()
    {
        using var folder = new TempDirectory();
        using (var server = new LocalServer(_ => (200, Document)))
        {
            folder.File("haruspex.json", Config(server.Url + "openapi.json"));
            folder.File("db/tables.sql", Tables);
            folder.File("db/procedures.sql", Procedure);
            Assert.Equal(0, Run(folder, "generate").ExitCode);
        }

        var (exitCode, output, error) = Run(folder, "explain", "shop.get_orders", "order_id");

        Assert.Equal((0, ""), (exitCode, error));
        Assert.Contains("CREATE TABLE shop.orders", output, StringComparison.Ordinal);
        Assert.Equal(HaruspexCli.ExitCodes.Usage, Run(folder, "check").ExitCode);
    }

    [Theory]
    [InlineData("""{ "source": "db", "out": "generated", "sources": "db" }""", "HAR3004")]
    [InlineData("""{ "source": """, "HAR3002")]
    [InlineData("""{ "out": "generated", "columns": { "shop.orders.order_id": { "jsonSchema": "missing.schema.json" } } }""", "HAR3001")]
    [InlineData("""{ "out": "generated", "services": [{ "url": "http://rates.example.com", "openapi": "https://rates.example.com/openapi.json" }] }""", "HAR3006")]
    public void Explain_says_what_is_wrong_with_the_config_file_as_check_does(string config, string code)
    {
        using var folder = Project(config);

        var (exitCode, output, error) = Run(folder, "explain", "shop.get_orders");

        Assert.Equal((HaruspexCli.ExitCodes.Usage, ""), (exitCode, output));
        Assert.StartsWith("haruspex.json:", error, StringComparison.Ordinal);
        Assert.Contains($"error {code}: ", error, StringComparison.Ordinal);
        Assert.DoesNotContain("HAR6037", error, StringComparison.Ordinal);
        Assert.Contains($"error {code}: ", Run(folder, "check") is var (_, said, wrong) ? said + wrong : "", StringComparison.Ordinal);
    }

    [Fact]
    public void Explain_says_that_a_config_file_named_isn_t_there()
    {
        using var folder = new TempDirectory();

        var (exitCode, _, error) = Run(folder, "explain", "shop.get_orders", "--config", "nowhere.json");

        Assert.Equal(HaruspexCli.ExitCodes.Usage, exitCode);
        Assert.Equal("haruspex: error HAR6002: config file not found: nowhere.json", error.TrimEnd());
    }

    [Fact]
    public void With_no_config_file_or_one_with_no_output_folder_there_is_no_ir_to_read()
    {
        using var folder = Project("""{ "source": "db" }""");
        using var empty = new TempDirectory();

        Assert.Contains("error HAR6037: no IR to read", Run(folder, "explain", "shop.get_orders").Error, StringComparison.Ordinal);
        Assert.Contains("error HAR6037: no IR to read", Run(empty, "explain", "shop.get_orders").Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Explain_answers_from_the_ir_it_is_given_and_warns_that_the_config_file_shows_it_no_sql()
    {
        using var folder = Project("""{ "source": "db", "out": "generated", "schemas": { "shop": { "include": ["*"] } } }""");
        Assert.Equal(0, Run(folder, "generate").ExitCode);
        var (wholeExitCode, wholeOutput, wholeError) = Run(folder, "explain", "shop.get_orders", "order_id", "--ir", "generated/haruspex.ir.json");
        Assert.Equal((0, ""), (wholeExitCode, wholeError));
        Assert.Contains("CREATE TABLE shop.orders", wholeOutput, StringComparison.Ordinal);

        folder.File("haruspex.json", """{ "source": "db", "outs": "generated" }""");
        var (exitCode, output, error) = Run(folder, "explain", "shop.get_orders", "order_id", "--ir", "generated/haruspex.ir.json");

        Assert.Equal(0, exitCode);
        Assert.NotEmpty(output);
        Assert.DoesNotContain("CREATE TABLE", output, StringComparison.Ordinal);
        Assert.Contains("warning HAR6051: no line of the SQL is shown, since the config file that says where it is can't be used: haruspex.json:1:19: error HAR3004: ", error, StringComparison.Ordinal);
    }

    [Fact]
    public void What_a_request_has_read_is_no_part_of_what_it_asks()
    {
        var read = Request();
        read.ConfigFile.Of(read, _ => new Succeeded<ModuleRun.Settings>(new(new HaruspexConfig { File = "haruspex.json", Directory = "/work" }, null), []));

        EqualityLaws.Hold([read.ConfigFile, new ConfigOnce(), new object()]);
        EqualityLaws.Hold([read, Request(), Request() with { Config = "other.json" }]);

        static RunRequest Request() => new([], "haruspex.json", [], null, "/work") { Build = FixedBuild.Terminal.Build };
    }
}
