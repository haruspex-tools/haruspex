using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// Two documents combined (<see cref="IrCombination"/>): the types a new application is generated with when it may meet the
/// database before its change (the baseline) or after it (the candidate). Results widen, so every value either database returns
/// is accepted; parameters narrow, so every call the function makes is one both procedures take; and what can't be bridged in
/// one call is reported and left out. Each case infers the same procedure from two versions of its SQL, as a change to a database
/// would; <c>CombinedTypesTests</c>, in the differential tests, calls pairs like them through the combined functions on a server.
/// </summary>
public partial class IrCombinationTests
{
    private const string Orders = """
        CREATE TABLE shop.orders (
            order_id int NOT NULL PRIMARY KEY,
            customer nvarchar(50) NOT NULL,
            note nvarchar(200) NULL,
            status varchar(10) NOT NULL CHECK (status IN ('open', 'closed')),
            channel varchar(10) NULL,
            qty tinyint NOT NULL,
            total decimal(10, 2) NOT NULL);
        """;

    private const string GetOrder = "CREATE PROCEDURE shop.get_order @order_id int AS SELECT o.order_id, o.status FROM shop.orders AS o WHERE o.order_id = @order_id;";

    private static IrDocument Infer(string procedures, string tables = Orders) =>
        InferProcedure.Infer("shop.*", ("tables.sql", tables), ("procedures.sql", procedures));

    private static IrCombined Combine(IrDocument baseline, IrDocument candidate, bool strict = false) =>
        IrCombination.Of(baseline, candidate, new IrFitOptions { StrictObjects = strict });

    private static string Edit(string text, string from, string to)
    {
        Assert.Contains(from, text, StringComparison.Ordinal);
        return text.Replace(from, to, StringComparison.Ordinal);
    }

    /// <summary>The field of the combined document's first result's row type, by name.</summary>
    private static IrField Field(IrDocument document, string procedure, string name, int set = 0)
    {
        var result = document.Objects.Single(o => o.Id == procedure).Results![set];
        var row = (IrRef)((IrArray)result.Type).Items;
        return document.Types[row.Name].Fields.Single(f => f.Name == name);
    }

    private static IrParameter Parameter(IrDocument document, string procedure, string name) =>
        document.Objects.Single(o => o.Id == procedure).Parameters.Single(p => p.Name == name);

    /// <summary>
    /// The combined document fits both databases, as the fits-within operation judges it: an application built against it meeting
    /// either refuses nothing. Every case asserts it.
    /// </summary>
    private static void FitsBoth(IrCombined combined, IrDocument baseline, IrDocument candidate, bool strict = false)
    {
        var options = new IrFitOptions { StrictObjects = strict };
        foreach (var database in new[] { baseline, candidate })
        {
            var refused = IrFit.Of(combined.Document, database, options).Where(f => f.Verdict == IrFitVerdict.Refused).ToList();
            Assert.True(refused.Count == 0, string.Join("\n", refused));
        }
    }

    [Fact]
    public void A_document_combined_with_itself_says_what_it_says_and_names_its_baseline_with_no_field_s_sides_repeated()
    {
        var document = Infer(GetOrder);

        var combined = Combine(document, document);

        // Every field as both give it, so no field repeats it as its sides.
        Assert.Empty(combined.Findings);
        Assert.Equal(document with { Source = document.Source with { Baseline = document.Source } }, combined.Document);
    }

    [Fact]
    public void A_key_only_the_candidate_returns_may_be_left_out_and_a_value_set_that_grew_is_the_union()
    {
        // The example: { order_id, status } before, { order_id, status, channel } after, and 'held' a new status.
        var baseline = Infer(GetOrder);
        var candidate = Infer(Edit(GetOrder, "o.status FROM", "o.status, o.channel FROM"), Edit(Orders, "('open', 'closed')", "('open', 'closed', 'held')"));

        var combined = Combine(baseline, candidate);

        Assert.Empty(combined.Findings);
        var channel = Field(combined.Document, "shop.get_order", "channel");
        Assert.Equal(IrPresence.Optional, channel.Presence);
        Assert.True(channel.Nullable);
        Assert.Equal(["closed", "held", "open"], ((IrScalar)Field(combined.Document, "shop.get_order", "status").Type).Facets!.Values!.Items.Select(v => v.Text).Order(StringComparer.Ordinal));
        FitsBoth(combined, baseline, candidate);
        FitsBoth(combined, baseline, candidate, strict: true);
    }

