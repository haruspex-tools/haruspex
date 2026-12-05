using Haruspex.Cli;
using Haruspex.Ir;

namespace Haruspex.Tests.Cli;

/// <summary>
/// A config file, or a command line, whose patterns name a procedure the release adds: a source baseline is selected by them and
/// takes every pattern it can, and one that matches nothing there isn't an error (<c>HaruspexConfig.AppliedToBaseline</c>). The
/// combination says the added procedure is in the release only (HAR6035). A pattern that matches nothing in the release either is
/// a typo, and the release's own run still refuses it.
/// Why: docs/decisions/0073-generate-with-a-baseline-writes-types-that-hold-against-both-databases.md.
/// </summary>
public partial class GenerateBaselineTests
{
    private const string CrateTables = "CREATE SCHEMA crate;\nGO\nCREATE TABLE crate.boxes (box_id int NOT NULL PRIMARY KEY);";

    private const string ListBoxes = "CREATE PROCEDURE crate.list_boxes AS\nSELECT b.box_id FROM crate.boxes AS b;";

    private const string OldBox = "CREATE PROCEDURE crate.old_box AS\nSELECT b.box_id FROM crate.boxes AS b;";

    private const string ListOrdersOld = "CREATE PROCEDURE shop.list_orders_old AS\nSELECT o.order_id FROM shop.orders AS o;";

    private const string ListOld = "CREATE PROCEDURE shop.list_old AS\nSELECT o.order_id FROM shop.orders AS o;";

    /// <summary>
    /// A case: the code a baseline would raise, the deployed database's procedures and what the release adds to them, the config
    /// file's schema blocks, the command line's <c>--include</c> patterns, and the procedure the release adds that they select.
    /// </summary>
    private sealed record SelectionCase(string Code, string Deployed, string Added, string Schemas, string[] Include, string Procedure);

    /// <summary>The cases by code, which a theory runs.</summary>
    public static TheoryData<string> SelectionCases => [.. Selections.Select(c => c.Code)];

    private static SelectionCase Selection(string code) => Selections.Single(c => c.Code == code);

    private static readonly SelectionCase[] Selections =
    [
        // A schema the release adds.
        new("HAR4001", GetOrder, ListBoxes, """{ "shop": { "include": ["*"] }, "crate": { "include": ["*"], "prefix": "Crate" } }""", [], "crate.list_boxes"),

        // An include naming a procedure the release adds.
        new("HAR4002", GetOrder, ListOrders, """{ "shop": { "include": ["get_order", "list_orders"] } }""", [], "shop.list_orders"),

        // An exclude naming a procedure the release adds and leaves out.
        new("HAR4003", GetOrder, ListOrders + "\nGO\n" + ListOrdersOld, """{ "shop": { "include": ["*"], "exclude": ["list_orders_old"] } }""", [], "shop.list_orders"),

        // A schema whose only deployed procedure is excluded, to which the release adds one.
        new("HAR4004", GetOrder + "\nGO\n" + OldBox, ListBoxes, """{ "shop": { "include": ["*"] }, "crate": { "include": ["*"], "exclude": ["old_*"], "prefix": "Crate" } }""", [], "crate.list_boxes"),

        // An --include naming a procedure the release adds.
        new("HAR4005", GetOrder, ListOrders, """{ "shop": { "include": ["*"] } }""", ["shop.get_order", "shop.list_orders"], "shop.list_orders"),

        // An --include whose only deployed match is excluded, to which the release adds one.
        new("HAR4006", GetOrder + "\nGO\n" + ListOld, ListOrders, """{ "shop": { "include": ["*"], "exclude": ["list_old"] } }""", ["shop.get_order", "shop.list_*"], "shop.list_orders"),
    ];

    /// <summary>The case's project, whose release adds the case's procedures unless <paramref name="typo"/>, where it adds none.</summary>
    private static TempDirectory SelectionProject(SelectionCase c, bool typo = false)
    {
        var config = Config.Replace("""{ "shop": { "include": ["*"] } }""", c.Schemas, StringComparison.Ordinal);
        var folder = Project(c.Deployed, typo ? c.Deployed : c.Deployed + "\nGO\n" + c.Added, config);
        folder.File("release/db/crate.sql", CrateTables);
        folder.File("db/crate.sql", CrateTables);
        return folder;
    }

    private static string[] SelectionArgs(SelectionCase c, params string[] args) => [.. args, .. c.Include.SelectMany(i => new[] { "--include", i })];

    [Theory]
    [MemberData(nameof(SelectionCases))]
    public void A_pattern_naming_a_procedure_the_release_adds_lets_a_source_baseline_go_on_and_the_procedure_is_said_to_be_in_the_release_only(string code)
    {
        var c = Selection(code);
        using var folder = SelectionProject(c);

        var (exitCode, _, error) = Run(folder, SelectionArgs(c, "generate", "--baseline", "release/db"));

        Assert.True(exitCode == 0, error);
        Assert.DoesNotContain(code, error, StringComparison.Ordinal);
        Assert.Contains(error.Split('\n'), line => line.Contains("warning HAR6035:", StringComparison.Ordinal) && line.Contains($" {c.Procedure}", StringComparison.Ordinal));

        // Every other pattern still selects in the baseline: the procedure both have is combined, not said to be in one only.
        Assert.DoesNotContain(error.Split('\n'), line => line.Contains("HAR6035", StringComparison.Ordinal) && line.Contains("shop.get_order", StringComparison.Ordinal));
        Assert.Contains(IrJsonReader.Read(Written(folder, HaruspexCli.IrFileName)).Objects, o => o.Id == "shop.get_order");
    }

    [Theory]
    [MemberData(nameof(SelectionCases))]
    public void A_pattern_that_matches_nothing_in_the_release_either_still_stops_the_run_with_a_baseline(string code)
    {
        var c = Selection(code);
        using var folder = SelectionProject(c, typo: true);

        var (exitCode, _, error) = Run(folder, SelectionArgs(c, "generate", "--baseline", "release/db"));

        Assert.True(exitCode == 2 && error.Contains($"error {code}:", StringComparison.Ordinal), $"{exitCode}: {error}");
    }

    [Theory]
    [MemberData(nameof(SelectionCases))]
    public void A_pattern_naming_a_procedure_the_release_adds_still_stops_a_plain_run_of_the_deployed_database(string code)
    {
        var c = Selection(code);
        using var folder = SelectionProject(c);

        var (exitCode, _, error) = Run(folder, SelectionArgs(c, "generate", "release/db", "--out", "release"));

        Assert.True(exitCode == 2 && error.Contains($"error {code}:", StringComparison.Ordinal), $"{exitCode}: {error}");
    }

    [Theory]
    [MemberData(nameof(SelectionCases))]
    public void Check_selects_the_baseline_by_the_same_rules_and_agrees_with_generate(string code)
    {
        var c = Selection(code);
        using var folder = SelectionProject(c);
        var (generated, _, said) = Run(folder, SelectionArgs(c, "generate", "--baseline", "release/db"));
        Assert.True(generated == 0, said);

        var (exitCode, _, error) = Run(folder, SelectionArgs(c, "check", "--baseline", "release/db"));

        Assert.DoesNotContain(code, error, StringComparison.Ordinal);
        Assert.Equal(
            said.Split('\n').Where(l => l.Contains("HAR6035", StringComparison.Ordinal)),
            error.Split('\n').Where(l => l.Contains("HAR6035", StringComparison.Ordinal)));
        Assert.True(exitCode is 0 or 1, $"{exitCode}: {error}");
    }
}
