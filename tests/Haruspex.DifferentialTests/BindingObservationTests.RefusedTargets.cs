namespace Haruspex.DifferentialTests;

// Which sources an UPDATE's or DELETE's target may be, by whether the server goes on to the error in the statement's WHERE (8155) or defers the
// statement for a table that isn't there. HAR2109 and HAR2110 both follow it (DmlTarget.IsSourceOf).
public partial class BindingObservationTests
{
    [Theory]
    [InlineData("UPDATE u SET qty = 1 FROM obs_shop.orders AS u WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("UPDATE u SET qty = 1 FROM obs_shop.orders AS z JOIN obs_shop.orders AS u ON u.id = z.id WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("UPDATE u SET qty = 1 FROM (obs_shop.orders AS z JOIN obs_shop.orders AS u ON u.id = z.id) WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("UPDATE u SET qty = 1 FROM (SELECT id, qty FROM obs_shop.orders) AS u WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("UPDATE u SET qty = 1 FROM obs_shop.orders AS u CROSS APPLY (SELECT u.id) AS d WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("UPDATE u SET qty = 1 FROM obs_shop.orders AS z CROSS APPLY (SELECT id, qty FROM obs_shop.orders) AS u WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("WITH u AS (SELECT id, qty FROM obs_shop.orders) UPDATE u SET qty = 1 WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("WITH c AS (SELECT id, qty FROM obs_shop.orders) UPDATE u SET qty = 1 FROM c AS u WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("DELETE u FROM obs_shop.orders AS u WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("DELETE u FROM obs_shop.orders AS z JOIN obs_shop.orders AS u ON u.id = z.id WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("DELETE u FROM (obs_shop.orders AS z JOIN obs_shop.orders AS u ON u.id = z.id) WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("DELETE u FROM (SELECT id, qty FROM obs_shop.orders) AS u WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("DELETE u FROM obs_shop.orders AS u CROSS APPLY (SELECT u.id) AS d WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("DELETE u FROM obs_shop.orders AS z CROSS APPLY (SELECT id, qty FROM obs_shop.orders) AS u WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("WITH u AS (SELECT id, qty FROM obs_shop.orders) DELETE u WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("WITH c AS (SELECT id, qty FROM obs_shop.orders) DELETE u FROM c AS u WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    public async Task A_target_that_is_an_alias_of_its_from_lets_what_follows_refuse_the_procedure(string body) =>
        Assert.Equal("! 8155", await NotFound($"CREATE PROCEDURE obs_shop.p AS {body}"));

    [Theory]
    [InlineData("UPDATE u SET qty = 1 FROM (SELECT u.id FROM obs_shop.orders AS u) AS d WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("UPDATE u SET qty = 1 FROM obs_shop.orders AS z JOIN (SELECT u.id FROM obs_shop.orders AS u) AS d ON d.id = z.id WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("UPDATE u SET qty = 1 FROM obs_shop.orders AS z CROSS APPLY (SELECT u.id FROM obs_shop.orders AS u) AS d WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("UPDATE u SET qty = 1 FROM obs_shop.orders AS z OUTER APPLY (SELECT u.id FROM obs_shop.orders AS u WHERE u.id = z.id) AS d WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("UPDATE u SET qty = 1 FROM obs_shop.orders AS z JOIN obs_shop.orders AS y ON EXISTS (SELECT 1 FROM obs_shop.orders AS u) WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("WITH c AS (SELECT u.id FROM obs_shop.orders AS u) UPDATE u SET qty = 1 FROM c WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("DELETE u FROM (SELECT u.id FROM obs_shop.orders AS u) AS d WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("DELETE u FROM obs_shop.orders AS z JOIN (SELECT u.id FROM obs_shop.orders AS u) AS d ON d.id = z.id WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("DELETE u FROM obs_shop.orders AS z CROSS APPLY (SELECT u.id FROM obs_shop.orders AS u) AS d WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("DELETE u FROM obs_shop.orders AS z OUTER APPLY (SELECT u.id FROM obs_shop.orders AS u WHERE u.id = z.id) AS d WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("DELETE u FROM obs_shop.orders AS z JOIN obs_shop.orders AS y ON EXISTS (SELECT 1 FROM obs_shop.orders AS u) WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    [InlineData("WITH c AS (SELECT u.id FROM obs_shop.orders AS u) DELETE u FROM c WHERE EXISTS (SELECT 1 FROM (SELECT 1 + 1) AS x);")]
    public async Task An_alias_out_of_a_target_s_reach_leaves_it_a_table_not_there(string body)
    {
        var procedure = $"CREATE PROCEDURE obs_shop.p AS {body}";
        Assert.Equal("", await NotFound("SELECT 1 AS created WHERE 1 = 0;", procedure));
        Assert.Equal("! 208", await NotFound("EXEC obs_shop.p;", procedure));
    }

    [Theory]
    // A source without an alias is known by its own name, whatever its schema, though the procedure's schema and dbo have no such table.
    [InlineData("UPDATE orders SET qty = 1 FROM obs_shop.orders WHERE missing = 1;", "! 207")]
    [InlineData("DELETE orders FROM obs_shop.orders WHERE missing = 1;", "! 207")]
    [InlineData("DELETE orders FROM obs_shop.lines AS l JOIN obs_shop.orders ON orders.missing = l.id;", "! 207")]
    [InlineData("DELETE orders FROM (obs_shop.lines AS l CROSS JOIN obs_shop.orders) WHERE missing = 1;", "! 207")]
    [InlineData("DELETE of_orders FROM obs_shop.of_orders() WHERE missing = 1;", "! 207")]
    // With an alias it isn't, nor inside an APPLY's query, and a schema on the target looks for that object.
    [InlineData("UPDATE orders SET qty = 1 FROM obs_shop.orders AS o WHERE missing = 1;", "")]
    [InlineData("DELETE orders FROM obs_shop.orders AS o WHERE missing = 1;", "")]
    [InlineData("DELETE orders FROM obs_shop.lines AS l CROSS APPLY (SELECT id FROM obs_shop.orders) AS d WHERE missing = 1;", "")]
    [InlineData("DELETE dbo.orders FROM obs_shop.orders WHERE missing = 1;", "")]
    public async Task A_target_that_is_a_source_s_own_name_is_that_source(string body, string created) =>
        Assert.Equal(
            created,
            await NotFound($"CREATE PROCEDURE dbo.p AS {body}", "CREATE FUNCTION obs_shop.of_orders() RETURNS TABLE AS RETURN SELECT id, qty FROM obs_shop.orders;"));
}
