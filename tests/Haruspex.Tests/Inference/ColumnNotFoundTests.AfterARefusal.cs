namespace Haruspex.Tests.Inference;

// A column SQL Server can't find in a module it refuses for something else too. Some refusals end the check, so that the column's error is given only once they are corrected;
// after others the server gives both (observed: BindingObservationTests.AfterARefusal).
public partial class ColumnNotFoundTests
{
    [Theory]
    [InlineData("UPDATE shop.orders SET @i = qty = 5; SELECT id FROM shop.orders WHERE missing = 1;")]
    [InlineData("UPDATE shop.orders SET @i = qty = 5; DELETE shop.orders WHERE missing = 1;")]
    [InlineData("UPDATE shop.orders SET @i = qty = 5, note = missing;")]
    [InlineData("IF @i = 1 UPDATE shop.orders SET @i = qty = 5; ELSE SELECT id FROM shop.orders WHERE missing = 1;")]
    [InlineData("INSERT shop.lines (id, order_id, qty) SELECT id, qty, CAST(doc AS int) FROM shop.orders; SELECT id FROM shop.orders WHERE missing = 1;")]
    [InlineData("WITH e AS (SELECT 1 AS a, 2 AS a) SELECT 1 AS y FROM e; SELECT id FROM shop.orders WHERE missing = 1;")]
    // The server gives both here.
    [InlineData("UPDATE shop.orders SET qty = 1, qty = 2; SELECT id FROM shop.orders WHERE missing = 1;")]
    public void A_column_after_another_refusal_is_given_its_own_error(string body) =>
        Assert.EndsWith("(error 207).", Warned($"CREATE PROCEDURE shop.p AS DECLARE @i tinyint; {body}"), StringComparison.Ordinal);

    [Theory]
    [InlineData("SELECT id FROM shop.orders WHERE missing = 1; UPDATE shop.orders SET @i = qty = 5;")]
    [InlineData("UPDATE shop.orders SET @i = 5, qty = 5; SELECT id FROM shop.orders WHERE missing = 1;")]
    public void A_column_before_any_other_refusal_is_given_its_own_error(string body) =>
        Assert.EndsWith("(error 207).", Warned($"CREATE PROCEDURE shop.p AS DECLARE @i tinyint; {body}"), StringComparison.Ordinal);

    [Theory]
    [InlineData("SELECT o.missing FROM shop.orders AS o, shop.gone AS g WHERE o.missing = 1; UPDATE shop.orders SET @i = qty = 5;")]
    [InlineData("SELECT o.id FROM shop.orders AS o, shop.gone AS g WHERE o.missing = 1; UPDATE shop.orders SET qty = 1, qty = 2;")]
    [InlineData("CREATE TABLE #t (a int); SELECT a FROM #t WHERE missing = 1; UPDATE shop.orders SET @i = qty = 5;")]
    public void A_column_whose_statement_may_wait_is_given_its_own_error_whatever_side_the_refusal_is_on(string body) =>
        Assert.All(Warnings(Run($"CREATE PROCEDURE shop.p AS DECLARE @i tinyint; {body}")), w => Assert.Contains("(error 207)", w.Message, StringComparison.Ordinal));

    [Theory]
    [InlineData("SELECT o.id FROM shop.orders AS o, shop.gone AS g WHERE o.missing = 1;")]
    [InlineData("CREATE TABLE #t (a int); SELECT a FROM #t WHERE missing = 1;")]
    public void A_column_whose_statement_may_wait_in_a_module_nothing_else_refuses_keeps_its_error(string body) =>
        Assert.Contains("(error 207)", Warned($"CREATE PROCEDURE shop.p AS {body}"), StringComparison.Ordinal);

    [Fact]
    public void A_trigger_s_column_after_another_refusal_is_given_its_own_error()
    {
        var run = Run("CREATE TRIGGER shop.tr ON shop.lines AFTER INSERT AS DECLARE @i tinyint; UPDATE shop.orders SET @i = qty = 5; UPDATE shop.orders SET qty = 1 WHERE missing = 1;", "CREATE PROCEDURE shop.p AS INSERT shop.lines (id, order_id, qty) VALUES (1, 1, 1);");
        Assert.EndsWith("(error 207).", Single(run), StringComparison.Ordinal);
    }
}
