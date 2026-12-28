using System.Globalization;
using Haruspex.Cli;
using Haruspex.Ir;
using Haruspex.Tests.Snapshotting;

namespace Haruspex.Tests.Cli;

/// <summary>
/// <c>haruspex check</c>: it infers as <c>generate</c> does, writes nothing, and fails when what it would write claims something
/// other than what is committed, saying what changed; when there is nothing to compare with; and when the module leaves a
/// selected procedure's results, or with the config file's say-so any value, unknown. Each case runs <c>generate</c> on a
/// small project, changes it as a database change would, and runs <c>check</c>.
/// </summary>
public class CheckTests
{
    private const string Tables = """
        CREATE TABLE shop.orders (
            order_id int NOT NULL PRIMARY KEY,
            customer nvarchar(50) NOT NULL,
            note nvarchar(200) NULL,
            status varchar(10) NOT NULL CHECK (status IN ('open', 'held')));
        """;

    private const string ListOrders = "CREATE PROCEDURE shop.list_orders AS\nSELECT o.order_id, o.customer, o.status FROM shop.orders AS o;";

    private const string Config = """{ "source": "db", "out": "generated", "schemas": { "shop": { "include": ["*"] } } }""";

    /// <summary>A folder with the project and its config file, generated, so that its output is what is committed.</summary>
    private static TempDirectory Generated(string procedures = ListOrders, string tables = Tables, string config = Config)
    {
        var folder = new TempDirectory();
        folder.File("db/tables.sql", tables);
        folder.File("db/procedures.sql", procedures);
        folder.File("haruspex.json", config);
        Assert.Equal(0, Run(folder, "generate").ExitCode);
        return folder;
    }

    private static (int ExitCode, string Output, string Error) Run(TempDirectory folder, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = HaruspexCli.Run(args, output, error, folder.Path);
        return (exitCode, CliOutput.Shown(output.ToString(), folder.Path), CliOutput.Shown(error.ToString(), folder.Path));
    }

    /// <summary>Every file under the output folder with its bytes, to show that a check wrote nothing.</summary>
    private static Dictionary<string, string> Written(TempDirectory folder)
    {
        var generated = Path.Combine(folder.Path, "generated");
        return Directory.EnumerateFiles(generated, "*", SearchOption.AllDirectories)
            .ToDictionary(f => Path.GetRelativePath(generated, f), File.ReadAllText, StringComparer.Ordinal);
    }

    [Fact]
    public void Check_passes_when_the_project_claims_what_is_committed()
    {
        using var folder = Generated();

        var (exitCode, output, error) = Run(folder, "check");

        Assert.Equal(0, exitCode);
        Assert.Equal("", error);
        Assert.Equal("haruspex: 1 procedure, no unknowns. generated is up to date.\n", output);
    }

    /// <summary>A table type with an identity column, so no row type, and a closed set of values its collation folds.</summary>
    private const string Crates = """
        CREATE TYPE shop.crate_list AS TABLE (
            serial int IDENTITY(1, 1) PRIMARY KEY,
            state varchar(10) COLLATE Latin1_General_100_CI_AS NOT NULL CHECK (state IN ('open', 'held', 'closed')));
        """;

    private const string CountCrates = "CREATE PROCEDURE shop.count_crates @crates shop.crate_list READONLY AS\nSELECT count(*) AS crates FROM @crates;";

    [Fact]
    public void Check_passes_on_what_generate_wrote_when_only_a_table_type_s_column_names_a_fold()
    {
        using var folder = Generated(procedures: CountCrates, tables: Crates);

        var (exitCode, _, error) = Run(folder, "check");

        Assert.Equal("", error);
        Assert.Equal(0, exitCode);
        Assert.Contains("\"Latin1_General_100_CI_AS.codepage\": {", File.ReadAllText(Path.Combine(folder.Path, "generated", HaruspexCli.IrFileName)), StringComparison.Ordinal);
    }

