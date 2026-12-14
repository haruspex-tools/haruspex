using System.Text.Json;
using Haruspex.Cli;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// A procedure's function runs number 1, whatever other numbers its group holds
/// (docs/decisions/0213-only-number-1-of-a-numbered-procedure-is-read.md).
/// </summary>
public partial class MssqlFunctionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_function_of_a_procedure_with_a_number_2_gives_number_1_s_rows(bool valibot)
    {
        string[] procedures =
        [
            "CREATE PROCEDURE outlet.count_kites @least int AS SELECT @least AS one;",
            "CREATE PROCEDURE outlet.count_kites;2 @colour nvarchar(20) AS SELECT @colour AS two;",
            "ALTER PROCEDURE outlet.count_kites;2 @colour nvarchar(20) AS SELECT @colour AS changed;",
            "CREATE PROCEDURE outlet.calls_1 AS EXEC outlet.count_kites;1 5;",
        ];
        using var folder = new TempDirectory();
        for (var i = 0; i < procedures.Length; i++)
            folder.File($"p{i}.sql", procedures[i]);
        var project = SqlProject.Load(folder.Path);
        var module = project.Infer(project.Procedures).Expected();

        // Number 2 is passed over with a warning at each of its definitions, and number 1 is typed.
        Assert.Equal(["p1.sql:1:1 HAR1025", "p2.sql:1:1 HAR1025"], project.Diagnostics.Select(d => $"{d.At} {d.Code}"));
        var responses = await GeneratedFunctions.RunAsync(
            server,
            module,
            [Schema, .. procedures],
            [new("by name", "countKites", Params(("least", 3))), new("by number 1", "calls1")],
            TestContext.Current.CancellationToken,
            valibot: valibot);

        Assert.Equal(["""[{"one":3}]""", """[{"one":5}]"""], responses.Select(r => r.Error?.ToString() ?? JsonSerializer.Serialize(r.Value)));
    }
}