    [Fact]
    public void A_combined_field_keeps_each_database_s_side_a_key_one_lacks_has_no_side_there_and_one_both_give_alike_has_none()
    {
        var baseline = Infer(GetOrder);
        var candidate = Infer(Edit(GetOrder, "o.status FROM", "o.status, o.channel FROM"));

        var combined = Combine(baseline, candidate);

        var channel = Field(combined.Document, "shop.get_order", "channel");
        var only = Assert.IsType<IrCandidateOnly>(channel.Sides);
        Assert.Equal(IrPresence.Always, only.Candidate.Presence);
        Assert.Equal(["shop.orders.channel"], only.Candidate.From.Select(c => c.Column));
        var status = Field(combined.Document, "shop.get_order", "status");
        Assert.Null(status.Sides);
        Assert.Equal(["shop.orders.status"], status.From.Select(c => c.Column));
    }

    [Fact]
    public void A_key_only_the_baseline_returns_may_be_left_out()
    {
        var baseline = Infer(Edit(GetOrder, "o.status FROM", "o.status, o.qty FROM"));
        var candidate = Infer(GetOrder);

        var combined = Combine(baseline, candidate);

        var qty = Field(combined.Document, "shop.get_order", "qty");
        Assert.Equal(IrPresence.Optional, qty.Presence);
        Assert.False(qty.Nullable);
        FitsBoth(combined, baseline, candidate);
    }

    [Fact]
    public void A_value_nullable_in_either_is_nullable_and_a_length_is_the_longer()
    {
        var baseline = Infer(Edit(GetOrder, "o.status FROM", "o.status, o.customer FROM"));
        var candidate = Infer(Edit(GetOrder, "o.status FROM", "o.status, o.customer FROM"), Edit(Orders, "customer nvarchar(50) NOT NULL", "customer nvarchar(80) NULL"));

        var combined = Combine(baseline, candidate);

        var customer = Field(combined.Document, "shop.get_order", "customer");
        Assert.True(customer.Nullable);
        Assert.Equal(IrPresence.Always, customer.Presence);
        Assert.Equal(80, ((IrScalar)customer.Type).Facets!.Length!.Value);
        FitsBoth(combined, baseline, candidate);
        FitsBoth(combined, candidate, baseline);
    }

    [Fact]
    public void A_fixed_length_in_utf_8_bytes_is_a_minimum_only_of_the_code_units_those_bytes_can_hold()
    {
        // char(8) of UTF-8 holding two emoji is 8 bytes but 4 UTF-16 code units (observed in the differential tests'
        // A_string_s_length_is_counted_by_the_server_in_code_units_or_bytes_and_by_zod_in_code_points): at least 3, not 8.
        const string Codes = "CREATE TABLE shop.codes (id int NOT NULL PRIMARY KEY, code char(8) COLLATE Latin1_General_100_CI_AS_SC_UTF8 NOT NULL);";
        const string List = "CREATE PROCEDURE shop.list_codes AS SELECT c.code FROM shop.codes AS c;";
        var baseline = Infer(List, Codes);
        var candidate = Infer(List, Edit(Codes, "char(8)", "char(10)"));

        var combined = Combine(baseline, candidate);

        var facets = ((IrScalar)Field(combined.Document, "shop.list_codes", "code").Type).Facets!;
        Assert.Equal((10, false, IrByteEncoding.Utf8), (facets.Length!.Value, facets.Length.IsFixed, facets.Length.Encoding));
        Assert.Equal(3, facets.MinLength!.Value);
        FitsBoth(combined, baseline, candidate);
    }

    [Fact]
    public void Minima_in_different_units_that_imply_neither_combine_as_the_fewer_code_units_both_hold()
    {
        // A CHECK of LEN >= 4 under Latin1_General_100_CI_AS is 4 code units; under _SC, 3 code points, which are at least 3 code
        // units. Neither implies the other, and both hold at least 3 code units.
        const string Codes = "CREATE TABLE shop.codes (id int NOT NULL PRIMARY KEY, code nvarchar(20) COLLATE Latin1_General_100_CI_AS NOT NULL CHECK (LEN(code) >= 4));";
        const string List = "CREATE PROCEDURE shop.list_codes AS SELECT c.code FROM shop.codes AS c;";
        var baseline = Infer(List, Codes);
        var candidate = Infer(List, Edit(Edit(Codes, "_CI_AS ", "_CI_AS_SC "), ">= 4", ">= 3"));

        var combined = Combine(baseline, candidate);

        var least = ((IrScalar)Field(combined.Document, "shop.list_codes", "code").Type).Facets!.MinLength!;
        Assert.Equal((3, IrLengthUnit.Utf16), (least.Value, least.Unit));
        FitsBoth(combined, baseline, candidate);
    }

