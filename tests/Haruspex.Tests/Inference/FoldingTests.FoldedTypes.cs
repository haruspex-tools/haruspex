using Haruspex.Ir;
using Haruspex.SqlServer.Model;

namespace Haruspex.Tests.Inference;

/// <summary>
/// The type of a CASE, IIF or COALESCE the server folds to one result when it derives the type: that result's own type where
/// converting it to the type over every result changes nothing, and the latter otherwise; unknown where the server may fold
/// and the two differ. Each rule rests on an observation in the differential tests' <c>FoldingObservationTests</c>
/// (Haruspex.SqlServer.Inference's README.md, "What the server folds"; decision 0182).
/// </summary>
public partial class FoldingTests
{
    private const string KindTables = """
        CREATE TABLE dbo.kind (
            id int NOT NULL PRIMARY KEY, kind_name varchar(11) NOT NULL, serial varchar(20) NULL, note nvarchar(40) NULL,
            price decimal(19,4) NOT NULL, qty int NULL, big bigint NULL, tag varbinary(16) NULL, fixed char(4) NULL,
            wide nchar(4) NULL, amount money NULL, at datetime2(3) NULL, code varchar(11) COLLATE Latin1_General_BIN2 NULL);
        GO
        """;

    private const string KindParameters = "@a1 nvarchar(40), @vb varbinary(16), @n int, @b bit, @s varchar(11)";

    private static IrDocument KindProcedure(string expression, string from = "FROM dbo.kind AS k", string before = "") =>
        InferProcedure.Infer("dbo.p", ("tables.sql", KindTables), ("p.sql", $"{before}CREATE PROCEDURE dbo.p {KindParameters} AS\nSELECT {expression} AS v {from};"));

    private static IrField KindField(IrDocument doc)
    {
        var results = doc.Objects[0].Results ?? throw new InvalidOperationException("The results are unknown: " + string.Join("; ", doc.Unknowns.Select(u => u.Detail)));
        return Assert.Single(doc.Types[Assert.IsType<IrRef>(((IrArray)results[0].Type).Items).Name].Fields, f => f.Name == "v");
    }

    /// <summary>The type of <paramref name="expression"/>, or <c>unknown: </c> and why.</summary>
    private static string KindType(string expression, string from = "FROM dbo.kind AS k", string before = "")
    {
        var doc = KindProcedure(expression, from, before);
        return KindField(doc).Type is IrScalar { Sql: { } sql } ? sql : "unknown: " + string.Join("; ", doc.Unknowns.Select(u => u.Detail));
    }

    /// <summary>Why <paramref name="expression"/> may be NULL, by rule, or <c>never</c>.</summary>
    private static string KindNulls(string expression, string before = "")
    {
        var reasons = KindField(KindProcedure(expression, before: before)).NullableBecause;
        return reasons.Count == 0 ? "never" : string.Join(" ", reasons.Select(r => IrWireNames.Of(r.Rule)));
    }

    // ---- the twelve shrunk cases ------------------------------------------------------------------------------------------

    [Fact]
    public void The_query_makers_shrunk_cases_take_the_type_of_the_result_the_server_folds_to()
    {
        // The_query_makers_twelve_shrunk_cases_take_the_type_of_the_result_the_server_folds_to: each condition or first
        // argument is decided by constants, so the type is the result's the server folds to.
        Assert.Equal("decimal(19,4)", KindType("IIF(0 > 0, 0.0, CAST(NULL AS decimal(19, 4)))"));
        Assert.Equal("decimal(19,4)", KindType("CASE WHEN $1.25 >= CAST(NULL AS money) THEN 0.0 ELSE CAST(NULL AS decimal(19, 4)) END"));
        Assert.Equal("nvarchar(1)", KindType("COALESCE(N'', k.kind_name)"));
        Assert.Equal("nvarchar(1)", KindType("COALESCE(CAST(NULL AS nvarchar(40)), N'')"));
        Assert.Equal("nvarchar(1)", KindType("COALESCE(N'', CAST(NULL AS nvarchar(40)))"));
        Assert.Equal("nvarchar(1)", KindType("CASE WHEN N'' = CAST(NULL AS nvarchar(40)) THEN CAST(k.note AS nvarchar(4000)) ELSE N'' END"));
        Assert.Equal("nvarchar(40)", KindType("CASE WHEN 0x > 0x THEN CAST(k.note AS nvarchar(4000)) ELSE @a1 END"));
        Assert.Equal("varbinary(1)", KindType("IIF(CAST(NULL AS nvarchar(40)) BETWEEN N'' AND N'', CAST(N'' AS varbinary(40)), 0x)"));
        Assert.Equal("varbinary(1)", KindType("COALESCE(0x, CAST(NULL AS varbinary(16)))"));

        // A cast of a literal folds, but haruspex doesn't work out its value, so where the results differ it can't say which
        // type the server gives.
        Assert.StartsWith("unknown: ", KindType("CASE WHEN CAST(1 AS bit) > CAST(1 AS bit) THEN k.serial ELSE k.kind_name END"), StringComparison.Ordinal);

        // Nothing folds with the constant a column or a parameter.
        Assert.Equal("numeric(19,4)", KindType("IIF(k.id > 0, 0.0, CAST(NULL AS decimal(19, 4)))"));
        Assert.Equal("varchar(20)", KindType("CASE WHEN @b > CAST(1 AS bit) THEN k.serial ELSE k.kind_name END"));
        Assert.Equal("varbinary(16)", KindType("COALESCE(@vb, 0x)"));
        Assert.Equal("varbinary(1)", KindType("COALESCE(0x, @vb)"));
        Assert.Equal("nvarchar(40)", KindType("COALESCE(@a1, N'')"));
    }

