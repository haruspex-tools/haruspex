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
    [InlineData(true, false, "The release has no such change, so there is nothing to write or to ship first: this ends once this release is the baseline.")]
    [InlineData(false, true, "Write the change into the procedure's CREATE, and the type is compared with the baseline's.")]
    [InlineData(true, true, "Write the change into the procedure's CREATE, and this ends once that release is the baseline.")]
    public void Check_still_refuses_a_procedure_a_script_changes_and_says_what_ends_it(bool baseline, bool release, string says)
    {
        using var folder = Project(Ids + Shelve, Ids + Shelve);
        Assert.Equal(0, ChangedIn(folder, baseline, release, Changed, "generate").ExitCode);

        var (exitCode, _, error) = Run(folder, "check", "--baseline", "release/db");

        Assert.Equal(1, exitCode);
        string[] refused = [.. error.Split('\n').Where(l => l.Contains("error HAR6026: shop.shelve parameters", StringComparison.Ordinal))];
        Assert.Equal(["@label", "@rows", "@seen"], refused.Select(l => l.Split('"')[1]));
        Assert.All(refused, line =>
        {
            Assert.Contains(says, line, StringComparison.Ordinal);
            Assert.Equal(baseline && release ? 2 : 1, line.Split("shop.shelve is changed by ALTER PROCEDURE at zz_changes.sql:1:1").Length - 1);
        });

        // The results the release no longer lists are a change of their own.
        Assert.Equal(release && !baseline, error.Contains("haruspex: 1 change the application already running", StringComparison.Ordinal));
        Assert.Equal(release && !baseline, error.Contains("Ship each in two steps", StringComparison.Ordinal));
    }

    /// <summary>A parameter the release takes away is a change of its own, whatever the baseline's script does.</summary>
    [Fact]
    public void Check_says_to_ship_in_two_steps_a_parameter_gone_from_a_procedure_only_the_baseline_changes()
    {
        const string Two = "CREATE PROCEDURE shop.note_order @id int, @note nvarchar(20) AS\nSET NOCOUNT ON;";
        using var folder = Project(Two, Edit(Two, ", @note nvarchar(20)", ""));
        folder.File("release/db/zz_changes.sql", Edit(Two, "CREATE", "ALTER"));

        var (_, _, error) = Run(folder, "check", "--baseline", "release/db");

        Assert.Contains(error.Split('\n'), l => l.Contains("error HAR6026: shop.note_order parameters[\"@note\"]", StringComparison.Ordinal) && l.Contains("ship a change it can take first", StringComparison.Ordinal));
        Assert.Contains("haruspex: 1 change the application already running", error, StringComparison.Ordinal);
    }

    /// <summary>Such a type isn't known with or without the change, so combining the two loses nothing.</summary>
    [Theory]
    [InlineData("@c cursor VARYING OUTPUT", true)]
    [InlineData("@c cursor VARYING OUTPUT", false)]
    [InlineData("@c geography OUTPUT", true)]
    [InlineData("@c geography OUTPUT", false)]
    [InlineData("@c sql_variant = NULL OUTPUT", true)]
    [InlineData("@c sql_variant = NULL OUTPUT", false)]
    public void An_output_parameter_of_a_type_not_known_either_way_is_combined_where_one_of_the_two_changes_the_procedure(string parameter, bool baseline)
    {
        var create = $"CREATE PROCEDURE shop.hand_over {parameter} AS\nSET NOCOUNT ON;";
        using var folder = Project(create, create);

        var (exitCode, said) = ChangedIn(folder, baseline, !baseline, Edit(create, "CREATE", "ALTER"), "generate");

        Assert.Equal(0, exitCode);
        Assert.DoesNotContain(said, l => l.Contains("HAR6033", StringComparison.Ordinal));
        Assert.IsType<IrUnknownType>(Assert.Single(Assert.Single(IrJsonReader.Read(Written(folder, HaruspexCli.IrFileName)).Objects).Parameters).Type);
    }

    private const string Tall = "CREATE FUNCTION shop.tall(@h nvarchar(20)) RETURNS int AS BEGIN RETURN 1; END;\nGO\n";
    private const string TallChanged = "ALTER FUNCTION shop.tall(@h nvarchar(3)) RETURNS int AS BEGIN RETURN 1; END;";
    private const string IsTall = "SELECT 1 AS one WHERE shop.tall(@h) = 1;";

    /// <summary>A project with a procedure, a query passed to the function, and one that isn't.</summary>
    private static TempDirectory Queries(string emit)
    {
        var folder = Project(Tall + GetOrder, Tall + GetOrder, Edit(Edit(Config, "\"out\"", "\"queries\": \"sql\", \"out\""), "[\"zod\", \"mssql\"]", emit));
        folder.File("sql/is_tall.sql", IsTall);
        folder.File("sql/count_orders.sql", "SELECT COUNT(*) AS orders FROM shop.orders;");
        return folder;
    }

    /// <summary>A query's text can't be sent without a type, so one that only one database decides is left out, with what to write.</summary>
    [Theory]
    [InlineData(true, false, "the baseline's")]
    [InlineData(false, true, "the release's")]
    public void A_query_passed_to_a_function_a_script_changes_in_one_of_the_two_is_left_out_until_its_type_is_declared(bool baseline, bool release, string database)
    {
        using var folder = Queries("[\"zod\", \"mssql\"]");

        var (exitCode, said) = ChangedIn(folder, baseline, release, TallChanged, "generate");

        Assert.Equal(1, exitCode);
        var error = Assert.Single(said);
        Assert.Contains($"error HAR6033: sql/is_tall.sql parameters[\"@h\"]: its type isn't decided against {database} database: ", error, StringComparison.Ordinal);
        Assert.Contains("ALTER FUNCTION at zz_changes.sql:1:1", error, StringComparison.Ordinal);
        Assert.Contains("Declare it in the file: -- @param @h <type>.", error, StringComparison.Ordinal);
        var left = Written(folder, HaruspexCli.MssqlFileName);
        Assert.Contains("export async function getOrder(", left, StringComparison.Ordinal);
        Assert.Contains("export async function countOrders(", left, StringComparison.Ordinal);
        Assert.DoesNotContain("function isTall(", left, StringComparison.Ordinal);

        folder.File("sql/is_tall.sql", "-- @param @h nvarchar(3)\n" + IsTall);
        (exitCode, _, var output) = Run(folder, "generate", "--baseline", "release/db");
        Assert.Equal((0, ""), (exitCode, output));
        var query = Assert.Single(IrJsonReader.Read(Written(folder, HaruspexCli.IrFileName)).Objects, o => o.Id == "sql/is_tall.sql");
        Assert.Equal("nvarchar(3)", Assert.IsType<IrScalar>(Assert.Single(query.Parameters).Type).Sql);
        Assert.Contains("export async function isTall(", Written(folder, HaruspexCli.MssqlFileName), StringComparison.Ordinal);
    }

    /// <summary>Nor is it combined as unknown where no function sends it, so that what a module holds doesn't turn on what else is written.</summary>
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void A_query_passed_to_a_function_a_script_changes_in_one_of_the_two_is_left_out_without_the_functions_too(bool baseline, bool release)
    {
        using var folder = Queries("[\"zod\"]");

        var (exitCode, said) = ChangedIn(folder, baseline, release, TallChanged, "generate");

        Assert.Equal(1, exitCode);
        Assert.Contains("error HAR6033: sql/is_tall.sql", Assert.Single(said), StringComparison.Ordinal);
        Assert.Contains("CountOrdersSchema", Written(folder, HaruspexCli.ZodFileName), StringComparison.Ordinal);
        Assert.DoesNotContain("IsTall", Written(folder, HaruspexCli.ZodFileName), StringComparison.Ordinal);
    }

    /// <summary>Changed in both, neither decides the type, and the run is as it is without a baseline: the schemas are written, and the functions aren't.</summary>
    [Fact]
    public void A_query_passed_to_a_function_a_script_changes_in_both_is_as_it_is_without_a_baseline()
    {
        using var schemas = Queries("[\"zod\"]");
        var (exitCode, said) = ChangedIn(schemas, baseline: true, release: true, TallChanged, "generate");
        Assert.Equal(0, exitCode);
        Assert.Empty(said);
        var query = Assert.Single(IrJsonReader.Read(Written(schemas, HaruspexCli.IrFileName)).Objects, o => o.Id == "sql/is_tall.sql");
        Assert.Equal(new IrUnknownType(IrUnknownReason.UndecidedParameter), Assert.Single(query.Parameters).Type);

        using var functions = Queries("[\"zod\", \"mssql\"]");
        (exitCode, said) = ChangedIn(functions, baseline: true, release: true, TallChanged, "generate");
        Assert.Equal(2, exitCode);
        Assert.Contains("error HAR5202: ", Assert.Single(said), StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(functions.Path, "generated")));

        functions.File("sql/is_tall.sql", "-- @param @h nvarchar(3)\n" + IsTall);
        Assert.Equal(0, Run(functions, "generate", "--baseline", "release/db").ExitCode);
        Assert.Contains("export async function isTall(", Written(functions, HaruspexCli.MssqlFileName), StringComparison.Ordinal);
    }
}