    [Fact]
    public void A_fixed_length_in_utf_16_code_units_is_a_minimum_of_as_many()
    {
        // A stored nchar(4) is always 4 code units (observed in the differential tests'
        // A_string_s_length_is_counted_by_the_server_in_code_units_or_bytes_and_by_zod_in_code_points).
        const string Codes = "CREATE TABLE shop.codes (id int NOT NULL PRIMARY KEY, code nchar(4) NOT NULL);";
        const string List = "CREATE PROCEDURE shop.list_codes AS SELECT c.code FROM shop.codes AS c;";
        var baseline = Infer(List, Codes);
        var candidate = Infer(List, Edit(Codes, "nchar(4)", "nchar(6)"));

        var combined = Combine(baseline, candidate);

        Assert.Equal(4, ((IrScalar)Field(combined.Document, "shop.list_codes", "code").Type).Facets!.MinLength!.Value);
        FitsBoth(combined, baseline, candidate);
    }

    [Fact]
    public void A_value_of_another_kind_is_a_union_of_both()
    {
        var baseline = Infer(Edit(GetOrder, "o.status FROM", "o.status, o.qty AS amount FROM"));
        var candidate = Infer(Edit(GetOrder, "o.status FROM", "o.status, o.customer AS amount FROM"));

        var combined = Combine(baseline, candidate);

        var amount = Assert.IsType<IrUnion>(Field(combined.Document, "shop.get_order", "amount").Type);
        Assert.Equal([IrScalarKind.String, IrScalarKind.Number], amount.Variants.Select(v => ((IrScalar)v).Kind));
        FitsBoth(combined, baseline, candidate);
    }

    [Fact]
    public void Integers_of_another_size_are_the_wider()
    {
        var baseline = Infer(Edit(GetOrder, "o.status FROM", "o.status, o.qty FROM"));
        var candidate = Infer(Edit(GetOrder, "o.status FROM", "o.status, o.qty FROM"), Edit(Orders, "qty tinyint", "qty smallint"));

        var combined = Combine(baseline, candidate);

        Assert.Equal(IrFormat.Int16, ((IrScalar)Field(combined.Document, "shop.get_order", "qty").Type).Format);
        FitsBoth(combined, baseline, candidate);
        FitsBoth(Combine(candidate, baseline), candidate, baseline);
    }

    [Fact]
    public void A_trailing_result_set_in_only_one_may_be_missing_against_the_other()
    {
        var one = Infer(GetOrder);
        var two = Infer(Edit(GetOrder, "= @order_id;", "= @order_id; SELECT o.qty FROM shop.orders AS o;"));

        foreach (var (baseline, candidate) in new[] { (one, two), (two, one) })
        {
            var combined = Combine(baseline, candidate);

            Assert.Empty(combined.Findings);
            var results = combined.Document.Objects.Single().Results!;
            Assert.Equal(2, results.Count);
            Assert.False(results[0].MayBeAbsentOrMissing);
            Assert.Equal([IrNullRule.NotInBoth], results[1].MissingBecause.Select(r => r.Rule));
            FitsBoth(combined, baseline, candidate);
            FitsBoth(combined, baseline, candidate, strict: true);
        }
    }

    [Fact]
    public void A_parameter_only_the_candidate_has_is_left_out_while_it_has_a_default()
    {
        var baseline = Infer(GetOrder);
        var candidate = Infer(Edit(GetOrder, "@order_id int AS", "@order_id int, @channel varchar(10) = 'web' AS"));

        var combined = Combine(baseline, candidate);

        Assert.Empty(combined.Findings);
        Assert.Equal(["@order_id"], combined.Document.Objects.Single().Parameters.Select(p => p.Name));
        FitsBoth(combined, baseline, candidate);
    }

    [Fact]
    public void A_parameter_only_the_baseline_has_is_left_out_while_it_has_a_default()
    {
        var baseline = Infer(Edit(GetOrder, "@order_id int AS", "@order_id int, @channel varchar(10) = 'web' AS"));
        var candidate = Infer(GetOrder);

        var combined = Combine(baseline, candidate);

        Assert.Empty(combined.Findings);
        Assert.Equal(["@order_id"], combined.Document.Objects.Single().Parameters.Select(p => p.Name));
        FitsBoth(combined, baseline, candidate);
    }

    [Fact]
    public void A_new_required_parameter_can_t_be_bridged_and_its_procedure_is_left_out()
    {
        var baseline = Infer(GetOrder);
        var candidate = Infer(Edit(GetOrder, "@order_id int AS", "@order_id int, @channel varchar(10) AS"));

        var combined = Combine(baseline, candidate);

        Assert.Equal(
            ["unbridgeable: shop.get_order parameters[\"@channel\"]: gained the required parameter @channel, which the baseline's procedure doesn't take: give it a default first, or ship the change in two releases"],
            combined.Findings.Select(f => f.ToString()));
        Assert.Empty(combined.Document.Objects);
        Assert.Empty(combined.Document.Types);
    }