    // ---- which type a folded result takes ---------------------------------------------------------------------------------

    [Fact]
    public void A_folded_string_or_binary_keeps_its_own_length_beside_a_longer_varying_one_of_its_kind()
    {
        Assert.Equal("varchar(11)", KindType("IIF(1 = 1, k.kind_name, k.serial)"));
        Assert.Equal("varchar(11)", KindType("CASE WHEN 1 = 1 THEN @s ELSE k.serial END"));
        Assert.Equal("varchar(3)", KindType("IIF(1 = 1, 'abc', k.kind_name)"));
        Assert.Equal("nvarchar(2)", KindType("COALESCE(N'ab', k.note)"));
        Assert.Equal("varbinary(1)", KindType("COALESCE(0x, k.tag)"));
        Assert.Equal("varchar(5)", KindType("IIF(1 = 1, CAST(NULL AS varchar(5)), k.kind_name)"));
    }

    [Fact]
    public void A_folded_fixed_length_string_or_binary_keeps_its_type_beside_a_varying_one()
    {
        Assert.Equal("char(4)", KindType("IIF(1 = 1, k.fixed, k.kind_name)"));
        Assert.Equal("nchar(2)", KindType("IIF(1 = 1, CAST(N'a' AS nchar(2)), k.note)"));
        Assert.Equal("binary(2)", KindType("IIF(1 = 1, CAST(0x01 AS binary(2)), CAST(0x01 AS varbinary(5)))"));
    }

    [Fact]
    public void A_folded_decimal_keeps_its_own_name_beside_a_numeric_of_the_same_digits()
    {
        Assert.Equal("decimal(19,4)", KindType("IIF(0 > 0, 0.0, CAST(NULL AS decimal(19, 4)))"));
        Assert.Equal("numeric(19,4)", KindType("IIF(1 = 1, CAST(1 AS numeric(19,4)), CAST(2 AS decimal(19,4)))"));
        Assert.Equal("decimal(19,4)", KindType("IIF(1 = 1, CAST(1 AS decimal(19,4)), CAST(2 AS numeric(19,4)))"));
        Assert.Equal("numeric(5,2)", KindType("IIF(1 = 0, CAST(1 AS decimal(5,2)), CAST(1 AS numeric(5,2)))"));
        Assert.Equal("numeric(19,4)", KindType("IIF(0 = 0, 0.0, CAST(NULL AS decimal(19, 4)))"));
    }

    [Fact]
    public void A_folded_result_takes_the_type_over_every_result_where_converting_it_changes_the_value()
    {
        // A_folded_result_takes_the_type_over_every_result_where_converting_it_changes_the_value: padding, national text,
        // max, other digits or another type keep the conversion; precedence still decides the kind of value.
        Assert.Equal("char(5)", KindType("IIF(1 = 1, CAST('a' AS char(2)), CAST('b' AS char(5)))"));
        Assert.Equal("nvarchar(40)", KindType("IIF(1 = 1, 'abc', k.note)"));
        Assert.Equal("varchar(max)", KindType("IIF(1 = 1, 'abc', CAST(k.note AS varchar(max)))"));
        Assert.Equal("decimal(10,2)", KindType("IIF(1 = 1, CAST(1 AS decimal(5,2)), CAST(1 AS decimal(10,2)))"));
        Assert.Equal("decimal(38,0)", KindType("CASE WHEN 0 > 0 THEN CAST(NULL AS decimal(38,0)) ELSE 0.1234567891 END"));
        Assert.Equal("bigint", KindType("COALESCE(1, k.big)"));
        Assert.Equal("numeric(2,1)", KindType("IIF(1 = 1, 5, 2.5)"));
        Assert.Equal("datetime2(7)", KindType("IIF(1 = 1, k.at, CAST(NULL AS datetime2(7)))"));
        Assert.Equal("varchar(11)", KindType("IIF(1 = 1, NULL, k.kind_name)"));
        Assert.Equal("int", KindType("IIF(1 = 1, 'abc', 5)"));
    }

