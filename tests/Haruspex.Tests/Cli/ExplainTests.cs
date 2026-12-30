using System.Text.Json;
using Haruspex.Cli;
using Haruspex.Collections;
using Haruspex.Ir;

namespace Haruspex.Tests.Cli;

/// <summary>
/// <c>haruspex explain</c> (<see cref="Explain"/>): why a field is what it is, read from the committed IR alone, with the line of
/// SQL each step refers to when that SQL is at hand and the reference alone when it isn't. The example is
/// <c>shop.order_summary</c>: a count, a sum and a <c>MAX</c> over a <c>LEFT JOIN</c> without <c>GROUP BY</c>, in a derived table beside a column
/// as it is declared.
/// </summary>
public class ExplainTests
{
    private const string Tables = """
        CREATE TABLE shop.customer_order (
            order_id int NOT NULL PRIMARY KEY,
            placed_at datetime2(0) NOT NULL);
        GO
        CREATE TABLE shop.order_line (
            line_id int NOT NULL PRIMARY KEY,
            order_id int NOT NULL,
            shipped_at datetime2(0) NULL,
            price decimal(9,2) NOT NULL);
        """;

    private const string OrderSummary = """
        CREATE PROCEDURE shop.order_summary @order_id int AS SELECT s.line_count, s.total, s.last_shipped, p.placed_at FROM (
        SELECT count(l.line_id) AS line_count,
               sum(l.price) AS total,
               max(l.shipped_at) AS last_shipped,
               max(l.price) AS dearest
        FROM shop.customer_order AS o
        LEFT JOIN shop.order_line AS l ON l.order_id = o.order_id
        WHERE o.order_id = @order_id) AS s
        CROSS JOIN shop.customer_order AS p WHERE p.order_id = @order_id;
        """;

    private const string Config = """{ "source": "db", "out": "generated", "schemas": { "shop": { "include": ["*"] } } }""";

    /// <summary>A project with <paramref name="procedures"/>, generated, so its IR is in <c>generated</c>.</summary>
    private static TempDirectory Generated(string procedures = OrderSummary)
    {
        var folder = new TempDirectory();
        folder.File("haruspex.json", Config);
        folder.File("db/tables.sql", Tables);
        folder.File("db/procedures.sql", procedures);
        Assert.Equal(0, Run(folder, "generate").ExitCode);
        return folder;
    }

    private static (int ExitCode, string Output, string Error) Run(TempDirectory folder, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = HaruspexCli.Run(args, output, error, folder.Path, FixedBuild.Terminal);
        return (exitCode, CliOutput.Shown(output.ToString(), folder.Path), CliOutput.Shown(error.ToString(), folder.Path));
    }

    [Fact]
    public void A_column_without_a_name_is_explained_by_its_place_and_the_key_empty_as_each_column_under_it()
    {
        using var folder = Generated("CREATE PROCEDURE shop.order_counts AS SELECT o.order_id, count(*), max(o.placed_at) FROM shop.customer_order AS o GROUP BY o.order_id;");

        var (oneCode, one, _) = Run(folder, "explain", "shop.order_counts", "[#2]");
        var (keyCode, key, _) = Run(folder, "explain", "shop.order_counts", "[\"\"]");

        Assert.Equal(0, oneCode);
        Assert.StartsWith("shop.order_counts [#2]: number (int32), int, nullable\n  no name: Columns 2 and 3 have no name", one, StringComparison.Ordinal);
        Assert.Equal(0, keyCode);
        Assert.StartsWith("shop.order_counts [\"\"]: unknown (unnamed-column)\n  Columns 2 and 3 have no name", key, StringComparison.Ordinal);
        Assert.Contains("shop.order_counts [#2]: ", key, StringComparison.Ordinal);
        Assert.Contains("shop.order_counts [#3]: ", key, StringComparison.Ordinal);
    }

