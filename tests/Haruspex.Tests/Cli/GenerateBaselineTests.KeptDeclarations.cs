using Haruspex.Cli;
using Haruspex.Ir;

namespace Haruspex.Tests.Cli;

/// <summary>
/// A declaration of results the release infers, which HAR4202 asks to remove, in a combined run: where the baseline can't list its
/// results without it, removing it would leave the combined results unlisted, so the warning says to keep it until the baseline
/// lists them. Why: docs/decisions/0073-generate-with-a-baseline-writes-types-that-hold-against-both-databases.md.
/// </summary>
public partial class GenerateBaselineTests
{
    /// <summary>The release's declaration, which agrees with what the release infers of <c>shop.get_order</c>.</summary>
    private const string DeclaredOrderId = """, "procedures": { "shop.get_order": { "results": { "rowset": { "type": "object", "properties": { "order_id": { "type": "integer" } }, "required": ["order_id"] } }, "why": "It returns the order's id." } } }""";

    /// <summary>The release's <c>shop.get_order</c>, which returns the order's id alone.</summary>
    private const string GetOrderId = "CREATE PROCEDURE shop.get_order @order_id int AS\nSELECT o.order_id FROM shop.orders AS o WHERE o.order_id = @order_id;";

    /// <summary>The deployed <c>shop.get_order</c>, which returns the order's id by dynamic SQL.</summary>
    private const string GetOrderIdDynamically = "CREATE PROCEDURE shop.get_order @order_id int AS\nEXEC (N'SELECT order_id FROM shop.orders;');";

    /// <summary>The head of HAR4202 at the declaration, as a plain run says it.</summary>
    private const string Agrees = "haruspex.json:1:127: warning HAR4202: procedures[\"shop.get_order\"]: the declared results agree with the inference, which already infers the results of shop.get_order.";

    [Fact]
    public void A_declaration_a_source_baseline_needs_to_list_its_results_is_kept()
    {
        // Case D: the release lists the results the config file declares, and the deployed database runs dynamic SQL. The source
        // baseline is read with the declaration, which lists its results, so removing it would leave the combined results
        // unlisted: HAR4202 says to keep it until the baseline lists them.
        using var folder = Project(GetOrderIdDynamically, GetOrderId);
        folder.File("haruspex.json", Config[..^1] + DeclaredOrderId);

        var (exitCode, output, error) = Run(folder, "generate", "--baseline", "release/db");

        Assert.Equal(0, exitCode);
        Assert.Equal(
            $"{Agrees} Keep the declaration while the baseline release/db needs it: its result sets can't be listed, and it is read with the config file, whose declaration lists them. Remove it once the baseline moves on to a release whose results can be listed.\n",
            error);
        Assert.StartsWith("haruspex: 1 procedure, no unknowns.", output, StringComparison.Ordinal);

        // check reads the baseline by the same rules (decision 0068).
        Assert.StartsWith($"{Agrees} Keep the declaration", Run(folder, "check", "--baseline", "release/db").Error, StringComparison.Ordinal);

        // A plain run asks for the declaration to go, as before.
        Assert.Equal($"{Agrees} Remove the declaration.\n", Run(folder, "generate").Error);
    }

    [Fact]
    public void A_declaration_an_ir_baseline_can_t_take_is_kept_for_its_source()
    {
        // Case D against an IR file written without the declaration: it isn't applied there, so the combined results can't be
        // listed (HAR6048), and HAR4202 says the declaration lists them once the baseline is given as its source.
        using var folder = Project(GetOrderIdDynamically, GetOrderId);
        Assert.Equal(0, Run(folder, "generate", "release/db", "--out", "release").ExitCode);
        folder.File("haruspex.json", Config[..^1] + DeclaredOrderId);

        var (exitCode, output, error) = Run(folder, "generate", "--baseline", "release/haruspex.ir.json");

        Assert.Equal(0, exitCode);
        Assert.Equal(
            $"{Agrees} Keep the declaration while the baseline's result sets can't be listed: the baseline release/haruspex.ir.json is an IR file, to which the config file isn't applied, but given as its source (a .dacpac, a .sqlproj or a folder), it is read with the declaration, which lists them. Remove it once the baseline moves on to a release whose results can be listed.\n"
            + "db/procedures.sql:1:1: warning HAR6048: shop.get_order results: its result sets can't be listed, since the baseline's can't (dynamic-sql at procedures.sql:2:1: EXEC (N'SELECT order_id FROM shop.orders;') runs dynamic SQL, a string built when the procedure runs, so its result sets are not known), so the combined function hands over every result set as it arrives, unchecked. They are known once the baseline lists them.\n",
            error);
        Assert.Contains("  1  unknown in the baseline only, as the warnings say\n", output, StringComparison.Ordinal);
        Assert.DoesNotContain("only a declaration can give", output, StringComparison.Ordinal);
        EachCountedUnknownIsNamedOnce(folder, output, error);
    }

    [Fact]
    public void A_declaration_an_ir_baseline_was_written_with_is_still_asked_to_go()
    {
        // Case D against an IR file written from the deployed database with the declaration: it lists its results already, and
        // nothing reads the config file into it again, so the release's declaration lists nothing either database needs.
        using var folder = Project(GetOrderIdDynamically, GetOrderId);
        folder.File("haruspex.json", Config[..^1] + DeclaredOrderId);
        Assert.Equal(0, Run(folder, "generate", "release/db", "--out", "release").ExitCode);
        Assert.NotNull(IrJsonReader.Read(File.ReadAllText(Path.Combine(folder.Path, "release", HaruspexCli.IrFileName))).Objects.Single(o => o.Id == "shop.get_order").Results);

        var (exitCode, _, error) = Run(folder, "generate", "--baseline", "release/haruspex.ir.json");

        Assert.Equal(0, exitCode);
        Assert.Equal($"{Agrees} Remove the declaration.\n", error);
    }

    [Theory]
    [InlineData("release/db")]
    [InlineData("release/haruspex.ir.json")]
    public void A_declaration_neither_database_needs_is_still_asked_to_go(string baseline)
    {
        // Both databases list the results, so the declaration lists nothing either needs, and removing it is right.
        using var folder = Project(GetOrderId, GetOrderId);
        Assert.Equal(0, Run(folder, "generate", "release/db", "--out", "release").ExitCode);
        folder.File("haruspex.json", Config[..^1] + DeclaredOrderId);

        var (exitCode, _, error) = Run(folder, "generate", "--baseline", baseline);

        Assert.Equal(0, exitCode);
        Assert.Equal($"{Agrees} Remove the declaration.\n", error);
    }
}
