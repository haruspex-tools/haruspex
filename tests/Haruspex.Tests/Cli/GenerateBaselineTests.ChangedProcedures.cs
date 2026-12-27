using Haruspex.Cli;
using Haruspex.Ir;

namespace Haruspex.Tests.Cli;

/// <summary>
/// A procedure that a script changes after its <c>CREATE</c> in the baseline, in the release or in both, and a query file passed to a function
/// changed so. The procedure's parameters have no type then (docs/decisions/0261-a-changed-procedure-s-parameters-have-no-type.md).
/// </summary>
public partial class GenerateBaselineTests
{
    private const string Shelve = "CREATE PROCEDURE shop.shelve @label nvarchar(20), @rows shop.ids READONLY, @seen datetime2(0) = NULL OUTPUT AS\nSET NOCOUNT ON;";
    private const string Ids = "CREATE TYPE shop.ids AS TABLE (id int NOT NULL);\nGO\n";
    private const string Changed = "ALTER PROCEDURE shop.shelve @label nvarchar(3), @rows shop.ids READONLY, @seen datetime2(0) = NULL OUTPUT AS\nSET NOCOUNT ON;";

    /// <summary>What was run of a project whose baseline or release has the script that changes it: the exit code, what was warned of, and the folder.</summary>
    private static (int ExitCode, string[] Said) ChangedIn(TempDirectory folder, bool baseline, bool release, string script, params string[] args)
    {
        if (baseline)
            folder.File("release/db/zz_changes.sql", script);
        if (release)
            folder.File("db/zz_changes.sql", script);
        var (exitCode, _, error) = Run(folder, [.. args, "--baseline", "release/db"]);
        return (exitCode, [.. error.Split('\n').Where(l => l.Contains(" HAR6033: ", StringComparison.Ordinal) || l.Contains(" HAR6048: ", StringComparison.Ordinal) || l.Contains(" HAR520", StringComparison.Ordinal))]);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void A_procedure_a_script_changes_in_either_database_has_its_function_with_parameters_of_no_type(bool baseline, bool release)
    {
        using var folder = Project(Ids + Shelve, Ids + Shelve);

        var (exitCode, said) = ChangedIn(folder, baseline, release, Changed, "generate");

        Assert.Equal(0, exitCode);
        var document = IrJsonReader.Read(Written(folder, HaruspexCli.IrFileName));
        var shelve = Assert.Single(document.Objects);
        Assert.All(shelve.Parameters, p => Assert.Equal((new IrUnknownType(IrUnknownReason.Redefined), null), (p.Type, p.TableType)));
        Assert.Equal([false, true, true], shelve.Parameters.Select(p => p.HasDefault));
        Assert.Equal(["parameters.@label", "parameters.@rows", "parameters.@seen"], document.Unknowns.Where(u => u.Path != "results").Select(u => u.Path));
        Assert.Empty(document.TableTypes);
        Assert.Contains("export async function shelve(", Written(folder, HaruspexCli.MssqlFileName), StringComparison.Ordinal);

        // Changed in both, nothing is lost by combining them, so only what a run without a baseline says is said.
        var changed = said.Where(l => l.Contains("HAR6048: shop.shelve parameters", StringComparison.Ordinal)).ToList();
        Assert.Equal(baseline == release ? 0 : 1, changed.Count);
        if (changed is [var warning])
        {
            Assert.StartsWith("db/procedures.sql:3:1: warning HAR6048: shop.shelve parameters[\"@label\"], parameters[\"@rows\"], parameters[\"@seen\"]: their types aren't known, since a script of "
                + $"{(baseline ? "the baseline's" : "the release's")} changes the procedure after its CREATE (shop.shelve is changed by ALTER PROCEDURE at zz_changes.sql:1:1", warning, StringComparison.Ordinal);
            Assert.EndsWith(baseline
                ? "The release has no such change, so there is nothing to write: this ends once this release is the baseline."
                : "Write the change into the procedure's CREATE.", warning, StringComparison.Ordinal);
        }
    }

    /// <summary>The team that writes the change into the <c>CREATE</c>, as the reason advises, keeps the function while the old release is the baseline.</summary>
    [Fact]
    public void A_change_written_into_the_create_since_the_baseline_leaves_the_procedure_its_function()
    {
        using var folder = Project(Ids + Shelve, Ids + Edit(Changed, "ALTER", "CREATE"));

        var (exitCode, said) = ChangedIn(folder, baseline: true, release: false, Changed, "generate");

        Assert.Equal(0, exitCode);
        Assert.Contains(said, l => l.Contains("warning HAR6048: shop.shelve parameters", StringComparison.Ordinal));
        Assert.Contains("export async function shelve(", Written(folder, HaruspexCli.MssqlFileName), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void A_changed_procedure_with_an_output_parameter_that_has_no_default_has_types_and_no_function(bool baseline, bool release)
    {
        const string Count = "CREATE PROCEDURE shop.count_rows @n int OUTPUT AS\nSET NOCOUNT ON;";
        using var folder = Project(Count, Count);

        var (exitCode, said) = ChangedIn(folder, baseline, release, "ALTER PROCEDURE shop.count_rows @n bigint OUTPUT AS\nSET NOCOUNT ON;", "generate");

        Assert.Equal(0, exitCode);
        Assert.Contains(said, l => l.Contains("warning HAR5206", StringComparison.Ordinal) && l.Contains("ALTER PROCEDURE at zz_changes.sql:1:1", StringComparison.Ordinal)
            && l.EndsWith("Where only a script of the baseline's changes the procedure, there is nothing to write: the type is known once this release is the baseline.", StringComparison.Ordinal));
        Assert.DoesNotContain("function countRows(", Written(folder, HaruspexCli.MssqlFileName), StringComparison.Ordinal);
        Assert.Contains("CountRowsParamsSchema", Written(folder, HaruspexCli.ZodFileName), StringComparison.Ordinal);
    }

    /// <summary>The running application sends what the old type allows, or what no type limits, and neither can be shown to be taken.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Check_still_refuses_a_procedure_a_script_changes_in_one_of_the_two(bool baseline, bool release)
    {
        using var folder = Project(Ids + Shelve, Ids + Shelve);
        Assert.Equal(0, ChangedIn(folder, baseline, release, Changed, "generate").ExitCode);

        var (exitCode, _, error) = Run(folder, "check", "--baseline", "release/db");

        Assert.Equal(1, exitCode);
        Assert.Contains("error HAR6026: shop.shelve parameters[\"@label\"]", error, StringComparison.Ordinal);
    }

    /// <summary>A query's text can't be sent without a type, so one that only one database decides is left out, with what to write.</summary>
    [Theory]
    [InlineData(true, false, "the baseline's")]
    [InlineData(false, true, "the release's")]
    public void A_query_passed_to_a_function_a_script_changes_in_one_of_the_two_is_left_out_until_its_type_is_declared(bool baseline, bool release, string database)
    {
        const string Tall = "CREATE FUNCTION shop.tall(@h nvarchar(20)) RETURNS int AS BEGIN RETURN 1; END;\nGO\n";
        const string Query = "SELECT 1 AS one WHERE shop.tall(@h) = 1;";
        using var folder = Project(Tall + GetOrder, Tall + GetOrder, Edit(Config, "\"out\"", "\"queries\": \"sql\", \"out\""));
        folder.File("sql/is_tall.sql", Query);
        const string Alter = "ALTER FUNCTION shop.tall(@h nvarchar(3)) RETURNS int AS BEGIN RETURN 1; END;";

        var (exitCode, said) = ChangedIn(folder, baseline, release, Alter, "generate");

        Assert.Equal(1, exitCode);
        var error = Assert.Single(said);
        Assert.Contains($"error HAR6033: sql/is_tall.sql parameters[\"@h\"]: its type isn't decided against {database} database: ", error, StringComparison.Ordinal);
        Assert.Contains("ALTER FUNCTION at zz_changes.sql:1:1", error, StringComparison.Ordinal);
        Assert.Contains("Declare it in the file: -- @param @h <type>.", error, StringComparison.Ordinal);
        Assert.Contains("export async function getOrder(", Written(folder, HaruspexCli.MssqlFileName), StringComparison.Ordinal);

        folder.File("sql/is_tall.sql", "-- @param @h nvarchar(3)\n" + Query);
        (exitCode, _, var output) = Run(folder, "generate", "--baseline", "release/db");
        Assert.Equal((0, ""), (exitCode, output));
        Assert.Contains("export async function isTall(", Written(folder, HaruspexCli.MssqlFileName), StringComparison.Ordinal);
    }
}