    [Fact]
    public void A_removed_parameter_the_baseline_requires_can_t_be_bridged()
    {
        var baseline = Infer(Edit(GetOrder, "@order_id int AS", "@order_id int, @channel varchar(10) AS"));
        var candidate = Infer(GetOrder);

        var combined = Combine(baseline, candidate);

        Assert.Equal(
            ["unbridgeable: shop.get_order parameters[\"@channel\"]: lost the parameter @channel, which the baseline's procedure requires: give it a default first, or ship the change in two releases"],
            combined.Findings.Select(f => f.ToString()));
        Assert.Empty(combined.Document.Objects);
    }

    [Fact]
    public void A_parameter_takes_the_narrower_of_two_types_and_may_be_left_out_only_when_both_have_a_default()
    {
        var baseline = Infer(Edit(GetOrder, "@order_id int AS", "@order_id int, @qty int = 1, @code nvarchar(20) = N'' AS"));
        var candidate = Infer(Edit(GetOrder, "@order_id int AS", "@order_id int, @qty tinyint = 1, @code nvarchar(10) AS"));

        var combined = Combine(baseline, candidate);

        Assert.Empty(combined.Findings);
        var qty = Parameter(combined.Document, "shop.get_order", "@qty");
        Assert.Equal((IrFormat.Uint8, true), (((IrScalar)qty.Type).Format, qty.HasDefault));
        var code = Parameter(combined.Document, "shop.get_order", "@code");
        Assert.Equal((10, false), (((IrScalar)code.Type).Facets!.Length!.Value, code.HasDefault));
        FitsBoth(combined, baseline, candidate);
        FitsBoth(Combine(candidate, baseline), candidate, baseline);
    }

    [Fact]
    public void A_parameter_of_another_kind_can_t_be_bridged()
    {
        var baseline = Infer(GetOrder);
        var candidate = Infer(Edit(GetOrder, "@order_id int AS", "@order_id uniqueidentifier AS").Replace("WHERE o.order_id = @order_id", "WHERE @order_id IS NOT NULL", StringComparison.Ordinal));

        var combined = Combine(baseline, candidate);

        Assert.Equal(
            ["unbridgeable: shop.get_order parameters[\"@order_id\"]: changed type from int to uniqueidentifier, which have no value in common the function could send: ship the change in two releases"],
            combined.Findings.Select(f => f.ToString()));
    }

    [Fact]
    public void A_procedure_in_only_one_database_is_left_out_and_said()
    {
        const string Other = "CREATE PROCEDURE shop.count_orders AS SELECT COUNT(*) AS n FROM shop.orders AS o;";
        var baseline = Infer(GetOrder + "\nGO\n" + Other.Replace("count_orders", "list_old", StringComparison.Ordinal));
        var candidate = Infer(GetOrder + "\nGO\n" + Other);

        var combined = Combine(baseline, candidate);

        Assert.Equal(
            [
                "only in the candidate: shop.count_orders: the baseline's database doesn't have it, so the application can't call it until the change is deployed",
                "only in the baseline: shop.list_old: the candidate's database doesn't have it, so the application can't call it once the change is deployed",
            ],
            combined.Findings.Select(f => f.ToString()));
        Assert.Equal(["shop.get_order"], combined.Document.Objects.Select(o => o.Id));
    }

    [Fact]
    public void A_key_gone_and_one_appeared_in_the_same_row_is_said_as_a_possible_rename_and_both_may_be_left_out()
    {
        var baseline = Infer(Edit(GetOrder, "o.status FROM", "o.status, o.customer AS customerName FROM"));
        var candidate = Infer(Edit(GetOrder, "o.status FROM", "o.status, o.customer AS customer_name FROM"));

        var combined = Combine(baseline, candidate);

        Assert.Equal(
            ["possible rename: shop.get_order results[0][]: customerName went and customer_name appeared; if it was renamed, read both until the baseline moves on"],
            combined.Findings.Select(f => f.ToString()));
        Assert.Equal(IrPresence.Optional, Field(combined.Document, "shop.get_order", "customerName").Presence);
        Assert.Equal(IrPresence.Optional, Field(combined.Document, "shop.get_order", "customer_name").Presence);
        FitsBoth(combined, baseline, candidate);
    }

    [Fact]
    public void A_result_that_changes_from_rows_to_JSON_can_t_be_bridged()
    {
        var baseline = Infer(GetOrder);
        var candidate = Infer(Edit(GetOrder, "= @order_id;", "= @order_id FOR JSON PATH;"));

        var combined = Combine(baseline, candidate);

        Assert.Equal(
            ["unbridgeable: shop.get_order results[0]: changed from rows to JSON, which one function can't read both ways: ship the change in two releases"],
            combined.Findings.Select(f => f.ToString()));
    }

