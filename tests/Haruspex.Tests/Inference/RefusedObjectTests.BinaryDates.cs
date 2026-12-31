namespace Haruspex.Tests.Inference;

// A binary that stores what it and a datetime give refuses its module (docs/decisions/0296).
public partial class RefusedObjectTests
{
    [Theory]
    [InlineData("DECLARE @l varbinary(9), @r datetime; SET @l += @r", "datetime to varbinary(9)")]
    [InlineData("DECLARE @l binary(9), @r smalldatetime; SET @l -= @r", "smalldatetime to binary(9)")]
    [InlineData("DECLARE @l varbinary(max), @r datetime; SET @l = @r + @l", "datetime to varbinary(max)")]
    [InlineData("DECLARE @t TABLE (c varbinary(9), e datetime); UPDATE @t SET c += e", "datetime to varbinary(9)")]
    public void A_binary_that_stores_a_datetime_refuses_the_module(string write, string converts) =>
        Assert.Contains($"converts {converts} implicitly, which SQL Server refuses (error 257)", Assert.Single(Refusals(Inferred("Latin1_General_100_CI_AS", Sourced, write))).Message, StringComparison.Ordinal);

    [Theory]
    [InlineData("DECLARE @l varbinary(9), @r datetime; SET @r += @l")]
    [InlineData("DECLARE @l varbinary(9), @r int; SET @l += @r")]
    [InlineData("DECLARE @l varbinary(9), @r varbinary(9); SET @l += @r")]
    public void A_datetime_that_stores_what_it_and_a_binary_give_refuses_nothing(string write) =>
        Assert.Empty(Refusals(Inferred("Latin1_General_100_CI_AS", Sourced, write)));
}
