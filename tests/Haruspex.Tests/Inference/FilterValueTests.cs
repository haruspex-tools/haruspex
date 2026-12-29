using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// What a filter proves of a column's value: an equality or <c>IN</c> with literals gives the set it names, compared as a CHECK of
/// the same form is, and a <c>CASE</c> whose tests that set decides takes only the branches it can. Observed in the differential
/// tests' <c>FilterValueObservationTests</c>; decision 0153.
/// </summary>
public class FilterValueTests
{
    private const string Orders = """
        CREATE TABLE shop.orders (
            order_id int NOT NULL PRIMARY KEY,
            status varchar(10) COLLATE Latin1_General_BIN2 NOT NULL,
            state varchar(10) COLLATE Latin1_General_CI_AS NOT NULL,
            kind nvarchar(10) COLLATE Latin1_General_CS_AS NULL,
            code char(4) COLLATE Latin1_General_BIN2 NULL,
            plain varchar(10) NULL,
            qty int NOT NULL,
            price decimal(5,2) NOT NULL,
            ratio float NOT NULL,
            placed datetime NOT NULL,
            flag bit NOT NULL,
            opened_at datetime2 NOT NULL,
            closed_at datetime2 NOT NULL);
        """;

    private const string Lines = "CREATE TABLE shop.lines (line_id int NOT NULL PRIMARY KEY, order_id int NOT NULL, tag varchar(5) COLLATE Latin1_General_BIN2 NOT NULL, n int NOT NULL);";

    private static IrDocument Procedure(string body, params string[] schema) =>
        InferProcedure.Infer("dbo.p", [("o.sql", Orders), ("l.sql", Lines), .. schema.Select((sql, i) => ($"s{i}.sql", sql)), ("p.sql", $"CREATE PROCEDURE dbo.p AS\n{body}")]);

    private static IrScalar Scalar(IrDocument doc, string name)
    {
        AllTyped(doc);
        return Assert.IsType<IrScalar>(Field(doc, name).Type);
    }

    private static IrValueSet Set(IrDocument doc, string name) => Assert.IsType<IrValueSet>(Scalar(doc, name).Facets?.Values);

    private static void NoSet(IrDocument doc, string name) => Assert.Null(Scalar(doc, name).Facets?.Values);

    /// <summary>The set, its match, and that it came from a filter.</summary>
    private static void Filtered(IrDocument doc, string name, IrValueMatch match, params string[] items)
    {
        var set = Set(doc, name);
        Assert.Equal(match, set.Match);
        Assert.Equal(items, set.Items.Select(i => i.Text));
        Assert.Contains(set.From, f => f.Kind == IrFactSourceKind.Filter);
    }

    // ---- literals without N ---------------------------------------------------------------------------------------------

    private const string Western = "SQL_Latin1_General_CP1_CI_AS";

    private static IrDocument Under(string? collation, string body) =>
        InferProcedure.InferUnder(collation, "dbo.p", ("o.sql", Orders), ("p.sql", $"CREATE PROCEDURE dbo.p AS\n{body}"));

    [Theory]
    // The server compares with 'O' (observed: A_filter_of_a_literal_without_n_keeps_what_the_code_page_makes_of_it).
    [InlineData(Western, "'Ω'", null)]
    [InlineData(null, "'é'", null)]
    [InlineData(Western, "'é'", "é")]
    [InlineData(null, "N'Ω'", "Ω")]
    public void A_filters_literal_without_n_gives_a_set_only_where_it_is_the_text_written(string? collation, string literal, string? item) =>
        Assert.Equal(item, Scalar(Under(collation, $"SELECT o.kind FROM shop.orders AS o WHERE o.kind = {literal};"), "kind").Facets?.Values?.Items.Single().Text);

