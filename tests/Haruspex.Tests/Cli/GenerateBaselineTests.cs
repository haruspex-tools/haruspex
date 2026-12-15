using System.Text.Json.Nodes;
using Haruspex.Cli;
using Haruspex.Ir;

namespace Haruspex.Tests.Cli;

/// <summary>
/// <c>haruspex generate --baseline</c> (<see cref="CombinedTypes"/>): types that work against the database before the change is
/// deployed (the baseline, kept in <c>release/db</c>) and after it (the source, <c>db</c>). The combining rules are
/// <c>IrCombinationTests</c>'; here, what the command writes and says, and how <c>check</c> agrees with it.
/// </summary>
public partial class GenerateBaselineTests
{
    private const string Tables = """
        CREATE TABLE shop.orders (
            order_id int NOT NULL PRIMARY KEY,
            status varchar(10) NOT NULL CHECK (status IN ('open', 'closed')),
            channel varchar(10) NULL);
        """;

    private const string GetOrder = "CREATE PROCEDURE shop.get_order @order_id int AS\nSELECT o.order_id, o.status FROM shop.orders AS o WHERE o.order_id = @order_id;";

    private const string ListOrders = "CREATE PROCEDURE shop.list_orders AS\nSELECT o.order_id FROM shop.orders AS o;";

    private const string Config = """{ "source": "db", "out": "generated", "emit": ["zod", "mssql"], "schemas": { "shop": { "include": ["*"] } } }""";

    /// <summary>A project released as <paramref name="released"/> (in <c>release/db</c>), and now <paramref name="now"/> (in <c>db</c>).</summary>
    private static TempDirectory Project(string released, string now, string config = Config, string tablesNow = Tables)
    {
        var folder = new TempDirectory();
        folder.File("haruspex.json", config);
        folder.File("release/db/tables.sql", Tables);
        folder.File("release/db/procedures.sql", released);
        folder.File("db/tables.sql", tablesNow);
        folder.File("db/procedures.sql", now);
        return folder;
    }

    private static (int ExitCode, string Output, string Error) Run(TempDirectory folder, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = HaruspexCli.Run(args, output, error, folder.Path, FixedBuild.Terminal);
        return (exitCode, CliOutput.Shown(output.ToString(), folder.Path), CliOutput.Shown(error.ToString(), folder.Path));
    }

    private static string Written(TempDirectory folder, string file) => File.ReadAllText(Path.Combine(folder.Path, "generated", file));

    private static string Edit(string text, string from, string to)
    {
        Assert.Contains(from, text, StringComparison.Ordinal);
        return text.Replace(from, to, StringComparison.Ordinal);
    }

    [Fact]
    public void The_module_is_written_from_the_combined_document_which_names_its_baseline()
    {
        // The example: channel only in the new database, and a status the new database allows.
        using var folder = Project(GetOrder, Edit(GetOrder, "o.status FROM", "o.status, o.channel FROM"), tablesNow: Edit(Tables, "('open', 'closed')", "('open', 'closed', 'held')"));

        var (exitCode, output, error) = Run(folder, "generate", "--baseline", "release/db");

        Assert.Equal(0, exitCode);
        Assert.Equal("", error);
        Assert.StartsWith("haruspex: 1 procedure, no unknowns. Wrote generated/haruspex.ir.json, generated/haruspex.zod.ts and generated/haruspex.mssql.ts. Its types work against the baseline release/db too.\n", output, StringComparison.Ordinal);
        var document = IrJsonReader.Read(Written(folder, HaruspexCli.IrFileName));
        // The baseline, inferred again from its source by the build that runs, holds that build's claims, as the document's own does.
        Assert.Equal(new IrSource("tsql") { Path = "release/db", Files = document.Source.Baseline!.Files, WrittenBy = FixedBuild.Terminal.Build }, document.Source.Baseline);
        Assert.Equal("db", document.Source.Path);
        Assert.Equal(FixedBuild.Terminal.Build, document.Source.WrittenBy);
        Assert.Equal(["procedures.sql", "tables.sql"], document.Source.Baseline.Files.Keys.Order(StringComparer.Ordinal));
        var zod = Written(folder, HaruspexCli.ZodFileName);
        Assert.Contains("channel: z.string().max(10).nullable().optional()", zod, StringComparison.Ordinal);
        Assert.Contains("One of \"open\", \"closed\", \"held\", as the database compares strings.", zod, StringComparison.Ordinal);
        Assert.Contains("// Combined with a baseline: results accept what either database returns, and parameters take only what both accept.", Written(folder, HaruspexCli.MssqlFileName), StringComparison.Ordinal);
    }

