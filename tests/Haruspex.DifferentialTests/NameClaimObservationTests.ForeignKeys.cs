using System.Globalization;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

// Which of two tables whose names may meet a foreign key references, and so whether SQL Server creates the table that has it: HAR2109 says nothing of such a key (RefusedObjectTests).
public partial class NameClaimObservationTests
{
    private const string Keyed = "v int NOT NULL PRIMARY KEY";
    private const string OfAnotherType = "v varchar(5) NOT NULL PRIMARY KEY";

    [Theory]
    // [Cafe] is dbo.[Café], whatever dbo.cafe is.
    [InlineData(OfAnotherType, Keyed, "Cafe", "")]
    [InlineData(Keyed, OfAnotherType, "Cafe", "1778")]
    [InlineData("v int NOT NULL", Keyed, "Cafe", "")]
    [InlineData(Keyed, "v int NOT NULL", "Cafe", "1776")]
    [InlineData("w int NOT NULL PRIMARY KEY", Keyed, "Cafe", "")]
    [InlineData(Keyed, "w int NOT NULL PRIMARY KEY", "Cafe", "1770")]
    // [café] is dbo.cafe.
    [InlineData(OfAnotherType, Keyed, "café", "1778")]
    [InlineData(Keyed, OfAnotherType, "café", "")]
    // Beside dbo.cafe alone, [Cafe] is no table.
    [InlineData(OfAnotherType, null, "Cafe", "1767")]
    public async Task A_foreign_key_to_a_table_named_as_neither_of_two_references_the_one_its_case_means(string lower, string? upper, string written, string refused)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync(Heeds);
        await scratch.ExecuteAsync($"CREATE TABLE dbo.cafe ({lower});" + (upper is null ? "" : $" CREATE TABLE dbo.[Café] ({upper});"), token);

        var error = await Record.ExceptionAsync(() => scratch.ExecuteAsync($"CREATE TABLE dbo.t (id int NOT NULL REFERENCES dbo.[{written}] (v));", token));

        Assert.Equal(refused, error is SqlException { Number: var number } ? number.ToString(CultureInfo.InvariantCulture) : error?.ToString() ?? "");
    }
}
