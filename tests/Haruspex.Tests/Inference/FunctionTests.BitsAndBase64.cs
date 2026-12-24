using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

// The functions that read a value's bits, BASE64_ENCODE, BASE64_DECODE, TERTIARY_WEIGHTS and COLLATIONPROPERTY, and JSON_CONTAINS,
// which needs a json column. Each test names the observation it rests on.
public partial class FunctionTests
{
    private const string Bytes = """
        CREATE TABLE dbo.b (
            id int NOT NULL PRIMARY KEY, ti tinyint NOT NULL, si smallint NULL, n int NOT NULL, bi bigint NOT NULL, bt bit NOT NULL, v int NULL,
            fixed binary(4) NOT NULL, vb varbinary(8) NULL, b6000 varbinary(6000) NOT NULL, b6001 varbinary(6001) NOT NULL, mb varbinary(max) NOT NULL,
            rv rowversion NOT NULL, d decimal(9,2) NOT NULL, s varchar(10) NOT NULL, c char(5) NULL, s5000 varchar(5000) NOT NULL, vm varchar(max) NOT NULL,
            ns nvarchar(10) NOT NULL, j json NOT NULL, jn json NULL, jt nvarchar(max) NOT NULL);
        GO
        """;

    private static IrDocument Over(string select, string parameters = "") =>
        InferProcedure.Infer("dbo.p", ("bytes.sql", Bytes), ("p.sql", $"CREATE PROCEDURE dbo.p {parameters} AS\nSELECT {select} FROM dbo.b;"));

    [Theory]
    [InlineData("LEFT_SHIFT(ti, 1)", "tinyint")]
    [InlineData("RIGHT_SHIFT(si, v)", "smallint nullable-column nullable-column")]
    [InlineData("LEFT_SHIFT(n, bi)", "int")]
    [InlineData("LEFT_SHIFT(bi, -1)", "bigint")]
    [InlineData("LEFT_SHIFT(fixed, 1)", "binary(4)")]
    [InlineData("RIGHT_SHIFT(vb, 1)", "varbinary(8) nullable-column")]
    [InlineData("LEFT_SHIFT(mb, 1)", "varbinary(8000)")]
    [InlineData("SET_BIT(n, 3)", "int")]
    [InlineData("SET_BIT(fixed, 3, bt)", "binary(4)")]
    [InlineData("SET_BIT(mb, 3, v)", "varbinary(8000) nullable-column")]
    [InlineData("GET_BIT(n, 3)", "bit")]
    [InlineData("GET_BIT(vb, v)", "bit nullable-column nullable-column")]
    [InlineData("BIT_COUNT(vb)", "bigint nullable-column")]
    public void A_bit_function_has_the_type_its_value_gives_it_and_is_null_only_with_an_argument(string call, string typed) =>
        Assert.Equal(typed, Typed(Over($"{call} AS a"), "a"));

    [Theory]
    [InlineData("ti", "8")]
    [InlineData("si", "16")]
    [InlineData("n", "32")]
    [InlineData("bi", "64")]
    [InlineData("fixed", "32")]
    [InlineData("vb", "64")]
    [InlineData("mb", "64000")]
    public void Bit_count_is_from_0_to_the_bits_its_value_has(string value, string most) =>
        // Bit_count_is_a_bigint_from_0_to_the_bits_its_value_has.
        Assert.Equal(("0", most, "BIT_COUNT"), Range(Over($"BIT_COUNT({value}) AS a"), "a"));

    [Theory]
    [InlineData("BASE64_ENCODE(fixed)", "varchar(8000)")]
    [InlineData("BASE64_ENCODE(vb, v)", "varchar(8000) nullable-column")]
    [InlineData("BASE64_ENCODE(fixed, v)", "varchar(8000)")]
    [InlineData("BASE64_ENCODE(fixed, NULL)", "varchar(8000)")]
    [InlineData("BASE64_ENCODE(fixed, bt)", "varchar(8000)")]
    [InlineData("BASE64_ENCODE(b6000)", "varchar(8000)")]
    [InlineData("BASE64_ENCODE(b6001)", "varchar(max)")]
    [InlineData("BASE64_ENCODE(mb)", "varchar(max)")]
    [InlineData("BASE64_DECODE(s)", "varbinary(8000)")]
    [InlineData("BASE64_DECODE(c)", "varbinary(8000) nullable-column")]
    [InlineData("BASE64_DECODE(vm)", "varbinary(max)")]
    [InlineData("TERTIARY_WEIGHTS('')", "varbinary(2) out-of-range")]
    [InlineData("TERTIARY_WEIGHTS(s)", "varbinary(20) out-of-range")]
    [InlineData("TERTIARY_WEIGHTS(c)", "varbinary(10) nullable-column out-of-range")]
    [InlineData("TERTIARY_WEIGHTS(s5000)", "varbinary(8000) out-of-range")]
    [InlineData("TERTIARY_WEIGHTS(vm)", "varbinary(max) out-of-range")]
    public void Base64_and_tertiary_weights_are_as_long_as_their_argument_makes_them(string call, string typed) =>
        Assert.Equal(typed, Typed(Over($"{call} AS a"), "a"));