    [Fact]
    public void A_string_whose_collation_may_differ_from_the_other_results_is_unknown_where_folding_changes_its_length()
    {
        // COALESCE('ab', k.code) is varchar(11) on the server, the collation converting; haruspex doesn't follow collations
        // through expressions, so where the folded and the combined lengths differ it can't say which holds.
        Assert.StartsWith("unknown: ", KindType("COALESCE('ab', k.code)"), StringComparison.Ordinal);
        Assert.StartsWith("unknown: ", KindType("COALESCE('ab' COLLATE Latin1_General_BIN2, k.kind_name)"), StringComparison.Ordinal);
    }

    // ---- when it folds -----------------------------------------------------------------------------------------------------

    [Fact]
    public void A_condition_decided_by_literals_or_null_folds_to_the_result_it_picks()
    {
        // A_case_folds_only_where_its_constants_decide_the_result_every_row_takes.
        foreach (var expression in (string[])[
            "IIF(1 = 1.0, k.kind_name, k.serial)", "IIF($1.5 = 1.5, k.kind_name, k.serial)", "IIF(2147483648 > 2147483647, k.kind_name, k.serial)",
            "IIF(-1 < 0, k.kind_name, k.serial)", "IIF(1.23456 = $1.2346, k.serial, k.kind_name)", "IIF(0x0102 > 0x0101, k.kind_name, k.serial)",
            "IIF(0x = 0x, k.kind_name, k.serial)", "IIF(1 = CAST(NULL AS int), k.serial, k.kind_name)", "IIF(NULL = NULL, k.serial, k.kind_name)",
            "IIF(k.id = NULL, k.serial, k.kind_name)", "IIF(1 BETWEEN NULL AND 2, k.serial, k.kind_name)", "IIF(1 NOT IN (2, NULL), k.serial, k.kind_name)",
            "IIF(0x IS NULL, k.serial, k.kind_name)", "IIF(CAST(NULL AS varchar(3)) IS NULL, k.kind_name, k.serial)", "IIF(NOT (1 = NULL OR 1 = 0), k.serial, k.kind_name)",
            "IIF(k.id > 0 OR 1 = 1, k.kind_name, k.serial)", "IIF(1 = 0 AND k.id > 0, k.serial, k.kind_name)", "CASE 1 WHEN 2 THEN k.serial ELSE k.kind_name END",
            "CASE WHEN 1 = 0 THEN k.serial WHEN 1 = 1 THEN k.kind_name ELSE k.serial END", "CASE WHEN 1 = 1 THEN k.kind_name WHEN k.id > 0 THEN k.serial ELSE k.serial END",
        ])
        {
            Assert.True(KindType(expression) == "varchar(11)", expression);
        }
    }

    [Fact]
    public void A_condition_on_a_column_a_variable_or_a_subquery_never_folds()
    {
        foreach (var expression in (string[])[
            "IIF(k.id > 0 AND 1 = 1, k.kind_name, k.serial)", "IIF(@b = 1, k.kind_name, k.serial)", "IIF(@n IS NULL, k.serial, k.kind_name)",
            "IIF((SELECT 1) = 1, k.kind_name, k.serial)", "IIF(k.id * 0 = 0, k.kind_name, k.serial)", "IIF(k.id + NULL IS NULL, k.kind_name, k.serial)",
            "IIF(LEN(k.kind_name) >= 0, k.kind_name, k.serial)", "IIF(ISNULL(k.qty, 1) = 1, k.kind_name, k.serial)", "IIF(k.kind_name LIKE @s + '%', k.kind_name, k.serial)",
            "CASE WHEN 1 = 0 THEN k.serial WHEN k.id > 0 THEN k.kind_name ELSE k.kind_name END", "CASE WHEN k.id > 0 THEN k.kind_name WHEN 1 = 1 THEN k.kind_name ELSE k.serial END",
            "CASE k.id WHEN 1 THEN k.kind_name ELSE k.serial END", "IIF(EXISTS (SELECT 1 FROM dbo.kind), k.kind_name, k.serial)",
        ])
        {
            Assert.True(KindType(expression) == "varchar(20)", expression);
            Assert.True(KindNulls(expression) != "never", expression);
        }
    }

