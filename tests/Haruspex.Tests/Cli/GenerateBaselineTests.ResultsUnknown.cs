namespace Haruspex.Tests.Cli;

/// <summary>
/// <c>check --baseline</c> where the combined results can't be listed (HAR6016): its remedy is one that works for the baseline
/// given. A declaration in the config file lists a source baseline's results, which is read with it, but does nothing for an IR
/// baseline, which isn't; and where the declaration is already there, asking for it asks for what exists.
/// Why: docs/decisions/0073-generate-with-a-baseline-writes-types-that-hold-against-both-databases.md.
/// </summary>
public partial class GenerateBaselineTests
{
    private const string NotCombined = "db/procedures.sql:1:1: error HAR6016: shop.get_order: its result sets are unknown, since the baseline's can't be listed. The check passes a selected procedure only when they are known or declared.";

    private const string Otherwise = " Or leave the procedure out of the selection; otherwise they are known once the baseline moves on to a release whose results can be listed.";

    /// <summary>The one HAR6016 line <c>check</c> says, whole.</summary>
    private static string ResultsUnknownSaid(TempDirectory folder, string baseline)
    {
        var (exitCode, _, error) = Run(folder, "check", "--baseline", baseline);
        Assert.Equal(1, exitCode);
        return Assert.Single(error.Split('\n'), l => l.Contains("HAR6016", StringComparison.Ordinal));
    }

    [Fact]
    public void Results_only_a_source_baseline_can_t_list_are_to_be_declared_since_it_is_read_with_the_declaration()
    {
        // Case A: the release lists the results, the deployed procedure runs dynamic SQL, and nothing is declared.
        using var folder = Project(GetOrderDynamically, GetOrder);

        Assert.Equal(
            NotCombined + " Declare them in haruspex.json under procedures[\"shop.get_order\"].results, as \"none\" or a JSON Schema: the baseline release/db is read with the config file, whose declaration lists them." + Otherwise,
            ResultsUnknownSaid(folder, "release/db"));
    }

    [Fact]
    public void Results_only_the_baseline_can_t_list_since_they_differ_by_the_path_are_not_to_be_declared()
    {
        const string Looping = "CREATE PROCEDURE shop.get_order @order_id int AS\nWHILE @order_id < 2\nBEGIN\n    SELECT @order_id AS order_id;\n    SET @order_id += 1;\nEND;";
        using var folder = Project(Looping, GetOrder);

        Assert.Equal(
            NotCombined.Replace("known or declared", "known", StringComparison.Ordinal) + Otherwise.Replace(" Or leave", " To pass it, leave", StringComparison.Ordinal),
            ResultsUnknownSaid(folder, "release/db"));
    }

    [Fact]
    public void Results_only_an_ir_baseline_can_t_list_are_listed_by_a_declaration_only_once_it_is_given_as_its_source()
    {
        // Case A against an IR file: the config file isn't applied to it, so a declaration does nothing there.
        using var folder = Project(GetOrderDynamically, GetOrder);
        Assert.Equal(0, Run(folder, "generate", "release/db", "--out", "release").ExitCode);

        Assert.Equal(
            NotCombined + " The baseline release/haruspex.ir.json is an IR file, to which the config file isn't applied: given as its source (a .dacpac, a .sqlproj or a folder), it is read with the config file, where a declaration under procedures[\"shop.get_order\"].results lists them." + Otherwise,
            ResultsUnknownSaid(folder, "release/haruspex.ir.json"));
    }

    [Fact]
    public void Results_only_the_baseline_s_database_refuses_are_never_to_be_declared()
    {
        // The deployed procedure can't be created as written, so declared results would be of a call that fails.
        const string Before = "CREATE PROCEDURE shop.get_order @order_id int AS\nDECLARE @n int;\nSET @n = GETDATE();\nSELECT @n AS n;";
        const string After = "CREATE PROCEDURE shop.get_order @order_id int AS\nDECLARE @n int;\nSET @n = DAY(GETDATE());\nSELECT @n AS n;";
        using var folder = Project(Before, After);
        Assert.Equal(0, Run(folder, "generate", "release/db", "--out", "release").ExitCode);

        foreach (var baseline in new[] { "release/db", "release/haruspex.ir.json" })
        {
            Assert.Equal(
                "db/procedures.sql:1:1: error HAR6016: shop.get_order: its result sets are unknown, since the baseline's can't be listed: its database refuses the SQL they come from, or may, when that is created or when it runs. "
                + "To pass the check, leave the procedure out of the selection; otherwise they are known once the baseline moves on to a release whose results can be listed. "
                + $"In the baseline {baseline}: shop.get_order: SET @n = GETDATE() converts datetime to int implicitly, which SQL Server refuses (error 257), so the procedure cannot be created; convert the value to int with CAST or CONVERT.",
                ResultsUnknownSaid(folder, baseline));
        }
    }