    [Theory]
    [InlineData("LEFT_SHIFT(bt, 1)", "bit as argument 1", 8116)]
    [InlineData("LEFT_SHIFT(rv, 1)", "timestamp as argument 1", 8116)]
    [InlineData("LEFT_SHIFT(s, 1)", "varchar(10) as argument 1", 8116)]
    [InlineData("LEFT_SHIFT(n, bt)", "bit as argument 2", 8116)]
    [InlineData("LEFT_SHIFT(n, NULL)", "NULL as argument 2", 8116)]
    [InlineData("RIGHT_SHIFT(NULL, 1)", "NULL as argument 1", 8116)]
    [InlineData("SET_BIT(n, 1, d)", "decimal(9,2) as argument 3", 8116)]
    [InlineData("SET_BIT(n, 1, NULL)", "NULL as argument 3", 8116)]
    [InlineData("GET_BIT(d, 1)", "decimal(9,2) as argument 1", 8116)]
    [InlineData("GET_BIT(n, d)", "decimal(9,2) as argument 2", 8116)]
    [InlineData("BIT_COUNT(bt)", "bit", 8116)]
    [InlineData("BIT_COUNT(rv)", "timestamp", 8116)]
    [InlineData("BIT_COUNT(NULL)", "NULL", 8116)]
    [InlineData("BASE64_ENCODE(s)", "varchar(10)", 8116)]
    [InlineData("BASE64_ENCODE(fixed, ti)", "tinyint as argument 2", 8116)]
    [InlineData("BASE64_DECODE(ns)", "nvarchar(10)", 8116)]
    [InlineData("BASE64_DECODE(fixed)", "binary(4)", 8116)]
    [InlineData("TERTIARY_WEIGHTS(ns)", "nvarchar(10)", 8116)]
    [InlineData("TERTIARY_WEIGHTS(n)", "int", 8116)]
    [InlineData("TERTIARY_WEIGHTS(NULL)", "NULL", 8116)]
    public void A_bit_base64_or_weights_call_the_server_refuses_for_an_argument_is_not_typed(string call, string given, int error) =>
        AssertRefused(Over($"{call} AS a, 5 AS five"), call, given, error);

    [Theory]
    [InlineData("BASE64_ENCODE(NULL)")]
    [InlineData("BASE64_DECODE(NULL)")]
    public void A_base64_call_of_a_null_literal_is_not_modelled(string call) =>
        Assert.Equal("unknown: unsupported-expression", Typed(Over($"{call} AS a"), "a"));

    [Fact]
    public void Collationproperty_is_unknown_for_its_type() =>
        // Collationproperty_is_sql_variant.
        Assert.Equal("unknown: unsupported-sql-type", Typed(Over("COLLATIONPROPERTY(s, 'CodePage') AS a"), "a"));

    [Fact]
    public void A_call_that_may_fail_keeps_its_nulls_in_a_conversion_and_a_null_test()
    {
        // A_bit_or_base64_call_that_fails_is_an_error_in_a_conversion_a_null_test_and_a_taken_branch: TRY_CONVERT doesn't catch
        // the call's error, so it adds only a reason of its own; a CASE claims what its results do.
        var doc = Over("""
            TRY_CONVERT(int, GET_BIT(n, 99)) AS a, ISNULL(GET_BIT(vb, 1), 0) AS b, COALESCE(BASE64_DECODE(c), 0x00) AS c,
            CASE WHEN n < 8 THEN GET_BIT(ti, n) ELSE 0 END AS d, CASE WHEN n < 8 THEN SET_BIT(ti, n) END AS e
            """);
        Assert.Equal("int", Typed(doc, "a"));
        Assert.Equal("bit", Typed(doc, "b"));
        Assert.StartsWith("varbinary", Typed(doc, "c"), StringComparison.Ordinal);
        Assert.Empty(Field(doc, "c").NullableBecause);
        Assert.Empty(Field(doc, "d").NullableBecause);
        Assert.Equal("tinyint no-branch-matched", Typed(doc, "e"));
    }

