using Haruspex.Cli;
using Haruspex.Ir;

namespace Haruspex.Tests.Cli;

/// <summary>
/// A config file written for the release, with entries the deployed database's procedure can't take: a source baseline is read
/// with it and leaves each such entry out (<c>HaruspexConfig.AppliedToBaseline</c>), and an IR baseline was written without it.
/// Either way the run goes on, and nothing is dropped without a word: each entry's claim is kept where it holds of both databases,
/// and is otherwise said to be out of effect (HAR6048), or its procedure to be in the release only (HAR6035).
/// Why: docs/decisions/0073-generate-with-a-baseline-writes-types-that-hold-against-both-databases.md.
/// </summary>
public partial class GenerateBaselineTests
{
    private const string GetOrderWithChannel = "CREATE PROCEDURE shop.get_order @order_id int AS\nSELECT o.order_id, o.status, o.channel FROM shop.orders AS o WHERE o.order_id = @order_id;";

    private const string GetOrderOfOldShape = "CREATE PROCEDURE shop.get_order @order_id int AS\nSELECT o.order_id FROM shop.orders AS o WHERE o.order_id = @order_id;";

    private const string ChannelNotNull = "\"[].channel\": { \"nullable\": false, \"why\": \"Every order has a channel.\" }";

    private const string ChannelType = "\"[].channel\": { \"type\": \"ChannelSchema\", \"import\": \"@app/channel\", \"why\": \"Channels follow the channel format.\" }";

    private const string StatusExact = "\"[].status\": { \"values\": \"exact\", \"why\": \"Only these statuses are written.\" }";

    /// <summary>Where an entry the baseline can't take is accounted for in the combined run.</summary>
    private enum Accounted
    {
        /// <summary>Its claim is in the combined IR's overrides: it holds of both databases.</summary>
        Kept,

        /// <summary>HAR6048 names it, out of effect.</summary>
        OutOfEffect,

        /// <summary>HAR6035 names its procedure, in the release only.</summary>
        InReleaseOnly,
    }

    /// <summary>
    /// A case: the deployed database's procedures and the release's, the procedure the entry is of and the entry itself, the
    /// claim's path and setting (null for set names), and where it is accounted for with a source baseline and with an IR one.
    /// </summary>
    private sealed record NotTakenCase(
        string Name, string Deployed, string Release, string Procedure, string Entry, string? Path, IrOverrideSetting? Setting,
        Accounted FromSource, Accounted FromIr, bool DeployedChecksStatus = true);

    /// <summary>The cases by name, which a theory runs.</summary>
    public static TheoryData<string> NotTakenCases => [.. NotTaken.Select(c => c.Name)];

    private static NotTakenCase Case(string name) => NotTaken.Single(c => c.Name == name);