    [Fact]
    public void Without_a_baseline_the_module_is_what_it_was()
    {
        using var folder = Project(GetOrder, GetOrder);

        Assert.Equal(0, Run(folder, "generate").ExitCode);

        Assert.StartsWith($"{{\n  \"irVersion\": \"{IrDocument.ResetVersion}\",\n", Written(folder, HaruspexCli.IrFileName), StringComparison.Ordinal);
        Assert.DoesNotContain("baseline", Written(folder, HaruspexCli.IrFileName), StringComparison.Ordinal);
        Assert.DoesNotContain("Combined", Written(folder, HaruspexCli.ZodFileName), StringComparison.Ordinal);
    }

    [Fact]
    public void A_change_that_can_t_be_bridged_fails_the_run_at_its_procedure_and_the_module_is_written_for_the_rest()
    {
        var released = GetOrder + "\nGO\n" + ListOrders;
        using var folder = Project(released, Edit(released, "@order_id int AS", "@order_id int, @channel varchar(10) AS"));

        var (exitCode, _, error) = Run(folder, "generate", "--baseline", "release/db");

        Assert.Equal(1, exitCode);
        Assert.Equal(
            "db/procedures.sql:1:1: error HAR6033: shop.get_order parameters[\"@channel\"]: gained the required parameter @channel, which the baseline's procedure doesn't take: give it a default first, or ship the change in two releases. Until then the module leaves out its function and types, since none works against both databases.\n"
            + "haruspex: 1 change no one function bridges, each procedure left out of the module written. Ship each in two releases.\n",
            error);
        var functions = Written(folder, HaruspexCli.MssqlFileName);
        Assert.Contains("export async function listOrders(", functions, StringComparison.Ordinal);
        Assert.DoesNotContain("getOrder", functions, StringComparison.Ordinal);
        Assert.DoesNotContain("shop.get_order", Written(folder, HaruspexCli.IrFileName), StringComparison.Ordinal);
    }

    [Fact]
    public void A_key_one_baseline_branch_sends_as_null_and_another_leaves_out_has_a_baseline_side_that_may_leave_it_out()
    {
        // One branch of the baseline sends a null channel, the other leaves the key out. The second is gone, so the first's type
        // takes both: the baseline side says optional, and the IR is labelled 0.47. Before 0.47 the procedure was left out (HAR6046).
        const string Released = """
            CREATE PROCEDURE shop.get_order @mode int AS
            IF @mode = 1 SELECT o.order_id, o.channel FROM shop.orders AS o FOR JSON PATH
            ELSE IF @mode = 2 SELECT o.order_id, o.channel FROM shop.orders AS o FOR JSON PATH, INCLUDE_NULL_VALUES
            ELSE SELECT o.status FROM shop.orders AS o FOR JSON PATH;
            """;
        const string Now = """
            CREATE PROCEDURE shop.get_order @mode int AS
            IF @mode = 1 SELECT o.order_id, o.channel FROM shop.orders AS o FOR JSON PATH
            ELSE SELECT o.status FROM shop.orders AS o FOR JSON PATH;
            """;
        using var folder = Project(Released + "\nGO\n" + ListOrders, Now + "\nGO\n" + ListOrders);

        var (exitCode, _, error) = Run(folder, "generate", "--baseline", "release/db");

        Assert.Equal("", error);
        Assert.Equal(0, exitCode);
        var ir = IrJsonReader.Read(Written(folder, HaruspexCli.IrFileName));
        Assert.Equal("0.47", ir.Version);
        var channel = ir.Types["GetOrderRow"].Fields.Single(f => f.Name == "channel");
        var both = Assert.IsType<IrBothSides>(channel.Sides);
        Assert.Equal((IrPresence.Optional, IrPresence.OmittedWhenNull), (both.Baseline.Presence, both.Candidate.Presence));
        Assert.Contains("export async function getOrder(", Written(folder, HaruspexCli.MssqlFileName), StringComparison.Ordinal);
    }