    [Theory]
    [InlineData("o.kind IN ('Ω', N'ok')", "WHEN N'Ω' THEN 1 WHEN N'ok' THEN 2", true)]
    [InlineData("o.kind IN (N'Ω', N'ok')", "WHEN 'Ω' THEN 1 WHEN N'ok' THEN 2", true)]
    [InlineData("o.kind IN (N'Ω', N'ok')", "WHEN N'Ω' THEN 1 WHEN N'ok' THEN 2", false)]
    [InlineData("o.kind IN ('é', N'ok')", "WHEN N'é' THEN 1 WHEN N'ok' THEN 2", false)]
    public void A_case_is_not_decided_by_a_literal_that_may_be_other_text(string filter, string whens, bool nullable) =>
        Assert.Equal(nullable, Field(Under(Western, $"SELECT CASE o.kind {whens} END AS k FROM shop.orders AS o WHERE {filter};"), "k").NullableBecause.Count > 0);

    // ---- which filters prove a set --------------------------------------------------------------------------------------

    [Theory]
    [InlineData("WHERE o.status = 'open'", "open")]
    [InlineData("WHERE o.status IN ('open', 'shut')", "open", "shut")]
    [InlineData("WHERE o.status = 'open' OR o.status = 'shut'", "open", "shut")]
    [InlineData("WHERE o.status IN ('open', NULL)", "open")]
    [InlineData("WHERE o.status = 'open   '", "open")]
    [InlineData("WHERE o.qty > 1 AND o.status = 'open'", "open")]
    [InlineData("WHERE (o.status) = 'open'", "open")]
    public void Equality_or_in_under_a_binary_collation_gives_a_set_exact_but_for_trailing_spaces(string filter, params string[] items) =>
        Filtered(Procedure($"SELECT o.status FROM shop.orders AS o {filter};"), "status", IrValueMatch.Padded, items);

    [Fact]
    public void A_nullable_char_columns_set_under_a_binary_collation_is_padded() =>
        Filtered(Procedure("SELECT o.code FROM shop.orders AS o WHERE o.code IN ('ab', 'cd');"), "code", IrValueMatch.Padded, "ab", "cd");

    [Fact]
    public void A_fixed_length_columns_set_under_a_binary_collation_is_exact_with_its_padding_and_met_with_its_checks()
    {
        const string Boxes = "CREATE TABLE shop.boxes (box_id int NOT NULL PRIMARY KEY, code char(4) COLLATE Latin1_General_BIN2 NOT NULL, band char(3) COLLATE Latin1_General_BIN2 NOT NULL CHECK (band IN ('ab', 'cd', 'xyz')));";

        Filtered(Procedure("SELECT b.code FROM shop.boxes AS b WHERE b.code IN ('ab', 'abcd', 'too long');", Boxes), "code", IrValueMatch.Exact, "ab  ", "abcd");
        Filtered(Procedure("SELECT b.band FROM shop.boxes AS b WHERE b.band IN ('ab', 'zz');", Boxes), "band", IrValueMatch.Exact, "ab ");
    }

    [Fact]
    public void A_case_insensitive_collation_whose_fold_is_proven_gives_a_canonical_set()
    {
        var set = Set(Procedure("SELECT o.state FROM shop.orders AS o WHERE o.state IN ('open', 'shut');"), "state");

        Assert.IsType<IrCanonicalMatch>(set.Match);
        Assert.Equal(["open", "shut"], set.Items.Select(i => i.Text));
    }

    [Fact]
    public void A_national_column_under_a_case_sensitive_collation_is_compared_under_it_not_exactly() =>
        // Full-width 'ａ' equals 'a' under Latin1_General_CS_AS (observed), and no fold is proven for nvarchar.
        Filtered(Procedure("SELECT o.kind FROM shop.orders AS o WHERE o.kind = N'a';"), "kind", IrValueMatch.Collation, "a");

    [Theory]
    [InlineData("WHERE o.status = 'open' COLLATE Latin1_General_CI_AS")]
    [InlineData("WHERE o.status COLLATE Latin1_General_CI_AS = 'open'")]
    public void A_collate_in_the_filter_compares_under_it(string filter) =>
        Filtered(Procedure($"SELECT o.status FROM shop.orders AS o {filter};"), "status", IrValueMatch.Collation, "open");