    private static readonly NotTakenCase[] NotTaken =
    [
        // The release lists what the deployed database runs as dynamic SQL.
        new("not null, unlisted", GetOrderDynamically, GetOrderWithChannel, "shop.get_order", $$"""{ "paths": { {{ChannelNotNull}} } }""",
            "results[0][].channel", IrOverrideSetting.NotNull, Accounted.OutOfEffect, Accounted.OutOfEffect),
        new("type, unlisted", GetOrderDynamically, GetOrderWithChannel, "shop.get_order", $$"""{ "paths": { {{ChannelType}} } }""",
            "results[0][].channel", IrOverrideSetting.Type, Accounted.OutOfEffect, Accounted.OutOfEffect),
        new("exact values, unlisted", GetOrderDynamically, GetOrderWithChannel, "shop.get_order", $$"""{ "paths": { {{StatusExact}} } }""",
            "results[0][].status", IrOverrideSetting.ExactValues, Accounted.OutOfEffect, Accounted.OutOfEffect),
        new("set names, unlisted", GetOrderDynamically, GetOrderWithChannel, "shop.get_order", """{ "sets": ["order"] }""",
            null, null, Accounted.OutOfEffect, Accounted.OutOfEffect),

        // A key the release adds: the deployed database never sends it.
        new("not null, key added", GetOrder, GetOrderWithChannel, "shop.get_order", $$"""{ "paths": { {{ChannelNotNull}} } }""",
            "results[0][].channel", IrOverrideSetting.NotNull, Accounted.Kept, Accounted.Kept),
        new("type, key added", GetOrder, GetOrderWithChannel, "shop.get_order", $$"""{ "paths": { {{ChannelType}} } }""",
            "results[0][].channel", IrOverrideSetting.Type, Accounted.Kept, Accounted.Kept),

        // A value set the release adds, by a CHECK constraint the deployed table hasn't got.
        new("exact values, set added", GetOrder, GetOrder, "shop.get_order", $$"""{ "paths": { {{StatusExact}} } }""",
            "results[0][].status", IrOverrideSetting.ExactValues, Accounted.OutOfEffect, Accounted.OutOfEffect, DeployedChecksStatus: false),

        // A claim the deployed procedure takes: a source baseline takes it, and an IR file written before it is wider.
        new("not null, taken", GetOrderWithChannel, GetOrderWithChannel, "shop.get_order", $$"""{ "paths": { {{ChannelNotNull}} } }""",
            "results[0][].channel", IrOverrideSetting.NotNull, Accounted.Kept, Accounted.OutOfEffect),

        // A procedure the release adds.
        new("procedure added", GetOrder, GetOrder + "\nGO\n" + ListOrders, "shop.list_orders", """{ "paths": { "[]": { "name": "OrderListed" } } }""",
            null, null, Accounted.InReleaseOnly, Accounted.InReleaseOnly),

        // Results the release declares, which differ from those the deployed procedure lists: its inference stands, and the
        // combined results take it too, so they aren't the declaration's alone.
        new("declared results, other shape", GetOrderOfOldShape, GetOrderDynamically, "shop.get_order",
            """{ "results": { "rowset": { "type": "object", "properties": { "order_id": { "type": "integer" }, "status": { "type": "string" } }, "required": ["order_id", "status"] } }, "why": "It returns the order's id and status." }""",
            "results", IrOverrideSetting.Results, Accounted.OutOfEffect, Accounted.OutOfEffect),
    ];

    /// <summary>The case's project, with its entry in the config file only once <paramref name="withEntry"/>.</summary>
    private static TempDirectory NotTakenProject(NotTakenCase c, bool withEntry = true)
    {
        var folder = Project(c.Deployed, c.Release);
        if (!c.DeployedChecksStatus)
            folder.File("release/db/tables.sql", Edit(Tables, " CHECK (status IN ('open', 'closed'))", ""));
        if (withEntry)
            folder.File("haruspex.json", Config[..^1] + $$""", "procedures": { "{{c.Procedure}}": {{c.Entry}} } }""");
        return folder;
    }

    /// <summary>
    /// Where the case's entry is accounted for in a combined run; null where it is nowhere, or where it is both said to be out of
    /// effect and kept, which would claim what the warning says doesn't hold.
    /// </summary>
    private static Accounted? Where(NotTakenCase c, TempDirectory folder, string error)
    {
        var said = error.Split('\n').Where(line => line.Contains($" {c.Procedure} ", StringComparison.Ordinal) || line.Contains($" {c.Procedure}:", StringComparison.Ordinal)).ToList();
        if (said.Any(line => line.Contains("warning HAR6035:", StringComparison.Ordinal)))
            return Accounted.InReleaseOnly;
        var overrides = IrJsonReader.Read(Written(folder, HaruspexCli.IrFileName)).Overrides;
        var kept = overrides.Any(o => o.Object == c.Procedure && o.Path == c.Path && o.Setting == c.Setting && o.Via is null);
        var named = c.Setting switch
        {
            null => "its set names",
            IrOverrideSetting.NotNull => $"{c.Path} not null",
            IrOverrideSetting.Type => $"{c.Path} of a declared type",
            IrOverrideSetting.ExactValues => $"{c.Path} with exact values",
            _ => "its declared results",
        };
        var outOfEffect = said.Any(line => line.Contains("warning HAR6048:", StringComparison.Ordinal) && line.Contains(named, StringComparison.Ordinal));
        return (outOfEffect, kept) switch
        {
            (true, false) => Accounted.OutOfEffect,
            (false, true) => Accounted.Kept,
            _ => null,
        };
    }

    [Theory]
    [MemberData(nameof(NotTakenCases))]
    public void An_entry_a_source_baseline_can_t_take_is_accounted_for_and_the_run_goes_on(string name)
    {
        var c = Case(name);
        using var folder = NotTakenProject(c);

        var (exitCode, _, error) = Run(folder, "generate", "--baseline", "release/db");

        Assert.True(exitCode == 0, error);
        Assert.Equal(c.FromSource, Where(c, folder, error));
    }

