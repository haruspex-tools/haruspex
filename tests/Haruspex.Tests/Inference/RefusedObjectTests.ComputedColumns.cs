using Haruspex.Diagnostics;
using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

// A computed column that reads a computed column, itself included, is refused with its table (1759, observed:
// ExpressionObservationTests, A_computed_column_may_not_read_a_computed_column), but a script may still declare one.
public partial class RefusedObjectTests
{
    [Theory]
    [InlineData("b AS b + 1")]
    [InlineData("b AS B + 1")]
    [InlineData("b AS b")]
    [InlineData("b AS (b)")]
    [InlineData("b AS -b")]
    [InlineData("b AS b + 1 PERSISTED")]
    [InlineData("b AS b + 1, CHECK (b > 1)")]
    [InlineData("b AS c + 1, c AS b + 1")]
    [InlineData("b AS c + 1, c AS d + 1, d AS b + 1")]
    [InlineData("b AS CASE WHEN b = 1 THEN b + 1 END")]
    [InlineData("b AS ABS(b + 1)")]
    public void A_computed_column_that_names_itself_does_not_end_the_run(string columns)
    {
        // The derived table's unnamed column (8155) has the module's expressions read for errors of their own.
        var (outcome, _) = InKind("procedure", "", "SELECT t.b + 1 AS x, d.z FROM dbo.loop AS t CROSS JOIN (SELECT b + 1 FROM dbo.loop) AS d", "Latin1_General_100_CI_AS", 170, $"CREATE TABLE dbo.loop (a int, {columns});");

        Assert.IsType<Succeeded<IrDocument>>(outcome);
    }
}
