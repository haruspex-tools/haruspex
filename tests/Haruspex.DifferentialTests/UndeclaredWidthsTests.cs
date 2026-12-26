namespace Haruspex.DifferentialTests;

/// <summary>What <see cref="UndeclaredWidths"/> takes for a width the collation decides, and what stays a fault. No server is asked.</summary>
public class UndeclaredWidthsTests
{
    [Theory]
    [InlineData("varchar(80)", "varchar(10)", "varchar(10)", true)]
    [InlineData("varchar(max)", "varchar(4000)", "varchar(4000)", true)]
    // Longer, and longer still than the server's once the collation is declared: the collation isn't why.
    [InlineData("varchar(80)", "varchar(80)", "varchar(10)", false)]
    [InlineData("varchar(80)", "varchar(11)", "varchar(10)", false)]
    [InlineData("varchar(80)", null, "varchar(10)", false)]
    // Shorter than the server's, whatever the declared claim is.
    [InlineData("varchar(9)", "varchar(10)", "varchar(10)", false)]
    // Of another type.
    [InlineData("nvarchar(80)", "varchar(10)", "varchar(10)", false)]
    [InlineData("char(80)", "varchar(10)", "varchar(10)", false)]
    [InlineData("varbinary(80)", "varbinary(10)", "varbinary(10)", false)]
    [InlineData("decimal(9,2)", "decimal(8,2)", "decimal(8,2)", false)]
    // Refused by the server.
    [InlineData("varchar(80)", "varchar(10)", "!8116", false)]
    public void Only_a_longer_string_that_is_exact_once_the_collation_is_declared_is_explained(string undeclared, string? declared, string server, bool explained) =>
        Assert.Equal(explained, UndeclaredWidths.Explain(undeclared, declared, server));
}