    [Fact]
    public void A_column_whose_collation_is_not_known_gives_a_set_under_the_collation() =>
        Filtered(Procedure("SELECT o.plain FROM shop.orders AS o WHERE o.plain = 'x';"), "plain", IrValueMatch.Collation, "x");

    [Theory]
    [InlineData("qty", "WHERE o.qty = 5", "5")]
    [InlineData("qty", "WHERE o.qty IN (1, 2, NULL)", "1", "2")]
    [InlineData("qty", "WHERE o.qty = 5.0", "5")]
    [InlineData("price", "WHERE o.price IN (1, 1.5)", "1", "1.5")]
    public void An_exact_number_compared_with_literals_in_its_scale_is_one_of_them(string column, string filter, params string[] items) =>
        Filtered(Procedure($"SELECT o.{column} FROM shop.orders AS o {filter};"), column, IrValueMatch.Exact, items);

    [Theory]
    // A literal past the column's scale is compared after both are converted, and keeps nothing here (observed).
    [InlineData("price", "WHERE o.price = 1.001")]
    // A float or real rounds the literal to its type; datetime and smalldatetime round it; bit converts it.
    [InlineData("ratio", "WHERE o.ratio = 0.1")]
    [InlineData("placed", "WHERE o.placed = '2026-01-01T23:59:59.999'")]
    [InlineData("flag", "WHERE o.flag = 1")]
    // A string compared with a number is converted, and '01' equals 1; a string literal compared with a number is too.
    [InlineData("plain", "WHERE o.plain = 1")]
    [InlineData("qty", "WHERE o.qty = '05'")]
    // Neither <>, NOT IN nor NOT proves a set, nor a parameter, a column or an expression.
    [InlineData("status", "WHERE o.status <> 'open'")]
    [InlineData("status", "WHERE o.status NOT IN ('open', 'shut')")]
    [InlineData("status", "WHERE NOT (o.status = 'open')")]
    [InlineData("status", "WHERE o.status = o.state COLLATE Latin1_General_BIN2")]
    [InlineData("status", "WHERE o.status = 'open' OR o.qty = 1")]
    [InlineData("status", "WHERE o.status LIKE 'open'")]
    [InlineData("status", "WHERE UPPER(o.status) = 'OPEN'")]
    [InlineData("status", "WHERE o.status IS NULL OR o.status = 'open'")]
    public void A_filter_that_does_not_fix_the_value_as_the_client_reads_it_proves_no_set(string column, string filter) =>
        NoSet(Procedure($"SELECT o.{column} FROM shop.orders AS o {filter};"), column);

    [Fact]
    public void A_parameter_proves_no_set() =>
        NoSet(InferProcedure.Infer("dbo.p", ("o.sql", Orders), ("p.sql", "CREATE PROCEDURE dbo.p @s varchar(10) AS SELECT o.status FROM shop.orders AS o WHERE o.status = @s;")), "status");

    // ---- where a set holds ----------------------------------------------------------------------------------------------

    [Fact]
    public void An_inner_joins_on_proves_a_set_of_either_side()
    {
        var doc = Procedure("SELECT o.status, l.tag FROM shop.orders AS o JOIN shop.lines AS l ON l.order_id = o.order_id AND l.tag = 'x' AND o.status = 'open';");

        Filtered(doc, "status", IrValueMatch.Padded, "open");
        Filtered(doc, "tag", IrValueMatch.Padded, "x");
    }

    [Fact]
    public void An_outer_joins_on_proves_a_set_of_its_optional_side_only()
    {
        var doc = Procedure("SELECT o.status, l.tag FROM shop.orders AS o LEFT JOIN shop.lines AS l ON l.order_id = o.order_id AND l.tag = 'x' AND o.status = 'open';");

        NoSet(doc, "status");
        Filtered(doc, "tag", IrValueMatch.Padded, "x");
        Assert.NotEmpty(Field(doc, "tag").NullableBecause);
    }

