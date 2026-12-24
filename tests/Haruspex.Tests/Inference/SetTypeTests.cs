using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A column whose values have different types: a set operation's, <c>COALESCE</c>'s and a <c>CASE</c>'s, all typed by one rule
/// (<c>TypeChain.Of</c>). Each rule rests on an observation in the differential tests' <c>SetTypeObservationTests</c>,
/// named where it matters; <c>SetTypeGridTests</c> compares the types with the server's over every pair of a grid.
/// </summary>
public class SetTypeTests
{
    private const string Tables = """
        CREATE TABLE dbo.sale (
            id int NOT NULL PRIMARY KEY,
            qty int NOT NULL CONSTRAINT ck_qty CHECK (qty BETWEEN 1 AND 500),
            tiny tinyint NOT NULL, big bigint NOT NULL,
            price decimal(9,2) NOT NULL CONSTRAINT ck_price CHECK (price >= 0),
            amount decimal(38,10) NOT NULL, whole decimal(30,0) NOT NULL, frac decimal(38,38) NOT NULL,
            tier decimal(38,0) NOT NULL CONSTRAINT ck_tier CHECK (tier IN (1, 2)),
            fee money NOT NULL, small smallmoney NOT NULL, rate float NOT NULL, ratio real NOT NULL, flag bit NOT NULL,
            code varchar(10) NOT NULL,
            kind varchar(10) NOT NULL CONSTRAINT ck_kind CHECK (kind IN ('stall', 'web')),
            nkind nvarchar(20) NOT NULL CONSTRAINT ck_nkind CHECK (nkind IN (N'auction')),
            digits varchar(3) NOT NULL CONSTRAINT ck_digits CHECK (digits IN ('1', '2')),
            fixed char(4) NOT NULL, note varchar(max) NULL,
            sold date NOT NULL CONSTRAINT ck_sold CHECK (sold IN ('2026-05-02', '2026-05-03')), at_time time(3) NOT NULL, stamp datetime NOT NULL, small_stamp smalldatetime NOT NULL,
            moment datetime2(7) NOT NULL, zoned datetimeoffset(3) NOT NULL,
            ref uniqueidentifier NOT NULL, ref_text varchar(36) NOT NULL, doc xml NULL, anything sql_variant NULL);
        GO
        """;

    private static IrDocument Procedure(string body) =>
        InferProcedure.Infer("dbo.p", ("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE dbo.p AS\n{body}"));

    // Stricter than IrNavigation.Field: the first result must be an array of rows.
    private static IrField Field(IrDocument doc, string name)
    {
        var results = doc.Objects[0].Results ?? throw new InvalidOperationException("The results are unknown: " + string.Join("; ", doc.Unknowns.Select(u => u.Detail)));
        var row = Assert.IsType<IrRef>(Assert.IsType<IrArray>(results[0].Type).Items);
        return Assert.Single(doc.Types[row.Name].Fields, f => f.Name == name);
    }

    /// <summary>The type and the reasons to be null, as one string: <c>smallmoney arithmetic-overflow</c>.</summary>
    private static string Typed(IrDocument doc, string name = "v")
    {
        var field = Field(doc, name);
        if (field.Type is not IrScalar { Sql: { } sql })
            return "unknown: " + string.Join("; ", doc.Unknowns.Select(u => u.Detail));
        return string.Join(" ", [sql, .. field.NullableBecause.Select(r => IrWireNames.Of(r.Rule))]);
    }

    /// <summary>Why the procedure can't be created, so that nothing of it is typed.</summary>
    private static string Refused(string body)
    {
        var doc = Procedure(body);
        Assert.Null(doc.Objects[0].Results);
        return Assert.Single(doc.Unknowns).Detail;
    }

    private static string Union(string left, string right) => Typed(Procedure($"SELECT s.{left} AS v FROM dbo.sale AS s UNION ALL SELECT s.{right} FROM dbo.sale AS s;"));

    private static IrFacets? Facets(IrDocument doc, string name = "v") => Assert.IsType<IrScalar>(Field(doc, name).Type).Facets;

