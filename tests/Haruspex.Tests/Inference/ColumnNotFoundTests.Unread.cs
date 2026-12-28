namespace Haruspex.Tests.Inference;

// A missing column in what an UPDATE sets, by what the write is through: the server reads the SET only where the target can take the write, so
// through any other it creates the module, and a column it can't find there is warned of no more (observed: UnreadAssignmentObservationTests).
public partial class ColumnNotFoundTests
{
    private const string Targets = """
        CREATE VIEW shop.order_quantities AS SELECT DISTINCT qty FROM shop.orders;
        GO
        CREATE VIEW shop.doubled AS SELECT id, qty, qty * 2 AS twice FROM shop.orders;
        GO
        CREATE TABLE shop.notes (id int NOT NULL PRIMARY KEY, body nvarchar(max) NULL, tags xml NULL);
        GO
        CREATE VIEW shop.checked_notes AS SELECT TOP (5) id, body, tags FROM shop.notes ORDER BY id WITH CHECK OPTION;
        GO
        CREATE FUNCTION shop.quantities () RETURNS TABLE AS RETURN SELECT qty FROM shop.orders GROUP BY qty;
        GO
        CREATE TABLE shop.prices (id int NOT NULL PRIMARY KEY, qty int NULL, f datetime2 GENERATED ALWAYS AS ROW START NOT NULL, u datetime2 GENERATED ALWAYS AS ROW END NOT NULL, PERIOD FOR SYSTEM_TIME (f, u)) WITH (SYSTEM_VERSIONING = ON);
        GO
        """;

    private static int Written(string body, int file = 0) => Warnings(Run([$"CREATE PROCEDURE shop.p{file} AS BEGIN {body} END;", Targets])).Count;

    [Theory]
    [InlineData("UPDATE shop.order_quantities SET qty = missing;")]
    [InlineData("UPDATE q SET qty = missing FROM shop.order_quantities AS q;")]
    [InlineData("DECLARE @i int; UPDATE shop.order_quantities SET @i = missing;")]
    [InlineData("DECLARE @i int; UPDATE shop.order_quantities SET qty = 1, @i = (SELECT MAX(missing) FROM shop.lines);")]
    [InlineData("UPDATE shop.order_quantities SET qty = (SELECT MAX(o.qty) FROM shop.orders AS o JOIN shop.lines AS l ON l.id = o.id WHERE qty = 1);")]
    [InlineData("UPDATE shop.doubled SET twice = missing;")]
    [InlineData("UPDATE shop.doubled SET qty = missing, twice = 1;")]
    [InlineData("UPDATE shop.quantities() SET qty = missing;")]
    [InlineData("WITH q AS (SELECT DISTINCT qty FROM shop.orders) UPDATE q SET qty = missing;")]
    [InlineData("WITH q AS (SELECT MAX(qty) AS qty FROM shop.orders) UPDATE q SET qty = missing;")]
    [InlineData("WITH q AS (SELECT DISTINCT qty FROM shop.orders) UPDATE w SET qty = missing FROM q AS w JOIN shop.lines AS l ON l.id = w.qty;")]
    // A method changes its column, so the server goes by that column (4406, 4403, 4427).
    [InlineData("DECLARE @i int; WITH q AS (SELECT id, body + N'a' AS body FROM shop.notes) UPDATE q SET body.WRITE(N'a', 0, 1), @i = missing;")]
    [InlineData("DECLARE @i int; WITH q AS (SELECT o.id, n.body FROM shop.orders AS o JOIN (SELECT DISTINCT id, body FROM shop.notes) AS n ON n.id = o.id) UPDATE q SET body.WRITE(N'a', 0, 1), @i = missing;")]
    [InlineData("DECLARE @i int; UPDATE shop.checked_notes SET tags.modify('delete /a'), @i = missing;")]
    // A CTE of a temporary table's name is what is written.
    [InlineData("WITH #z AS (SELECT DISTINCT qty FROM shop.orders) UPDATE #z SET qty = missing;")]
    [InlineData("CREATE TABLE #z (qty int); WITH #z AS (SELECT DISTINCT qty FROM shop.orders) UPDATE z SET qty = missing FROM #z AS z;")]
    // Refused, but for what the write is through (4418, 4421).
    [InlineData("UPDATE q SET qty = missing FROM (SELECT DISTINCT qty FROM shop.orders) AS q;")]
    [InlineData("UPDATE p SET qty = missing FROM shop.prices FOR SYSTEM_TIME ALL AS p;")]
    [InlineData("DECLARE @i int; UPDATE p SET @i = missing FROM shop.prices FOR SYSTEM_TIME ALL AS p;")]
    // What a synonym or a name the project lacks stands for may be such a view.
    [InlineData("UPDATE shop.order_lines SET qty = missing;")]
    [InlineData("UPDATE l SET qty = missing FROM shop.order_lines AS l;")]
    [InlineData("UPDATE shop.nowhere SET qty = (SELECT MAX(missing) FROM shop.orders);")]
    // The statement is read as it runs, and fails for the DISTINCT (4403).
    [InlineData("CREATE TABLE #z (id int, a int); WITH q AS (SELECT DISTINCT a FROM #z) UPDATE q SET a = nope;")]
    public void One_an_update_sets_through_what_may_not_take_the_write_is_not_warned_of(string body) => Assert.Equal(0, Written(body));

