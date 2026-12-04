using System.Text.Json.Nodes;
using Haruspex.Cli;

namespace Haruspex.Tests.Cli;

/// <summary>
/// What <c>generate</c> writes doesn't depend on the build that runs, but for the build the IR names (<c>source.writtenBy</c>,
/// decision 0117), which records where the claims came from and is no claim. Decision 0169 rests on it: a patch release is one in
/// which no generated output changes for any source, and if the generated code named the build, every release would change it.
/// </summary>
public class GeneratedBuildTests
{
    /// <summary>A build of another version, from another commit, as the next release would be.</summary>
    private static readonly Terminal Later = new() { Version = "9.9.9+1111111111111111111111111111111111111111" };

    private const string Config = """{ "source": "db", "out": "out", "emit": ["zod", "json-schema", "mssql"], "schemas": { "shop": { "include": ["*"] } } }""";

    private static TempDirectory Generated(Terminal by)
    {
        var folder = new TempDirectory();
        folder.File("haruspex.json", Config);
        folder.File("db/tables.sql", "CREATE TABLE shop.orders (order_id int NOT NULL PRIMARY KEY, customer nvarchar(50) NULL);");
        folder.File("db/procedures.sql", "CREATE PROCEDURE shop.list_orders @customer nvarchar(50) AS\nSELECT o.order_id, o.customer FROM shop.orders AS o WHERE o.customer = @customer;");
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(0, HaruspexCli.Run(["generate"], output, error, folder.Path, by));
        return folder;
    }

    private static Dictionary<string, string> Files(TempDirectory folder)
    {
        var root = Path.Combine(folder.Path, "out");
        return Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(root, f).Replace('\\', '/'), File.ReadAllText, StringComparer.Ordinal);
    }

    private static string WithoutBuild(string ir)
    {
        var json = JsonNode.Parse(ir)!.AsObject();
        json["source"]!.AsObject().Remove("writtenBy");
        return json.ToJsonString();
    }

    [Fact]
    public void Every_file_generate_writes_is_the_same_from_another_build_but_the_build_the_ir_names()
    {
        using var fixedBuild = Generated(FixedBuild.Terminal);
        using var later = Generated(Later);
        var before = Files(fixedBuild);
        var after = Files(later);

        Assert.Equal(before.Keys.Order(StringComparer.Ordinal), after.Keys.Order(StringComparer.Ordinal));
        Assert.Contains(before.Keys, f => f.EndsWith(".ts", StringComparison.Ordinal));
        Assert.Contains(before.Keys, f => f.EndsWith(".json", StringComparison.Ordinal) && f != HaruspexCli.IrFileName);
        foreach (var (file, text) in before.Where(f => f.Key != HaruspexCli.IrFileName))
            Assert.True(text == after[file], $"{file} differs between two builds: generated code must not name the build.");

        // The IR names each build, and differs in nothing else.
        Assert.NotEqual(before[HaruspexCli.IrFileName], after[HaruspexCli.IrFileName]);
        Assert.Equal(WithoutBuild(before[HaruspexCli.IrFileName]), WithoutBuild(after[HaruspexCli.IrFileName]));
    }
}