    [Fact]
    public void A_key_one_database_s_declared_json_requires_and_the_other_s_leaves_optional_has_a_side_that_may_leave_it_out()
    {
        // The column's JSON is declared in each database's own SQL (decision 0141): the baseline's schema requires gift, and the
        // candidate's doesn't, so the candidate's own field is optional (0.28) and its side says so (0.47). On main the procedure
        // was left out (HAR6046), and before that the run stopped (HAR6045).
        const string Table = """
            CREATE TABLE shop.orders (order_id int NOT NULL PRIMARY KEY, options nvarchar(max) NULL);
            GO
            EXECUTE sp_addextendedproperty @name = N'haruspex.jsonSchema', @value = N'schemas/{0}.schema.json', @level0type = N'SCHEMA', @level0name = N'shop', @level1type = N'TABLE', @level1name = N'orders', @level2type = N'COLUMN', @level2name = N'options';
            """;
        const string Schema = """
            { "type": "object", "properties": { "speed": { "enum": ["standard", "express"] }, "gift": { "type": "boolean" } }, "required": [{0}], "additionalProperties": false }
            """;
        const string Feed = "CREATE PROCEDURE shop.order_feed AS\nSELECT o.order_id, json_query(o.options) AS options FROM shop.orders AS o FOR JSON PATH;";
        using var folder = new TempDirectory();
        folder.File("haruspex.json", Config);
        folder.File("schemas/before.schema.json", Schema.Replace("{0}", "\"speed\", \"gift\"", StringComparison.Ordinal));
        folder.File("schemas/after.schema.json", Schema.Replace("{0}", "\"speed\"", StringComparison.Ordinal));
        folder.File("release/db/tables.sql", Table.Replace("{0}", "before", StringComparison.Ordinal));
        folder.File("release/db/procedures.sql", Feed);
        folder.File("db/tables.sql", Table.Replace("{0}", "after", StringComparison.Ordinal));
        folder.File("db/procedures.sql", Feed);

        var (exitCode, _, error) = Run(folder, "generate", "--baseline", "release/db");

        Assert.Equal("", error);
        Assert.Equal(0, exitCode);
        var ir = IrJsonReader.Read(Written(folder, HaruspexCli.IrFileName));
        Assert.Equal("0.47", ir.Version);
        var gift = ir.Types.Values.SelectMany(t => t.Fields).Single(f => f.Name == "gift");
        Assert.Equal(IrPresence.Optional, gift.Presence);
        Assert.False(gift.Nullable);
        var both = Assert.IsType<IrBothSides>(gift.Sides);
        Assert.Equal((IrPresence.Always, IrPresence.Optional), (both.Baseline.Presence, both.Candidate.Presence));
        Assert.Equal((0, 0), (both.Baseline.NullableBecause.Count, both.Candidate.NullableBecause.Count));
        var speed = ir.Types.Values.SelectMany(t => t.Fields).Single(f => f.Name == "speed");
        Assert.Equal(IrPresence.Always, speed.Presence);
        Assert.Null(speed.Sides);
        Assert.Contains("export async function orderFeed(", Written(folder, HaruspexCli.MssqlFileName), StringComparison.Ordinal);
    }

    [Fact]
    public void A_key_null_for_an_unusable_key_in_one_database_s_side_alone_labels_the_document_0_49()
    {
        // The new database adds a decrypted value, which FOR JSON leaves out when it is null, so the combined key is optional and
        // never null: the reason a key may not be usable (decision 0193) is in the candidate's side alone. The document was once
        // labelled 0.46, which lacks that reason, so the run stopped on its own schema (HAR6045).
        const string Cards = "CREATE TABLE shop.cards (card_id int NOT NULL PRIMARY KEY, secret varbinary(200) NOT NULL);";
        const string GetCards = "CREATE PROCEDURE shop.get_cards AS\nSELECT c.card_id FROM shop.cards AS c FOR JSON PATH;";
        using var folder = Project(GetCards, Edit(GetCards, "c.card_id FROM", "c.card_id, CONVERT(nvarchar(40), DECRYPTBYKEY(c.secret)) AS pin FROM"));
        folder.File("release/db/cards.sql", Cards);
        folder.File("db/cards.sql", Cards);

        var (exitCode, _, error) = Run(folder, "generate", "--baseline", "release/db");

        Assert.Equal("", error);
        Assert.Equal(0, exitCode);
        var text = Written(folder, HaruspexCli.IrFileName);
        Assert.Contains("\"irVersion\": \"0.49\"", text, StringComparison.Ordinal);
        var pin = IrJsonReader.Read(text).Types["GetCardsRow"].Fields.Single(f => f.Name == "pin");
        Assert.Equal((IrPresence.Optional, false), (pin.Presence, pin.Nullable));
        var side = Assert.IsType<IrCandidateOnly>(pin.Sides).Candidate;
        Assert.Contains(side.NullableBecause, r => r.Rule == IrNullRule.KeyUnusable);
        Assert.Equal(0, Run(folder, "check", "--baseline", "release/db").ExitCode);
    }