    private const string EmitsBoth = """{ "source": "db", "out": "generated", "emit": ["zod", "json-schema"], "schemas": { "shop": { "include": ["*"] } } }""";

    [Fact]
    public void Check_compares_every_file_emit_names_and_says_which_differs()
    {
        using var folder = Generated(config: EmitsBoth);
        var schema = Path.Combine(folder.Path, "generated", HaruspexCli.JsonSchemaFileName);
        File.WriteAllText(schema, File.ReadAllText(schema).Replace("SQL type int.", "Edited.", StringComparison.Ordinal));

        var (exitCode, _, error) = Run(folder, "check");

        Assert.Equal(1, exitCode);
        Assert.StartsWith($"generated/{HaruspexCli.JsonSchemaFileName}: error HAR6015: line ", error, StringComparison.Ordinal);
        Assert.Single(error.TrimEnd('\n').Split('\n'));
    }

    [Fact]
    public void Check_fails_when_a_file_emit_names_is_not_committed()
    {
        using var folder = Generated(config: EmitsBoth);
        File.Delete(Path.Combine(folder.Path, "generated", HaruspexCli.JsonSchemaFileName));

        var (exitCode, _, error) = Run(folder, "check");

        Assert.Equal(1, exitCode);
        Assert.Contains($"error HAR6011: nothing to compare with: generated/{HaruspexCli.JsonSchemaFileName} isn't there.", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Check_passes_when_every_file_emit_names_is_as_committed()
    {
        using var folder = Generated(config: EmitsBoth);

        Assert.Equal(0, Run(folder, "check").ExitCode);
    }

    [Fact]
    public void Check_passes_when_only_locations_moved_since_they_are_not_claims()
    {
        using var folder = Generated();
        folder.File("db/procedures.sql", "-- The orders, for the list page.\n\n" + ListOrders);

        Assert.Equal(0, Run(folder, "check").ExitCode);
    }

    [Fact]
    public void Check_fails_with_each_change_at_the_procedure_and_writes_nothing()
    {
        using var folder = Generated();
        var committed = Written(folder);
        folder.File("db/tables.sql", Tables
            .Replace("customer nvarchar(50) NOT NULL", "customer nvarchar(50) NULL", StringComparison.Ordinal)
            .Replace("('open', 'held')", "('open', 'held', 'closed')", StringComparison.Ordinal));

        var (exitCode, output, error) = Run(folder, "check");

        Assert.Equal(1, exitCode);
        Assert.Equal("", output);
        Assert.Equal(committed, Written(folder));
        Snapshot.Match(error.ReplaceLineEndings("\n"), $"{nameof(CheckTests)}.{nameof(Check_fails_with_each_change_at_the_procedure_and_writes_nothing)}", "txt");
    }

    [Fact]
    public void A_procedure_added_or_removed_fails_the_check()
    {
        using var folder = Generated();
        folder.File("db/procedures.sql", ListOrders + "\nGO\nCREATE PROCEDURE shop.count_orders AS SELECT count_big(*) AS orders FROM shop.orders AS o;");

        var (exitCode, _, error) = Run(folder, "check");

        Assert.Equal(1, exitCode);
        Assert.Contains("db/procedures.sql:4:1: error HAR6014: shop.count_orders: added", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Nothing_committed_fails_the_check_naming_what_is_missing_and_creates_no_folder()
    {
        using var folder = Generated();
        Directory.Delete(Path.Combine(folder.Path, "generated"), recursive: true);

        var (exitCode, _, error) = Run(folder, "check");

        Assert.Equal(1, exitCode);
        Assert.Contains("error HAR6011:", error, StringComparison.Ordinal);
        Assert.Contains(HaruspexCli.IrFileName, error, StringComparison.Ordinal);
        Assert.Contains(HaruspexCli.ZodFileName, error, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(folder.Path, "generated")));
    }

    [Fact]
    public void A_committed_module_alone_missing_fails_the_check()
    {
        using var folder = Generated();
        File.Delete(Path.Combine(folder.Path, "generated", HaruspexCli.ZodFileName));

        var (exitCode, _, error) = Run(folder, "check");

        Assert.Equal(1, exitCode);
        Assert.Contains($"error HAR6011: nothing to compare with: generated/{HaruspexCli.ZodFileName} isn't there.", error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_committed_ir_of_another_version_fails_the_check_naming_both_versions()
    {
        using var folder = Generated();
        var ir = Path.Combine(folder.Path, "generated", HaruspexCli.IrFileName);
        File.WriteAllText(ir, File.ReadAllText(ir).Replace($"\"irVersion\": \"{IrDocument.ResetVersion}\"", "\"irVersion\": \"0.9\"", StringComparison.Ordinal));

        var (exitCode, _, error) = Run(folder, "check");

        Assert.Equal(1, exitCode);
        Assert.Contains($"generated/{HaruspexCli.IrFileName}: error HAR6012: this file is IR 0.9, and this haruspex reads IR 0.46, 0.47, 0.48 and 0.49, so", error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_committed_ir_that_does_not_read_fails_the_check_saying_where()
    {
        using var folder = Generated();
        folder.File("generated/" + HaruspexCli.IrFileName, $$"""{ "irVersion": "{{IrDocument.CurrentVersion}}" }""");

        var (exitCode, _, error) = Run(folder, "check");

        Assert.Equal(1, exitCode);
        Assert.Contains("error HAR6013:", error, StringComparison.Ordinal);
        Assert.Contains("$.source is missing", error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_module_that_differs_when_no_claim_does_fails_the_check()
    {
        using var folder = Generated();
        var zod = Path.Combine(folder.Path, "generated", HaruspexCli.ZodFileName);
        File.AppendAllText(zod, "// edited by hand\n");

        var (exitCode, _, error) = Run(folder, "check");

        Assert.Equal(1, exitCode);
        Assert.Contains("error HAR6015: line ", error, StringComparison.Ordinal);
        Assert.Contains("is `// edited by hand` where haruspex now writes nothing (the module ends before)", error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_reason_the_module_comments_on_that_changes_fails_the_check_with_the_line_that_changed()
    {
        using var folder = Generated(ListOrders.Replace("o.status", "o.gone AS status", StringComparison.Ordinal));
        folder.File("db/procedures.sql", ListOrders.Replace("o.status", "dbo.gone(1) AS status", StringComparison.Ordinal));

        var (exitCode, _, error) = Run(folder, "check");

        Assert.Equal(1, exitCode);
        Assert.DoesNotContain("HAR6014", error, StringComparison.Ordinal);
        Assert.Contains("error HAR6015: line ", error, StringComparison.Ordinal);
        Assert.DoesNotContain("another version of haruspex wrote it", error, StringComparison.Ordinal);
    }

    /// <summary>
    /// A description is no claim, so a changed one is no change of contract (no HAR6014), but the module's text changes, so the
    /// check still fails, at the line. A document that gains its first description moves from its label to 0.33, and one that
    /// loses its last moves back; both versions are read, so the move is no change of version either
    /// (docs/decisions/0128-a-column-s-description-reaches-the-fields-that-are-that-column.md).
    /// </summary>
    [Theory]
    [InlineData("'Who placed the order.'", "'The name the order is for.'")]
    [InlineData("'Who placed the order.'", null)]
    [InlineData(null, "'Who placed the order.'")]
    public void A_description_changed_added_or_dropped_fails_the_check_at_the_module_s_line_and_is_no_change_of_claim(string? was, string? now)
    {
        const string Described = "EXEC sp_addextendedproperty 'MS_Description', {0}, 'SCHEMA', 'shop', 'TABLE', 'orders', 'COLUMN', 'customer';";
        static string With(string? value) => value is null ? Tables : Tables + "\nGO\n" + string.Format(CultureInfo.InvariantCulture, Described, value);
        using var folder = Generated(tables: With(was));
        Assert.Equal(was is not null, File.ReadAllText(Path.Combine(folder.Path, "generated", HaruspexCli.IrFileName)).Contains("\"description\": \"Who placed the order.\"", StringComparison.Ordinal));
        folder.File("db/tables.sql", With(now));

        var (exitCode, _, error) = Run(folder, "check");

        Assert.Equal(1, exitCode);
        Assert.DoesNotContain("HAR6014", error, StringComparison.Ordinal);
        Assert.DoesNotContain("HAR6012", error, StringComparison.Ordinal);
        Assert.Contains("error HAR6015: line ", error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_module_checked_out_with_crlf_line_endings_is_the_same_module()
    {
        using var folder = Generated();
        var zod = Path.Combine(folder.Path, "generated", HaruspexCli.ZodFileName);
        File.WriteAllText(zod, File.ReadAllText(zod).ReplaceLineEndings("\r\n"));

        Assert.Equal(0, Run(folder, "check").ExitCode);
    }

    [Fact]
    public void Results_that_are_unknown_fail_the_check_until_they_are_declared()
    {
        const string Dynamic = "CREATE PROCEDURE shop.find_orders @where nvarchar(200) AS\nDECLARE @sql nvarchar(max) = N'SELECT o.order_id FROM shop.orders AS o WHERE ' + @where;\nEXEC sp_executesql @sql;";
        using var folder = Generated(Dynamic);

        var (exitCode, _, error) = Run(folder, "check");

        Assert.Equal(1, exitCode);
        Assert.Contains("db/procedures.sql:1:1: error HAR6016: shop.find_orders: its result sets are unknown", error, StringComparison.Ordinal);

        using var declared = Generated(Dynamic, config: """{ "source": "db", "out": "generated", "schemas": { "shop": { "include": ["*"] } }, "procedures": { "shop.find_orders": { "results": "none", "why": "it only runs the search it is given" } } }""");
        Assert.Equal(0, Run(declared, "check").ExitCode);
    }

    private const string Looping = "CREATE PROCEDURE shop.twice AS\nDECLARE @i int = 0;\nWHILE @i < 2\nBEGIN\n    SELECT @i AS i;\n    SET @i += 1;\nEND;";
    private const string Searching = "CREATE PROCEDURE shop.find_orders @sql nvarchar(200) AS\nEXEC sp_executesql @sql;";
    private const string Selected = "\"schemas\": { \"shop\": { \"include\": [\"*\"] } }";

    [Fact]
    public void Results_that_differ_by_the_path_are_to_be_changed_in_the_sql_and_not_declared()
    {
        using var folder = Generated(Looping);

        Assert.Contains(
            "error HAR6016: shop.twice: its result sets are unknown: A result set is returned inside a loop, which may return it any number of times. (procedures.sql:3:1) The check passes a selected procedure only when they are known. Return the same result sets on every path, or leave the procedure out of the selection.\n",
            Run(folder, "check").Error,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Generate_names_each_procedure_the_check_fails_on_and_no_other()
    {
        // The two agree on every selected procedure, whichever reason makes its results unknown.
        using var folder = Generated(Looping + "\nGO\n" + Searching + "\nGO\nCREATE PROCEDURE shop.one AS SELECT 1 AS n;");
        const string Fails = "haruspex check fails on 2 procedures, whose results are still unknown: shop.find_orders and shop.twice (--verbose says why).";

        // Said by a run that changes nothing too: it is as true then.
        Assert.EndsWith(Fails, Run(folder, "generate").Output.TrimEnd(), StringComparison.Ordinal);

        var (exitCode, _, error) = Run(folder, "check");
        Assert.Equal(1, exitCode);
        Assert.Equal(["shop.find_orders", "shop.twice"], error.Split('\n').Where(l => l.Contains("error HAR6016", StringComparison.Ordinal)).Select(l => l.Split("HAR6016: ")[1].Split(':')[0]));
        Assert.EndsWith(
            "haruspex: the results of 2 procedures are unknown, and committing the module doesn't change that: do what each error says, or leave them out of the selection.",
            error.TrimEnd(),
            StringComparison.Ordinal);
        Assert.DoesNotContain("commit what it writes", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Generate_says_nothing_of_the_check_where_it_would_pass()
    {
        using var folder = Generated("CREATE PROCEDURE shop.one AS SELECT 1 AS n;");

        Assert.DoesNotContain("haruspex check fails", Run(folder, "generate").Output, StringComparison.Ordinal);
        Assert.Equal(0, Run(folder, "check").ExitCode);
    }

    [Fact]
    public void Past_five_procedures_generate_counts_them_and_verbose_names_them()
    {
        using var folder = Generated(string.Join("\nGO\n", Enumerable.Range(1, 6).Select(i => Looping.Replace("twice", $"twice{i}", StringComparison.Ordinal))));

        Assert.Contains("haruspex check fails on 6 procedures, whose results are still unknown (--verbose names them and says why).", Run(folder, "generate").Output, StringComparison.Ordinal);
        Assert.Contains("whose results are still unknown: shop.twice1, shop.twice2, shop.twice3, shop.twice4, shop.twice5 and shop.twice6.", Run(folder, "generate", "--verbose").Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Where_any_unknown_fails_the_check_generate_says_so_and_the_check_closes_with_what_to_do()
    {
        using var folder = Generated(
            "CREATE PROCEDURE shop.one AS SELECT o.nothing FROM shop.orders AS o;",
            config: $$"""{ "source": "db", "out": "generated", "check": { "unknowns": "fail" }, {{Selected}} }""");

        Assert.EndsWith("haruspex check fails on the unknown, as \"check\": { \"unknowns\": \"fail\" } asks.", Run(folder, "generate").Output.TrimEnd(), StringComparison.Ordinal);
        Assert.EndsWith(
            "haruspex: 1 unknown in the module, and committing the module doesn't change that: do what haruspex explain says of it, or set \"check\": { \"unknowns\": \"report\" }.",
            Run(folder, "check").Error.TrimEnd(),
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_change_and_unknown_results_are_both_closed_the_one_that_committing_leaves_last()
    {
        using var folder = Generated("CREATE PROCEDURE shop.one AS SELECT 1 AS n;");
        folder.File("db/procedures.sql", "CREATE PROCEDURE shop.one AS SELECT N'x' AS n;\nGO\n" + Searching);

        var closing = Run(folder, "check").Error.TrimEnd().Split('\n')[^2..];

        Assert.StartsWith("haruspex: 2 changes from the module in generated. If they are meant, run haruspex generate and commit what it writes;", closing[0], StringComparison.Ordinal);
        Assert.StartsWith("haruspex: the results of 1 procedure are unknown, and committing the module doesn't change that: do what the error says, or leave it out", closing[1], StringComparison.Ordinal);
    }

    [Fact]
    public void Results_sql_server_refuses_are_to_be_changed_in_the_sql_and_never_declared()
    {
        const string Refused = "CREATE PROCEDURE shop.count_orders AS\nDECLARE @n int;\nSET @n = GETDATE();\nSELECT @n AS n;";
        const string Detail = "shop.count_orders: SET @n = GETDATE() converts datetime to int implicitly, which SQL Server refuses (error 257), so the procedure cannot be created; convert the value to int with CAST or CONVERT.";
        using var folder = Generated(Refused, config: """{ "source": "db", "out": "generated", "emit": ["zod", "mssql"], "schemas": { "shop": { "include": ["*"] } } }""");

        var (exitCode, _, error) = Run(folder, "check");

        Assert.Equal(1, exitCode);
        Assert.Contains(
            "db/procedures.sql:1:1: error HAR6016: shop.count_orders: its result sets are unknown, since the database refuses the SQL they come from, or may, when that is created or when it runs. To pass the check, change the SQL, or the declared compatibility level, as said here, or leave the procedure out of the selection. " + Detail,
            error,
            StringComparison.Ordinal);
        Assert.DoesNotContain("Declare them", error, StringComparison.Ordinal);

        // The generated comment takes its advice from the same reason.
        var mssql = File.ReadAllText(Path.Combine(folder.Path, "generated", HaruspexCli.MssqlFileName));
        Assert.Contains("Its result sets can't be listed: the database refuses the SQL it comes from, or may, when that is created or when it runs (refused).", mssql, StringComparison.Ordinal);
        Assert.DoesNotContain("declare the results", mssql, StringComparison.Ordinal);
    }

    [Fact]
    public void A_query_file_sql_server_refuses_is_to_be_changed_in_its_sql()
    {
        using var folder = new TempDirectory();
        folder.File("db/tables.sql", "CREATE TABLE shop.orders (id int NOT NULL);");
        folder.File("queries/total.sql", "DECLARE @n int;\nSET @n = GETDATE();\nSELECT @n AS n;");
        folder.File("haruspex.json", """{ "source": "db", "out": "generated", "queries": "queries" }""");
        Assert.Equal(0, Run(folder, "generate").ExitCode);

        var (exitCode, _, error) = Run(folder, "check");

        Assert.Equal(1, exitCode);
        var said = Assert.Single(error.Split('\n'), l => l.Contains("HAR6016", StringComparison.Ordinal));
        Assert.Contains("its result sets are unknown, since the database refuses its SQL, or may. To pass the check, change the SQL, or the declared compatibility level, as said here, or leave it out of \"queries\". ", said, StringComparison.Ordinal);
        Assert.Contains("SQL Server refuses (error 257)", said, StringComparison.Ordinal);
        Assert.DoesNotContain("can be inferred", said, StringComparison.Ordinal);
    }

    [Fact]
    public void Results_declared_of_a_procedure_sql_server_refuses_apply_and_the_warning_says_each_call_fails()
    {
        const string Refused = "CREATE PROCEDURE shop.count_orders AS\nDECLARE @n int;\nSET @n = GETDATE();\nSELECT @n AS n;";
        using var declared = Generated(Refused, config: """{ "source": "db", "out": "generated", "schemas": { "shop": { "include": ["*"] } }, "procedures": { "shop.count_orders": { "results": "none", "why": "it is created by hand" } } }""");

        var (exitCode, _, error) = Run(declared, "check");

        Assert.Equal(0, exitCode);
        Assert.Contains("warning HAR2109: shop.count_orders: SET @n = GETDATE() converts datetime to int implicitly", error, StringComparison.Ordinal);
        Assert.Contains("CAST or CONVERT. Its results are declared, so where it is selected a function that calls it is generated all the same, and each call fails.", error, StringComparison.Ordinal);
        Assert.DoesNotContain("HAR6016", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Unknowns_are_noted_and_pass_unless_the_config_file_fails_them()
    {
        const string Unknown = "CREATE PROCEDURE shop.list_notes AS\nSELECT json_query(o.note) AS note FROM shop.orders AS o FOR JSON PATH;";
        using var reported = Generated(Unknown);
        var (passed, summary, quiet) = Run(reported, "check");
        var (_, _, notes) = Run(reported, "check", "--verbose");

        Assert.Equal(0, passed);
        Assert.Equal("", quiet);
        Assert.Contains("1 unknown (--verbose lists them).", summary, StringComparison.Ordinal);
        Assert.Contains("note HAR2013:", notes, StringComparison.Ordinal);

        using var failed = Generated(Unknown, config: """{ "source": "db", "out": "generated", "schemas": { "shop": { "include": ["*"] } }, "check": { "unknowns": "fail" } }""");
        var (exitCode, _, error) = Run(failed, "check");

        Assert.Equal(1, exitCode);
        Assert.Contains("note HAR2013:", error, StringComparison.Ordinal);
        Assert.Contains("haruspex.json: error HAR6017: 1 unknown in the module", error, StringComparison.Ordinal);
    }

    [Fact]
    public void Check_takes_the_same_command_line_as_generate()
    {
        using var folder = Generated();

        Assert.Equal(0, Run(folder, "check", "db", "--include", "shop.*", "--out", "generated").ExitCode);
        Assert.Equal(1, Run(folder, "check", "db", "--include", "shop.list_*", "--out", "elsewhere").ExitCode);
        Assert.Equal(2, Run(folder, "check", "db", "--include", "a.b.c").ExitCode);
    }

    [Fact]
    public void A_file_in_the_output_folder_that_can_t_be_read_fails_the_check_naming_that_file()
    {
        using var folder = Generated();
        var module = Path.Combine(folder.Path, "generated", "haruspex.zod.ts");

        // Held open with no sharing, the file is there but can't be read, on every platform and whoever runs the test.
        using (new FileStream(module, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var (exitCode, _, error) = Run(folder, "check");
            var (_, output, problems) = Run(folder, "generate");

            Assert.Equal(1, exitCode);
            Assert.StartsWith("generated/haruspex.zod.ts: error HAR6013: this file can't be read: ", error.ReplaceLineEndings("\n"), StringComparison.Ordinal);

            // Elsewhere generate says it can't compare and why, naming the file it couldn't read; on Windows, where a file held so
            // can't be replaced either, it can't write the folder, and says so.
            Assert.Contains(OperatingSystem.IsWindows() ? "error HAR6008: cannot write to generated: " : "Nothing to compare with: the earlier haruspex.zod.ts can't be read (", output + problems, StringComparison.Ordinal);
        }

        using var copy = Generated();
        Assert.Equal(0, Run(copy, "check").ExitCode);
    }

    [Fact]
    public void A_value_made_nullable_by_an_outer_join_is_placed_at_the_table_on_its_optional_side()
    {
        const string Lines = "CREATE TABLE shop.lines (order_id int NOT NULL, sku varchar(10) NOT NULL);";
        const string Joined = "CREATE PROCEDURE shop.list_lines AS\nSELECT o.order_id, l.sku\nFROM shop.orders AS o\nJOIN shop.lines AS l ON l.order_id = o.order_id;";
        using var folder = Generated(Joined, Tables + "\nGO\n" + Lines);
        folder.File("db/procedures.sql", Joined.Replace("JOIN shop.lines", "LEFT JOIN shop.lines", StringComparison.Ordinal));

        var (exitCode, _, error) = Run(folder, "check");

        Assert.Equal(1, exitCode);
        Assert.Contains("db/procedures.sql:4:11: error HAR6014: shop.list_lines results[0][].sku: became nullable. Why, once generated: haruspex explain shop.list_lines sku", error, StringComparison.Ordinal);
    }

    /// <summary>
    /// A strict read under an <c>IF</c> may not run, so the key may still be left out: what changes is only that it may be required, which a later
    /// <c>check --baseline</c> judges by. Said nowhere, the committed IR would be out of date with nothing to show it.
    /// </summary>
    [Fact]
    public void A_strict_read_that_may_run_fails_the_check_and_is_a_claim_generate_says_changed()
    {
        const string Place = "CREATE PROCEDURE shop.place_note @note nvarchar(max) AS\nDECLARE @text nvarchar(40);\nIF DATEPART(hour, SYSDATETIME()) > 12 SELECT @text = JSON_VALUE(@note, '$.text');\nSELECT @text AS text;";
        using var folder = Generated(Place);
        folder.File("db/procedures.sql", Place.Replace("'$.text'", "'strict $.text'", StringComparison.Ordinal));

        var (exitCode, output, error) = Run(folder, "check");

        Assert.Equal(1, exitCode);
        Assert.Equal("", output);
        Assert.Contains("db/procedures.sql:1:1: error HAR6014: shop.place_note parameters[\"@note\"]<json>.text: a strict read that may run now requires the key", error, StringComparison.Ordinal);
        Assert.DoesNotContain("No claim changed", Run(folder, "generate").Output, StringComparison.Ordinal);
        Assert.Equal(0, Run(folder, "check").ExitCode);
    }
}
