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

    public static TheoryData<string, string> ContentChanges => new()
    {
        { PlaceLines, Edit(PlaceLines, "'$.sku'", "'strict $.sku'") },
        { PlaceLines, Edit(PlaceLines, "varchar(20)", "varchar(10)") },
        { PlaceLines, Edit(PlaceLines, "smallint", "tinyint") },
        { PlaceLines, Edit(PlaceLines, ", qty smallint '$.qty'", "").Replace("sku, qty FROM", "sku FROM", StringComparison.Ordinal) },
        { SetMode, Edit(SetMode, "JSON_QUERY", "JSON_VALUE") },
        { "CREATE PROCEDURE shop.set_mode @options nvarchar(max) AS\nSELECT @options AS options;", Edit(SetMode, "JSON_QUERY(@options, '$.limits')", "JSON_VALUE(@options, 'strict $.mode')") },
    };

    [Theory]
    [MemberData(nameof(ContentChanges))]
    public void A_procedure_whose_json_content_changed_is_kept_with_a_string_that_takes_both(string released, string now)
    {
        KeptAsString(released, now);
        KeptAsString(now, released);
    }

    private static void KeptAsString(string released, string now)
    {
        using var folder = Project(released, now);

        var (exitCode, output, error) = Run(folder, "generate", "--baseline", "release/db");

        Assert.Equal(0, exitCode);
        Assert.DoesNotContain("HAR6033", error, StringComparison.Ordinal);
        // JSON_QUERY of the parameter's JSON is of unknown shape, and a variable of a declared type keeps its type but may be null
        // for it, which is counted where it reaches (docs/decisions/0223-an-unknown-is-counted-where-a-claim-in-the-output-rests-on-it.md).
        var unknowns = released.Contains("JSON_QUERY", StringComparison.Ordinal) || now.Contains("JSON_QUERY", StringComparison.Ordinal) ? "1 unknown" : "no unknowns";
        Assert.StartsWith($"haruspex: 1 procedure, {unknowns}.", output, StringComparison.Ordinal);
        var parameter = Assert.Single(Assert.Single(IrJsonReader.Read(Written(folder, HaruspexCli.IrFileName)).Objects).Parameters);
        Assert.Null(parameter.JsonContent);
    }
}
