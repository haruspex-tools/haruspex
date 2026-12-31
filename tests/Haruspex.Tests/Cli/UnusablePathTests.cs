using System.Text.Json;
using Haruspex.Cli;

namespace Haruspex.Tests.Cli;

/// <summary>
/// A path no file can have is an ordinary error of the config file or the schema that gives it. A NUL character is one everywhere; the others are ones
/// Windows doesn't allow, so there these tests ask Windows itself, and elsewhere only that no such file is there.
/// </summary>
public class UnusablePathTests
{
    /// <summary>Paths with a character that Windows, or every platform, refuses in one; the last two only once their escapes are taken out.</summary>
    public static TheoryData<string> Names =>
        ["a\0.json", "\0", "./a.json\0", "a<b.json", "a>b.json", "a|b.json", "a\"b.json", "a*.json", "a:b:c.json", "a\u0001.json", "a\nb.json", "a .", "%", "a%00.json", "a%7Cb.json"];

    private static (int ExitCode, string Error) Run(object config, params (string Name, object Json)[] files)
    {
        using var folder = new TempDirectory();
        folder.File("db/objects.sql", """
            CREATE SCHEMA shop;
            GO
            CREATE TABLE shop.plans (id int NOT NULL PRIMARY KEY, body nvarchar(max) NOT NULL);
            GO
            CREATE PROCEDURE shop.p AS SELECT JSON_QUERY(p.body) AS body FROM shop.plans AS p FOR JSON PATH;
            """);
        folder.File("haruspex.json", JsonSerializer.Serialize(config));
        foreach (var (name, json) in files)
            folder.File(name, JsonSerializer.Serialize(json));
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = HaruspexCli.Run(["generate"], output, error, folder.Path);
        return (exitCode, error.ToString());
    }

    private static readonly object Shop = new { shop = new { include = new[] { "*" } } };

    private static void Refused((int ExitCode, string Error) run, string code)
    {
        Assert.Equal(2, run.ExitCode);
        Assert.Contains("error " + code, run.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("internal error", run.Error, StringComparison.Ordinal);
        Assert.DoesNotContain('\0', run.Error);
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void A_reference_to_one_is_an_error_of_the_schema(string name) =>
        Refused(
            Run(
                new { source = "db", @out = "out", schemas = Shop, columns = new Dictionary<string, object> { ["shop.plans.body"] = new { jsonSchema = "plan.json" } } },
                ("plan.json", new { type = "object", properties = new { a = new Dictionary<string, string> { ["$ref"] = name } } })),
            "HAR3001");

    [Theory]
    [MemberData(nameof(Names))]
    public void A_declaration_s_schema_at_one_is_an_error(string name) =>
        Refused(Run(new { source = "db", @out = "out", schemas = Shop, columns = new Dictionary<string, object> { ["shop.plans.body"] = new { jsonSchema = name } } }), "HAR3001");

    /// <summary>A service's response that reaches one is unknown, and the run goes on: only a call to the service needs it.</summary>
    [Theory]
    [MemberData(nameof(Names))]
    public void A_service_s_schema_that_refers_to_one_ends_no_run_as_an_internal_error(string name)
    {
        var schema = new Dictionary<string, string> { ["$ref"] = name };
        var content = new Dictionary<string, object> { ["application/json"] = new { schema } };
        var responses = new Dictionary<string, object> { ["default"] = new { description = "", content } };
        var paths = new Dictionary<string, object> { ["/plans"] = new { get = new { responses } } };

        var (exitCode, error) = Run(
            new { source = "db", @out = "out", schemas = Shop, services = new[] { new { url = "https://billing.example", openapi = "api.json" } } },
            ("api.json", new { openapi = "3.1.0", info = new { title = "t", version = "1" }, paths }));

        Assert.True(exitCode is 0 or 2, error);
        Assert.DoesNotContain("internal error", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "source": "a\u0000", "out": "out" }""")]
    [InlineData("""{ "source": ["db", "a\u0000"], "out": "out" }""")]
    [InlineData("""{ "source": "db", "out": "a\u0000" }""")]
    [InlineData("""{ "source": "db", "out": "out", "baseline": "a\u0000" }""")]
    [InlineData("""{ "source": "db", "out": "out", "services": [{ "url": "https://billing.example", "openapi": "a\u0000" }] }""")]
    [InlineData("""{ "source": "db", "out": "out", "services": [{ "url": "https://billing.example", "openapi": "a.json", "unlisted": "a\u0000#/x" }] }""")]
    [InlineData("""{ "source": "db", "out": "out", "procedures": { "shop.p": { "paths": { "results[0][].body": { "type": "PlanSchema", "import": "./a\u0000" } } } } }""")]
    public void A_path_in_the_config_file_with_a_nul_character_is_an_error(string config)
    {
        var run = Run(JsonSerializer.Deserialize<JsonElement>(config));

        Refused(run, "HAR30");
        Assert.Contains("must not hold a NUL character", run.Error, StringComparison.Ordinal);
    }
}