    [Fact]
    public void A_predicate_over_a_column_a_variable_or_a_subquery_never_folds()
    {
        foreach (var expression in (string[])[
            "IIF(REGEXP_LIKE(k.note, N'^a'), k.kind_name, k.serial)", "IIF(NOT REGEXP_LIKE(TRIM(k.note), N'^[a-z]+@[a-z]+$'), k.kind_name, k.serial)",
            "IIF(REGEXP_LIKE(@a1, N'^a'), k.kind_name, k.serial)", "IIF(REGEXP_LIKE(N'abc', k.note), k.kind_name, k.serial)",
            "IIF(REGEXP_LIKE(k.note, NULL), k.serial, k.kind_name)", "IIF(REGEXP_LIKE(k.note, N'^a', NULL), k.serial, k.kind_name)",
            "IIF(REGEXP_LIKE(k.note, N'^a', 'i'), k.kind_name, k.serial)", "IIF(REGEXP_LIKE(k.note, N'^a') AND 1 = 1, k.kind_name, k.serial)",
            "IIF(k.kind_name LIKE NULL, k.serial, k.kind_name)", "IIF('abc' LIKE k.serial, k.kind_name, k.serial)",
            "IIF(NOT (k.kind_name LIKE k.serial), k.kind_name, k.serial)", "IIF(TRIM(k.kind_name) LIKE 'a%' ESCAPE '!', k.kind_name, k.serial)",
            "IIF(EXISTS (SELECT 1 FROM dbo.kind AS i WHERE i.id = k.id), k.kind_name, k.serial)", "IIF(NOT EXISTS (SELECT 1), k.serial, k.kind_name)",
            "IIF(k.id IN (SELECT i.id FROM dbo.kind AS i), k.kind_name, k.serial)", "IIF(1 IN (SELECT 1), k.kind_name, k.serial)",
            "IIF(k.id NOT IN (SELECT i.id FROM dbo.kind AS i), k.kind_name, k.serial)", "IIF(k.id = ANY (SELECT i.id FROM dbo.kind AS i), k.kind_name, k.serial)",
            "IIF(1 = ANY (SELECT 1), k.kind_name, k.serial)", "IIF(NULL = ANY (SELECT i.id FROM dbo.kind AS i), k.serial, k.kind_name)",
            "IIF(k.id > ALL (SELECT i.id FROM dbo.kind AS i), k.kind_name, k.serial)", "IIF(k.serial IS DISTINCT FROM 'x', k.kind_name, k.serial)",
            "IIF(k.serial IS NOT DISTINCT FROM NULL, k.serial, k.kind_name)", "IIF(@s IS DISTINCT FROM NULL, k.kind_name, k.serial)",
            "IIF(PARSE(CAST(k.id AS varchar(11)) AS int) > 0, k.kind_name, k.serial)", "IIF(TRY_PARSE(k.serial AS int) > 0, k.kind_name, k.serial)",
            "IIF(k.at AT TIME ZONE 'UTC' IS NULL, k.kind_name, k.serial)",
        ])
        {
            Assert.True(KindType(expression) == "varchar(20)", expression);
            Assert.True(KindNulls(expression) != "never", expression);
        }

        // A constant beside one still decides OR; the same predicates over literals alone may fold, and aren't evaluated.
        Assert.Equal("varchar(11)", KindType("IIF(REGEXP_LIKE(k.note, N'^a') OR 1 = 1, k.kind_name, k.serial)"));
        foreach (var expression in (string[])["IIF(REGEXP_LIKE(N'abc', N'^a'), k.kind_name, k.serial)", "IIF('abc' LIKE 'a%', k.kind_name, k.serial)", "IIF(1 IS DISTINCT FROM 2, k.kind_name, k.serial)"])
            Assert.StartsWith("unknown: ", KindType(expression), StringComparison.Ordinal);

        // Three literals of different lengths, every condition reading a column: the type over every result.
        Assert.Equal("nvarchar(25)", KindType(
            "CASE WHEN k.note IS NULL OR NOT REGEXP_LIKE(TRIM(k.note), N'^[a-z]+@[a-z]+$') THEN N'missing or malformed note' WHEN k.id > 1 THEN N'abc' ELSE N'fine' END"));
    }

    [Fact]
    public void A_condition_the_server_may_fold_but_haruspex_does_not_evaluate_is_unknown_where_the_results_types_differ()
    {
        // Arithmetic, functions and casts of literals, string comparisons (decided by the database's collation), money of
        // more than four places and binary of two lengths: haruspex doesn't say how the server decides them.
        foreach (var expression in (string[])[
            "IIF(LEN(N'') = 0, k.kind_name, k.serial)", "IIF(CAST('1' AS int) = 1, k.kind_name, k.serial)", "IIF('a' = 'A', k.kind_name, k.serial)",
            "IIF(1 + 1 = 2, k.kind_name, k.serial)", "IIF($1.00001 = 1, k.serial, k.kind_name)", "IIF(0x01 = 0x0100, k.serial, k.kind_name)",
            "IIF(IIF(1 = 1, 1, 0) = 1, k.kind_name, k.serial)", "IIF(1e0 = 1, k.kind_name, k.serial)",
        ])
        {
            var type = KindType(expression);
            Assert.True(type.Contains("its type depends on whether SQL Server folds", StringComparison.Ordinal), $"{expression}: {type}");
        }

        // Where every result is of one type, folding changes nothing.
        Assert.Equal("varchar(11)", KindType("IIF(LEN(N'') = 0, k.kind_name, 'abcdefghijk')"));
    }

