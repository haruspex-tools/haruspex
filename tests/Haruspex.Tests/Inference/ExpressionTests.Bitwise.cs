namespace Haruspex.Tests.Inference;

// The bitwise operators, the shifts and ||. The types are observed over a grid in BitwiseGridTests, the values in
// ExpressionObservationTests (Bitwise_operators_shifts_and_concatenation_are_null_when_an_operand_is_and_never_overflow).
public partial class ExpressionTests
{
    [Theory]
    [InlineData("t.id & t.small", "int")]
    [InlineData("t.small | t.tiny", "smallint nullable-column")]
    [InlineData("t.big ^ t.id", "bigint nullable-column")]
    [InlineData("CAST(1 AS bit) & t.tiny", "tinyint nullable-column")]
    [InlineData("CAST(1 AS bit) ^ CAST(0 AS bit)", "bit")]
    [InlineData("t.small & 1", "int")]
    [InlineData("t.tiny << 3", "tinyint nullable-column")]
    [InlineData("t.id >> t.big", "int nullable-column")]
    [InlineData("~t.small", "smallint")]
    [InlineData("~t.tiny", "tinyint nullable-column")]
    [InlineData("~CAST(0 AS bit)", "bit")]
    public void A_bitwise_operator_or_a_shift_is_typed_by_its_operands_and_never_overflows(string expression, string expected) =>
        Assert.Equal(expected, Typed(Procedure($"SELECT {expression} AS x FROM dbo.t AS t;"), "x"));

    [Theory]
    // The server groups a shift with + and &, from left to right, after the products (OperatorGrouping), so its type is its first
    // operand's: a tinyint shifted by a bigint product, and not a product of a shifted tinyint and a bigint.
    [InlineData("t.tiny << 1 * t.big", "tinyint nullable-column nullable-column arithmetic-overflow")]
    [InlineData("t.id >> t.big / 2", "int nullable-column")]
    [InlineData("t.small * 1 << t.big", "int arithmetic-overflow nullable-column")]
    [InlineData("(t.tiny << 1) * t.big", "bigint nullable-column nullable-column arithmetic-overflow")]
    public void A_shift_beside_a_product_is_of_the_product(string expression, string expected) =>
        Assert.Equal(expected, Typed(Procedure($"SELECT {expression} AS x FROM dbo.t AS t;"), "x"));

    [Theory]
    // A binary value is shifted too, and keeps its type; varbinary(max) is read as varbinary(8000), an error past it
    // (A_shift_of_a_binary_value_keeps_its_type_and_one_past_8000_bytes_is_an_error).
    [InlineData("CAST(0x01 AS binary(4)) << 1", "binary(4)")]
    [InlineData("CAST(0x01 AS varbinary(8)) >> t.tiny", "varbinary(8) nullable-column")]
    [InlineData("CAST(t.short AS varbinary(8)) << t.id", "varbinary(8) nullable-column")]
    [InlineData("CAST(0x01 AS varbinary(max)) << t.big", "varbinary(8000) nullable-column")]
    [InlineData("0x0F >> 1", "varbinary(1)")]
    public void A_shift_of_a_binary_value_keeps_its_type_and_max_becomes_8000(string expression, string expected) =>
        Assert.Equal(expected, Typed(Procedure($"SELECT {expression} AS x FROM dbo.t AS t;"), "x"));

    [Theory]
    // A binary value is read as the integer or bit beside it, on either side, and cannot overflow
    // (A_bitwise_operator_reads_a_binary_value_as_the_integer_beside_it).
    [InlineData("t.id & 0x0F", "int")]
    [InlineData("0x0102030405060708090A | t.tiny", "tinyint nullable-column")]
    [InlineData("CAST(t.short AS varbinary(max)) ^ t.small", "smallint nullable-column")]
    [InlineData("CAST(0x01 AS binary(4)) & t.big", "bigint nullable-column")]
    [InlineData("CAST(1 AS bit) | CAST(0x01 AS rowversion)", "bit")]
    public void A_binary_value_beside_a_bitwise_operator_is_read_as_the_integer_beside_it(string expression, string expected) =>
        Assert.Equal(expected, Typed(Procedure($"SELECT {expression} AS x FROM dbo.t AS t;"), "x"));