    [Theory]
    [InlineData("UPDATE shop.open_orders SET qty = missing;")]
    [InlineData("UPDATE q SET qty = missing FROM shop.open_orders AS q;")]
    [InlineData("DECLARE @i int; UPDATE shop.open_orders SET @i = missing;")]
    [InlineData("UPDATE shop.doubled SET qty = missing;")]
    [InlineData("DECLARE @i int; UPDATE shop.doubled SET qty = 1, @i = missing;")]
    [InlineData("WITH q AS (SELECT id, qty FROM shop.orders) UPDATE q SET qty = missing;")]
    [InlineData("WITH q AS (SELECT TOP (1) id, qty FROM shop.orders) UPDATE q SET qty = missing;")]
    [InlineData("WITH #z AS (SELECT id, qty FROM shop.orders) UPDATE #z SET qty = missing;")]
    [InlineData("UPDATE q SET qty = missing FROM (SELECT id, qty FROM shop.orders) AS q;")]
    [InlineData("DECLARE @i int; WITH q AS (SELECT id, body FROM shop.notes) UPDATE q SET body.WRITE(N'a', 0, 1), @i = missing;")]
    [InlineData("DECLARE @i int; WITH q AS (SELECT n.tags FROM (SELECT DISTINCT id FROM shop.orders) AS o JOIN shop.notes AS n ON n.id = o.id) UPDATE q SET tags.modify('delete /a'), @i = missing;")]
    [InlineData("UPDATE shop.prices SET qty = missing;")]
    [InlineData("UPDATE p SET qty = missing FROM shop.prices AS p;")]
    [InlineData("DECLARE @t TABLE (a int); UPDATE @t SET a = nope;")]
    [InlineData("DECLARE @t TABLE (a int); UPDATE t SET a = nope FROM @t AS t;")]
    // The rest of the statement is read whatever the write is through.
    [InlineData("UPDATE shop.order_quantities SET qty = 1 WHERE missing = 1;")]
    [InlineData("UPDATE q SET qty = 1 FROM shop.order_quantities AS q JOIN shop.lines AS l ON l.id = missing;")]
    [InlineData("WITH q AS (SELECT DISTINCT qty FROM shop.orders WHERE missing = 1) UPDATE q SET qty = 1;")]
    // One statement's target says nothing of the next's.
    [InlineData("UPDATE shop.order_quantities SET qty = missing; UPDATE shop.orders SET qty = missing;")]
    public void One_the_server_reads_is_warned_of(string body) => Assert.Equal(1, Written(body));

    [Theory]
    [InlineData("UPDATE #z SET a = nope;", 1)]
    [InlineData("UPDATE z SET a = nope FROM #z AS z;", 1)]
    public void One_an_update_of_a_temporary_table_sets_is_warned_of_as_it_runs(string update, int warnings)
    {
        var run = Run($"CREATE PROCEDURE shop.p0 AS BEGIN CREATE TABLE #z (id int, a int); {update} END;");

        Assert.Equal(warnings, Warnings(run).Count);
        Assert.Contains("when it runs: ", Warnings(run)[0].Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("UPDATE shop.order_quantities SET qty = missing;", 0)]
    [InlineData("WITH q AS (SELECT DISTINCT qty FROM shop.orders) UPDATE q SET qty = missing;", 0)]
    [InlineData("UPDATE shop.order_lines SET qty = missing;", 0)]
    [InlineData("UPDATE shop.open_orders SET qty = missing;", 1)]
    [InlineData("WITH q AS (SELECT id, qty FROM shop.orders) UPDATE q SET qty = missing;", 1)]
    [InlineData("UPDATE shop.order_quantities SET qty = 1 WHERE missing = 1;", 1)]
    public void In_a_trigger_it_is_as_in_a_procedure(string body, int warnings) =>
        Assert.Equal(warnings, Warnings(Run(Trigger(body), Fires, Targets)).Count);
}