    [Theory]
    [InlineData("JSON_CONTAINS(j, 1, '$.a')", "int json-null-or-absent")]
    [InlineData("JSON_CONTAINS(j, 1)", "int json-null-or-absent")]
    [InlineData("JSON_CONTAINS(jn, s, 'strict $.a[*]', 1)", "int nullable-column json-null-or-absent")]
    [InlineData("JSON_CONTAINS(j, v, '$.a', NULL)", "int json-null-or-absent")]
    [InlineData("JSON_CONTAINS(j, d, s, v)", "int json-null-or-absent")]
    [InlineData("JSON_CONTAINS(@doc, bt, '$.a')", "int parameter unknown json-null-or-absent")]
    [InlineData("JSON_CONTAINS(JSON_OBJECT('a': n RETURNING json), 1, '$.a')", "int json-null-or-absent")]
    public void Json_contains_is_null_with_its_document_and_where_its_path_finds_nothing(string call, string typed)
    {
        // Json_contains_is_0_or_1_null_where_its_path_finds_nothing_and_0_for_a_null_search_value: the value's and the mode's
        // reasons are left out.
        var doc = Over($"{call} AS a", "@doc json");
        Assert.Equal(typed, Typed(doc, "a"));
        Assert.Equal(("0", "1", "JSON_CONTAINS"), Range(doc, "a"));
        Assert.Contains(Field(doc, "a").NullableBecause, r => r.Detail == "NULL where the path finds nothing");
    }

    [Theory]
    [InlineData("JSON_CONTAINS(jt, 1, '$.a')", "nvarchar(max) as argument 1", 8116)]
    [InlineData("JSON_CONTAINS(j, NULL, '$.a')", "NULL as argument 2", 8116)]
    [InlineData("JSON_CONTAINS(j, fixed, '$.a')", "binary(4) as argument 2", 8116)]
    [InlineData("JSON_CONTAINS(j, jn, '$.a')", "json as argument 2", 8116)]
    [InlineData("JSON_CONTAINS(j, 1, n)", "int as argument 3", 8116)]
    [InlineData("JSON_CONTAINS(j, 1, '$.a', bt)", "bit as argument 4", 8116)]
    [InlineData("JSON_CONTAINS(j, 1, '$.a', bi)", "bigint as argument 4", 8116)]
    public void A_json_contains_call_the_server_refuses_for_an_argument_is_not_typed(string call, string given, int error) =>
        // Json_contains_refuses_what_it_cannot_read_and_is_there_at_every_compatibility_level.
        AssertRefused(Over($"{call} AS a, 5 AS five"), call, given, error);

    [Theory]
    [InlineData("JSON_CONTAINS(NULL, 1, '$.a')")]
    [InlineData("JSON_CONTAINS(JSON_OBJECT('a': n), 1, '$.a')")]
    [InlineData("JSON_CONTAINS((SELECT n AS a FOR JSON PATH), 1, '$.a')")]
    [InlineData("JSON_CONTAINS(j, 1, NULL)")]
    public void A_json_contains_call_the_server_refuses_or_whose_document_may_be_text_is_not_modelled(string call) =>
        // Json_contains_refuses_what_it_cannot_read_and_is_there_at_every_compatibility_level.
        Unknown(Over($"{call} AS a"), "a");

    [Fact]
    public void The_servers_time_zone_may_be_null_and_the_reason_says_only_linux_was_observed()
    {
        // The_servers_time_zone_is_nvarchar_128_and_no_null_was_seen_on_linux.
        var doc = Over("CURRENT_TIMEZONE() AS a, CURRENT_TIMEZONE_ID() AS b");
        foreach (var name in new[] { "a", "b" })
        {
            Assert.Equal("nvarchar(128) session-state", Typed(doc, name));
            Assert.Contains("on Linux only", Assert.Single(Field(doc, name).NullableBecause).Detail, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Current_date_is_a_date_never_null() =>
        // The_current_date_and_time_functions_are_never_null.
        Assert.Equal("date", Typed(Over("CURRENT_DATE AS a"), "a"));

    [Fact]
    public void Regexp_like_as_a_value_says_it_is_a_condition()
    {
        // Regexp_like_is_a_condition_refused_as_a_value.
        var doc = Over("REGEXP_LIKE(s, '^a') AS a, CASE WHEN REGEXP_LIKE(s, '^a') THEN 1 ELSE 0 END AS b");
        Unknown(doc, "a");
        Assert.Contains("REGEXP_LIKE is a condition", Assert.Single(doc.Unknowns).Detail, StringComparison.Ordinal);
        Assert.Equal("int", Typed(doc, "b"));
    }
}
