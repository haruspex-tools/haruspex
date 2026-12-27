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

    /// <summary>Said where a <c>varchar</c> is sent and the config file gives no collation.</summary>
    private const string NoCollation = " It says nothing of a changed collation, which neither gives: set \"collation\" to have it compared.";

    private const string NotCovered = " That doesn't cover what a procedure does with a value of a parameter's JSON once it is read, and shop.place_lines may have changed that: see https://haruspex.tools/diagnostics/HAR6049.";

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
        Assert.Equal("haruspex: 1 procedure, no unknowns. generated is up to date, and fits the baseline release/db." + NoCollation + "\n", output);
    }

    [Fact]
    public void A_read_relaxed_fits()
    {
        using var folder = Released(Edit(PlaceLines, "'$.sku'", "'strict $.sku'"), PlaceLines);

        var (exitCode, output, error) = Run(folder, "check", "--baseline", "release/db");

        Assert.Equal(0, exitCode);
        Assert.Equal("", error);
        Assert.Equal("haruspex: 1 procedure, no unknowns. generated is up to date, and fits the baseline release/db." + NoCollation + "\n", output);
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
    /// What a procedure does with the value <c>JSON_VALUE</c> gives isn't in the IR, so the check can't see that it is now rounded: it says which procedure it can't
    /// vouch for, and only where one may have changed.
    /// </summary>
    [Fact]
    public void A_fit_names_each_procedure_that_reads_json_and_may_have_changed()
    {
        const string Load = "CREATE PROCEDURE shop.place_lines @lines nvarchar(max) AS\nSELECT CAST(JSON_VALUE(@lines, '$.at') AS datetime2(7)) AS at;";
        using var changed = Released(Load, Edit(Load, "datetime2(7)", "datetime2(0)"));
        using var same = Released(Load, Load);

        Assert.Equal((0, "haruspex: 1 procedure, no unknowns. generated is up to date, and fits the baseline release/db." + NotCovered + "\n", ""), Run(changed, "check", "--baseline", "release/db"));
        Assert.EndsWith("It fits the baseline release/db." + NotCovered + "\n", Run(changed, "check", "--baseline", "release/db", "--fit-only").Output, StringComparison.Ordinal);
        Assert.Equal((0, "haruspex: 1 procedure, no unknowns. generated is up to date, and fits the baseline release/db.\n", ""), Run(same, "check", "--baseline", "release/db"));
    }

    [Fact]
    public void A_key_read_into_a_coarser_date_is_refused_with_a_time_it_rounds()
    {
        const string Load = "CREATE PROCEDURE shop.place_lines @lines nvarchar(max) AS\nSELECT COUNT(at) AS n FROM OPENJSON(@lines) WITH (at datetime2(7) '$.at');";
        using var folder = Released(Load, Edit(Load, "datetime2(7)", "datetime2(0)"));

        var (exitCode, _, error) = Run(folder, "check", "--baseline", "release/db");

        Assert.Equal(1, exitCode);
        Assert.Contains("error HAR6026: shop.place_lines parameters[\"@lines\"]<json>.at: is read as datetime2(0) by a WITH column (certain to run), and was read as datetime2(7) by a WITH column (certain to run), and the application may send {\"at\":\"2024-01-31T10:20:30.1234567\"}, which the procedure now fails on or loses.", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, null, 0, "")]
    [InlineData("Latin1_General_CI_AS", "Latin1_General_CI_AS", 0, "")]
    [InlineData("Latin1_General_CI_AS", null, 0, "warning HAR6049: source.collation: changed from Latin1_General_CI_AS to one not known, and it holds the char or varchar text the application sends to 1 procedure (shop.find_lines): it isn't known that it keeps every character the other kept. It isn't refused: make sure the database keeps what the application already running sends.\n")]
    [InlineData("Latin1_General_CI_AS", "Japanese_CI_AS", 1, "error HAR6026: source.collation: changed from Latin1_General_CI_AS to Japanese_CI_AS, and it holds the char or varchar text the application sends to 1 procedure (shop.find_lines): its code page is another, so a character outside it is changed without an error. The application already running,")]
    public void The_database_s_collation_is_judged_once_against_the_baseline_s(string? was, string? now, int exit, string says)
    {
        const string Find = "CREATE PROCEDURE shop.find_lines @sku varchar(max) AS\nSELECT @sku AS sku;";
        static string In(string? collation) => collation is null ? Config : Edit(Config, "\"source\"", $"\"collation\": \"{collation}\", \"source\"");
        using var folder = Released(Find, Find, In(was));
        folder.File("haruspex.json", In(now));

        var (exitCode, output, error) = Run(folder, "check", "--baseline", "release/haruspex.ir.json", "--fit-only");

        Assert.Equal(exit, exitCode);
        Assert.Contains(says, error, StringComparison.Ordinal);
        Assert.Equal(says.Length == 0, error.Length == 0);
        Assert.Equal(was is null && now is null, output.Contains(NoCollation, StringComparison.Ordinal));
    }

    [Fact]
    public void A_fit_names_no_procedure_whose_parameters_hold_no_json()
    {
        const string Find = "CREATE PROCEDURE shop.find_lines @sku varchar(20) AS\nSELECT @sku AS sku;";
        using var folder = Released(Find, Find + " -- edited");

        Assert.Equal((0, "haruspex: 1 procedure, no unknowns. generated is up to date, and fits the baseline release/db." + NoCollation + "\n", ""), Run(folder, "check", "--baseline", "release/db"));
    }

    /// <summary>A package gives no hash of its scripts, so whether a procedure read from one changed isn't known, whichever side it is on.</summary>
    [Fact]
    public void A_procedure_that_reads_json_is_named_where_either_side_has_no_hash_of_its_script()
    {
        using var folder = Released(PlaceLines, PlaceLines);
        var hashed = IrJsonReader.Read(File.ReadAllText(Path.Combine(folder.Path, "release", "haruspex.ir.json")));
        var package = hashed with { Source = hashed.Source with { Files = [] } };

        Assert.Empty(BaselineCheck.JsonNotCompared(hashed, hashed, judged: false));
        Assert.Equal(["shop.place_lines"], BaselineCheck.JsonNotCompared(package, hashed, judged: false));
        Assert.Equal(["shop.place_lines"], BaselineCheck.JsonNotCompared(hashed, package, judged: false));
        Assert.Equal(["shop.place_lines"], BaselineCheck.JsonNotCompared(package, package, judged: false));

        // Read by columns alone, whose types check compares.
        Assert.Empty(BaselineCheck.JsonNotCompared(package, package, judged: true));
    }
}