    [Fact]
    public void Check_with_the_same_baseline_finds_the_combined_module_up_to_date_and_fails_on_what_can_t_be_bridged()
    {
        using var folder = Project(GetOrder, Edit(GetOrder, "o.status FROM", "o.status, o.channel FROM"));
        Assert.Equal(0, Run(folder, "generate", "--baseline", "release/db").ExitCode);

        Assert.Equal(0, Run(folder, "check", "--baseline", "release/db").ExitCode);
        Assert.Equal(1, Run(folder, "check").ExitCode);

        folder.File("db/procedures.sql", Edit(GetOrder, "@order_id int AS", "@order_id int, @channel varchar(10) AS"));
        var (exitCode, _, error) = Run(folder, "check", "--baseline", "release/db");
        Assert.Equal(1, exitCode);
        Assert.Contains("error HAR6033: shop.get_order parameters[\"@channel\"]: gained the required parameter @channel", error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_fold_only_a_table_type_s_column_names_survives_a_baseline_and_check_agrees()
    {
        // An identity column leaves the type without a row type, so the column's set is the only one that names its fold.
        const string Crates = "CREATE TYPE shop.crate_list AS TABLE (serial int IDENTITY(1, 1) PRIMARY KEY, state varchar(10) COLLATE Latin1_General_100_CI_AS NOT NULL CHECK (state IN ('open', 'held', 'closed')));";
        const string CountCrates = "CREATE PROCEDURE shop.count_crates @crates shop.crate_list READONLY AS\nSELECT count(*) AS crates FROM @crates;";
        using var folder = Project(GetOrder + "\nGO\n" + CountCrates, GetOrder + "\nGO\n" + CountCrates);
        folder.File("release/db/types.sql", Crates);
        folder.File("db/types.sql", Crates);

        Assert.Equal(0, Run(folder, "generate", "--baseline", "release/db").ExitCode);
        var (exitCode, _, error) = Run(folder, "check", "--baseline", "release/db");

        Assert.Equal("", error);
        Assert.Equal(0, exitCode);
        Assert.Contains("\"Latin1_General_100_CI_AS.codepage\": {", Written(folder, HaruspexCli.IrFileName), StringComparison.Ordinal);
    }

    [Fact]
    public void A_result_under_a_fold_the_baseline_ir_holds_otherwise_is_written_without_its_set_and_the_run_succeeds()
    {
        // The baseline's IR holds the fold with one class taken out, under the same name, as another version of haruspex may
        // observe the collation. The result accepts what either database returns, so it drops the set rather than failing the run.
        var collated = Edit(Tables, "status varchar(10) NOT NULL", "status varchar(10) COLLATE Latin1_General_100_CI_AS NOT NULL");
        using var folder = Project(GetOrder, GetOrder, tablesNow: collated);
        folder.File("release/db/tables.sql", collated);
        Assert.Equal(0, Run(folder, "generate", "release/db", "--out", "release").ExitCode);
        var released = JsonNode.Parse(File.ReadAllText(Path.Combine(folder.Path, "release", HaruspexCli.IrFileName)))!;
        foreach (var (_, fold) in released["folds"]!.AsObject())
            Assert.True(fold!["classes"]!.AsObject().Remove("R"));
        folder.File("release/haruspex.ir.json", released.ToJsonString());

        var (exitCode, _, error) = Run(folder, "generate", "--baseline", "release/haruspex.ir.json");

        Assert.Equal("", error);
        Assert.Equal(0, exitCode);
        var document = IrJsonReader.Read(Written(folder, HaruspexCli.IrFileName));
        var order = document.Objects.Single(o => o.Id == "shop.get_order");
        var row = (IrRef)((IrArray)order.Results![0].Type).Items;
        Assert.Null(((IrScalar)document.Types[row.Name].Fields.Single(f => f.Name == "status").Type).Facets?.Values);
    }

    [Fact]
    public void The_config_file_s_baseline_is_used_by_generate_and_the_command_line_s_wins()
    {
        using var folder = Project(GetOrder, Edit(GetOrder, "o.status FROM", "o.status, o.channel FROM"), config: Edit(Config, "\"out\"", "\"baseline\": \"release/db\", \"out\""));

        Assert.Equal(0, Run(folder, "generate").ExitCode);
        Assert.Contains("channel: z.string().max(10).nullable().optional()", Written(folder, HaruspexCli.ZodFileName), StringComparison.Ordinal);

        Assert.Equal(0, Run(folder, "generate", "--baseline", "db").ExitCode);
        Assert.Contains("channel: z.string().max(10).nullable(),", Written(folder, HaruspexCli.ZodFileName), StringComparison.Ordinal);
    }

    [Fact]
    public void A_possible_rename_and_a_procedure_in_one_database_are_warnings_and_a_return_shape_that_changes_too()
    {
        using var folder = Project(
            GetOrder + "\nGO\n" + ListOrders,
            Edit(GetOrder, "o.status FROM", "o.status AS state FROM") + "\nSELECT count(*) AS orders FROM shop.orders;");

        var (exitCode, _, error) = Run(folder, "generate", "--baseline", "release/db");

        Assert.Equal(0, exitCode);
        Assert.Contains("warning HAR6034: shop.get_order results[0][]: status went and state appeared; if it was renamed, read both until the baseline moves on.", error, StringComparison.Ordinal);
        Assert.Contains("warning HAR6035: shop.list_orders: the candidate's database doesn't have it, so the application can't call it once the change is deployed", error, StringComparison.Ordinal);
        Assert.Contains("warning HAR6028: shop.get_order: its function now returns { result1, result2 } where it returned the result itself", error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_combined_ir_is_refused_as_the_database_to_combine_with_but_not_by_a_fit_alone()
    {
        using var folder = Project(GetOrder, Edit(GetOrder, "o.status FROM", "o.status, o.channel FROM"));
        Assert.Equal(0, Run(folder, "generate", "--baseline", "release/db").ExitCode);
        folder.File("release/haruspex.ir.json", Written(folder, HaruspexCli.IrFileName));

        var (exitCode, _, error) = Run(folder, "generate", "--baseline", "release/haruspex.ir.json");

        Assert.Equal(1, exitCode);
        Assert.StartsWith("haruspex: error HAR6036: the baseline release/haruspex.ir.json is a combined IR", error, StringComparison.Ordinal);
        Assert.Equal(0, Run(folder, "check", "--baseline", "release/haruspex.ir.json", "--fit-only").ExitCode);
    }

    [Theory]
    [InlineData(2, 3)]
    [InlineData(3, 2)]
    public void Named_sets_a_change_adds_to_or_takes_from_are_read_from_a_source_baseline_without_stopping_the_run(int released, int now)
    {
        // The config file names the source's sets; read as a baseline, a list of another length names what the baseline returns.
        static string Procedure(int sets) => "CREATE PROCEDURE shop.get_sheet AS\n" + string.Join("\n", Enumerable.Range(1, sets).Select(i => $"SELECT CAST({i} AS int) AS v{i};"));
        string[] names = ["head", "lines", "notes"];
        var config = Edit(Config, "\"schemas\"", $"\"procedures\": {{ \"shop.get_sheet\": {{ \"sets\": [{string.Join(", ", names.Take(now).Select(n => $"\"{n}\""))}] }} }}, \"schemas\"");
        using var folder = Project(Procedure(released), Procedure(now), config);

        var (exitCode, _, error) = Run(folder, "generate", "--baseline", "release/db");

        Assert.Equal(0, exitCode);
        Assert.DoesNotContain("HAR4112", error, StringComparison.Ordinal);
        Assert.Equal([.. names.Take(now)], IrJsonReader.Read(Written(folder, HaruspexCli.IrFileName)).Objects.Single().SetNames);

        // A set gone changes the function's shape, but the names the baseline's sets had aren't known from its source.
        Assert.Equal(
            now < released ? ["shop.get_sheet: its function now returns { head, lines }; the baseline returns 3 result sets, more than the config file names, so what the application already running named them isn't known from its source, so each call of it changes when the application is next built"] : [],
            error.Split('\n').Where(l => l.Contains("HAR6028", StringComparison.Ordinal)).Select(l => l[(l.IndexOf("HAR6028: ", StringComparison.Ordinal) + 9)..l.IndexOf("; the application already running is unaffected", StringComparison.Ordinal)]));

        // The fit is judged, not stopped: a set gone is one the application already running counts on.
        var (checkExit, _, checkError) = Run(folder, "check", "--baseline", "release/db", "--fit-only");
        Assert.Equal(now < released ? 1 : 0, checkExit);
        Assert.Equal(now < released, checkError.Contains("error HAR6026: shop.get_sheet results[2]: removed", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("release/db")]
    [InlineData("release/haruspex.ir.json")]
    public void A_set_the_baseline_returns_that_names_cut_off_takes_nothing_unknown_in_it_into_the_combined_document(string baseline)
    {
        // The deployed procedure returns a third set, whose value haruspex can't type; the release returns two, which the config
        // file names. The baseline's sets are named by position, and its third, which can't be named, is cut off.
        const string Released = "CREATE PROCEDURE shop.get_sheet AS\nSELECT CAST(1 AS int) AS v1;\nSELECT CAST(2 AS int) AS v2;\nSELECT t.v3 FROM #sheet AS t;";
        const string Now = "CREATE PROCEDURE shop.get_sheet AS\nSELECT CAST(1 AS int) AS v1;\nSELECT CAST(2 AS int) AS v2;";
        using var folder = Project(Released, Now);
        Assert.Equal(0, Run(folder, "generate", "release/db", "--out", "release").ExitCode);
        folder.File("haruspex.json", Edit(Config, "\"schemas\"", "\"procedures\": { \"shop.get_sheet\": { \"sets\": [\"head\", \"lines\"] } }, \"schemas\""));

        var (exitCode, output, error) = Run(folder, "generate", "--baseline", baseline);

        Assert.Equal(0, exitCode);
        Assert.Equal(["HAR6028"], error.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split(' ')[2].TrimEnd(':')));
        var document = IrJsonReader.Read(Written(folder, HaruspexCli.IrFileName));
        Assert.Equal(2, document.Objects.Single().Results!.Count);
        Assert.Empty(document.Unknowns);
        Assert.StartsWith("haruspex: 1 procedure, no unknowns.", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("release/db")]
    [InlineData("release/haruspex.ir.json")]
    public void A_set_the_release_adds_keeps_what_is_unknown_in_it(string baseline)
    {
        // The other way round: the release returns a third set, so the combined object returns three, the third missing against
        // the baseline, and what is unknown in it is still said.
        const string Released = "CREATE PROCEDURE shop.get_sheet AS\nSELECT CAST(1 AS int) AS v1;\nSELECT CAST(2 AS int) AS v2;";
        const string Now = "CREATE PROCEDURE shop.get_sheet AS\nSELECT CAST(1 AS int) AS v1;\nSELECT CAST(2 AS int) AS v2;\nSELECT t.v3 FROM #sheet AS t;";
        using var folder = Project(Released, Now);
        Assert.Equal(0, Run(folder, "generate", "release/db", "--out", "release").ExitCode);
        folder.File("haruspex.json", Edit(Config, "\"schemas\"", "\"procedures\": { \"shop.get_sheet\": { \"sets\": [\"head\", \"lines\", \"notes\"] } }, \"schemas\""));

        var (exitCode, output, _) = Run(folder, "generate", "--baseline", baseline);

        Assert.Equal(0, exitCode);
        var document = IrJsonReader.Read(Written(folder, HaruspexCli.IrFileName));
        Assert.Equal(3, document.Objects.Single().Results!.Count);
        Assert.Equal(["results[2][].v3"], document.Unknowns.Select(u => u.Path));
        Assert.StartsWith("haruspex: 1 procedure, 1 unknown.", output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_declaration_a_baseline_ir_was_written_without_is_said_to_be_out_of_effect_and_a_source_baseline_takes_it()
    {
        // Both run dynamic SQL, whose results the config file declares. The release's IR was written before the declaration, so
        // its results can't be listed, and the combined function can't count on the declared ones; the source is read with it.
        const string Dynamic = "CREATE PROCEDURE shop.get_order @order_id int AS\nEXEC (N'SELECT order_id FROM shop.orders;');";
        using var folder = Project(Dynamic, Dynamic);
        Assert.Equal(0, Run(folder, "generate", "release/db", "--out", "release").ExitCode);
        folder.File("haruspex.json", Config[..^1] + """, "procedures": { "shop.get_order": { "results": { "rowset": { "type": "object", "properties": { "order_id": { "type": "integer" } }, "required": ["order_id"] } }, "why": "It returns the order's id." } } }""");

        var (exitCode, _, error) = Run(folder, "generate", "--baseline", "release/haruspex.ir.json");

        Assert.Equal(0, exitCode);
        Assert.Equal(
            "db/procedures.sql:1:1: warning HAR6048: shop.get_order results: the claims declared of its results aren't in effect (its declared results), since the baseline's result sets can't be listed (dynamic-sql at procedures.sql:2:1: EXEC (N'SELECT order_id FROM shop.orders;') runs dynamic SQL, a string built when the procedure runs, so its result sets are not known). The baseline release/haruspex.ir.json is an IR file, to which the config file isn't applied: where the config file declares the results, give the baseline as its source (a .dacpac, a .sqlproj or a folder), which is read with it; otherwise the claims take effect once the baseline lists the results.\n",
            error);
        Assert.Empty(IrJsonReader.Read(Written(folder, HaruspexCli.IrFileName)).Overrides);

        (exitCode, _, error) = Run(folder, "generate", "--baseline", "release/db");

        Assert.Equal(0, exitCode);
        Assert.Equal("", error);
        Assert.Equal(["results"], IrJsonReader.Read(Written(folder, HaruspexCli.IrFileName)).Overrides.Select(o => o.Path));
    }

    /// <summary>The dynamic SQL of <c>shop.get_order</c>, which can't list its results.</summary>
    private const string GetOrderDynamically = "CREATE PROCEDURE shop.get_order @order_id int AS\nEXEC (N'SELECT order_id, status FROM shop.orders;');";

    [Fact]
    public void Results_the_release_declares_in_its_sql_are_out_of_effect_against_a_source_baseline_that_lacks_the_declaration()
    {
        // The release declares the results in the SQL (decision 0152), which the deployed database's source doesn't have: given as
        // its source, the baseline still can't list them, so the claims wait for the baseline to list them, with no remedy to try.
        const string Declaration = "\nGO\nEXEC sys.sp_addextendedproperty @name = N'haruspex.results', @value = N'get_order.results.json',\n    @level0type = N'SCHEMA', @level0name = N'shop', @level1type = N'PROCEDURE', @level1name = N'get_order';";
        using var folder = Project(GetOrderDynamically, GetOrderDynamically + Declaration);
        folder.File("get_order.results.json", """{ "results": { "rowset": { "type": "object", "properties": { "order_id": { "type": "integer" } }, "required": ["order_id"] } }, "why": "It returns the order's id." }""");

        var (exitCode, _, error) = Run(folder, "generate", "--baseline", "release/db");

        Assert.Equal(0, exitCode);
        Assert.Equal(
            "db/procedures.sql:1:1: warning HAR6048: shop.get_order results: the claims declared of its results aren't in effect (its declared results), since the baseline's result sets can't be listed (dynamic-sql at procedures.sql:2:1: EXEC (N'SELECT order_id, status FROM shop.orders;') runs dynamic SQL, a string built when the procedure runs, so its result sets are not known). They take effect once the baseline lists the results.\n",
            error);
    }

    [Fact]
    public void A_path_override_on_results_an_ir_baseline_can_t_list_is_out_of_effect_with_no_source_to_give()
    {
        // A path override lists nothing, so the baseline's source, read with it, couldn't list the results either (and refuses the
        // override there, HAR4104): the claim waits for the baseline to list them.
        using var folder = Project(GetOrderDynamically, GetOrder);
        Assert.Equal(0, Run(folder, "generate", "release/db", "--out", "release").ExitCode);
        folder.File("haruspex.json", Config[..^1] + """, "procedures": { "shop.get_order": { "paths": { "[].status": { "values": "exact", "why": "Only these statuses are written." } } } } }""");

        var (exitCode, _, error) = Run(folder, "generate", "--baseline", "release/haruspex.ir.json");

        Assert.Equal(0, exitCode);
        Assert.Equal(
            "db/procedures.sql:1:1: warning HAR6048: shop.get_order results: the claims declared of its results aren't in effect (results[0][].status with exact values), since the baseline's result sets can't be listed (dynamic-sql at procedures.sql:2:1: EXEC (N'SELECT order_id, status FROM shop.orders;') runs dynamic SQL, a string built when the procedure runs, so its result sets are not known). They take effect once the baseline lists the results.\n",
            error);
    }

    /// <summary>What HAR6048 says where only the baseline's results can't be listed and no claim declared of them says so.</summary>
    private const string ResultsUnlisted = "db/procedures.sql:1:1: warning HAR6048: shop.get_order results: its result sets can't be listed, since the baseline's can't (dynamic-sql at procedures.sql:2:1: EXEC (N'SELECT order_id, status FROM shop.orders;') runs dynamic SQL, a string built when the procedure runs, so its result sets are not known), so the combined function hands over every result set as it arrives, unchecked. They are known once the baseline lists them.\n";

    [Theory]
    [InlineData("release/db")]
    [InlineData("release/haruspex.ir.json")]
    public void Results_only_the_baseline_can_t_list_are_said_where_nothing_is_declared_and_check_says_the_same(string baseline)
    {
        // The release lists the results and the deployed database runs dynamic SQL, so the combined results can't be listed. The
        // summary counts them as the baseline's alone, under what the warnings say, so a warning says it, naming the baseline's
        // reason and place. A declaration doesn't give them against an IR baseline, so the summary doesn't say it does.
        using var folder = Project(GetOrderDynamically, GetOrder);
        Assert.Equal(0, Run(folder, "generate", "release/db", "--out", "release").ExitCode);

        var (exitCode, output, error) = Run(folder, "generate", "--baseline", baseline);

        Assert.Equal(0, exitCode);
        Assert.Equal(ResultsUnlisted, error);
        Assert.Contains("  1  unknown in the baseline only, as the warnings say\n", output, StringComparison.Ordinal);
        Assert.DoesNotContain("only a declaration can give", output, StringComparison.Ordinal);

        // check reads the baseline by the same rules (decision 0068), and fails as it does on any results that can't be listed.
        var (checkExit, _, checkError) = Run(folder, "check", "--baseline", baseline);
        Assert.Equal(1, checkExit);
        Assert.Equal(ResultsUnlisted, checkError.Split('\n')[0] + "\n");
        Assert.Contains("error HAR6016: shop.get_order", checkError, StringComparison.Ordinal);
        Assert.Single(checkError.Split('\n'), l => l.Contains("HAR6048", StringComparison.Ordinal));

        // A plain run of the release lists them, and says nothing.
        var (plainExit, _, plainError) = Run(folder, "generate");
        Assert.Equal(0, plainExit);
        Assert.Equal("", plainError);
    }

    [Theory]
    [InlineData("release/db")]
    [InlineData("release/haruspex.ir.json")]
    public void Results_only_the_baseline_can_t_list_are_said_once_where_a_declared_claim_says_so(string baseline)
    {
        // A path override on the results the baseline can't list: the claims' HAR6048 says the results can't be listed, with the
        // baseline's reason, so no second warning repeats it. A source baseline leaves the override out, as its procedure can't
        // take it; an IR file was written before it.
        using var folder = Project(GetOrderDynamically, GetOrder);
        Assert.Equal(0, Run(folder, "generate", "release/db", "--out", "release").ExitCode);
        folder.File("haruspex.json", Config[..^1] + """, "procedures": { "shop.get_order": { "paths": { "[].status": { "values": "exact", "why": "Only these statuses are written." } } } } }""");

        var (exitCode, _, error) = Run(folder, "generate", "--baseline", baseline);

        Assert.Equal(0, exitCode);
        Assert.Equal(
            ["warning HAR6048: shop.get_order results: the claims declared of its results aren't in effect (results[0][].status with exact values)"],
            error.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l[l.IndexOf("warning", StringComparison.Ordinal)..l.IndexOf(", since", StringComparison.Ordinal)]));
    }

    [Fact]
    public void A_baseline_reason_with_a_note_of_its_own_keeps_it_beside_what_the_combination_does()
    {
        // The deployed database has a trigger that returns a result set, so a write to its table leaves the procedure's results
        // unknown (trigger-results), which has a note of its own (HAR2xxx): the note says why the baseline's results are unknown,
        // and HAR6048 what the combination does with them. The release drops the trigger and lists the results.
        const string Close = "CREATE PROCEDURE shop.close_order @order_id int AS\nUPDATE shop.orders SET status = 'closed' WHERE order_id = @order_id;\nSELECT o.order_id FROM shop.orders AS o WHERE o.order_id = @order_id;";
        using var folder = Project(Close, Close);
        folder.File("release/db/trigger.sql", "CREATE TRIGGER shop.orders_echo ON shop.orders AFTER UPDATE AS\nSELECT i.order_id FROM inserted AS i;");
        Assert.Equal(0, Run(folder, "generate", "release/db", "--out", "release").ExitCode);

        var (exitCode, output, error) = Run(folder, "generate", "--baseline", "release/haruspex.ir.json");

        Assert.Equal(0, exitCode);
        Assert.Contains("  1  HAR2021  A trigger that may return result sets\n", output, StringComparison.Ordinal);
        Assert.DoesNotContain("as the warnings say", output, StringComparison.Ordinal);
        const string Why = "The write at procedures.sql:2:1 fires the trigger shop.orders_echo on shop.orders (trigger.sql:1:1), which returns a result set at trigger.sql:2:1";
        Assert.Equal(
            $"db/procedures.sql:1:1: warning HAR6048: shop.close_order results: its result sets can't be listed, since the baseline's can't (trigger-results at procedures.sql:2:1: {Why}), so the combined function hands over every result set as it arrives, unchecked. They are known once the baseline lists them.\n",
            error);

        // Listed one by one, the unknown has its note, which says why, once; the warning, once, says what the combination does.
        var (_, listed, said) = Run(folder, "generate", "--baseline", "release/haruspex.ir.json", "--verbose");
        var lines = (listed + said).Split('\n');
        Assert.Single(lines, l => l.Contains("note HAR2021", StringComparison.Ordinal));
        Assert.Single(lines, l => l.Contains("warning HAR6048", StringComparison.Ordinal));
        Assert.Contains($"note HAR2021: shop.close_order results: {Why}\n", listed + said, StringComparison.Ordinal);
    }
}