    private static string? Values(IrDocument doc, string name = "v") =>
        Facets(doc, name)?.Values is { } set ? string.Join("|", set.Items.Select(i => i.Text)) : null;

    // ---- types ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void Exact_numbers_past_38_digits_keep_their_integer_digits_and_cut_the_scale_without_overflowing()
    {
        // Exact_numbers_past_38_digits_keep_their_integer_digits_and_cut_the_scale;
        // A_cut_scale_rounds_but_never_overflows_since_the_integer_digits_are_kept.
        Assert.Equal("decimal(38,8) precision-loss", Union("amount", "whole"));
        Assert.Equal("decimal(38,23) precision-loss", Union("frac", "fee"));
        Assert.Equal("decimal(38,28) precision-loss", Union("frac", "qty"));
        Assert.Equal("decimal(38,0) precision-loss", Union("frac", "tier"));
    }

    [Fact]
    public void A_chain_is_typed_left_to_right_so_money_absorbs_an_integer_before_a_decimal()
    {
        // A_chain_is_typed_left_to_right_so_money_absorbs_an_integer_before_a_decimal: the bigint must become
        // decimal(19,4), which it may overflow.
        static string Chain(params string[] columns) =>
            Typed(Procedure(string.Join(" UNION ALL ", columns.Select((c, i) => $"SELECT s.{c}{(i == 0 ? " AS v" : "")} FROM dbo.sale AS s")) + ";"));
        Assert.Equal("decimal(19,4) arithmetic-overflow", Chain("big", "fee", "price"));
        Assert.Equal("decimal(23,4)", Chain("big", "price", "fee"));
        Assert.Equal("decimal(11,4) arithmetic-overflow", Chain("qty", "small", "price"));
        Assert.Equal("decimal(14,4)", Chain("qty", "price", "small"));
        Assert.Equal("decimal(38,23) arithmetic-overflow precision-loss", Chain("big", "fee", "frac"));
        Assert.Equal("decimal(19,4) arithmetic-overflow", Typed(Procedure("SELECT COALESCE(s.big, s.fee, s.price) AS v FROM dbo.sale AS s;")));
        Assert.Equal("decimal(19,4) arithmetic-overflow", Typed(Procedure("SELECT CHOOSE(s.id, s.big, s.fee, s.price) AS v FROM dbo.sale AS s;")).Replace(" out-of-range", "", StringComparison.Ordinal));

        // Dates keep the most fractional digits of all (A_chain_takes_the_most_fractional_digits_of_every_date_and_time).
        Assert.Equal("datetime2(7)", Chain("at_time", "sold", "moment"));
        Assert.StartsWith("datetime2(7)", Typed(Procedure("SELECT s.zoned AS v FROM dbo.sale AS s UNION ALL SELECT CAST('10:00' AS time(7)) FROM dbo.sale AS s;")).Replace("datetimeoffset(7)", "datetime2(7)", StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public void A_chain_is_refused_only_when_a_value_cannot_become_its_type()
    {
        // A_chain_is_refused_only_when_a_value_cannot_become_its_type.
        Assert.StartsWith("datetime ", Typed(Procedure("SELECT 1 AS v UNION ALL SELECT s.sold FROM dbo.sale AS s UNION ALL SELECT s.stamp FROM dbo.sale AS s;")), StringComparison.Ordinal);
        Assert.Equal("datetime2(7)", Typed(Procedure("SELECT s.sold AS v FROM dbo.sale AS s UNION ALL SELECT s.at_time FROM dbo.sale AS s UNION ALL SELECT s.moment FROM dbo.sale AS s;")));
        Assert.StartsWith("datetime ", Typed(Procedure("SELECT COALESCE(1, s.sold, s.stamp) AS v FROM dbo.sale AS s;")), StringComparison.Ordinal);
        var refused = Refused("SELECT s.qty AS v FROM dbo.sale AS s UNION ALL SELECT s.ref FROM dbo.sale AS s UNION ALL SELECT s.code FROM dbo.sale AS s;");
        Assert.Contains("converts uniqueidentifier to int implicitly, which SQL Server refuses (error 206)", refused, StringComparison.Ordinal);
    }

    [Fact]
    public void An_int_constant_counts_its_own_digits_and_one_the_server_may_fold_leaves_the_scale_unknown()
    {
        // An_int_constant_counts_its_own_digits_beside_a_decimal.
        static string Beside(string other) => Typed(Procedure($"SELECT s.frac AS v FROM dbo.sale AS s UNION ALL SELECT {other} FROM dbo.sale AS s;"));
        Assert.Equal("decimal(38,37) precision-loss null-literal", Beside("CAST(NULL AS int)"));
        Assert.Equal("decimal(38,37) precision-loss null-literal", Beside("TRY_CONVERT(int, NULL)"));
        Assert.Equal("decimal(38,33) precision-loss null-literal", Beside("CAST(NULL AS smallint)"));
        Assert.Equal("decimal(38,36) precision-loss", Beside("-(12)"));
        Assert.Equal("decimal(38,28) precision-loss", Beside("CAST(2 AS int)"));
        Assert.Equal("decimal(38,28) precision-loss", Beside("(SELECT 1)"));
        Assert.Equal("decimal(38,37) precision-loss", Typed(Procedure("SELECT s.frac AS v FROM dbo.sale AS s UNION ALL SELECT q.y FROM (SELECT 1 AS y) AS q;")));
        Assert.StartsWith("unknown: ", Beside("IIF(s.id > 0 OR 1 = 1, 1, 2)"), StringComparison.Ordinal);
        Assert.Contains("folds", Beside("CASE WHEN s.id = NULL THEN 1 END"), StringComparison.Ordinal);
        Assert.Equal("decimal(38,37) precision-loss", Typed(Procedure("SELECT COALESCE(s.frac, CAST(NULL AS int)) AS v FROM dbo.sale AS s;")));

        // Beside a decimal(9,2) the scale is 2 however the server folds it: typed, with the most digits.
        Assert.Equal("decimal(12,2)", Typed(Procedure("SELECT s.price AS v FROM dbo.sale AS s UNION ALL SELECT IIF(s.id > 0, 1, 2) FROM dbo.sale AS s;")));

        // Decimal arithmetic counts the same digits.
        Assert.Equal("decimal(38,37) arithmetic-overflow precision-loss", Typed(Procedure("SELECT s.frac + CAST(NULL AS int) AS v FROM dbo.sale AS s;")).Replace(" null-literal", "", StringComparison.Ordinal));
        Assert.StartsWith("unknown: ", Typed(Procedure("SELECT s.frac + IIF(1 = 1, 1, 2) AS v FROM dbo.sale AS s;")), StringComparison.Ordinal);
    }

    /// <summary>
    /// Every int haruspex models that the server computes rather than folds, read beside a decimal where its digits change the
    /// type: as it is, and through a derived table. Each counts its type's 10 digits, so each is typed: one whose rule forgot to
    /// say so would carry unknown digits (the top) and be unknown. A guard over every such rule, rather than over the fixtures.
    /// </summary>
    [Theory]
    [InlineData("s.qty")]
    [InlineData("s.qty + 1")]
    [InlineData("-s.qty")]
    [InlineData("ABS(s.qty)")]
    [InlineData("SIGN(s.qty)")]
    [InlineData("CAST(s.tiny AS int)")]
    [InlineData("CONVERT(int, s.big)")]
    [InlineData("TRY_CAST(s.code AS int)")]
    [InlineData("ISNULL(s.qty, 0)")]
    [InlineData("COALESCE(s.qty, s.id)")]
    [InlineData("NULLIF(s.qty, 3)")]
    [InlineData("IIF(s.flag = 1, s.qty, s.id)")]
    [InlineData("CASE WHEN s.flag = 1 THEN s.qty ELSE s.id END")]
    [InlineData("CHOOSE(s.tiny, s.qty, s.id)")]
    [InlineData("LEN(s.code)")]
    [InlineData("DATALENGTH(s.code)")]
    [InlineData("DATEDIFF(day, s.sold, s.stamp)")]
    [InlineData("DATEPART(year, s.sold)")]
    [InlineData("YEAR(s.sold)")]
    [InlineData("DAY(s.sold)")]
    [InlineData("ROW_NUMBER() OVER (ORDER BY s.id)")]
    [InlineData("RANK() OVER (ORDER BY s.id)")]
    [InlineData("DENSE_RANK() OVER (ORDER BY s.id)")]
    [InlineData("NTILE(2) OVER (ORDER BY s.id)")]
    [InlineData("LAG(s.qty) OVER (ORDER BY s.id)")]
    [InlineData("FIRST_VALUE(s.qty) OVER (ORDER BY s.id)")]
    [InlineData("COUNT(*) OVER ()")]
    [InlineData("SUM(s.qty) OVER ()")]
    [InlineData("(SELECT COUNT(*) FROM dbo.sale)")]
    [InlineData("(SELECT MAX(t.qty) FROM dbo.sale AS t)")]
    public void Every_int_the_server_computes_counts_its_types_digits_beside_a_decimal(string expression)
    {
        // An_int_constant_counts_its_own_digits_beside_a_decimal: decimal(9,2) divided by an int, whose scale is 2 + its digits + 1.
        Assert.StartsWith("decimal(", Typed(Procedure($"SELECT s.price / ({expression}) AS v FROM dbo.sale AS s;")), StringComparison.Ordinal);
        Assert.StartsWith("decimal(", Typed(Procedure($"SELECT x.price / x.n AS v FROM (SELECT s.price, {expression} AS n FROM dbo.sale AS s) AS x;")), StringComparison.Ordinal);
    }

    [Fact]
    public void Counts_divided_into_a_decimal_through_apply_and_a_derived_table_are_typed()
    {
        // An_aggregate_counts_its_types_digits_beside_a_decimal: a net score from counts applied per unit, and a percentage
        // from counts in a derived table.
        const string tables = """
            CREATE TABLE dbo.unit (id int NOT NULL PRIMARY KEY);
            CREATE TABLE dbo.response (id int NOT NULL PRIMARY KEY, unit_id int NOT NULL, kind tinyint NOT NULL, grade tinyint NOT NULL);
            CREATE TABLE dbo.deal (id int NOT NULL PRIMARY KEY, is_order int NOT NULL);
            GO
            """;
        static string Score(string body) => Typed(InferProcedure.Infer("dbo.p", ("tables.sql", tables), ("p.sql", $"CREATE PROCEDURE dbo.p AS\n{body}")), "score");

        Assert.StartsWith("int ", Score("""
            SELECT CONVERT(int, ROUND(100.0 * (a.promoters - a.detractors) / a.responses, 0)) AS score
            FROM dbo.unit AS u
            CROSS APPLY (SELECT COUNT(CASE WHEN r.kind = 1 THEN 1 END) AS responses,
                                COUNT(CASE WHEN r.kind = 1 AND r.grade = 2 THEN 1 END) AS promoters,
                                COUNT(CASE WHEN r.kind = 1 AND r.grade = 0 THEN 1 END) AS detractors
                         FROM dbo.response AS r WHERE r.unit_id = u.id) AS a;
            """), StringComparison.Ordinal);
        Assert.StartsWith("decimal(5,1)", Score("""
            SELECT CONVERT(decimal(5,1), COALESCE(100.0 * s.became / NULLIF(s.opened, 0), 0)) AS score
            FROM (SELECT COUNT(*) AS opened, SUM(d.is_order) AS became FROM dbo.deal AS d) AS s;
            """), StringComparison.Ordinal);
    }

    /// <summary>The same for the aggregates, which group: beside the decimal's MAX, alone, through a derived table and applied.</summary>
    [Theory]
    [InlineData("COUNT(*)")]
    [InlineData("COUNT(s.code)")]
    [InlineData("COUNT_BIG(*)")]
    [InlineData("SUM(s.qty)")]
    [InlineData("MIN(s.qty)")]
    [InlineData("MAX(s.qty)")]
    [InlineData("AVG(s.qty)")]
    [InlineData("COUNT(DISTINCT s.qty)")]
    public void Every_aggregate_counts_its_types_digits_beside_a_decimal(string aggregate)
    {
        Assert.StartsWith("decimal(", Typed(Procedure($"SELECT MAX(s.price) / {aggregate} AS v FROM dbo.sale AS s;")), StringComparison.Ordinal);
        Assert.StartsWith("decimal(", Typed(Procedure($"SELECT x.price / x.n AS v FROM (SELECT MAX(s.price) AS price, {aggregate} AS n FROM dbo.sale AS s) AS x;")), StringComparison.Ordinal);
        Assert.StartsWith("decimal(", Typed(Procedure($"SELECT s.price / a.n AS v FROM dbo.sale AS s CROSS APPLY (SELECT {aggregate.Replace("s.", "t.", StringComparison.Ordinal)} AS n FROM dbo.sale AS t WHERE t.id = s.id) AS a;")), StringComparison.Ordinal);
    }

    [Fact]
    public void A_recursive_ctes_column_counts_its_types_digits_even_when_every_member_is_one_literal()
    {
        // A_recursive_ctes_column_is_not_a_constant_even_when_every_member_is_one_literal. The recursive members read the
        // column as it stands and give the same shape as the anchor's literal, but not a constant: the CTE's fixed point
        // compares the values with their digits, so it takes one more pass and the column loses them.
        static string Beside(string cte) => Typed(Procedure($"WITH {cte} SELECT s.frac AS v FROM dbo.sale AS s UNION ALL SELECT c.n FROM c;"));
        Assert.Equal("decimal(38,37) precision-loss", Beside("c AS (SELECT 1 AS n)"));
        Assert.Equal("decimal(38,28) precision-loss", Beside("c AS (SELECT 1 AS n UNION ALL SELECT 1 FROM c WHERE 1 = 0)"));
        Assert.StartsWith("decimal(38,28)", Beside("c AS (SELECT 12 AS n UNION ALL SELECT n + 1 FROM c WHERE n < 20)"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_values_lists_int_column_counts_its_literals_digits_in_one_row_only()
    {
        // A_values_lists_int_column_is_a_constant_in_one_row_only. Several rows are joined, and the column is not a constant
        // even when every row is the same literal.
        static string Beside(string rows) => Typed(Procedure($"SELECT s.frac AS v FROM dbo.sale AS s UNION ALL SELECT r.n FROM (VALUES {rows}) AS r(n);"));
        Assert.Equal("decimal(38,37) precision-loss", Beside("(1)"));
        Assert.Equal("decimal(38,28) precision-loss", Beside("(1), (1)"));
        Assert.Equal("decimal(38,28) precision-loss", Beside("(1), (22)"));
        Assert.Equal("decimal(38,28) precision-loss", Beside("(22), (1)"));
    }

    [Fact]
    public void A_bit_takes_the_other_type_and_overflows_only_a_decimal_of_places_only()
    {
        // A_bit_takes_the_other_types_and_a_string_the_number_date_or_uniqueidentifier_beside_it;
        // A_conversion_that_overflows_is_an_error_by_default_and_null_under_the_callers_options (bit beside decimal(38,38)).
        Assert.Equal("tinyint", Union("flag", "tiny"));
        Assert.Equal("decimal(9,2)", Union("flag", "price"));
        Assert.Equal("real", Union("flag", "ratio"));
        Assert.Equal("decimal(38,38) arithmetic-overflow", Union("flag", "frac"));
        Assert.Equal("bit arithmetic-overflow", Union("code", "flag"));
    }

    [Fact]
    public void A_conversion_that_may_overflow_makes_the_column_nullable_rather_than_unknown()
    {
        // A_conversion_that_overflows_is_an_error_by_default_and_null_under_the_callers_options.
        Assert.Equal("smallmoney arithmetic-overflow", Union("big", "small"));
        Assert.Equal("money arithmetic-overflow", Union("big", "fee"));
        Assert.Equal("money", Union("qty", "fee"));
        Assert.Equal("smallmoney", Union("tiny", "small"));
        Assert.Equal("datetime arithmetic-overflow", Union("rate", "stamp"));
        Assert.Equal("int arithmetic-overflow", Union("code", "qty"));
        Assert.Equal("smalldatetime arithmetic-overflow", Union("sold", "small_stamp"));
        Assert.Equal("datetime arithmetic-overflow", Union("sold", "stamp"));
    }

    [Fact]
    public void A_conversion_that_cannot_overflow_adds_nothing()
    {
        // A_conversion_that_cannot_overflow_keeps_every_value_at_its_edges;
        // A_string_that_is_not_a_value_of_the_type_is_an_error_even_under_the_callers_options (uniqueidentifier).
        Assert.Equal("smalldatetime", Union("tiny", "small_stamp"));
        Assert.Equal("datetime", Union("flag", "stamp"));
        Assert.Equal("datetime", Union("at_time", "stamp"));
        Assert.Equal("datetime2(7)", Union("sold", "moment"));
        Assert.Equal("datetime2(7)", Union("at_time", "moment"));
        Assert.Equal("datetimeoffset(3)", Union("at_time", "zoned"));
        Assert.Equal("datetimeoffset(3)", Union("stamp", "zoned"));
        Assert.Equal("datetimeoffset(7)", Union("moment", "zoned"));
        Assert.Equal("uniqueidentifier", Union("ref_text", "ref"));
    }

    [Fact]
    public void Strings_are_national_if_any_is_varying_if_any_is_and_max_if_any_is()
    {
        // Strings_are_national_if_any_is_varying_if_any_is_and_national_ones_stop_at_4000.
        Assert.Equal("nvarchar(20)", Union("code", "nkind"));
        Assert.Equal("varchar(10)", Union("fixed", "kind"));
        Assert.Equal("nvarchar(max) nullable-column", Union("note", "nkind"));
    }

    [Fact]
    public void Types_sql_server_refuses_to_combine_are_unknown_naming_both()
    {
        // Types_without_an_implicit_conversion_are_refused_with_an_operand_type_clash.
        static string Clash(string left, string right) => Refused($"SELECT s.{left} AS v FROM dbo.sale AS s UNION ALL SELECT s.{right} FROM dbo.sale AS s;");
        Assert.Contains("converts uniqueidentifier to int implicitly, which SQL Server refuses (error 206)", Clash("qty", "ref"), StringComparison.Ordinal);
        Assert.Contains("converts time(3) to date", Clash("sold", "at_time"), StringComparison.Ordinal);
        Assert.Contains("converts decimal(9,2) to datetime2", Clash("price", "moment"), StringComparison.Ordinal);

        // A value of a type not modelled is unknown by its own reason, which names it.
        var variant = Union("code", "anything");
        Assert.StartsWith("unknown: ", variant, StringComparison.Ordinal);
        Assert.Contains("sql_variant", variant, StringComparison.Ordinal);
    }

    [Fact]
    public void Text_beside_xml_is_converted_to_xml()
    {
        // xml is above every string in type precedence, so the text is parsed as XML (observed: Text_beside_xml_takes_xml_by_precedence).
        Assert.Equal("xml nullable-column", Union("code", "doc"));
        Assert.Equal("xml nullable-column", Union("doc", "code"));
    }

    [Fact]
    public void Coalesce_and_case_combine_types_by_the_same_rule()
    {
        // A_conversion_that_overflows_is_an_error_by_default_and_null_under_the_callers_options (COALESCE and CASE too).
        Assert.Equal("smallmoney arithmetic-overflow", Typed(Procedure("SELECT COALESCE(s.big, s.small) AS v FROM dbo.sale AS s;")));
        Assert.Equal("smallmoney arithmetic-overflow", Typed(Procedure("SELECT CASE WHEN s.id > 0 THEN s.big ELSE s.small END AS v FROM dbo.sale AS s;")));
        Assert.Equal("decimal(38,8) precision-loss", Typed(Procedure("SELECT COALESCE(s.amount, s.whole) AS v FROM dbo.sale AS s;")));
        Assert.Equal("datetimeoffset(3)", Typed(Procedure("SELECT IIF(s.id > 0, s.at_time, s.zoned) AS v FROM dbo.sale AS s;")));
        Assert.Contains("converts uniqueidentifier to int", Refused("SELECT COALESCE(s.qty, s.ref) AS v FROM dbo.sale AS s;"), StringComparison.Ordinal);
        Assert.Contains("converts uniqueidentifier to int", Refused("SELECT CASE WHEN s.id > 0 THEN s.qty ELSE s.ref END AS v FROM dbo.sale AS s;"), StringComparison.Ordinal);
    }

    [Fact]
    public void An_overflow_in_a_query_that_intersect_compares_away_makes_nothing_nullable()
    {
        // INTERSECT has no NULL when either side has none (Intersect_and_except_treat_nulls_as_equal_so_intersect_with_a_non_null_side_has_no_null):
        // a bigint that overflows smallmoney is NULL on the left, and no NULL is on the right. EXCEPT keeps the left side's.
        Assert.Equal("smallmoney", Typed(Procedure("SELECT s.big AS v FROM dbo.sale AS s INTERSECT SELECT s.small FROM dbo.sale AS s;")));
        Assert.Equal("smallmoney", Typed(Procedure("SELECT s.small AS v FROM dbo.sale AS s INTERSECT SELECT s.big FROM dbo.sale AS s;")));
        Assert.Equal("smallmoney arithmetic-overflow", Typed(Procedure("SELECT s.big AS v FROM dbo.sale AS s EXCEPT SELECT s.small FROM dbo.sale AS s;")));
        Assert.Equal("smallmoney", Typed(Procedure("SELECT s.small AS v FROM dbo.sale AS s EXCEPT SELECT s.big FROM dbo.sale AS s;")));
    }

    // ---- facets and value sets --------------------------------------------------------------------------------------------

    [Fact]
    public void Ranges_widen_to_cover_every_query_whose_values_convert_unchanged()
    {
        // qty is 1 to 500 (a CHECK) and tinyint 0 to 255: as int, 0 to 500. Beside decimal(9,2) of at least 0, at least 0.
        var doc = Procedure("SELECT s.qty AS v FROM dbo.sale AS s UNION ALL SELECT s.tiny FROM dbo.sale AS s;");
        Assert.Equal("int", Typed(doc));
        Assert.Equal("0", Facets(doc)?.Min?.Value);
        Assert.Equal("500", Facets(doc)?.Max?.Value);

        // frac's places are cut from 38 to 28 beside an int, so its values round and its type's bounds do not carry: the
        // column has its own type's, not qty's 500.
        doc = Procedure("SELECT s.frac AS v FROM dbo.sale AS s UNION ALL SELECT s.qty FROM dbo.sale AS s;");
        Assert.Equal("decimal(38,28) precision-loss", Typed(doc));
        Assert.Equal("9999999999.9999999999999999999999999999", Facets(doc)?.Max?.Value);

        doc = Procedure("SELECT s.qty AS v FROM dbo.sale AS s UNION ALL SELECT s.price FROM dbo.sale AS s;");
        Assert.Equal("decimal(12,2)", Typed(doc));
        Assert.Equal("0", Facets(doc)?.Min?.Value);
        Assert.Equal(new IrDigits(12, 2, Facets(doc)!.Digits!.From), Facets(doc)?.Digits);
    }

    [Fact]
    public void A_query_whose_values_are_rounded_or_approximated_keeps_only_the_types_facts()
    {
        // price's CHECK says at least 0; as float or past a cut scale its values change, so only the column's type speaks.
        var doc = Procedure("SELECT s.price AS v FROM dbo.sale AS s UNION ALL SELECT s.rate FROM dbo.sale AS s;");
        Assert.Equal("float", Typed(doc));
        Assert.Null(Facets(doc)?.Min);
    }

    [Fact]
    public void Lengths_widen_to_the_longest_query()
    {
        var doc = Procedure("SELECT s.fixed AS v FROM dbo.sale AS s UNION ALL SELECT s.code FROM dbo.sale AS s;");
        Assert.Equal("varchar(10)", Typed(doc));
        Assert.Equal(10, Facets(doc)?.Length?.Value);
        Assert.False(Facets(doc)?.Length?.IsFixed);
    }

    [Fact]
    public void Value_sets_merge_across_types_converted_as_the_server_converts_them_or_drop()
    {
        // 'stall'/'web' (varchar) and N'auction' (nvarchar): as nvarchar(20), every one of them.
        Assert.Equal("auction|stall|web", Values(Procedure("SELECT s.kind AS v FROM dbo.sale AS s UNION ALL SELECT s.nkind FROM dbo.sale AS s;")));

        // '1'/'2' as int are numbers, not those strings: no set claimed.
        var digits = Procedure("SELECT s.digits AS v FROM dbo.sale AS s UNION ALL SELECT s.qty FROM dbo.sale AS s;");
        Assert.Equal("int arithmetic-overflow", Typed(digits));
        Assert.Null(Values(digits));

        // A 4001-character literal beside an nvarchar is cut to nvarchar(4000)'s 4000 characters, and the set holds it cut
        // (Strings_are_national_if_any_is_varying_if_any_is_and_national_ones_stop_at_4000,
        // A_longer_string_is_cut_to_4000_characters_beside_a_national_one_without_an_error; decision 0229).
        var cut = Procedure($"SELECT CASE WHEN s.id > 0 THEN '{new string('a', 4001)}' ELSE 'b' END AS v FROM dbo.sale AS s UNION ALL SELECT N'x';");
        Assert.Equal("nvarchar(4000)", Typed(cut));
        Assert.Equal($"{new string('a', 4000)}|b|x", Values(cut));

        // A date's set, as datetime2, would be dates where the values are datetimes: not claimed.
        Assert.Null(Values(Procedure("SELECT s.sold AS v FROM dbo.sale AS s UNION ALL SELECT s.moment FROM dbo.sale AS s;")));

        // tier is 1 or 2 as decimal(38,0); 2.5 beside it is rounded to 3, which the set holds in its place. Where the
        // rounding is an error or NULL instead (precision-loss), there is no value to hold.
        var tier = Procedure("SELECT s.tier AS v FROM dbo.sale AS s UNION ALL SELECT 2.5;");
        Assert.Equal("decimal(38,0) precision-loss", Typed(tier));
        Assert.Equal("1|2|3", Values(tier));

        // Within 38 digits nothing is rounded: 1, 2 and 2.5.
        Assert.Equal("1|2|2.5", Values(Procedure("SELECT CASE WHEN s.id > 0 THEN 1 ELSE 2 END AS v FROM dbo.sale AS s UNION ALL SELECT 2.5;")));
    }

    [Fact]
    public void A_set_operation_in_steps_claims_no_set_holding_a_string_cut_to_exactly_4000()
    {
        // Alone, the queries in parentheses give the literal cut to 4000. Beside a varchar(max) the server combines all three at once
        // and returns its 5000 characters (LiteralValueSetObservationTests' long_union_step_exact), so the 4000 isn't claimed.
        const string Max = "DECLARE @m TABLE (a varchar(max) NOT NULL); INSERT @m VALUES ('m'); ";
        Assert.Null(Values(Procedure($"{Max}(SELECT '{new string('a', 5000)}' AS v UNION ALL SELECT N'b') UNION ALL SELECT m.a FROM @m AS m;")));

        // One character shorter, nothing can have been cut.
        Assert.Equal($"{new string('a', 3999)}|b|m", Values(Procedure($"{Max}(SELECT '{new string('a', 3999)}' AS v UNION ALL SELECT N'b') UNION ALL SELECT m.a FROM @m AS m;")));
    }

    [Fact]
    public void A_case_of_literals_past_38_digits_claims_each_literal_rounded_to_the_cut_scale()
    {
        // A 38-digit integer literal is numeric(38,0), so 2.5 beside it is rounded to 3, which the set holds (decision 0229).
        var doc = Procedure("SELECT CASE WHEN s.id > 0 THEN 12345678901234567890123456789012345678 ELSE 2.5 END AS v FROM dbo.sale AS s;");
        Assert.Equal("numeric(38,0) precision-loss", Typed(doc));
        Assert.Equal("3|12345678901234567890123456789012345678", Values(doc));
    }
}