    [Fact]
    public void A_constant_that_raises_is_never_taken_as_decided()
    {
        // A_constant_that_raises_is_not_folded_when_the_type_is_derived_and_fails_when_run: the server types the expression
        // over every result and fails when it runs.
        foreach (var expression in (string[])[
            "IIF(1 / 0 > 0, k.kind_name, k.serial)", "IIF(CAST('x' AS int) = 1, k.kind_name, k.serial)",
            "IIF(2147483647 + 1 > 0, k.kind_name, k.serial)", "IIF(CAST(300 AS tinyint) = 1, k.kind_name, k.serial)",
        ])
        {
            var type = KindType(expression);
            Assert.True(type == "varchar(20)" || type.StartsWith("unknown: ", StringComparison.Ordinal), $"{expression}: {type}");
        }

        Assert.Equal("int", KindType("COALESCE(1 / 0, k.qty)"));
    }

    [Fact]
    public void Coalesce_folds_to_its_first_constant_other_than_null_or_to_its_one_argument_left()
    {
        // Coalesce_folds_to_its_first_constant_other_than_null_or_to_its_one_argument_left.
        Assert.Equal("varchar(2)", KindType("COALESCE('ab', k.kind_name)"));
        Assert.Equal("varchar(2)", KindType("COALESCE(CAST(NULL AS varchar(40)), 'ab', k.kind_name)"));
        Assert.Equal("varchar(11)", KindType("COALESCE(CAST(NULL AS varchar(40)), k.kind_name)"));
        Assert.Equal("int", KindType("COALESCE(1, k.qty)"));
        Assert.Equal("varchar(40)", KindType("COALESCE(CAST(NULL AS varchar(40)), k.kind_name, 'ab')"));
        Assert.Equal("varchar(11)", KindType("COALESCE(@s, k.kind_name)"));
        Assert.Equal("nvarchar(40)", KindType("COALESCE(k.serial, 'ab', k.note)"));
        Assert.Equal("nvarchar(40)", KindType("COALESCE(ISNULL('ab', k.serial), k.note)"));
        Assert.Contains("its type depends on whether SQL Server folds NULLIF('ab', 'a')", KindType("COALESCE(NULLIF('ab', 'a'), k.kind_name)"), StringComparison.Ordinal);

        // A cast of a literal first may be folded; haruspex doesn't say to what.
        Assert.StartsWith("unknown: ", KindType("COALESCE(CAST(0x01 AS binary(2)), CAST(0x01 AS varbinary(5)))"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("NULL")]
    [InlineData("CAST(NULL AS varchar(16))")]
    [InlineData("CONVERT(varchar(16), NULL)")]
    [InlineData("TRY_CAST(NULL AS varchar(16))")]
    [InlineData("TRY_CONVERT(varchar(16), NULL)")]
    [InlineData("COALESCE(CAST(NULL AS varchar(16)), NULL)")]
    [InlineData("CAST(COALESCE(COALESCE(CAST(NULL AS varchar(16)), NULL), CAST(NULL AS varchar(16))) AS varchar(12))")]
    [InlineData("IIF(1 = 1, CAST(NULL AS varchar(16)), 'bb')")]
    [InlineData("CASE WHEN 1 = 0 THEN CAST(NULL AS varchar(16)) END")]
    [InlineData("CASE 1 WHEN 1 THEN CAST(NULL AS varchar(16)) END")]
    [InlineData("NULLIF(CAST(NULL AS varchar(16)), k.kind_name)")]
    [InlineData("CAST(CAST(NULL AS int) + 1 AS varchar(16))")]
    [InlineData("CAST(1.5 + CAST(NULL AS decimal(4,1)) AS varchar(16))")]
    public void An_expression_of_only_null_is_passed_over_and_decides_as_the_null_literal_does(string value)
    {
        // Which_expressions_of_only_null_are_a_null_constant_at_every_level.
        Assert.Equal("varchar(1)", KindType($"COALESCE({value}, 'a')"));
        Assert.Equal("varchar(1)", KindType($"IIF({value} IS NULL, 'a', CAST(NULL AS varchar(16)))"));
        Assert.Equal("varchar(1)", KindType($"IIF({value} = 'x', CAST(NULL AS varchar(16)), 'a')"));
    }

    [Theory]
    [InlineData("CAST(NULL AS varchar(16)) + 'b'")]
    [InlineData("'b' + CAST(NULL AS varchar(16))")]
    [InlineData("CAST(NULL AS varbinary(16)) + 0x01")]
    public void A_null_added_to_a_string_is_a_null_constant_only_where_callers_have_concat_null_yields_null_on(string value)
    {
        // A_null_added_to_a_string_is_the_string_where_concat_null_yields_null_is_off_and_to_a_number_is_null.
        static string Under(bool? on, string expression)
        {
            var doc = InferProcedure.Infer("dbo.p", new SessionOptions(ConcatNullYieldsNull: on), ("tables.sql", KindTables), ("p.sql", $"CREATE PROCEDURE dbo.p AS SELECT {expression} AS v FROM dbo.kind AS k;"));
            return KindField(doc).Type is IrScalar { Sql: { } sql } ? sql : "unknown";
        }

        var passedOver = $"COALESCE(CAST({value} AS varchar(16)), 'a')";
        var decides = $"IIF({value} IS NULL, 'a', CAST(NULL AS varchar(16)))";
        var beside = $"IIF(k.kind_name = CAST({value} AS varchar(16)), CAST(NULL AS varchar(16)), 'a')";
        foreach (var expression in new[] { passedOver, decides, beside })
        {
            Assert.Equal("varchar(1)", Under(true, expression));
            Assert.Equal("unknown", Under(false, expression));
            Assert.Equal("unknown", Under(null, expression));
        }
    }

    [Theory]
    [InlineData("ISNULL(CAST(NULL AS varchar(16)), NULL)")]
    [InlineData("ISNULL(CAST(NULL AS varchar(16)), CAST(NULL AS varchar(16)))")]
    [InlineData("IIF(k.id = 1, CAST(NULL AS varchar(16)), CAST(NULL AS varchar(16)))")]
    [InlineData("CHOOSE(1, CAST(NULL AS varchar(16)), CAST(NULL AS varchar(16)))")]
    [InlineData("CAST(NULL AS varchar(16)) + k.kind_name")]
    [InlineData("CAST(NULL AS varchar(max))")]
    [InlineData("CAST(CAST(NULL AS varchar(max)) AS varchar(16))")]
    [InlineData("CAST(NULL AS varchar(16)) + CAST(NULL AS varchar(max))")]
    [InlineData("IIF(1 = 1, CAST(NULL AS varchar(16)), CAST(NULL AS xml))")]
    public void A_null_the_server_does_not_fold_is_never_said_to_fold(string value)
    {
        // The same observation, and A_null_of_a_max_type_is_no_null_constant.
        Assert.NotEqual("varchar(1)", KindType($"COALESCE(CAST({value} AS varchar(16)), 'a')"));
        Assert.NotEqual("varchar(1)", KindType($"IIF({value} IS NULL, 'a', CAST(NULL AS varchar(16)))"));
    }

    [Fact]
    public void Coalesce_of_only_null_has_the_type_of_its_last_argument_unless_that_is_bare()
    {
        // Coalesce_of_only_null_has_the_type_of_its_last_argument_unless_that_is_bare.
        Assert.Equal("varchar(5)", KindType("COALESCE(CAST(NULL AS varchar(16)), CAST(NULL AS varchar(5)))"));
        Assert.Equal("varchar(16)", KindType("COALESCE(CAST(NULL AS varchar(16)), CAST(NULL AS varchar(5)), NULL)"));
        Assert.Equal("varchar(40)", KindType("COALESCE(CAST(NULL AS varchar(40)), k.kind_name, NULL)"));
        Assert.Equal("varchar(11)", KindType("COALESCE(CAST(NULL AS varchar(40)), NULL, k.kind_name)"));
    }

    [Fact]
    public void Only_constants_haruspex_decides_fold_where_the_procedure_was_made_with_ansi_nulls_off()
    {
        // Under ANSI_NULLS off a comparison with NULL may be TRUE, and nothing about folding there was observed, so nothing
        // counts as decided: where the results differ it is unknown.
        const string Off = "SET ANSI_NULLS OFF;\nGO\n";
        Assert.StartsWith("unknown: ", KindType("IIF(NULL = NULL, k.serial, k.kind_name)", before: Off), StringComparison.Ordinal);
        Assert.StartsWith("unknown: ", KindType("IIF(1 = 1, k.kind_name, k.serial)", before: Off), StringComparison.Ordinal);
        Assert.Equal("varchar(20)", KindType("IIF(k.id > 0, k.kind_name, k.serial)", before: Off));
    }

    // ---- what may be NULL --------------------------------------------------------------------------------------------------

    [Fact]
    public void A_result_constants_rule_out_adds_nothing_to_what_may_make_it_null()
    {
        // Where haruspex decides the condition, no row takes another result, folded or not: the condition's truth is fixed.
        Assert.Equal("never", KindNulls("IIF(1 = 1, k.kind_name, k.serial)"));
        Assert.Equal("never", KindNulls("IIF(1 = 0, NULL, k.kind_name)"));
        Assert.Equal("never", KindNulls("CASE WHEN 1 = 1 THEN k.kind_name END"));
        Assert.Equal("never", KindNulls("COALESCE(CAST(NULL AS varchar(40)), 'ab', k.kind_name)"));
        Assert.Equal("nullable-column", KindNulls("IIF(1 = 0, k.kind_name, k.serial)"));
        Assert.Equal("no-branch-matched", KindNulls("CASE WHEN 1 = 0 THEN k.kind_name END"));

        // Where the server may fold, or nothing folds, every result counts.
        Assert.Equal("null-literal", KindNulls("IIF(LEN(N'') = 0, k.kind_name, NULL)"));
        Assert.Equal("null-literal", KindNulls("IIF(k.id > 0, k.kind_name, NULL)"));
        Assert.Equal("null-literal", KindNulls("IIF(1 = 1, k.kind_name, NULL)", before: "SET ANSI_NULLS OFF;\nGO\n"));
    }

    /// <summary>The type of a CASE decided by <c>dbo.f(@x int, @y int)</c>, made with <paramref name="body"/>, at a level, or null where no level is known.</summary>
    private static string DecidedBy(string body, string call, int? level = null)
    {
        (string, string)[] files =
        [
            ("tables.sql", KindTables),
            ("f.sql", $"CREATE FUNCTION dbo.two(@x int) RETURNS int AS BEGIN RETURN 2; END\nGO\nCREATE FUNCTION dbo.f(@x int, @y int = 2) RETURNS int AS BEGIN {body} END"),
            ("p.sql", $"CREATE PROCEDURE dbo.p {KindParameters} AS\nSELECT CASE WHEN {call} = 2 THEN k.kind_name ELSE k.serial END AS v FROM dbo.kind AS k;"),
        ];
        var doc = level is { } known ? InferProcedure.InferAtLevel(known, files) : InferProcedure.Infer("dbo.p", files);
        return KindField(doc).Type is IrScalar { Sql: { } sql } ? sql : "unknown: " + string.Join("; ", doc.Unknowns.Select(u => u.Detail));
    }

    [Theory]
    [InlineData("RETURN 2;", "dbo.f(k.id, 2)")]
    [InlineData("RETURN 1 + 1;", "dbo.f(@n, 2)")]
    [InlineData("RETURN NULL;", "dbo.f(@n, 2)")]
    [InlineData("BEGIN RETURN (2); END", "dbo.f(@n, 2)")]
    [InlineData("DECLARE @z int; RETURN 2;", "dbo.f(@n, 2)")]
    [InlineData("RETURN IIF(1 = 1, 2, @x);", "dbo.f(@n, 2)")]
    [InlineData("RETURN IIF(1 = 1, @y, @x);", "dbo.f(@n, 2)")]
    [InlineData("RETURN @y;", "dbo.f(@n, 2)")]
    [InlineData("RETURN @Y;", "dbo.f(@n, 1 + 1)")]
    [InlineData("RETURN @x;", "dbo.f(dbo.two(@n), @n)")]
    [InlineData("RETURN 2;", "dbo.f(@n, 2) + 1")]
    [InlineData("RETURN 2;", "ABS(dbo.f(@n, 2))")]
    [InlineData("RETURN +@y;", "dbo.f(@n, 2)")]
    [InlineData("RETURN CAST(@y AS int);", "dbo.f(@n, 2)")]
    [InlineData("RETURN CONVERT(int, @y);", "dbo.f(@n, 2)")]
    [InlineData("RETURN TRY_CAST(@y AS int);", "dbo.f(@n, 2)")]
    [InlineData("RETURN TRY_CONVERT(int, @y);", "dbo.f(@n, 2)")]
    [InlineData("RETURN NULLIF(@y, NULL);", "dbo.f(@n, 2)")]
    [InlineData("RETURN CAST(+NULLIF(@y, NULL) AS int);", "dbo.f(@n, 2)")]
    [InlineData("DECLARE @z int; RETURN @z;", "dbo.f(@n, 2)")]
    [InlineData("DECLARE @z int; RETURN COALESCE(@z, 2);", "dbo.f(@n, 2)")]
    [InlineData("DECLARE @z int; RETURN IIF(@z IS NULL, 2, 3);", "dbo.f(@n, 2)")]
    [InlineData("DECLARE @z int; RETURN @z + 1;", "dbo.f(@n, 2)")]
    [InlineData("DECLARE @z int, @w int; RETURN COALESCE(@z, @w, @y);", "dbo.f(@n, 2)")]
    [InlineData("DECLARE @z int; RETURN NULLIF(@y, @z);", "dbo.f(@n, 2)")]
    [InlineData("DECLARE @z int; RETURN CASE WHEN @x = @z THEN 3 ELSE 2 END;", "dbo.f(@n, 2)")]
    [InlineData("DECLARE @z int; RETURN CASE WHEN @x > 0 OR @z IS NULL THEN 2 ELSE 3 END;", "dbo.f(@n, 2)")]
    [InlineData("BEGIN DECLARE @z int; END RETURN @z;", "dbo.f(@n, 2)")]
    [InlineData("RETURN IIF(1 = 1, @y, CASE WHEN DATEADD(day, @x, 0) < GETDATE() THEN 1 ELSE 0 END);", "dbo.f(@n, 2)")]
    [InlineData("RETURN CASE WHEN @y = 2 THEN 2 ELSE @x END;", "dbo.f(@n, 2)")]
    [InlineData("RETURN 2;", "dbo.elsewhere(@n)")]
    [InlineData("RETURN 2;", "crates.dbo.f(@n, 2)")]
    [InlineData("RETURN 2;", "elsewhere.dbo.f(k.id, 2)")]
    public void A_case_a_function_the_server_inlines_may_decide_is_unknown_from_level_150(string body, string call)
    {
        // A_scalar_function_the_server_inlines_is_folded_from_level_150_where_its_one_return_is. A condition on a
        // parameter given a literal wasn't seen to fold, nor was a function the project doesn't show unless called with its database's name.
        Assert.All(new int?[] { null, 150, 170 }, l => Assert.StartsWith("unknown: ", DecidedBy(body, call, l), StringComparison.Ordinal));
        Assert.Equal("varchar(20)", DecidedBy(body, call, 140));
    }

    [Theory]
    [InlineData("RETURN CASE WHEN EXISTS (SELECT 1 FROM dbo.kind AS t WHERE t.id = @x) THEN 2 ELSE 3 END;", "dbo.f(@n, 2)")]
    [InlineData("RETURN (SELECT MAX(t.qty) FROM dbo.kind AS t WHERE t.id = @x);", "dbo.f(k.id, 2)")]
    [InlineData("DECLARE @z int = 2; RETURN @z;", "dbo.f(@n, 2)")]
    [InlineData("DECLARE @z int; SELECT @z = COUNT(*) FROM dbo.kind; RETURN @z;", "dbo.f(@n, 2)")]
    [InlineData("IF @x > 0 RETURN 2; RETURN 3;", "dbo.f(@n, 2)")]
    [InlineData("RETURN CASE WHEN @x > 0 THEN 2 ELSE 2 END;", "dbo.f(@n, 2)")]
    [InlineData("RETURN ISNULL(@y, @x);", "dbo.f(@n, 2)")]
    [InlineData("RETURN @x * 0 + 2;", "dbo.f(@n, 2)")]
    [InlineData("RETURN @x;", "dbo.f(@n, 2)")]
    [InlineData("RETURN @y;", "dbo.f(@n, k.id)")]
    [InlineData("RETURN 2;", "dbo.f(@n, 2) + @n")]
    [InlineData("SET @x = 1; RETURN 2;", "dbo.f(@n, 2)")]
    [InlineData("IF @x > 0 SET @x = 1; RETURN 2;", "dbo.f(@n, 2)")]
    [InlineData("DECLARE @z int = 2; RETURN 2;", "dbo.f(@n, 2)")]
    [InlineData("DECLARE @z int, @w int = 1; RETURN @z;", "dbo.f(@n, 2)")]
    [InlineData("DECLARE @z int; SET @z = NULL; RETURN @z;", "dbo.f(@n, 2)")]
    [InlineData("DECLARE @t TABLE (a int); RETURN 2;", "dbo.f(@n, 2)")]
    [InlineData("RETURN 2; RETURN 3;", "dbo.f(@n, 2)")]
    [InlineData("RETURN dbo.two(@x);", "dbo.f(@n, 2)")]
    [InlineData("RETURN dbo.two(2);", "dbo.f(@n, 2)")]
    [InlineData("RETURN CASE WHEN dbo.two(@x) = 2 THEN 2 ELSE 3 END;", "dbo.f(@n, 2)")]
    [InlineData("RETURN CASE WHEN @x > @y THEN 2 ELSE 3 END;", "dbo.f(@n, 2)")]
    [InlineData("RETURN CASE WHEN @x BETWEEN 1 AND @y THEN 2 ELSE 3 END;", "dbo.f(@n, 2)")]
    [InlineData("RETURN CASE WHEN DATEADD(day, @x, 0) < GETDATE() THEN 2 ELSE 3 END;", "dbo.f(@n, 2)")]
    [InlineData("RETURN CASE WHEN DATEADD(day, @x, 0) < CAST(SYSDATETIME() AS date) THEN 2 ELSE 3 END;", "dbo.f(@n, 2)")]
    [InlineData("RETURN CASE WHEN DATEADD(day, @x, 0) < CURRENT_TIMESTAMP THEN 2 ELSE 3 END;", "dbo.f(@n, 2)")]
    public void A_case_a_function_decides_by_what_it_reads_is_typed_at_every_level(string body, string call) =>
        // The observation of A_case_a_function_the_server_inlines_may_decide_is_unknown_from_level_150.
        Assert.All(new int?[] { null, 140, 150, 170 }, l => Assert.Equal("varchar(20)", DecidedBy(body, call, l)));
}
