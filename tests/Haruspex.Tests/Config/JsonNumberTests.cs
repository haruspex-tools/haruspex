namespace Haruspex.Tests.Config;

/// <summary>A JSON number's text read as the exact value it writes, compared and written out without rounding.</summary>
public class JsonNumberTests
{
    [Theory]
    [InlineData("0", "0")]
    [InlineData("-0", "0")]
    [InlineData("-0.000e7", "0")]
    [InlineData("1e-3", "0.001")]
    [InlineData("-12e2", "-1200")]
    [InlineData("0012.50", "12.5")]
    [InlineData("1.25E+1", "12.5")]
    [InlineData("999999999999999868928", "999999999999999868928")]
    [InlineData("123.456e-5", "0.00123456")]
    public void Its_value_is_written_as_plain_decimal_text(string text, string plain) =>
        Assert.Equal(plain, Assert.NotNull(JsonNumber.Parse(text)).ToPlainDecimal());

    [Theory]
    [InlineData("")]
    [InlineData("-")]
    [InlineData("1.")]
    [InlineData(".5")]
    [InlineData("1e")]
    [InlineData("1e+")]
    [InlineData("1x")]
    [InlineData("+1")]
    public void Text_that_is_not_a_json_number_has_no_value(string text) => Assert.Null(JsonNumber.Parse(text));

    [Theory]
    [InlineData("1e-30", "0", 1)]
    [InlineData("-1e-30", "0", -1)]
    [InlineData("-0", "0", 0)]
    [InlineData("10e299", "1e300", 0)]
    [InlineData("1e2147483648", "9e2147483647", 1)]
    [InlineData("-1e2147483648", "-9e2147483647", -1)]
    [InlineData("0.1", "0.09999999999999999999999999999999", 1)]
    [InlineData("12.5", "12.50001", -1)]
    [InlineData("-12.5", "-12.50001", 1)]
    public void Two_values_compare_exactly(string left, string right, int sign) =>
        Assert.Equal(sign, Math.Sign(Assert.NotNull(JsonNumber.Parse(left)).CompareTo(Assert.NotNull(JsonNumber.Parse(right)))));
}