    [Fact]
    public void Having_proves_a_set_of_a_grouped_column() =>
        Filtered(Procedure("SELECT o.qty, COUNT_BIG(*) AS n FROM shop.orders AS o GROUP BY o.qty HAVING o.qty IN (4, 5);"), "qty", IrValueMatch.Exact, "4", "5");

    [Fact]
    public void A_set_of_an_enclosing_column_does_not_hold_in_an_aggregate_without_group_by()
    {
        // Its one row is returned whatever WHERE kept, with the outer column as it is.
        var doc = Procedure("SELECT (SELECT o.status FROM shop.lines AS l WHERE o.status = 'open' HAVING COUNT(*) >= 0) AS s FROM shop.orders AS o;");

        NoSet(doc, "s");
    }

    [Fact]
    public void A_set_of_its_own_column_holds_inside_an_aggregate_without_group_by() =>
        Filtered(Procedure("SELECT MAX(o.qty) AS m FROM shop.orders AS o WHERE o.qty IN (1, 2);"), "m", IrValueMatch.Exact, "1", "2");

    [Theory]
    [InlineData("SELECT d.status FROM (SELECT o.status FROM shop.orders AS o WHERE o.status = 'open') AS d;")]
    [InlineData("WITH d AS (SELECT o.status FROM shop.orders AS o WHERE o.status = 'open') SELECT d.status FROM d;")]
    [InlineData("SELECT v.status FROM shop.open_orders AS v;")]
    [InlineData("SELECT o.status INTO #t FROM shop.orders AS o WHERE o.status = 'open'; SELECT t.status FROM #t AS t;")]
    public void A_set_passes_through_derived_tables_ctes_views_and_select_into(string query) =>
        Filtered(Procedure(query, "CREATE VIEW shop.open_orders AS SELECT o.status FROM shop.orders AS o WHERE o.status = 'open';"), "status", IrValueMatch.Padded, "open");

    [Fact]
    public void A_derived_tables_number_filtered_outside_it_has_a_set_but_its_string_none()
    {
        // A derived column's collation is that of the query that made it, which isn't tracked.
        var doc = Procedure("SELECT d.q, d.s FROM (SELECT o.qty AS q, o.status AS s FROM shop.orders AS o) AS d WHERE d.q = 3 AND d.s = 'open';");

        Filtered(doc, "q", IrValueMatch.Exact, "3");
        NoSet(doc, "s");
    }

    [Fact]
    public void A_filter_meets_a_check_constraints_set()
    {
        var doc = InferProcedure.Infer(
            "dbo.p",
            ("t.sql", "CREATE TABLE shop.t (id int NOT NULL PRIMARY KEY, n int NOT NULL CONSTRAINT ck_n CHECK (n IN (1, 2, 3)));"),
            ("p.sql", "CREATE PROCEDURE dbo.p AS SELECT t.n FROM shop.t AS t WHERE t.n IN (2, 3, 4);"));

        var set = Set(doc, "n");
        Assert.Equal(["2", "3"], set.Items.Select(i => i.Text));
        Assert.Contains(set.From, f => f.Kind == IrFactSourceKind.Check);
        Assert.Contains(set.From, f => f.Kind == IrFactSourceKind.Filter);
    }

    [Fact]
    public void A_column_the_server_may_compute_again_gets_no_set()
    {
        var doc = InferProcedure.Infer(
            "dbo.p",
            ("m.sql", "CREATE TABLE inv.meter (id int NOT NULL PRIMARY KEY);"),
            ("n.sql", "CREATE FUNCTION inv.next_reading(@meter int) RETURNS int AS EXTERNAL NAME MeterTools.[Meters].Next;"),
            ("p.sql", "CREATE PROCEDURE dbo.p AS SELECT x.r, CASE x.r WHEN 1 THEN 'one' WHEN 2 THEN 'two' END AS c FROM (SELECT inv.next_reading(m.id) AS r FROM inv.meter AS m) AS x WHERE x.r = 1;"));

        // The CASE reads the call again, so the filter's 1 decides none of its tests: each branch can be taken, and none.
        NoSet(doc, "r");
        Assert.Equal(["one", "two"], Set(doc, "c").Items.Select(i => i.Text));
        Assert.Contains(Field(doc, "c").NullableBecause, r => r.Rule == IrNullRule.NoBranchMatched);
    }

