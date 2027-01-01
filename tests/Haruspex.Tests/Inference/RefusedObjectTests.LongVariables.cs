using System.Globalization;

namespace Haruspex.Tests.Inference;

// A variable of text, ntext or image refuses its module (docs/decisions/0296).
public partial class RefusedObjectTests
{
    [Fact]
    public void A_variable_of_a_type_no_variable_has_refuses_the_module_before_what_is_bound()
    {
        var wrong = new List<string>();
        foreach (var (module, error) in LongVariables.Modules.Concat(LongVariables.Bodies.Select(b => ($"CREATE PROCEDURE dbo.p AS {b.Body}", b.Error))))
        {
            var given = string.Join(" and ", Errors($"{LongVariables.Schema}\nGO\n{LongVariables.Refused}\nGO\n{module}", "dbo.p"));

            // Beside a type that isn't there (2715) the variable's own error is named, which the server gives where that type is there.
            if (given != (error is null ? "" : error is 2715 ? "2739" : error.Value.ToString(CultureInfo.InvariantCulture)))
                wrong.Add($"{module}: {given} for {error}");
        }

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Fact]
    public void A_variable_of_a_type_no_variable_has_is_named_in_the_warning() =>
        Assert.StartsWith(
            "dbo.p1: it declares @note as NTEXT, a type SQL Server refuses a variable of (error 2739), so the procedure cannot be created; declare it as varchar(max), nvarchar(max) or varbinary(max)",
            Assert.Single(Refusals(Inferred("Latin1_General_100_CI_AS", "CREATE TABLE dbo.k (id int);", "DECLARE @note NTEXT; SELECT 1 AS a"))).Message,
            StringComparison.Ordinal);

    [Theory]
    // One that isn't in the project, and one whose arguments the server refuses.
    [InlineData("DECLARE @e dbo.gone; DECLARE @d text")]
    [InlineData("DECLARE @x xml(dbo.gone); DECLARE @d text")]
    [InlineData("DECLARE @x decimal(99); DECLARE @d text")]
    public void After_a_type_the_server_may_refuse_a_variable_s_is_named(string body) =>
        Assert.Contains("(error 2739)", Assert.Single(Refusals(Inferred("Latin1_General_100_CI_AS", "CREATE TABLE dbo.k (id int);", body))).Message, StringComparison.Ordinal);
}