    [Fact]
    public void A_JSON_key_left_out_when_null_in_one_and_sent_as_null_in_the_other_may_be_left_out_or_null()
    {
        const string Json = "CREATE PROCEDURE shop.get_card @order_id int AS SELECT o.order_id, o.note FROM shop.orders AS o WHERE o.order_id = @order_id FOR JSON PATH;";
        var baseline = Infer(Json);
        var candidate = Infer(Edit(Json, "FOR JSON PATH;", "FOR JSON PATH, INCLUDE_NULL_VALUES;"));

        foreach (var (a, b) in new[] { (baseline, candidate), (candidate, baseline) })
        {
            var combined = Combine(a, b);

            var note = Field(combined.Document, "shop.get_card", "note");
            Assert.Equal((IrPresence.Optional, true), (note.Presence, note.Nullable));
            FitsBoth(combined, a, b);
        }
    }

    [Fact]
    public void A_query_file_whose_text_changed_since_the_baseline_can_t_be_combined()
    {
        var document = Infer(GetOrder);
        var query = new IrObject("queries/find.sql", "Find", IrObjectKind.Query, "queries/find.sql:1:1", [], []) { Text = "SELECT 1 AS a;" };
        var baseline = document with { Objects = [.. document.Objects, query] };
        var candidate = document with { Objects = [.. document.Objects, query with { Text = "SELECT 2 AS a;" }] };

        var combined = Combine(baseline, candidate);

        Assert.Equal(
            ["unbridgeable: queries/find.sql: its text changed since the baseline, which says what the old text returns, not the new: give the baseline as a source, so that this text is read against it"],
            combined.Findings.Select(f => f.ToString()));
    }

    [Fact]
    public void An_output_parameter_is_output_only_where_both_are_and_one_of_another_type_can_t_be_bridged()
    {
        const string Count = "CREATE PROCEDURE shop.count_orders @n int OUTPUT, @m int AS SELECT @n = COUNT(*), @m = 1 FROM shop.orders AS o;";
        var baseline = Infer(Count);
        var candidate = Infer(Edit(Count, "@m int AS", "@m int OUTPUT AS"));

        var combined = Combine(baseline, candidate);

        Assert.Empty(combined.Findings);
        Assert.Equal([("@n", true), ("@m", false)], combined.Document.Objects.Single().Parameters.Select(p => (p.Name, p.IsOutput)));
        FitsBoth(combined, baseline, candidate);

        // Declared once, its value goes as the narrower type and comes back as that type, which the wider value doesn't fit.
        var wider = Infer(Edit(Count, "@n int OUTPUT", "@n bigint OUTPUT"));
        Assert.Equal(
            ["unbridgeable: shop.count_orders parameters[\"@n\"]: changed the type of the OUTPUT parameter @n from int to bigint: it is declared as one type, which can't both send only what both take and hold what both give back, so ship the change in two releases"],
            Combine(baseline, wider).Findings.Select(f => f.ToString()));
        Assert.Single(Combine(wider, baseline).Findings);
    }

    [Fact]
    public void Two_decimals_neither_of_which_holds_the_other_meet_at_the_fewer_places_on_each_side_of_the_point()
    {
        // decimal(9,3) and decimal(9,2) both take every decimal(8,2): six places before the point and two after.
        var baseline = Infer(Edit(GetOrder, "@order_id int AS", "@order_id int, @price decimal(9,3) AS"));
        var candidate = Infer(Edit(GetOrder, "@order_id int AS", "@order_id int, @price decimal(9,2) AS"));

        var combined = Combine(baseline, candidate);

        Assert.Empty(combined.Findings);
        var price = (IrScalar)Parameter(combined.Document, "shop.get_order", "@price").Type;
        Assert.Equal(("decimal(8,2)", 8, 2), (price.Sql, price.Facets!.Digits!.Precision, price.Facets.Digits.Scale));
        FitsBoth(combined, baseline, candidate);
    }

    [Fact]
    public void A_string_parameter_counted_in_another_unit_can_t_be_bridged_and_the_message_says_why()
    {
        var baseline = Infer(Edit(GetOrder, "@order_id int AS", "@order_id int, @code nvarchar(10) AS"));
        var candidate = Infer(Edit(GetOrder, "@order_id int AS", "@order_id int, @code varchar(10) AS"));

        Assert.Equal(
            ["unbridgeable: shop.get_order parameters[\"@code\"]: changed type from nvarchar(10) to varchar(10), whose lengths are counted in another unit, so what one takes can't be shown to be taken by the other (a character outside a code page is changed without an error): ship the change in two releases"],
            Combine(baseline, candidate).Findings.Select(f => f.ToString()));
    }