    // ---- a CASE the set decides -----------------------------------------------------------------------------------------

    [Theory]
    [InlineData("status")]
    [InlineData("state")]
    public void A_case_over_a_filtered_column_takes_only_the_branches_its_values_reach(string column)
    {
        // Under the case-insensitive collation 'OPEN' is kept too, but the CASE compares as the filter did, so takes a branch.
        var doc = Procedure($"SELECT CASE o.{column} WHEN 'open' THEN o.opened_at WHEN 'shut' THEN o.closed_at END AS since FROM shop.orders AS o WHERE o.{column} IN ('open', 'shut');");

        AllTyped(doc);
        Assert.Empty(Field(doc, "since").NullableBecause);
    }

    [Theory]
    // Another text: under the binary collation it is never equal, so the CASE never matches; under the case-insensitive one the
    // fold is proven, so 'OPEN' is decided as 'open' is.
    [InlineData("WHERE o.state = 'open'", "CASE o.state WHEN 'OPEN' THEN o.opened_at END", false)]
    [InlineData("WHERE o.status = 'open'", "CASE o.status WHEN 'shut' THEN o.opened_at END", true)]
    [InlineData("WHERE o.status = 'open'", "CASE o.status WHEN 'open' THEN o.opened_at ELSE NULL END", false)]
    [InlineData("WHERE o.status = 'open'", "CASE WHEN o.status = 'open' AND o.qty > 0 THEN o.opened_at END", true)]
    // Not the filter's comparison: a national literal against a varchar column, a COLLATE, a parameter.
    [InlineData("WHERE o.state = 'open'", "CASE o.state WHEN N'open' THEN o.opened_at END", true)]
    [InlineData("WHERE o.state = 'open'", "CASE o.state WHEN 'open' COLLATE Latin1_General_BIN2 THEN o.opened_at END", true)]
    [InlineData("WHERE o.kind = N'a'", "CASE o.kind WHEN N'A' THEN o.opened_at END", true)]
    public void A_case_is_decided_only_where_it_compares_as_the_filter_did(string filter, string expression, bool nullable)
    {
        var doc = Procedure($"SELECT {expression} AS c FROM shop.orders AS o {filter};");

        AllTyped(doc);
        Assert.Equal(nullable, Field(doc, "c").NullableBecause.Count > 0);
    }

    [Fact]
    public void A_decided_case_keeps_the_type_of_every_result_and_the_set_of_those_reached()
    {
        var doc = Procedure("SELECT CASE o.qty WHEN 1 THEN 1 WHEN 2 THEN 2.5 WHEN 3 THEN NULL END AS c, CASE o.qty WHEN 1 THEN 'one' WHEN 2 THEN 'two' ELSE 'many' END AS w FROM shop.orders AS o WHERE o.qty = 1;");

        var c = Scalar(doc, "c");
        Assert.Equal("numeric(2,1)", c.Sql);
        Assert.Empty(Field(doc, "c").NullableBecause);
        Assert.Equal(["one"], Set(doc, "w").Items.Select(i => i.Text));
    }

