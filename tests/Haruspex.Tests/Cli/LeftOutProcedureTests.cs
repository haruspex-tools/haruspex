using System.Globalization;
using Haruspex.Cli;

namespace Haruspex.Tests.Cli;

/// <summary>
/// A procedure whose name means SQL Server's own is left out of the output with a warning, and a config file may name it all the same
/// (docs/decisions/0290-a-name-the-server-keeps-for-itself-is-never-the-project-s.md).
/// </summary>
public class LeftOutProcedureTests
{
    [Theory]
    [InlineData("generate")]
    [InlineData("check")]
    public void A_config_file_that_names_it_is_no_error(string command)
    {
        using var folder = new TempDirectory();
        folder.File("db/who.sql", "CREATE PROCEDURE dbo.sp_who AS EXEC (N'SELECT 1 AS one;');");
        folder.File("db/list_kites.sql", "CREATE PROCEDURE dbo.list_kites AS SELECT 1 AS one;");
        folder.File("haruspex.json", """
            {
                "source": "db", "out": "out", "schemas": { "dbo": { "include": ["*"] } },
                "procedures": { "dbo.sp_who": { "results": [{ "rowset": { "type": "object", "properties": { "one": { "type": "integer" } } } }], "why": "dynamic SQL" } }
            }
            """);

        var (exitCode, errors) = Run(folder, "generate");
        if (command == "check")
            (exitCode, errors) = Run(folder, "check");

        Assert.Equal(0, exitCode);
        Assert.Contains("warning HAR1029: ", errors, StringComparison.Ordinal);
        Assert.DoesNotContain("error HAR", errors, StringComparison.Ordinal);
        Assert.Contains(
            "warning HAR4203: procedures[\"dbo.sp_who\"]: the declared results are not used: dbo.sp_who is a name SQL Server keeps for an object of its own, so no call runs the project's procedure, which is left out. "
            + "What SQL Server's own returns is declared under procedures[\"sys.sp_who\"].", errors, StringComparison.Ordinal);
        Assert.DoesNotContain("sp_who", File.ReadAllText(Path.Combine(folder.Path, "out", "haruspex.zod.ts")), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"collation\": \"SQL_Latin1_General_CP1_CI_AS\",", "so dbo.SP_WHO can't be run. It has no schemas and no function.", false)]
    [InlineData("\"collation\": \"Latin1_General_100_CS_AS\", \"catalogCollation\": \"DATABASE_DEFAULT\",", null, true)]
    [InlineData("\"collation\": \"Latin1_General_100_CS_AS\",", "Its parameters and results have no type.", true)]
    [InlineData("", "Its parameters and results have no type.", true)]
    public void The_warning_goes_by_the_collation_the_config_file_gives(string collation, string? said, bool isKept)
    {
        using var folder = new TempDirectory();
        folder.File("db/who.sql", "CREATE PROCEDURE dbo.SP_WHO @kite int AS SELECT 1 AS one;");
        folder.File("haruspex.json", $$"""{ "source": "db", "out": "out", {{collation}} "schemas": { "dbo": { "include": ["*"] } } }""");

        var (_, errors) = Run(folder, "generate");

        if (said is null)
            Assert.DoesNotContain("HAR1029", errors, StringComparison.Ordinal);
        else
            Assert.Contains(said, errors, StringComparison.Ordinal);
        Assert.Equal(isKept, File.ReadAllText(Path.Combine(folder.Path, "out", "haruspex.ir.json")).Contains("dbo.SP_WHO", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("dbo.sysfiles", "What SQL Server's own returns", false)]
    [InlineData("dbo.sp_who", "What SQL Server's own returns", true)]
    public void Results_are_declared_under_sys_only_for_a_procedure_of_the_servers(string name, string said, bool isSaid)
    {
        using var folder = new TempDirectory();
        folder.File("db/p.sql", $"CREATE PROCEDURE {name} AS SELECT 1 AS one;\nGO\nCREATE PROCEDURE dbo.list_kites AS EXEC dbo.sp_who;");
        folder.File("haruspex.json", $$"""
            {
                "source": "db", "out": "out", "schemas": { "dbo": { "include": ["*"] } },
                "procedures": { "{{name}}": { "results": "none", "why": "it is so" }, "sys.sp_who": { "results": "none", "why": "it is so" } }
            }
            """);

        var (_, errors) = Run(folder, "generate");

        Assert.Contains($"HAR4203: procedures[\"{name}\"]", errors, StringComparison.Ordinal);
        Assert.Equal(isSaid, errors.Contains(said, StringComparison.Ordinal));

        // The advice holds: the entry it names is used.
        if (isSaid)
            Assert.DoesNotContain("HAR4203: procedures[\"sys.sp_who\"]", errors, StringComparison.Ordinal);
    }

    private static (int ExitCode, string Errors) Run(TempDirectory folder, string command)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var exitCode = HaruspexCli.Run([command], output, error, folder.Path);
        return (exitCode, error.ToString());
    }
}