    [Fact]
    public void A_value_set_that_shrank_keeps_the_values_the_baseline_returns()
    {
        var baseline = Infer(GetOrder);
        var candidate = Infer(GetOrder, Edit(Orders, "('open', 'closed')", "('open')"));

        var combined = Combine(baseline, candidate);

        Assert.Equal(["closed", "open"], ((IrScalar)Field(combined.Document, "shop.get_order", "status").Type).Facets!.Values!.Items.Select(v => v.Text).Order(StringComparer.Ordinal));
        FitsBoth(combined, baseline, candidate);
    }

    [Fact]
    public void A_trailing_set_only_the_baseline_returns_without_a_name_of_its_own_is_set_aside_unless_objects_are_strict()
    {
        // The config file names the candidate's one set; the baseline, read with it, returns two, which it can't name.
        var named = Infer(GetOrder);
        var candidate = named with { Objects = [.. named.Objects.Select(o => o with { Results = [.. o.Results!.Select(r => r with { Name = "order" })] })] };
        var baseline = Infer(Edit(GetOrder, "= @order_id;", "= @order_id; SELECT o.qty FROM shop.orders AS o;"));

        var combined = Combine(baseline, candidate);

        Assert.Empty(combined.Findings);
        Assert.Equal(["order"], combined.Document.Objects.Single().SetNames!);
        FitsBoth(combined, baseline, candidate);
        Assert.Equal(
            ["unbridgeable: shop.get_order results: returns fewer result sets than the baseline, whose others have no names of their own beside the ones the config file gives now, and the function, with \"objects\": \"strict\", refuses a set it doesn't know: ship the change in two releases"],
            Combine(baseline, candidate, strict: true).Findings.Select(f => f.ToString()));
    }

    [Fact]
    public void A_query_file_whose_text_names_what_the_baseline_lacks_can_t_be_combined()
    {
        var document = Infer(GetOrder);
        var query = new IrObject("queries/find.sql", "Find", IrObjectKind.Query, "queries/find.sql:1:1", [], []) { Text = "SELECT o.channel FROM shop.orders AS o;" };
        var candidate = document with { Objects = [.. document.Objects, query] };
        var baseline = candidate with
        {
            Unknowns = [new IrUnknown("queries/find.sql", "results[0][].channel", IrUnknownReason.UnresolvedColumn, "The column o.channel is not found.", "queries/find.sql:1:8")],
        };

        Assert.Equal(
            ["unbridgeable: queries/find.sql results[0][].channel: its text doesn't run against the baseline's database (The column o.channel is not found): ship the change to the database first, or the query in a later release"],
            Combine(baseline, candidate).Findings.Select(f => f.ToString()));
    }

    private const string GetOrderDynamically = "CREATE PROCEDURE shop.get_order @order_id int AS EXEC (N'SELECT 1;');";

    [Theory]
    [InlineData(GetOrderDynamically, GetOrder, "baseline")]
    [InlineData(GetOrder, GetOrderDynamically, "candidate")]
    [InlineData(GetOrderDynamically, GetOrderDynamically, "candidate")]
    public void Results_that_can_t_be_listed_in_either_keep_the_reason_of_the_one_that_says_so(string before, string after, string whose)
    {
        // An unknown always carries its reason (decision 0002), and a procedure whose results can't be listed is unknown as a
        // whole, so the combined document says why, even when only the baseline's results can't be listed.
        var baseline = Infer(before);
        var candidate = Infer(after);

        var combined = Combine(baseline, candidate).Document;

        Assert.Null(combined.Objects.Single().Results);
        var said = (whose == "baseline" ? baseline : candidate).Unknowns.Single(u => u.Path == "results");
        Assert.Equal([said], combined.Unknowns.Where(u => u.Path == "results"));
        Assert.Equal(IrUnknownReason.DynamicSql, said.Reason);
    }

    [Fact]
    public void A_field_only_the_baseline_leaves_unknown_is_unknown_and_keeps_the_baseline_s_reason()
    {
        var baseline = Infer(Edit(GetOrder, "o.status FROM", "o.state AS status FROM"));
        var candidate = Infer(GetOrder);

        var combined = Combine(baseline, candidate).Document;

        Assert.Contains(IrTypeTree.Within(Field(combined, "shop.get_order", "status").Type), t => t is IrUnknownType { Reason: IrUnknownReason.UnresolvedColumn });
        var said = baseline.Unknowns.Single();
        Assert.Equal(IrUnknownReason.UnresolvedColumn, said.Reason);
        Assert.Equal([said], combined.Unknowns);
    }