    [Theory]
    [MemberData(nameof(NotTakenCases))]
    public void An_entry_an_ir_baseline_was_written_without_is_accounted_for(string name)
    {
        var c = Case(name);
        using var folder = NotTakenProject(c, withEntry: false);
        Assert.Equal(0, Run(folder, "generate", "release/db", "--out", "release").ExitCode);
        folder.File("haruspex.json", Config[..^1] + $$""", "procedures": { "{{c.Procedure}}": {{c.Entry}} } }""");

        var (exitCode, _, error) = Run(folder, "generate", "--baseline", "release/haruspex.ir.json");

        Assert.True(exitCode == 0, error);
        Assert.Equal(c.FromIr, Where(c, folder, error));
    }

    [Theory]
    [MemberData(nameof(NotTakenCases))]
    public void An_entry_its_own_procedure_can_t_take_still_stops_a_plain_run_of_the_deployed_database(string name)
    {
        var c = Case(name);
        // The deployed database generated on its own, with the release's config file: the entry is an error there, as ever, unless
        // the deployed procedure takes it.
        using var folder = NotTakenProject(c);

        var (exitCode, _, error) = Run(folder, "generate", "release/db", "--out", "release");

        if (c.Name == "not null, taken")
            Assert.Equal(0, exitCode);
        else
            Assert.True(exitCode == 2 && error.Contains(": error HAR4", StringComparison.Ordinal), $"{exitCode}: {error}");
    }

    [Fact]
    public void A_claim_a_source_baseline_s_procedure_can_t_take_is_said_to_wait_for_the_release()
    {
        using var folder = NotTakenProject(Case("exact values, set added"));

        var (exitCode, _, error) = Run(folder, "generate", "--baseline", "release/db");

        Assert.Equal(0, exitCode);
        Assert.Equal(
            "db/procedures.sql:1:1: warning HAR6048: shop.get_order results: the claims declared of its results aren't in effect where the baseline's values are wider (results[0][].status with exact values, where the baseline's aren't known to be exact). Its procedure can't take them, so they take effect once the baseline moves on to a release that makes them hold.\n",
            error);
    }

    [Fact]
    public void A_claim_an_ir_baseline_was_written_without_is_said_with_its_source_as_the_remedy()
    {
        var c = Case("not null, taken");
        using var folder = NotTakenProject(c, withEntry: false);
        Assert.Equal(0, Run(folder, "generate", "release/db", "--out", "release").ExitCode);
        folder.File("haruspex.json", Config[..^1] + $$""", "procedures": { "{{c.Procedure}}": {{c.Entry}} } }""");

        var (exitCode, _, error) = Run(folder, "generate", "--baseline", "release/haruspex.ir.json");

        Assert.Equal(0, exitCode);
        Assert.Equal(
            "db/procedures.sql:1:1: warning HAR6048: shop.get_order results: the claims declared of its results aren't in effect where the baseline's values are wider (results[0][].channel not null, where the baseline's may be null). The baseline release/haruspex.ir.json is an IR file, to which the config file isn't applied: given as its source (a .dacpac, a .sqlproj or a folder), it is read with the config file and takes each claim its procedure can; the others take effect once the baseline moves on to a release that makes them hold.\n",
            error);
    }

    [Theory]
    [MemberData(nameof(NotTakenCases))]
    public void Check_with_the_baseline_reads_it_by_the_same_rules_and_agrees_with_generate(string name)
    {
        var c = Case(name);
        // Decision 0068: check judges the same baseline generate combines with, read the same way.
        using var folder = NotTakenProject(c);
        var (generated, _, said) = Run(folder, "generate", "--baseline", "release/db");
        Assert.Equal(0, generated);

        var (exitCode, _, error) = Run(folder, "check", "--baseline", "release/db");

        Assert.DoesNotContain(": error HAR41", error, StringComparison.Ordinal);
        Assert.DoesNotContain(": error HAR42", error, StringComparison.Ordinal);
        Assert.Equal(
            said.Split('\n').Where(l => l.Contains("HAR6048", StringComparison.Ordinal) || l.Contains("HAR6035", StringComparison.Ordinal)),
            error.Split('\n').Where(l => l.Contains("HAR6048", StringComparison.Ordinal) || l.Contains("HAR6035", StringComparison.Ordinal)));
        Assert.True(exitCode is 0 or 1, $"{exitCode}: {error}");
    }
}