    [Fact]
    public void A_declaration_already_there_isn_t_asked_for_again_where_an_ir_baseline_can_t_take_it()
    {
        // Case D against an IR file written without the declaration: it is there, and only the baseline's source would take it.
        using var folder = Project(GetOrderIdDynamically, GetOrderId);
        Assert.Equal(0, Run(folder, "generate", "release/db", "--out", "release").ExitCode);
        folder.File("haruspex.json", Config[..^1] + DeclaredOrderId);

        var said = ResultsUnknownSaid(folder, "release/haruspex.ir.json");

        Assert.Equal(
            NotCombined + " The baseline release/haruspex.ir.json is an IR file, to which the config file isn't applied: given as its source (a .dacpac, a .sqlproj or a folder), it is read with the declaration in haruspex.json, which lists them." + Otherwise,
            said);
    }

    [Fact]
    public void A_declaration_a_source_baseline_takes_leaves_nothing_unknown_to_check()
    {
        // Case D against the source: it is read with the declaration, which lists its results, so the combined results are listed.
        using var folder = Project(GetOrderIdDynamically, GetOrderId);
        folder.File("haruspex.json", Config[..^1] + DeclaredOrderId);
        Assert.Equal(0, Run(folder, "generate", "--baseline", "release/db").ExitCode);

        Assert.DoesNotContain("HAR6016", Run(folder, "check", "--baseline", "release/db").Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Results_neither_database_lists_are_to_be_declared_and_an_ir_baseline_given_as_its_source()
    {
        // The release can't list them either: declaring them lists the release's, and a source baseline's, but not an IR file's.
        using var folder = Project(GetOrderDynamically, GetOrderDynamically);
        Assert.Equal(0, Run(folder, "generate", "release/db", "--out", "release").ExitCode);
        const string Plain = "db/procedures.sql:1:1: error HAR6016: shop.get_order: its result sets are unknown: EXEC (N'SELECT order_id, status FROM shop.orders;') runs dynamic SQL, a string built when the procedure runs, so its result sets are not known. (procedures.sql:2:1) The check passes a selected procedure only when they are known or declared. Declare them in haruspex.json under procedures[\"shop.get_order\"].results, as \"none\" or a JSON Schema, or leave the procedure out of the selection.";

        Assert.Equal(Plain, ResultsUnknownSaid(folder, "release/db"));
        Assert.Equal(
            Plain + " The baseline release/haruspex.ir.json is an IR file, to which the config file isn't applied, so its result sets stay unknown until it is given as its source (a .dacpac, a .sqlproj or a folder), which is read with the declaration, or moves on to a release whose results can be listed.",
            ResultsUnknownSaid(folder, "release/haruspex.ir.json"));

        // A plain check says what it always has.
        Assert.Equal(0, Run(folder, "generate").ExitCode);
        Assert.Equal(Plain, Assert.Single(Run(folder, "check").Error.Split('\n'), l => l.Contains("HAR6016", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_callee_s_declaration_already_there_is_named_where_an_ir_baseline_can_t_take_it()
    {
        // The release's caller lists its results through its callee's declared results; the IR baseline was written without the
        // declaration, so neither lists them there. Given as its source, the baseline is read with the callee's declaration.
        using var folder = Project(CallsDynamically, CallsDynamically, CallerAlone);
        Assert.Equal(0, Run(folder, "generate", "release/db", "--out", "release").ExitCode);
        folder.File("haruspex.json", CallerAlone[..^1] + DeclaredOrder);

        Assert.Equal(
            NotCombined.Replace("procedures.sql:1:1", "procedures.sql:4:1", StringComparison.Ordinal).Replace("shop.get_order:", "shop.show_order:", StringComparison.Ordinal)
                + " The baseline release/haruspex.ir.json is an IR file, to which the config file isn't applied: given as its source (a .dacpac, a .sqlproj or a folder), it is read with the declaration in haruspex.json of shop.get_order's results, which lists them." + Otherwise,
            ResultsUnknownSaid(folder, "release/haruspex.ir.json"));
    }
}