    /// <summary>
    /// A candidate that lists the results, with a field it leaves unknown and claims a person made on them: one at a field, and one
    /// at the results as a whole, through a declared callee.
    /// </summary>
    private static IrDocument Claimed(IrDocument document) => document with
    {
        Overrides =
        [
            new IrOverride("shop.get_order", "results[0][].order_id", IrOverrideSetting.NotNull, "Every order has an id."),
            new IrOverride("shop.get_order", "results", IrOverrideSetting.Results, "The feed returns each order.") { Via = "shop.order_feed" },
        ],
    };

    [Fact]
    public void Where_only_the_baseline_s_results_can_t_be_listed_nothing_of_the_candidate_s_points_into_them()
    {
        // The combined results can't be listed, so the combined function hands over whatever arrives, and a claim about the
        // candidate's fields holds of neither. A plain document never has one: a declaration lists the results it claims,
        // inference claims nothing on results it can't list, and a path into them is refused (HAR4104). Only the whole
        // unknown, with the baseline's reason, is left (decisions 0002 and 0073).
        var baseline = Infer(GetOrderDynamically);
        var candidate = Claimed(Infer(Edit(GetOrder, "o.status FROM", "o.state AS status FROM")));
        Assert.Contains(candidate.Unknowns, u => u.Path == "results[0][].status");

        var combined = Combine(baseline, candidate).Document;

        Assert.Null(combined.Objects.Single().Results);
        Assert.Equal([baseline.Unknowns.Single(u => u.Path == "results")], combined.Unknowns);
        Assert.Empty(combined.Overrides);
    }

    [Fact]
    public void Where_both_list_the_results_the_candidate_s_unknowns_and_the_claims_both_rest_on_stay()
    {
        // The baseline's results rest on the same declared callee, so the claim through it holds of both; where the baseline's
        // rest on none, the claim is left out and said (IrCombinationTests.ClaimsKept).
        var baseline = Claimed(Infer(GetOrder));
        var candidate = Claimed(Infer(Edit(GetOrder, "o.status FROM", "o.state AS status FROM")));

        var combined = Combine(baseline, candidate).Document;

        Assert.NotNull(combined.Objects.Single().Results);
        Assert.Equal(candidate.Unknowns, combined.Unknowns);
        Assert.Equal(candidate.Overrides, combined.Overrides);
    }

    [Fact]
    public void Where_only_the_candidate_s_results_can_t_be_listed_the_baseline_s_unknowns_and_claims_in_them_don_t_come_through()
    {
        var baseline = Claimed(Infer(Edit(GetOrder, "o.status FROM", "o.state AS status FROM")));
        var candidate = Infer(GetOrderDynamically);

        var combined = Combine(baseline, candidate).Document;

        Assert.Null(combined.Objects.Single().Results);
        Assert.Equal(candidate.Unknowns, combined.Unknowns);
        Assert.Empty(combined.Overrides);
    }

    /// <summary>The candidate's one set, named <c>order</c> by the config file.</summary>
    private static IrDocument NamedOrder(IrDocument document) =>
        document with { Objects = [.. document.Objects.Select(o => o with { Results = [.. o.Results!.Select(r => r with { Name = "order" })] })] };

    [Fact]
    public void The_baseline_s_unknowns_in_a_set_cut_off_don_t_come_through()
    {
        // The config file names the candidate's one set, so the baseline's second set, which can't be named, is cut off and the
        // combined object returns one set. A value in a set the combined object doesn't have needs no reason (decision 0002);
        // an unknown there would point at nothing, at the set itself or anywhere inside it.
        var two = Infer(Edit(GetOrder, "= @order_id;", "= @order_id; SELECT o.state AS qty FROM shop.orders AS o;"));
        var baseline = two with { Unknowns = [.. two.Unknowns, new IrUnknown("shop.get_order", "results[1]", IrUnknownReason.UnresolvedColumn, "The set as a whole.", "procedures.sql:1:1")] };
        Assert.Equal(["results[1][].qty", "results[1]"], baseline.Unknowns.Select(u => u.Path));
        var candidate = NamedOrder(Infer(GetOrder));

        var combined = Combine(baseline, candidate);

        Assert.Empty(combined.Findings);
        Assert.Single(combined.Document.Objects.Single().Results!);
        Assert.Empty(combined.Document.Unknowns);
    }

