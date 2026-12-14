namespace Haruspex.Tests.Inference;

public partial class NullArgumentTests
{
    [Theory]
    [InlineData("@x int = NULL, @y int", false)]
    [InlineData("@x int = null, @y int", false)]
    [InlineData("@x int = DEFAULT, @y int", false)]
    [InlineData("@x nvarchar(10) = /* none */ default, @y int", false)]
    [InlineData("@x int = 0, @y int", true)]
    [InlineData("@x int = -1, @y int", true)]
    [InlineData("@x nvarchar(10) = N'NULL', @y int", true)]
    [InlineData("@x nvarchar(10) = 'null', @y int", true)]
    [InlineData("@x nvarchar(10) = none, @y int", true)]
    [InlineData("@x nvarchar(10) = [DEFAULT], @y int", true)]
    [InlineData("@x nvarchar(10) = \"DEFAULT\", @y int", true)]
    [InlineData("@x nvarchar(10) = 'DEFAULT', @y int", true)]
    [InlineData("@x nvarchar(10) = [NULL], @y int", true)]
    [InlineData("@x nvarchar(10) = \"NULL\", @y int", true)]
    [InlineData("@x money = -$5, @y int", true)]
    [InlineData("@x int = @@SPID, @y int", true)]
    public void A_refused_parameter_may_be_left_out_unless_its_default_is_null(string parameters, bool mayBeLeftOut)
    {
        // A_parameter_left_out_or_sent_default_takes_its_default_and_only_a_null_one_meets_the_guard: left out, the parameter holds
        // its default, and only the literal NULL, or the keyword DEFAULT, which is NULL too, fails at the guard. The string 'NULL',
        // a bare word and either keyword in brackets or quotes are strings.
        var parameter = Parameter("IF @x IS NULL THROW 50001, N'x', 1;", parameters: parameters);

        Assert.True(parameter.RefusesNull);
        Assert.True(parameter.HasDefault);
        Assert.Equal(mayBeLeftOut, parameter.MayBeLeftOut);
        Assert.Equal(!mayBeLeftOut, parameter.DefaultRefused);
    }

    [Theory]
    [InlineData("IF @x IS NULL RETURN;")]
    [InlineData("SELECT @x AS x;")]
    [InlineData("INSERT INTO dbo.t (id) VALUES (1);\nIF @x IS NULL THROW 50001, N'x', 1;")]
    [InlineData("SELECT @x AS x;", "DEFAULT")]
    public void A_null_default_of_a_parameter_not_refused_says_nothing_and_it_may_be_left_out(string body, string written = "NULL")
    {
        // Leaving it out sends NULL, which the procedure accepts, so it may be: the NULL default decides nothing and isn't said.
        var parameter = Parameter(body, parameters: $"@x int = {written}, @y int");

        Assert.False(parameter.RefusesNull);
        Assert.False(parameter.DefaultRefused);
        Assert.True(parameter.MayBeLeftOut);
    }

    [Fact]
    public void An_output_parameter_with_a_null_default_says_nothing_of_it()
    {
        var parameter = Parameter("IF @x IS NULL THROW 50001, N'x', 1;", parameters: "@x int = NULL OUTPUT, @y int");

        Assert.False(parameter.DefaultRefused);
        Assert.True(parameter.MayBeLeftOut);
    }
}
