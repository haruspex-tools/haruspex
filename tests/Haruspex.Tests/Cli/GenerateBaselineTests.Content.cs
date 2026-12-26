using Haruspex.Cli;
using Haruspex.Ir;

namespace Haruspex.Tests.Cli;

/// <summary>
/// A JSON parameter's content that changed, which <c>check --baseline</c> refuses or warns of
/// (docs/decisions/0185-a-baseline-s-json-content-is-judged-by-a-witness.md): <c>generate --baseline</c> doesn't judge content,
/// so it keeps the procedure, whose combined parameter takes both sides' content as a string (0181), as it did before.
/// </summary>
public partial class GenerateBaselineTests
{
    private const string PlaceLines = "CREATE PROCEDURE shop.place_lines @lines nvarchar(max) AS\nSELECT sku, qty FROM OPENJSON(@lines) WITH (sku varchar(20) '$.sku', qty smallint '$.qty');";

    private const string SetMode = "CREATE PROCEDURE shop.set_mode @options nvarchar(max) AS\nDECLARE @limits nvarchar(max) = JSON_QUERY(@options, '$.limits'); SELECT @limits AS limits;";

    /// <summary>
    /// The released and current procedures, and the unknowns the combined procedure counts. Where either side's
    /// <c>@limits</c> is a JSON_QUERY of the parameter's JSON, it's of unknown shape, and the variable of a declared type keeps
    /// its type but may be null for it, which is counted where it reaches
    /// (docs/decisions/0223-an-unknown-is-counted-where-a-claim-in-the-output-rests-on-it.md).
    /// </summary>
    public static TheoryData<string, string, int> ContentChanges => new()
    {
        { PlaceLines, Edit(PlaceLines, "'$.sku'", "'strict $.sku'"), 0 },
        { PlaceLines, Edit(PlaceLines, "varchar(20)", "varchar(10)"), 0 },
        { PlaceLines, Edit(PlaceLines, "smallint", "tinyint"), 0 },
        { PlaceLines, Edit(PlaceLines, ", qty smallint '$.qty'", "").Replace("sku, qty FROM", "sku FROM", StringComparison.Ordinal), 0 },
        { SetMode, Edit(SetMode, "JSON_QUERY", "JSON_VALUE"), 1 },
        { "CREATE PROCEDURE shop.set_mode @options nvarchar(max) AS\nSELECT @options AS options;", Edit(SetMode, "JSON_QUERY(@options, '$.limits')", "JSON_VALUE(@options, 'strict $.mode')"), 0 },
    };

    [Theory]
    [MemberData(nameof(ContentChanges))]
    public void A_procedure_whose_json_content_changed_is_kept_with_a_string_that_takes_both(string released, string now, int unknowns)
    {
        KeptAsString(released, now, unknowns);
        KeptAsString(now, released, unknowns);
    }

    private static void KeptAsString(string released, string now, int unknowns)
    {
        using var folder = Project(released, now);

        var (exitCode, output, error) = Run(folder, "generate", "--baseline", "release/db");

        Assert.Equal(0, exitCode);
        Assert.DoesNotContain("HAR6033", error, StringComparison.Ordinal);
        Assert.StartsWith($"haruspex: 1 procedure, {unknowns switch { 0 => "no unknowns", 1 => "1 unknown", _ => $"{unknowns} unknowns" }}.", output, StringComparison.Ordinal);
        var parameter = Assert.Single(Assert.Single(IrJsonReader.Read(Written(folder, HaruspexCli.IrFileName)).Objects).Parameters);
        Assert.Null(parameter.JsonContent);
    }

    /// <summary>A procedure that only moved down its file keeps the type of its JSON, rather than a string.</summary>
    [Fact]
    public void A_procedure_that_moved_down_its_file_keeps_its_json_content()
    {
        using var folder = Project(PlaceLines, "\n\n" + PlaceLines);

        Assert.Equal(0, Run(folder, "generate", "--baseline", "release/db").ExitCode);

        var parameter = Assert.Single(Assert.Single(IrJsonReader.Read(Written(folder, HaruspexCli.IrFileName)).Objects).Parameters);
        Assert.NotNull(parameter.JsonContent);
    }
}