    [Theory]
    // A string beside an integer is converted to its type, which may overflow, as a CAST may (Conversions.Table).
    [InlineData("t.code & t.id", "int nullable-column arithmetic-overflow")]
    [InlineData("t.tiny | t.short", "tinyint nullable-column nullable-column arithmetic-overflow")]
    public void A_string_beside_an_integer_is_converted_to_its_type(string expression, string expected) =>
        Assert.Equal(expected, Typed(Procedure($"SELECT {expression} AS x FROM dbo.t AS t;"), "x"));

    [Theory]
    [InlineData("t.label || N'!'", "nvarchar(11)")]
    [InlineData("t.code || t.short", "varchar(9) nullable-column nullable-column")]
    [InlineData("t.short || t.id", "varchar(17) nullable-column")]
    [InlineData("t.label || t.amount", "nvarchar(51) nullable-column")]
    [InlineData("t.born || t.label", "nvarchar(50)")]
    [InlineData("t.label || t.ratio", "nvarchar(33) nullable-column")]
    [InlineData("CAST(t.label AS nvarchar(4000)) || t.label", "nvarchar(4000)")]
    [InlineData("CAST(t.short AS varchar(max)) || t.label", "nvarchar(max) nullable-column")]
    public void Concatenation_with_two_bars_is_a_varying_string_as_long_as_both_and_null_when_either_is(string expression, string expected) =>
        Assert.Equal(expected, Typed(Procedure($"SELECT {expression} AS x FROM dbo.t AS t;"), "x"));

    [Theory]
    // As + gives, but null when either is, whatever the callers' CONCAT_NULL_YIELDS_NULL
    // (Two_bars_join_two_binary_values_as_plus_does_but_are_null_when_either_is_under_any_options).
    [InlineData("CAST(0x01 AS binary(4)) || CAST(0x01 AS binary(1))", "binary(5)")]
    [InlineData("0x0F || CAST(t.short AS varbinary(8))", "varbinary(9) nullable-column")]
    [InlineData("CAST(0x01 AS varbinary(8000)) || 0x01", "varbinary(8000)")]
    [InlineData("CAST(t.short AS varbinary(max)) || 0x01", "varbinary(max) nullable-column")]
    public void Two_bars_join_two_binary_values_as_plus_does(string expression, string expected) =>
        Assert.Equal(expected, Typed(Procedure($"SELECT {expression} AS x FROM dbo.t AS t;"), "x"));

    [Fact]
    public void Two_bars_beside_a_rowversion_are_unknown_without_saying_sql_server_refuses_them()
    {
        var doc = Procedure("SELECT CAST(0x01 AS rowversion) || 0x01 AS x;");

        Assert.Equal("unknown: unsupported-expression", Sql(doc, "x"));
        Assert.Contains("|| of a rowversion is not modelled yet", Assert.Single(doc.Unknowns).Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("t.amount & t.id")]
    [InlineData("t.ratio | 1")]
    [InlineData("t.short ^ t.code")]
    [InlineData("0x01 & 0x01")]
    [InlineData("0x01 | t.short")]
    [InlineData("t.amount ^ 0x01")]
    [InlineData("t.id << CAST(1 AS bit)")]
    [InlineData("t.amount >> 1")]
    [InlineData("t.short << 1")]
    [InlineData("0x0F << CAST(1 AS bit)")]
    [InlineData("t.id << 0x01")]
    [InlineData("0x0F >> 0x01")]
    [InlineData("t.id || t.small")]
    [InlineData("0x01 || t.label")]
    [InlineData("t.id || 0x01")]
    [InlineData("CAST(1 AS bit) || t.label")]
    [InlineData("~t.amount")]
    [InlineData("~t.label")]
    public void A_pair_sql_server_refuses_leaves_the_procedure_unknown(string expression)
    {
        var doc = Procedure($"SELECT 1 AS one, {expression} AS x FROM dbo.t AS t;");

        Assert.Null(doc.Objects[0].Results);
        Assert.Contains("which SQL Server refuses (error ", Assert.Single(doc.Unknowns).Detail, StringComparison.Ordinal);
    }
}
