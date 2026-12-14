using Haruspex.Cli;

namespace Haruspex.Tests.Cli;

/// <summary>
/// A run reads that an <c>OUTPUT</c> parameter has a default from a folder of scripts, a DACPAC and a project alike, so the function leaves the
/// parameter out whichever the source is, and the run says so and goes ahead
/// (docs/decisions/0208-an-output-parameter-that-can-t-be-received-is-left-out-where-it-has-a-default.md).
/// </summary>
public class LeftOutParameterTests
{
    private const string Project = """
        <Project Sdk="Microsoft.Build.Sql/2.3.0">
          <PropertyGroup>
            <Name>till</Name>
            <DSP>Microsoft.Data.Tools.Schema.Sql.Sql170DatabaseSchemaProvider</DSP>
          </PropertyGroup>
        </Project>
        """;

    [Theory]
    [InlineData("scripts")]
    [InlineData("till.dacpac")]
    [InlineData("scripts/till.sqlproj")]
    public void Every_source_gives_the_function_that_leaves_the_parameter_out(string source)
    {
        using var folder = new TempDirectory();
        var database = Path.Combine(RepositoryPaths.Root, "tests", "fixtures", "till", "database");
        foreach (var file in Directory.EnumerateFiles(database, "*.sql", SearchOption.AllDirectories))
            folder.File(Path.Combine("scripts", Path.GetRelativePath(database, file)), File.ReadAllText(file));
        folder.File("scripts/till.sqlproj", Project);
        File.Copy(Path.Combine(RepositoryPaths.Root, "tests", "dacpacs", "fixtures", "till.dacpac"), Path.Combine(folder.Path, "till.dacpac"));
        folder.File("haruspex.json", $$"""{ "source": "{{source}}", "out": "out", "emit": ["zod", "mssql"], "schemas": { "till": { "include": ["print_receipt"] } } }""");

        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = HaruspexCli.Run(["generate"], output, error, folder.Path);

        Assert.True(exitCode == 0, error.ToString());
        Assert.Contains("warning HAR5206: till.print_receipt has an xml OUTPUT parameter, @receipt, ", error.ToString(), StringComparison.Ordinal);
        var module = File.ReadAllText(Path.Combine(folder.Path, "out", "haruspex.mssql.ts"));
        Assert.Contains("params: types.PrintReceiptParams & { receipt?: never }): Promise<{ result: types.PrintReceipt; output: Omit<types.PrintReceiptOutput, 'receipt'> }>", module, StringComparison.Ordinal);
    }
}