    [Fact]
    public void A_set_only_one_database_returns_that_isn_t_cut_off_keeps_its_unknowns()
    {
        // Unnamed sets aren't cut: a trailing set only one database returns is kept, missing against the other, and so is
        // the reason for what is unknown in it, the baseline's or the candidate's.
        var two = Infer(Edit(GetOrder, "= @order_id;", "= @order_id; SELECT o.state AS qty FROM shop.orders AS o;"));
        var one = Infer(GetOrder);

        var fewer = Combine(two, one).Document;
        var more = Combine(one, two).Document;

        Assert.Equal(2, fewer.Objects.Single().Results!.Count);
        Assert.Equal(two.Unknowns, fewer.Unknowns);
        Assert.Equal(2, more.Objects.Single().Results!.Count);
        Assert.Equal(two.Unknowns, more.Unknowns);
    }

    /// <summary>The candidate with claims the config file makes of its results: one at the results as a whole, and two at a field.</summary>
    private static IrDocument Declared(IrDocument document) => document with
    {
        Overrides =
        [
            new IrOverride("shop.get_order", "results", IrOverrideSetting.Results, "The order is returned as a row."),
            new IrOverride("shop.get_order", "results[0][].order_id", IrOverrideSetting.NotNull, "Every order has an id."),
            new IrOverride("shop.get_order", "results[0][].status", IrOverrideSetting.ExactValues, "Only these statuses are written."),
        ],
    };

    [Fact]
    public void Claims_declared_of_results_only_the_baseline_can_t_list_are_said_to_be_out_of_effect_once_for_the_object()
    {
        // A declaration that the combined document drops is said, so that it isn't dropped silently: a baseline read without it
        // (an IR file written before it) can't list the results, so the combined function can't count on what it claims.
        var baseline = Infer(GetOrderDynamically);
        var candidate = Declared(Infer(GetOrder));
        var why = baseline.Unknowns.Single(u => u.Path == "results");

        var combined = Combine(baseline, candidate);

        Assert.Empty(combined.Document.Overrides);
        Assert.Equal(
            [$"claims out of effect: shop.get_order results: the claims declared of its results aren't in effect (its declared results; results[0][].order_id not null; results[0][].status with exact values), since the baseline's result sets can't be listed (dynamic-sql at {why.At}: {why.Detail.TrimEnd('.')})"],
            combined.Findings.Select(f => f.ToString()));
    }

    [Fact]
    public void Claims_out_of_effect_go_unsaid_where_both_declare_the_results_or_neither_lists_them_or_the_claims_are_inference_s()
    {
        Assert.Empty(Combine(Declared(Infer(GetOrder)), Declared(Infer(GetOrder))).Findings);
        Assert.Empty(Combine(Infer(GetOrderDynamically), Declared(Infer(GetOrderDynamically))).Findings);

        // Inference's own claims rest on what the candidate's procedure reads or calls, which the baseline's doesn't share: dropping
        // them takes nothing a person declared of this procedure.
        var inferred = Infer(GetOrder) with
        {
            Overrides =
            [
                new IrOverride("shop.get_order", "results", IrOverrideSetting.Results, "The feed returns each order.") { Via = "shop.order_feed" },
                new IrOverride("shop.get_order", "results", IrOverrideSetting.EndpointJson, null) { Via = "GET https://orders.example/orders" },
            ],
        };
        var combined = Combine(Infer(GetOrderDynamically), inferred);
        Assert.Empty(combined.Document.Overrides);
        Assert.DoesNotContain(combined.Findings, f => f.Kind == IrCombinationKind.ClaimsOutOfEffect);
    }

    [Fact]
    public void Results_only_the_baseline_can_t_list_are_said_once_where_no_declared_claim_says_so()
    {
        // The candidate lists the results and the baseline can't, so the combined results can't be listed either. With no claim a
        // person declared of them, nothing else says so; with one, the claims' finding says it, and this one isn't said again.
        var baseline = Infer(GetOrderDynamically);
        var why = baseline.Unknowns.Single(u => u.Path == "results");
        var inferred = Infer(GetOrder) with
        {
            Overrides = [new IrOverride("shop.get_order", "results", IrOverrideSetting.Results, "The feed returns each order.") { Via = "shop.order_feed" }],
        };

        foreach (var candidate in new[] { Infer(GetOrder), inferred })
        {
            Assert.Equal(
                [$"results unlisted: shop.get_order results: its result sets can't be listed, since the baseline's can't (dynamic-sql at {why.At}: {why.Detail.TrimEnd('.')}), so the combined function hands over every result set as it arrives, unchecked"],
                Combine(baseline, candidate).Findings.Select(f => f.ToString()));
        }

        Assert.Equal([IrCombinationKind.ClaimsOutOfEffect], Combine(baseline, Declared(Infer(GetOrder))).Findings.Select(f => f.Kind));
        Assert.Empty(Combine(Infer(GetOrder), baseline).Findings);
        Assert.Empty(Combine(baseline, baseline).Findings);
    }
}
