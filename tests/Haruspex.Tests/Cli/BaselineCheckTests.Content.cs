using Haruspex.Cli;
using Haruspex.Ir;

namespace Haruspex.Tests.Cli;

/// <summary>
/// A JSON parameter's content judged by <c>check --baseline</c> (docs/decisions/0185-a-baseline-s-json-content-is-judged-by-a-witness.md):
/// a change the procedure fails on or loses, for a value the running application may send, is refused with that value; a key
/// no longer read is HAR6049.
/// </summary>
public partial class BaselineCheckTests
{
    private const string PlaceLines = "CREATE PROCEDURE shop.place_lines @lines nvarchar(max) AS\nSELECT sku, qty FROM OPENJSON(@lines) WITH (sku varchar(20) '$.sku', qty smallint '$.qty');";

    private const string NotCovered = " That doesn't cover the type each key of a parameter's JSON is read into, and shop.place_lines may have changed one: see https://haruspex.tools/diagnostics/HAR6049.";

    [Fact]
    public void A_key_a_strict_read_now_requires_is_refused_with_a_value_the_application_may_send()
    {
        using var folder = Released(PlaceLines, Edit(PlaceLines, "'$.sku'", "'strict $.sku'"));

        var (exitCode, output, error) = Run(folder, "check", "--baseline", "release/db");

        Assert.Equal(1, exitCode);
        Assert.Equal(
            "db/procedures.sql:1:1: error HAR6026: shop.place_lines parameters[\"@lines\"]<json>.sku: presence changed from optional to always, and the application may send {\"qty\":0}, which the procedure now fails on: a strict read certain to run requires the key. The application already running, built against the baseline, would fail: ship a change it can take first, and this one once it is redeployed.\n" +
            "db/procedures.sql:1:1: error HAR6026: shop.place_lines parameters[\"@lines\"]<json>[]: became non-null, and the application may send [null], which the procedure now fails on or loses. The application already running, built against the baseline, would fail: ship a change it can take first, and this one once it is redeployed.\n" +
            "db/procedures.sql:1:1: error HAR6026: shop.place_lines parameters[\"@lines\"]<json>[].sku: presence changed from optional to always, and the application may send [{}], which the procedure now fails on: a strict read certain to run requires the key. The application already running, built against the baseline, would fail: ship a change it can take first, and this one once it is redeployed.\n" +
            "haruspex: 3 changes the application already running, built against release/db, would fail on. Ship each in two steps: first a change it can take, then the rest once it is redeployed.\n",
            error);
        Assert.Equal("", output);
    }

    [Fact]
    public void A_key_no_longer_read_is_a_warning_and_the_check_passes()
    {
        using var folder = Released(PlaceLines, Edit(Edit(PlaceLines, ", qty smallint '$.qty'", ""), "sku, qty FROM", "sku, CAST(NULL AS smallint) AS qty FROM"));

        var (exitCode, output, error) = Run(folder, "check", "--baseline", "release/db");

        Assert.Equal(0, exitCode);
        Assert.Equal(
            "db/procedures.sql:1:1: warning HAR6049: shop.place_lines parameters[\"@lines\"]<json>.qty: removed (one of string, number (int16), nullable), and the application may send {\"qty\":0}, and the procedure no longer reads the key, which it sets aside. Nothing fails: the application already running sends it until it is redeployed.\n" +
            "db/procedures.sql:1:1: warning HAR6049: shop.place_lines parameters[\"@lines\"]<json>[].qty: removed (one of string, number (int16), nullable), and the application may send [{\"qty\":0}], and the procedure no longer reads the key, which it sets aside. Nothing fails: the application already running sends it until it is redeployed.\n",
            error);
        Assert.Equal("haruspex: 1 procedure, no unknowns. generated is up to date, and fits the baseline release/db." + NotCovered + "\n", output);
    }

    [Fact]
    public void A_read_relaxed_fits()
    {
        using var folder = Released(Edit(PlaceLines, "'$.sku'", "'strict $.sku'"), PlaceLines);

        var (exitCode, output, error) = Run(folder, "check", "--baseline", "release/db");

        Assert.Equal(0, exitCode);
        Assert.Equal("", error);
        Assert.Equal("haruspex: 1 procedure, no unknowns. generated is up to date, and fits the baseline release/db." + NotCovered + "\n", output);
    }