    [Theory]
    // Under a collation set nothing but the filter's own text is decided: N'A' may or may not equal what N'a' kept, so both the
    // WHEN and the ELSE can be taken.
    [InlineData("WHERE o.kind = N'a'", "CASE o.kind WHEN N'A' THEN 'x' ELSE 'y' END", "x", "y")]
    [InlineData("WHERE o.kind = N'a'", "CASE o.kind WHEN N'A' THEN 'x' WHEN N'a' THEN 'y' END", "x", "y")]
    [InlineData("WHERE o.kind = N'a'", "CASE o.kind WHEN N'a' THEN 'x' ELSE 'y' END", "x")]
    // NOT and <> are read through the same logic as the filter's own tests.
    [InlineData("WHERE o.qty = 1", "CASE WHEN NOT (o.qty = 1) THEN 'x' ELSE 'y' END", "y")]
    [InlineData("WHERE o.qty = 1", "CASE WHEN o.qty <> 1 THEN 'x' ELSE 'y' END", "y")]
    [InlineData("WHERE o.qty = 1", "CASE WHEN NOT (o.qty = 2) THEN 'x' ELSE 'y' END", "x")]
    [InlineData("WHERE o.qty IN (1, 2)", "CASE WHEN o.qty NOT IN (2) THEN 'x' ELSE 'y' END", "x", "y")]
    [InlineData("WHERE o.status = 'open'", "CASE WHEN o.status <> 'shut' THEN 'x' ELSE 'y' END", "x")]
    public void A_case_takes_the_results_of_the_branches_its_values_can_reach(string filter, string expression, params string[] results) =>
        Assert.Equal(results, Set(Procedure($"SELECT {expression} AS c FROM shop.orders AS o {filter};"), "c").Items.Select(i => i.Text));

    [Fact]
    public void A_case_over_a_column_that_may_still_be_null_keeps_the_branch_none_match()
    {
        // The optional side's row may be missing, so its column NULL, which no WHEN matches.
        var doc = Procedure("SELECT CASE l.tag WHEN 'x' THEN 1 END AS c FROM shop.orders AS o LEFT JOIN shop.lines AS l ON l.order_id = o.order_id AND l.tag = 'x';");

        AllTyped(doc);
        Assert.Contains(Field(doc, "c").NullableBecause, r => r.Rule == IrNullRule.NoBranchMatched);
    }

    [Fact]
    public void A_searched_case_is_decided_false_where_the_set_rules_its_value_out() =>
        Assert.Equal(["a"], Set(Procedure("SELECT CASE WHEN o.qty = 3 THEN 'c' WHEN o.qty IN (1, 2) THEN 'a' END AS c FROM shop.orders AS o WHERE o.qty IN (1, 2);"), "c").Items.Select(i => i.Text));

    // ---- variables and parameters ---------------------------------------------------------------------------------------

    [Fact]
    public void A_filter_proves_an_inline_functions_parameter_non_null()
    {
        var doc = Procedure(
            "SELECT f.n FROM shop.orders AS o CROSS APPLY shop.noted(o.plain) AS f;",
            "CREATE FUNCTION shop.noted(@n varchar(10)) RETURNS TABLE AS RETURN SELECT @n AS n WHERE @n IS NOT NULL;");

        AllTyped(doc);
        Assert.Empty(Field(doc, "n").NullableBecause);
    }

    [Theory]
    [InlineData("SELECT @p AS v FROM shop.orders AS o WHERE @p IS NOT NULL;", false)]
    [InlineData("SELECT @p AS v FROM shop.orders AS o WHERE o.qty = @p;", false)]
    [InlineData("SELECT @p AS v FROM shop.orders AS o JOIN shop.lines AS l ON l.n = @p;", false)]
    // An outer join's ON never removes a row of its kept side, and an aggregate's one row is returned whatever WHERE kept.
    [InlineData("SELECT @p AS v FROM shop.orders AS o LEFT JOIN shop.lines AS l ON @p IS NOT NULL;", true)]
    [InlineData("SELECT @p AS v, COUNT(*) AS n FROM shop.orders AS o WHERE @p IS NOT NULL;", true)]
    public void A_filter_proves_a_parameter_non_null_where_it_keeps_the_row_read(string query, bool nullable)
    {
        var doc = InferProcedure.Infer("dbo.p", ("o.sql", Orders), ("l.sql", Lines), ("p.sql", $"CREATE PROCEDURE dbo.p @p int AS {query}"));

        AllTyped(doc);
        Assert.Equal(nullable, Field(doc, "v").NullableBecause.Count > 0);
    }
}