    [Fact]
    public void A_field_of_a_view_sql_server_refuses_is_explained_by_the_refusal_and_asks_for_no_declaration()
    {
        using var folder = Generated("CREATE VIEW shop.pair AS SELECT o.order_id AS id, o.order_id AS id FROM shop.customer_order AS o;\nGO\nCREATE PROCEDURE shop.read_pair AS SELECT p.id FROM shop.pair AS p;");

        var (exitCode, output, _) = Run(folder, "explain", "shop.read_pair", "id");

        Assert.Equal(0, exitCode);
        Assert.StartsWith("shop.read_pair id: unknown (refused)", output, StringComparison.Ordinal);
        Assert.Contains("unknown refused: the database refuses the SQL it comes from, or may, when that is created or when it runs", output, StringComparison.Ordinal);
        Assert.Contains("to change it: change the SQL, or the declared compatibility level, as the unknown's detail says", output, StringComparison.Ordinal);
        Assert.DoesNotContain("declare the results", output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_parsed_text_whose_culture_may_be_null_is_never_said_to_be_null_for_it()
    {
        // A NULL culture is an error (9818), not a NULL result (observed: A_null_culture_is_an_error_for_parse_and_try_parse_never_null).
        using var folder = Generated("CREATE PROCEDURE shop.order_codes @culture nvarchar(10) AS SELECT PARSE(N'1' AS int USING @culture) AS read_as, PARSE(N'1' AS int USING NULL) AS never_read, TRY_PARSE(N'1' AS int USING @culture) AS tried FROM shop.customer_order;");

        foreach (var name in new[] { "read_as", "never_read" })
        {
            var (exitCode, output, _) = Run(folder, "explain", "shop.order_codes", name);
            Assert.Equal(0, exitCode);
            Assert.StartsWith($"shop.order_codes {name}: number (int32), int\n", output, StringComparison.Ordinal);
            Assert.DoesNotContain("null", output.Replace("a null culture is an error", "", StringComparison.Ordinal), StringComparison.OrdinalIgnoreCase);
        }

        var (_, tried, _) = Run(folder, "explain", "shop.order_codes", "tried");
        Assert.Contains("TRY_PARSE give null for a value that doesn't convert", tried, StringComparison.Ordinal);
        Assert.DoesNotContain("parameter", tried, StringComparison.Ordinal);
    }

    [Fact]
    public void The_key_empty_as_json_is_one_document_whose_fields_are_each_column_without_a_name()
    {
        // It wrote a document for each column, one after another, which is not one JSON text.
        using var folder = Generated("CREATE PROCEDURE shop.order_counts AS SELECT o.order_id, count(*), max(o.placed_at) FROM shop.customer_order AS o GROUP BY o.order_id;");

        var (exitCode, output, _) = Run(folder, "explain", "shop.order_counts", "[\"\"]", "--json");

        Assert.Equal(0, exitCode);
        using var json = JsonDocument.Parse(output);
        Assert.Equal(["[#2]", "[#3]"], json.RootElement.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("path").GetString()));
    }

    [Fact]
    public void A_field_s_derivation_is_its_column_and_each_rule_with_the_line_of_sql_it_applied_at()
    {
        using var folder = Generated();

        var (exitCode, output, error) = Run(folder, "explain", "shop.order_summary", "last_shipped");

        Assert.Equal(0, exitCode);
        Assert.Equal("", error);
        Assert.Equal(
            """
            shop.order_summary last_shipped: datetime (local), datetime2(0), nullable
              from shop.order_line.shipped_at (datetime2(0)), declared at tables.sql:8:5
                | shipped_at datetime2(0) NULL,
              null nullable-column at shop.order_line.shipped_at: the column it reads is declared nullable
                | shipped_at datetime2(0) NULL,
              null unmatched-row at procedures.sql:7:11: it comes from the optional side of an outer join, which has no row when nothing matches
                | LEFT JOIN shop.order_line AS l ON l.order_id = o.order_id
              null empty-aggregate at procedures.sql:4:8: it is an aggregate over rows that may be none, and null over none
                | max(l.shipped_at) AS last_shipped,
              to change it: if the data rules it out, declare it in the config file with "nullable": false and why
                in haruspex.json: procedures["shop.order_summary"].paths["[].last_shipped"]
              page nullable-column: https://haruspex.tools/reasons/nullable-column
              page unmatched-row: https://haruspex.tools/reasons/unmatched-row
              page empty-aggregate: https://haruspex.tools/reasons/empty-aggregate

            """,
            output);
    }

    [Fact]
    public void Without_a_field_it_lists_each_surprise_a_line_each_and_leaves_out_a_field_that_is_as_its_column_declares()
    {
        using var folder = Generated();

        var (exitCode, output, _) = Run(folder, "explain", "shop.order_summary");

        Assert.Equal(0, exitCode);
        Assert.Equal(
            """
            shop.order_summary: 3 fields differ from what their columns declare.
              line_count    may be null: count-overflow
              total         decimal(38,2), not its column's type; may be null: unmatched-row, empty-aggregate
              last_shipped  may be null: unmatched-row, empty-aggregate
            Run haruspex explain shop.order_summary <field> for a field in full.

            """,
            output);
    }

    [Theory]
    [InlineData("SELECT max(l.shipped_at) AS last_shipped FROM shop.order_line AS l FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData("SELECT JSON_OBJECT('last_shipped': max(l.shipped_at) ABSENT ON NULL) AS summary FROM shop.order_line AS l;")]
    public void A_key_left_out_when_null_names_both_constructs_that_leave_one_out(string query)
    {
        // The IR doesn't say which construct built the object, so the line names both, as the Zod module's header does.
        using var folder = Generated($"CREATE PROCEDURE shop.order_summary AS\n{query}");

        var (exitCode, output, _) = Run(folder, "explain", "shop.order_summary", query.Contains("JSON_OBJECT", StringComparison.Ordinal) ? "summary<json>.last_shipped" : "last_shipped");

        Assert.Equal(0, exitCode);
        Assert.Contains("  absent when null: FOR JSON, and JSON_OBJECT with ABSENT ON NULL, leave out a key whose value is null\n", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Where_the_sql_isn_t_at_hand_each_step_is_its_reference_alone()
    {
        using var folder = Generated();
        using var elsewhere = new TempDirectory();
        File.Copy(Path.Combine(folder.Path, "generated", HaruspexCli.IrFileName), Path.Combine(elsewhere.Path, "app.ir.json"));

        var (exitCode, output, error) = Run(elsewhere, "explain", "shop.order_summary", "last_shipped", "--ir", "app.ir.json");

        Assert.Equal(0, exitCode);
        Assert.Equal("", error);
        Assert.Contains("  null unmatched-row at procedures.sql:7:11: it comes from the optional side of an outer join, which has no row when nothing matches\n  null empty-aggregate", output, StringComparison.Ordinal);
        Assert.DoesNotContain("|", output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_line_in_a_package_is_shown_only_when_its_sha_256_is_the_one_the_ir_recorded()
    {
        using var folder = new TempDirectory();
        File.Copy(Path.Combine(RepositoryPaths.Root, "tests", "dacpacs", "fixtures", "orders.dacpac"), Path.Combine(folder.Path, "orders.dacpac"));
        folder.File("haruspex.json", """{ "source": "orders.dacpac", "out": "generated", "schemas": { "sales": { "include": ["get_order"] } } }""");
        Assert.Equal(0, Run(folder, "generate").ExitCode);
        var document = IrJsonReader.Read(File.ReadAllText(Path.Combine(folder.Path, "generated", HaruspexCli.IrFileName)));
        var field = IrFieldPlaces.Fields(document, document.Objects.Single(o => o.Id == "sales.get_order"))
            .First(p => p.Field.From.Count > 0 && p.Field.NullableBecause.Any(r => r.At.Contains(".dacpac/", StringComparison.Ordinal)));

        var shown = Run(folder, "explain", "sales.get_order", field.Path).Output;
        File.AppendAllText(Path.Combine(folder.Path, "orders.dacpac"), " ");
        var changed = Run(folder, "explain", "sales.get_order", field.Path).Output;

        Assert.Contains("    | ", shown, StringComparison.Ordinal);
        Assert.DoesNotContain("|", changed, StringComparison.Ordinal);
        Assert.Equal(shown.Split('\n').Count(l => !l.Contains('|', StringComparison.Ordinal)), changed.Split('\n').Length);
    }

    [Fact]
    public void A_parameter_is_its_declared_type_which_a_caller_may_pass_as_null()
    {
        using var folder = Generated();

        var (exitCode, output, _) = Run(folder, "explain", "shop.order_summary", "@order_id");

        Assert.Equal(0, exitCode);
        Assert.Equal("shop.order_summary @order_id: number (int32), int, nullable\n  a parameter of shop.order_summary, which is defined at procedures.sql:1:1; a caller may pass it as null\n", output);
    }

    private const string OrderCard = """
        CREATE PROCEDURE shop.order_card @order_id int, @note nvarchar(10) AS
        IF @order_id IS NULL THROW 50001, N'order_id is required', 1;
        IF @note IS NULL RETURN;
        SELECT o.placed_at FROM shop.customer_order AS o WHERE o.order_id = @order_id;
        """;

    [Fact]
    public void A_parameter_a_guard_refuses_null_names_each_error_that_refuses_it_with_its_line()
    {
        using var folder = Generated(OrderCard);

        var (exitCode, output, _) = Run(folder, "explain", "shop.order_card", "@order_id");

        Assert.Equal(0, exitCode);
        Assert.Contains("a null argument fails every call, so a caller may not pass one\n", output, StringComparison.Ordinal);
        Assert.Contains("\n  refused by THROW 50001 at procedures.sql:2:22\n    | IF @order_id IS NULL THROW 50001, N'order_id is required', 1;\n", output, StringComparison.Ordinal);
        Assert.DoesNotContain("nullable", output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_refused_parameter_whose_default_is_null_says_it_may_not_be_left_out()
    {
        // Decision 0161: left out, it is sent its default, a NULL that fails the call.
        using var folder = Generated(OrderCard.Replace("@order_id int,", "@order_id int = NULL,", StringComparison.Ordinal));

        var output = Run(folder, "explain", "shop.order_card", "@order_id").Output;
        var json = Run(folder, "explain", "shop.order_card", "@order_id", "--json").Output;

        Assert.Contains("a null argument fails every call, so a caller may not pass one, nor leave it out: its default is NULL, which fails the call as a NULL sent does\n", output, StringComparison.Ordinal);
        Assert.Contains("\"defaultRefused\": true", json, StringComparison.Ordinal);
    }

    [Fact]
    public void A_parameter_tested_for_null_that_a_null_still_gets_past_says_why()
    {
        using var folder = Generated(OrderCard);

        var output = Run(folder, "explain", "shop.order_card", "@note").Output;

        Assert.Contains("a caller may pass it as null\n", output, StringComparison.Ordinal);
        Assert.Contains("\n  null null-accepted at procedures.sql:3:18: the body tests it for null, but a null argument may still not fail the call: a NULL @note reaches the RETURN at procedures.sql:3:18 with no error\n    | IF @note IS NULL RETURN;\n", output, StringComparison.Ordinal);
        Assert.EndsWith("  page null-accepted: https://haruspex.tools/reasons/null-accepted\n", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("shop.nothing", null, "error HAR6038: shop.nothing is neither an object nor a type in generated/haruspex.ir.json; the file's object is shop.order_summary. Name a procedure as schema.name,")]
    [InlineData("order_summary", null, "generated/haruspex.ir.json; the nearest is shop.order_summary. ")]
    [InlineData("[sales].[ORDER_SUMMARY]", null, "generated/haruspex.ir.json; the nearest is shop.order_summary. ")]
    [InlineData("shop.older_summary", null, "generated/haruspex.ir.json; the nearest is shop.order_summary. ")]
    [InlineData("shop.order_summary", "last_shipping", "error HAR6038: shop.order_summary has no field last_shipping; its fields are line_count, total, last_shipped and placed_at.")]
    [InlineData("shop.order_summary", "@id", "error HAR6038: shop.order_summary has no parameter @id; its parameters are @order_id.")]
    public void What_isn_t_in_the_ir_is_a_usage_error_naming_what_is(string target, string? field, string expected)
    {
        using var folder = Generated();

        var (exitCode, _, error) = Run(folder, field is null ? ["explain", target] : ["explain", target, field]);

        Assert.Equal(HaruspexCli.ExitCodes.Usage, exitCode);
        Assert.Contains(expected, error, StringComparison.Ordinal);
    }

    [Fact]
    public void An_object_that_isn_t_there_is_answered_with_the_nearest_or_with_how_many_there_are()
    {
        using var folder = Generated(string.Join("\nGO\n", Enumerable.Range(10, 11).Select(i => $"CREATE PROCEDURE shop.basket{i} AS SELECT 1 AS one;")));

        Assert.Contains("; the nearest is shop.basket15. Name a procedure", Run(folder, "explain", "shop.casket15").Error, StringComparison.Ordinal);
        Assert.Contains("; the file has 11 objects. Name a procedure", Run(folder, "explain", "shop.nothing").Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("db")]
    [InlineData("-")]
    [InlineData(".")]
    public void A_name_too_short_to_be_near_another_is_not_called_the_nearest(string target)
    {
        using var folder = Generated("CREATE PROCEDURE shop.p AS SELECT 1 AS one;");

        Assert.Contains("; the file's object is shop.p. Name a procedure", Run(folder, "explain", target).Error, StringComparison.Ordinal);
    }

    [Fact]
    public void With_no_ir_written_yet_it_says_to_generate_first()
    {
        using var folder = new TempDirectory();
        folder.File("haruspex.json", Config);

        var (exitCode, _, error) = Run(folder, "explain", "shop.order_summary");

        Assert.Equal(HaruspexCli.ExitCodes.Failed, exitCode);
        Assert.Contains("error HAR6037: no IR at generated/haruspex.ir.json: run haruspex generate first, or name the file with --ir.", error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_value_read_from_json_at_a_path_names_the_step_that_may_find_nothing_in_text_and_in_json()
    {
        using var folder = Generated(OrderSummary + """

            GO
            CREATE PROCEDURE shop.last_line AS
            SELECT JSON_VALUE((SELECT TOP (1) l.shipped_at FROM shop.order_line AS l ORDER BY l.line_id FOR JSON PATH, WITHOUT_ARRAY_WRAPPER), '$.shipped_at') AS shipped;
            """);

        var text = Run(folder, "explain", "shop.last_line", "shipped").Output;
        using var json = JsonDocument.Parse(Run(folder, "explain", "shop.last_line", "shipped", "--json").Output);

        Assert.Contains("null json-null-or-absent at procedures.sql:", text, StringComparison.Ordinal);
        Assert.Contains("it is read from JSON, which may hold null or nothing there: `$.shipped_at` is left out when it is null", text, StringComparison.Ordinal);
        var reason = Assert.Single(Assert.Single(json.RootElement.GetProperty("fields").EnumerateArray()).GetProperty("nullableBecause").EnumerateArray(), r => r.GetProperty("rule").GetString() == "json-null-or-absent");
        Assert.Equal("`$.shipped_at` is left out when it is null", reason.GetProperty("detail").GetString());
    }

    [Fact]
    public void Json_carries_its_version_and_the_ir_s_codes_with_each_step_s_line()
    {
        using var folder = Generated();

        var (exitCode, output, _) = Run(folder, "explain", "shop.order_summary", "line_count", "--json");

        Assert.Equal(0, exitCode);
        using var json = JsonDocument.Parse(output);
        var root = json.RootElement;
        Assert.Equal("https://haruspex.tools/schemas/main/haruspex.explain.schema.json", root.GetProperty("$schema").GetString());
        Assert.Equal(1, root.GetProperty("version").GetInt32());
        var field = Assert.Single(root.GetProperty("fields").EnumerateArray());
        Assert.Equal("line_count", field.GetProperty("path").GetString());
        Assert.True(field.GetProperty("surprise").GetBoolean());
        var reason = Assert.Single(field.GetProperty("nullableBecause").EnumerateArray());
        Assert.Equal("count-overflow", reason.GetProperty("rule").GetString());
        Assert.Equal("https://haruspex.tools/reasons/count-overflow", reason.GetProperty("page").GetString());
        Assert.Equal("SELECT count(l.line_id) AS line_count,", reason.GetProperty("line").GetString());
        Assert.Equal("haruspex explain shop.order_summary line_count", field.GetProperty("explain").GetString());
        Assert.Contains("COUNT_BIG", field.GetProperty("waysOut")[0].GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_combined_field_shows_each_database_s_side_labelled_with_its_source()
    {
        using var folder = Generated();
        folder.File("release/db/tables.sql", Tables);
        folder.File("release/db/procedures.sql", OrderSummary.Replace("p.placed_at", "p.order_id", StringComparison.Ordinal));
        Assert.Equal(0, Run(folder, "generate", "--baseline", "release/db").ExitCode);

        var (exitCode, output, _) = Run(folder, "explain", "shop.order_summary", "placed_at", "--config", "haruspex.json");

        Assert.Equal(0, exitCode);
        Assert.Contains("  baseline (release/db): doesn't return the key\n", output, StringComparison.Ordinal);
        Assert.Contains("  candidate (db): datetime2(0), always, never null\n    from shop.customer_order.placed_at (datetime2(0)), declared at tables.sql:3:5\n", output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_baseline_side_standing_for_types_of_different_SQL_types_says_no_one_is_recorded_not_that_it_isn_t_a_scalar()
    {
        // The baseline returns ref as an int from one branch and a decimal(9,2) from the other: its side has no one SQL type.
        const string Now = "CREATE PROCEDURE shop.order_ref @order_id int AS\nSELECT o.order_id AS ref FROM shop.customer_order AS o;";
        using var folder = Generated(Now);
        folder.File("release/db/tables.sql", Tables);
        folder.File("release/db/procedures.sql", """
            CREATE PROCEDURE shop.order_ref @order_id int AS
            IF @order_id = 1 SELECT o.order_id AS ref FROM shop.customer_order AS o
            ELSE SELECT l.price AS ref FROM shop.order_line AS l;
            """);
        Assert.Equal(0, Run(folder, "generate", "--baseline", "release/db").ExitCode);

        var output = Run(folder, "explain", "shop.order_ref", "ref").Output;

        Assert.Contains("  baseline (release/db): no one SQL type recorded, always, never null\n", output, StringComparison.Ordinal);
        Assert.Contains("    from shop.customer_order.order_id (int), declared at tables.sql:2:5\n", output, StringComparison.Ordinal);
        Assert.Contains("    from shop.order_line.price (decimal(9,2)), declared at tables.sql:9:5\n", output, StringComparison.Ordinal);
        Assert.Contains("  candidate (db): int, always, never null\n", output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_side_of_a_value_that_isn_t_a_scalar_says_no_one_SQL_type_is_recorded()
    {
        // JSON text built by FOR JSON is typed by its content, not as a scalar, so the IR records no SQL type for it.
        const string Lines = "(SELECT l.line_id FROM shop.order_line AS l WHERE l.order_id = o.order_id FOR JSON PATH) AS lines";
        using var folder = Generated($"CREATE PROCEDURE shop.order_lines AS\nSELECT o.order_id, {Lines} FROM shop.customer_order AS o;");
        folder.File("release/db/tables.sql", Tables);
        folder.File("release/db/procedures.sql", "CREATE PROCEDURE shop.order_lines AS\nSELECT o.order_id FROM shop.customer_order AS o;");
        Assert.Equal(0, Run(folder, "generate", "--baseline", "release/db").ExitCode);

        var output = Run(folder, "explain", "shop.order_lines", "lines").Output;

        Assert.Contains("  baseline (release/db): doesn't return the key\n", output, StringComparison.Ordinal);
        Assert.Contains("  candidate (db): no one SQL type recorded, always, may be null\n", output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_combined_key_left_out_when_null_says_why_it_is_never_null_though_its_side_may_be_null()
    {
        // The column may be null, but FOR JSON leaves the key out then, so neither database sends the key as null.
        using var folder = Generated("CREATE PROCEDURE shop.line_dates AS\nSELECT l.line_id, l.shipped_at FROM shop.order_line AS l FOR JSON PATH;");
        folder.File("release/db/tables.sql", Tables);
        folder.File("release/db/procedures.sql", "CREATE PROCEDURE shop.line_dates AS\nSELECT l.line_id FROM shop.order_line AS l FOR JSON PATH;");
        Assert.Equal(0, Run(folder, "generate", "--baseline", "release/db").ExitCode);

        var output = Run(folder, "explain", "shop.line_dates", "shipped_at").Output;

        Assert.Contains("  candidate (db): datetime2(0), omitted-when-null, may be null\n", output, StringComparison.Ordinal);
        Assert.Contains(
            "  combined: datetime2(0), optional, never null in either, since SQL Server leaves the key out where its value is null: as wide as both, so the application accepts what either database returns\n",
            output,
            StringComparison.Ordinal);
    }

    [Fact]
    public void A_combined_key_that_may_be_null_on_one_side_and_is_sent_as_null_says_null_where_either_may_be()
    {
        // With INCLUDE_NULL_VALUES the key arrives as null, so the combined key may be null and no reason for never null is given.
        using var folder = Generated("CREATE PROCEDURE shop.line_dates AS\nSELECT l.line_id, l.shipped_at FROM shop.order_line AS l FOR JSON PATH, INCLUDE_NULL_VALUES;");
        folder.File("release/db/tables.sql", Tables);
        folder.File("release/db/procedures.sql", "CREATE PROCEDURE shop.line_dates AS\nSELECT l.line_id FROM shop.order_line AS l FOR JSON PATH, INCLUDE_NULL_VALUES;");
        Assert.Equal(0, Run(folder, "generate", "--baseline", "release/db").ExitCode);

        var output = Run(folder, "explain", "shop.line_dates", "shipped_at").Output;

        Assert.Contains("  combined: datetime2(0), optional, null where either may be: as wide as both,", output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_baseline_read_from_an_ir_that_records_no_source_columns_is_said_to_have_no_derivations()
    {
        using var folder = Generated();
        var ir = Path.Combine(folder.Path, "generated", HaruspexCli.IrFileName);
        var old = IrJsonReader.Read(File.ReadAllText(ir));
        var stripped = old with
        {
            Source = old.Source with { Files = [], Path = null, WrittenBy = null },
            Types = old.Types.ToDictionary(t => t.Key, t => t.Value with { Fields = [.. t.Value.Fields.Select(f => f with { From = [] })] }),
        };
        folder.File("release/haruspex.ir.json", IrJsonWriter.Write(stripped));
        Assert.Equal(0, Run(folder, "generate", "--baseline", "release/haruspex.ir.json").ExitCode);

        var (_, output, _) = Run(folder, "explain", "shop.order_summary", "last_shipped");

        Assert.Contains("  baseline (release/haruspex.ir.json): datetime2(0), always, may be null\n    the baseline was read from an IR that doesn't say where its fields came from\n", output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_parameter_passed_to_a_callee_whose_json_can_t_be_taken_names_the_callee_its_reason_and_what_to_change()
    {
        using var folder = Generated(OrderSummary + """

            GO
            CREATE PROCEDURE shop.read_notes @notes varchar(max) AS SELECT JSON_VALUE(@notes, '$.gift') AS gift;
            GO
            CREATE PROCEDURE shop.take_notes @notes nvarchar(max) AS SELECT JSON_VALUE(@notes, '$.mode') AS mode; EXEC shop.read_notes @notes = @notes;
            """);

        var output = Run(folder, "explain", "shop.take_notes", "@notes").Output;

        Assert.Contains("isn't inferred (callee) at procedures.sql:", output, StringComparison.Ordinal);
        Assert.Contains("@notes is passed whole to shop.read_notes's @notes, which is of varchar(max): the text is converted to its code page", output, StringComparison.Ordinal);
        Assert.Contains("  to have it inferred, change the call or the callee where the note says what stops it (the callee, its parameter's type, OUTPUT, a cycle), or declare its schema under \"parameters\" in the config file\n", output, StringComparison.Ordinal);
    }

    [Fact]
    public void An_output_parameter_is_said_to_be_one()
    {
        using var folder = Generated(OrderSummary + "\nGO\nCREATE PROCEDURE shop.count_lines @order_id int, @lines int OUTPUT AS SELECT @lines = count(*) FROM shop.order_line AS l WHERE l.order_id = @order_id;");

        var output = Run(folder, "explain", "shop.count_lines", "@lines").Output;

        Assert.Contains("  an OUTPUT parameter: the procedure may set it, and its function returns the value it ends with, which may be null\n", output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_script_edited_since_the_ir_was_written_shows_no_line_only_the_reference()
    {
        using var folder = Generated();
        folder.File("db/procedures.sql", "-- A line added above the procedure moves every line of it down.\n" + OrderSummary);

        var (exitCode, output, _) = Run(folder, "explain", "shop.order_summary", "last_shipped");

        Assert.Equal(0, exitCode);
        Assert.Contains("  null unmatched-row at procedures.sql:7:11: it comes from the optional side of an outer join, which has no row when nothing matches\n  null empty-aggregate", output, StringComparison.Ordinal);
        Assert.Contains("    | shipped_at datetime2(0) NULL,\n", output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_location_outside_the_project_or_absolute_is_never_followed_even_with_its_hash_recorded()
    {
        using var folder = Generated();
        using var outside = new TempDirectory();
        var secret = outside.File("secret.sql", "the line nobody should see");
        var ir = Path.Combine(folder.Path, "generated", HaruspexCli.IrFileName);
        var document = IrJsonReader.Read(File.ReadAllText(ir));
        var relative = Path.GetRelativePath(Path.Combine(folder.Path, "db"), secret).Replace('\\', '/');
        var hash = Assert.IsType<string>(ScriptFiles.Sha256(secret));
        string[] places = [relative, secret.Replace('\\', '/')];
        foreach (var place in places)
        {
            var edited = document with
            {
                Source = document.Source with { Files = document.Source.Files.Concat([new KeyValuePair<string, string>(place, hash)]).ToEquatableMap(f => f.Key, f => f.Value) },
                Types = document.Types.ToDictionary(t => t.Key, t => t.Value with { Fields = [.. t.Value.Fields.Select(f => f with { NullableBecause = [.. f.NullableBecause.Select(r => r with { At = place + ":1:1" })] })] }),
            };
            File.WriteAllText(ir, IrJsonWriter.Write(edited));

            var output = Run(folder, "explain", "shop.order_summary", "last_shipped").Output;

            Assert.DoesNotContain("nobody", output, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_control_character_from_the_sql_is_printed_as_an_escape_never_raw()
    {
        using var folder = Generated(OrderSummary.Replace("max(l.shipped_at) AS last_shipped,", "max(l.shipped_at) AS last_shipped, -- \u001b]0;title\u0007\u001b[31m", StringComparison.Ordinal));

        var output = Run(folder, "explain", "shop.order_summary", "last_shipped").Output;

        Assert.Contains("| max(l.shipped_at) AS last_shipped, -- \\x1B]0;title\\x07\\x1B[31m\n", output, StringComparison.Ordinal);
        Assert.DoesNotContain('\u001b', output);
    }

    [Theory]
    [InlineData("[shop].[order_summary]")]
    [InlineData("Shop.Order_Summary")]
    [InlineData("OrderSummary")]
    public void An_object_is_named_as_sql_server_reads_a_name_in_brackets_or_any_case_or_by_its_generated_name(string name)
    {
        using var folder = Generated();

        var (exitCode, output, _) = Run(folder, "explain", name, "line_count");

        Assert.Equal(0, exitCode);
        Assert.StartsWith("shop.order_summary line_count: ", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_objects_that_differ_only_in_case_are_refused_by_a_name_that_matches_both_as_written_by_neither()
    {
        // A case-sensitive database could hold both; this one can't, so the IR is given the second by hand.
        using var folder = Generated();
        var ir = Path.Combine(folder.Path, "generated", HaruspexCli.IrFileName);
        var document = IrJsonReader.Read(File.ReadAllText(ir));
        File.WriteAllText(ir, IrJsonWriter.Write(document with { Objects = [.. document.Objects, document.Objects[0] with { Id = "shop.Order_Summary", Name = "OrderSummaryAgain" }] }));

        var (exitCode, _, error) = Run(folder, "explain", "SHOP.ORDER_SUMMARY");

        Assert.Equal(HaruspexCli.ExitCodes.Usage, exitCode);
        Assert.Contains("error HAR6038: SHOP.ORDER_SUMMARY names shop.Order_Summary and shop.order_summary, which differ only in case.", error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_combined_field_both_databases_give_alike_is_said_to_be_so()
    {
        using var folder = Generated();
        folder.File("release/db/tables.sql", Tables);
        folder.File("release/db/procedures.sql", OrderSummary);
        Assert.Equal(0, Run(folder, "generate", "--baseline", "release/db").ExitCode);

        var output = Run(folder, "explain", "shop.order_summary", "line_count").Output;

        Assert.Contains("  both databases (release/db and db) give it exactly as it is\n", output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_key_another_of_the_baseline_s_types_lacks_names_that_cause_beside_sides_that_always_send_it()
    {
        // Both sides say the key is always there, never null, so the reason must not be that one leaves it out
        // when null where the other sends null. The baseline's other branch doesn't return it.
        using var folder = Generated("CREATE PROCEDURE shop.order_when @order_id int AS\nSELECT o.order_id, o.placed_at FROM shop.customer_order AS o;");
        folder.File("release/db/tables.sql", Tables);
        folder.File("release/db/procedures.sql", """
            CREATE PROCEDURE shop.order_when @order_id int AS
            IF @order_id = 1 SELECT o.order_id, o.placed_at FROM shop.customer_order AS o
            ELSE SELECT o.order_id FROM shop.customer_order AS o;
            """);
        Assert.Equal(0, Run(folder, "generate", "--baseline", "release/db").ExitCode);

        var output = Run(folder, "explain", "shop.order_when", "placed_at").Output;
        var json = Run(folder, "explain", "shop.order_when", "placed_at", "--json").Output;

        Assert.Contains("  baseline (release/db): datetime2(0), always, never null\n", output, StringComparison.Ordinal);
        Assert.Contains("  candidate (db): datetime2(0), always, never null\n", output, StringComparison.Ordinal);
        Assert.Contains("  absent: another of the baseline's types at this place doesn't return the key\n", output, StringComparison.Ordinal);
        Assert.DoesNotContain("leaves it out when null", output, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(json);
        var field = Assert.Single(document.RootElement.GetProperty("fields").EnumerateArray());
        Assert.Equal("another of the baseline's types at this place doesn't return the key", field.GetProperty("absent").GetString());
    }

    [Fact]
    public void A_key_only_one_database_returns_is_said_so_in_text_and_json_and_a_key_that_is_never_left_out_has_no_absent()
    {
        using var folder = Generated();
        folder.File("release/db/tables.sql", Tables);
        folder.File("release/db/procedures.sql", OrderSummary.Replace("p.placed_at", "p.order_id", StringComparison.Ordinal));
        Assert.Equal(0, Run(folder, "generate", "--baseline", "release/db").ExitCode);

        var output = Run(folder, "explain", "shop.order_summary", "placed_at").Output;
        using var placed = JsonDocument.Parse(Run(folder, "explain", "shop.order_summary", "placed_at", "--json").Output);
        using var count = JsonDocument.Parse(Run(folder, "explain", "shop.order_summary", "line_count", "--json").Output);

        Assert.Contains("  absent: the baseline's types this one accepts don't return the key\n", output, StringComparison.Ordinal);
        Assert.Equal("the baseline's types this one accepts don't return the key", placed.RootElement.GetProperty("fields")[0].GetProperty("absent").GetString());
        Assert.False(count.RootElement.GetProperty("fields")[0].TryGetProperty("absent", out _));
    }

    [Fact]
    public void A_declared_key_both_databases_give_alike_names_only_the_declaration_not_a_cause_of_combining()
    {
        // Each database's own field may be left out, as the column's declared schema doesn't require the key; combining made
        // nothing optional, so "one of the two databases doesn't return the key" would contradict "give it exactly as it is".
        const string Prefs = "CREATE TABLE shop.prefs (pref_id int NOT NULL PRIMARY KEY, options nvarchar(max) NULL);";
        const string Procedure = "CREATE PROCEDURE shop.pref_options AS\nSELECT p.pref_id, json_query(p.options) AS options FROM shop.prefs AS p FOR JSON PATH;";
        using var folder = new TempDirectory();
        folder.File("haruspex.json", """{ "source": "db", "out": "generated", "schemas": { "shop": { "include": ["*"] } }, "columns": { "shop.prefs.options": { "jsonSchema": "options.schema.json" } } }""");
        folder.File("options.schema.json", """{ "type": "object", "properties": { "note": { "type": "string" } }, "additionalProperties": false }""");
        folder.File("db/tables.sql", Prefs);
        folder.File("db/procedures.sql", Procedure);
        folder.File("release/db/tables.sql", Prefs);
        folder.File("release/db/procedures.sql", Procedure);
        Assert.Equal(0, Run(folder, "generate", "--baseline", "release/db").ExitCode);

        var output = Run(folder, "explain", "shop.pref_options", "options.note").Output;

        Assert.Contains("  both databases (release/db and db) give it exactly as it is\n", output, StringComparison.Ordinal);
        Assert.Contains("  absent: the schema a column is declared to hold doesn't require the key\n", output, StringComparison.Ordinal);
    }

    [Fact]
    public void Results_that_are_declared_or_unknown_are_said_to_be_so_and_not_to_be_as_columns_declare()
    {
        const string Procedures = """
            CREATE PROCEDURE shop.run_it @s nvarchar(200) AS EXEC (@s);
            GO
            CREATE PROCEDURE shop.told @s nvarchar(200) AS EXEC (@s);
            GO
            CREATE PROCEDURE shop.calls AS
            SELECT max(l.shipped_at) AS last_shipped FROM shop.order_line AS l;
            EXEC shop.told N'SELECT 1 AS n';
            """;
        using var folder = Generated(Procedures);
        folder.File("haruspex.json", Config[..^2] + """, "procedures": { "shop.told": { "results": { "rowset": { "type": "object", "properties": { "n": { "type": "integer" } }, "required": ["n"] } }, "why": "every caller sends this" } } }""");
        var (exitCode, _, error) = Run(folder, "generate");
        Assert.True(exitCode == 0, error);
        const string Where = "declared, not inferred, under procedures[\"shop.told\"].results in the config file, or in the SQL (haruspex.results)";

        Assert.StartsWith("shop.run_it: its result sets are unknown.\n  unknown results (dynamic-sql) at ", Run(folder, "explain", "shop.run_it").Output, StringComparison.Ordinal);
        Assert.Equal($"shop.told: its results are {Where}: every caller sends this\n", Run(folder, "explain", "shop.told").Output);
        Assert.StartsWith(
            $"shop.calls: its results include those of shop.told, {Where}.\nshop.calls: 1 field differs from what its columns declare.\n",
            Run(folder, "explain", "shop.calls").Output,
            StringComparison.Ordinal);
    }
}
