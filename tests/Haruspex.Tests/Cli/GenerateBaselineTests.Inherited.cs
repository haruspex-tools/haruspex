using Haruspex.Ir;

namespace Haruspex.Tests.Cli;

/// <summary>
/// A caller whose results the release takes from its callee's declared results, in a combined run: where the deployed callee
/// infers its own, so the deployed caller's results rest on no declaration, the claim the caller inherits isn't true of what the
/// deployed database returns. It is left out of the combined document and said, as the callee's own declaration is.
/// Why: docs/decisions/0073-generate-with-a-baseline-writes-types-that-hold-against-both-databases.md.
/// </summary>
public partial class GenerateBaselineTests
{
    /// <summary>The release's procedures: <c>shop.get_order</c> runs dynamic SQL, and <c>shop.show_order</c> calls it.</summary>
    private const string CallsDynamically = GetOrderDynamically + "\nGO\n" + ShowOrder;

    /// <summary>The deployed procedures: <c>shop.get_order</c> returns the order's channel too, and <c>shop.show_order</c> calls it.</summary>
    private const string CallsWithChannel = GetOrderWithChannel + "\nGO\n" + ShowOrder;

    private const string ShowOrder = "CREATE PROCEDURE shop.show_order @order_id int AS\nEXEC shop.get_order @order_id = @order_id;";

    /// <summary>The release's declaration of <c>shop.get_order</c>'s results, which its callers' results rest on.</summary>
    private const string DeclaredOrder = """, "procedures": { "shop.get_order": { "results": { "rowset": { "type": "object", "properties": { "order_id": { "type": "integer" }, "status": { "type": "string" } }, "required": ["order_id", "status"] } }, "why": "It returns the order's id and status." } } }""";

    /// <summary>A config file that selects the caller alone.</summary>
    private const string CallerAlone = """{ "source": "db", "out": "generated", "emit": ["zod", "mssql", "json-schema"], "schemas": { "shop": { "include": ["show_order"] } } }""";

    /// <summary>A config file that selects both procedures.</summary>
    private const string BothSelected = """{ "source": "db", "out": "generated", "emit": ["zod", "mssql", "json-schema"], "schemas": { "shop": { "include": ["*"] } } }""";

    private const string Inherited = "its results declared through shop.get_order, where the baseline infers its own";

    private const string FromIr = "The baseline release/haruspex.ir.json is an IR file, to which the config file isn't applied: given as its source (a .dacpac, a .sqlproj or a folder), it is read with the config file and takes each claim its procedure can; the others take effect once the baseline moves on to a release that makes them hold.";

    private const string FromSource = "Its procedure can't take them, so they take effect once the baseline moves on to a release that makes them hold.";

    /// <summary>HAR6048 for a procedure's results, at the line its <c>CREATE PROCEDURE</c> is on.</summary>
    private static string Widened(string procedure, int line, string claims, string remedy) =>
        $"db/procedures.sql:{line}:1: warning HAR6048: {procedure} results: the claims declared of its results aren't in effect where the baseline's values are wider ({claims}). {remedy}\n";

    /// <summary>The project, with an IR baseline written from the deployed database by a config file that declares nothing.</summary>
    private static TempDirectory InheritedProject(string selecting)
    {
        var folder = Project(CallsWithChannel, CallsDynamically, selecting);
        Assert.Equal(0, Run(folder, "generate", "release/db", "--out", "release").ExitCode);
        folder.File("haruspex.json", selecting[..^1] + DeclaredOrder);
        return folder;
    }

    /// <summary>The claims the combined IR keeps, as <c>object path setting via</c>.</summary>
    private static string[] Claims(TempDirectory folder) =>
        [.. IrJsonReader.Read(Written(folder, "haruspex.ir.json")).Overrides.Select(o => $"{o.Object} {o.Path} {IrWireNames.Of(o.Setting)} {o.Via}")];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Results_a_caller_inherits_through_a_declaration_are_left_out_where_an_ir_baseline_infers_its_own(bool both)
    {
        // The deployed shop.get_order returns the channel too, so the combined row has it, and "Declared, not
        // inferred (results, through shop.get_order)" would say the declaration lists what the deployed database returns.
        using var folder = InheritedProject(both ? BothSelected : CallerAlone);

        var (exitCode, _, error) = Run(folder, "generate", "--baseline", "release/haruspex.ir.json");

        Assert.Equal(0, exitCode);
        Assert.Equal(
            (both ? Widened("shop.get_order", 1, "its declared results, where the baseline infers its own", FromIr) : "")
            + Widened("shop.show_order", 4, Inherited, FromIr),
            error);
        Assert.Empty(Claims(folder));
        Assert.DoesNotContain("Declared, not inferred", Written(folder, "haruspex.jsonschema.json"), StringComparison.Ordinal);
        Assert.Contains("channel", Written(folder, "haruspex.zod.ts"), StringComparison.Ordinal);

        // check reads the baseline by the same rules (decision 0068), and then says what the release changes for the application
        // built against it (HAR6026).
        Assert.StartsWith(error, Run(folder, "check", "--baseline", "release/haruspex.ir.json").Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Results_a_caller_inherits_through_a_declaration_are_left_out_where_a_source_baseline_infers_its_own()
    {
        // Both selected: the deployed callee, being selected, isn't given the declaration its inference disagrees with, so the
        // deployed caller's results rest on no declaration either.
        using var folder = InheritedProject(BothSelected);

        var (exitCode, _, error) = Run(folder, "generate", "--baseline", "release/db");

        Assert.Equal(0, exitCode);
        Assert.Equal(
            Widened("shop.get_order", 1, "its declared results, where the baseline infers its own", FromSource)
            + Widened("shop.show_order", 4, Inherited, FromSource),
            error);
        Assert.Empty(Claims(folder));
        Assert.DoesNotContain("Declared, not inferred", Written(folder, "haruspex.jsonschema.json"), StringComparison.Ordinal);
        Assert.StartsWith(error, Run(folder, "check", "--baseline", "release/db").Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("release/db")]
    [InlineData("release/haruspex.ir.json")]
    public void Results_a_caller_inherits_through_a_declaration_the_baseline_rests_on_too_are_kept(string baseline)
    {
        // The deployed callee runs dynamic SQL as well, and the IR baseline was written with the declaration: both databases'
        // caller results rest on it, so the claim holds of both and nothing is said.
        using var folder = Project(CallsDynamically, CallsDynamically, CallerAlone[..^1] + DeclaredOrder);
        Assert.Equal(0, Run(folder, "generate", "release/db", "--out", "release").ExitCode);

        var (exitCode, _, error) = Run(folder, "generate", "--baseline", baseline);

        Assert.Equal(0, exitCode);
        Assert.Equal("", error);
        Assert.Equal(["shop.show_order results results shop.get_order"], Claims(folder));
        Assert.Contains("Declared, not inferred (results, through shop.get_order)", Written(folder, "haruspex.jsonschema.json"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_caller_selected_alone_still_stops_a_source_baseline_on_its_callee_s_declaration()
    {
        // Not changed here: the declaration of a callee that isn't selected is checked on the baseline, and the deployed callee
        // infers other results (HAR4201).
        using var folder = InheritedProject(CallerAlone);

        var (exitCode, _, error) = Run(folder, "generate", "--baseline", "release/db");

        Assert.Equal(2, exitCode);
        Assert.Contains("error HAR4201: procedures[\"shop.get_order\"]", error, StringComparison.Ordinal);
    }
}