    /// <summary>
    /// The module <c>generate --baseline</c> wrote, the application's committed IR on the database's side
    /// (docs/decisions/0069-check-with-a-baseline-judges-the-deploy-window.md), as the baseline of the database it was combined
    /// with: its parameter is a string, as the two sides' content differs, which doesn't say the procedure took any text, so the
    /// check warns that it can't decide, and refuses nothing.
    /// </summary>
    [Fact]
    public void A_combined_module_as_the_baseline_of_its_own_database_refuses_nothing_of_its_content()
    {
        using var folder = Released(PlaceLines, Edit(PlaceLines, "'$.sku'", "'strict $.sku'"));

        var (exitCode, output, error) = Run(folder, "check", "--baseline", "generated/haruspex.ir.json", "--fit-only");

        Assert.Equal(0, exitCode);
        Assert.Equal(
            "db/procedures.sql:1:1: warning HAR6049: shop.place_lines parameters[\"@lines\"]<json>: can't be shown either way to take what was sent, and the baseline is an IR file, where a string parameter doesn't say whether its procedure reads it as JSON (a combined document leaves it a string where the two databases read it otherwise), so what the application may send isn't known. It isn't refused: make sure the procedure takes what the application already running sends.\n",
            error);
        Assert.StartsWith("haruspex: 1 procedure, no unknowns. It fits the baseline", output, StringComparison.Ordinal);
    }

    /// <summary>
    /// The IR says a date and a coarser one alike, so the check can't see that the time is now rounded: it says which procedure it can't vouch for, and only where
    /// one may have changed.
    /// </summary>
    [Fact]
    public void A_fit_names_each_procedure_that_reads_json_and_may_have_changed()
    {
        const string Load = "CREATE PROCEDURE shop.place_lines @lines nvarchar(max) AS\nSELECT COUNT(at) AS n FROM OPENJSON(@lines) WITH (at datetime2(7) '$.at');";
        using var changed = Released(Load, Edit(Load, "datetime2(7)", "datetime2(0)"));
        using var same = Released(Load, Load);

        Assert.Equal((0, "haruspex: 1 procedure, no unknowns. generated is up to date, and fits the baseline release/db." + NotCovered + "\n", ""), Run(changed, "check", "--baseline", "release/db"));
        Assert.EndsWith("It fits the baseline release/db." + NotCovered + "\n", Run(changed, "check", "--baseline", "release/db", "--fit-only").Output, StringComparison.Ordinal);
        Assert.Equal((0, "haruspex: 1 procedure, no unknowns. generated is up to date, and fits the baseline release/db.\n", ""), Run(same, "check", "--baseline", "release/db"));
    }

    [Fact]
    public void A_fit_names_no_procedure_whose_parameters_hold_no_json()
    {
        const string Find = "CREATE PROCEDURE shop.find_lines @sku varchar(20) AS\nSELECT @sku AS sku;";
        using var folder = Released(Find, Find + " -- edited");

        Assert.Equal((0, "haruspex: 1 procedure, no unknowns. generated is up to date, and fits the baseline release/db.\n", ""), Run(folder, "check", "--baseline", "release/db"));
    }

    /// <summary>A package gives no hash of its scripts, so whether a procedure read from one changed isn't known, whichever side it is on.</summary>
    [Fact]
    public void A_procedure_that_reads_json_is_named_where_either_side_has_no_hash_of_its_script()
    {
        using var folder = Released(PlaceLines, PlaceLines);
        var hashed = IrJsonReader.Read(File.ReadAllText(Path.Combine(folder.Path, "release", "haruspex.ir.json")));
        var package = hashed with { Source = hashed.Source with { Files = [] } };

        Assert.Empty(BaselineCheck.JsonNotCompared(hashed, hashed));
        Assert.Equal(["shop.place_lines"], BaselineCheck.JsonNotCompared(package, hashed));
        Assert.Equal(["shop.place_lines"], BaselineCheck.JsonNotCompared(hashed, package));
        Assert.Equal(["shop.place_lines"], BaselineCheck.JsonNotCompared(package, package));
    }
}
