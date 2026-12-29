using Haruspex.SqlServer.Inference;

namespace Haruspex.Tests.Inference;

// A graph table's pseudo columns in what a write sets or lists: they have no name of their own, so nothing that compares names is
// claimed of them, and no write that names one ends the run. Where the server surely refuses one, the module is unknown.
public partial class GraphIdTests
{
    private const string Views = """
        CREATE VIEW yard.roads AS SELECT miles FROM yard.road;
        GO
        CREATE VIEW yard.joined AS SELECT r.miles, d.depot_id FROM yard.road AS r JOIN yard.depot AS d ON d.depot_id = r.miles;
        GO
        CREATE TABLE dbo.lane (m int NULL) AS EDGE;
        GO
        CREATE TABLE yard.tag (g uniqueidentifier ROWGUIDCOL NOT NULL, v int NULL, id int IDENTITY);
        GO
        CREATE VIEW yard.tags AS SELECT g, v FROM yard.tag;
        GO
        CREATE VIEW yard.ends AS SELECT miles, $from_id AS f, $to_id AS t FROM yard.road;
        GO
        CREATE VIEW yard.everything AS SELECT * FROM yard.road;
        GO
        CREATE SYNONYM yard.other_road FOR yard.road;
        GO
        CREATE SYNONYM yard.other_roads FOR yard.roads;
        GO
        """;

    [Theory]
    // The server refuses each at CREATE (observed at 100 and 170): a pseudo column of the table's own kind where it is set (271),
    // wherever it stands in the SET and through an alias, and any other set or listed for a table the write surely names (207).
    [InlineData("UPDATE yard.road SET $from_id = NULL, miles = 1")]
    [InlineData("UPDATE yard.road SET miles = 1, $to_id = NULL")]
    [InlineData("UPDATE yard.depot SET $node_id = NULL")]
    [InlineData("UPDATE yard.road SET $from_id = NULL, $from_id = NULL")]
    [InlineData("UPDATE r SET $from_id = NULL FROM yard.road AS r")]
    [InlineData("UPDATE r SET $to_id = NULL FROM yard.depot AS d JOIN yard.road AS r ON r.miles = d.depot_id")]
    [InlineData("MERGE yard.road AS t USING yard.depot AS s ON s.depot_id = t.miles WHEN MATCHED THEN UPDATE SET $to_id = NULL;")]
    [InlineData("MERGE yard.road AS t USING yard.depot AS s ON s.depot_id = t.miles WHEN MATCHED THEN UPDATE SET miles = 1, $from_id = NULL;")]
    [InlineData("UPDATE yard.road SET $node_id = NULL")]
    [InlineData("UPDATE yard.depot SET $from_id = NULL")]
    [InlineData("UPDATE yard.depot SET $edge_id = NULL")]
    [InlineData("UPDATE yard.plain SET $from_id = NULL")]
    [InlineData("INSERT INTO yard.depot ($from_id, depot_id, name) VALUES (NULL, 1, N'a')")]
    [InlineData("INSERT INTO yard.road ($node_id, $from_id, $to_id) VALUES (NULL, NULL, NULL)")]
    [InlineData("INSERT INTO yard.plain ($from_id) VALUES (NULL)")]
    [InlineData("MERGE yard.depot AS t USING yard.road AS s ON s.miles = t.depot_id WHEN NOT MATCHED THEN INSERT ($from_id, depot_id, name) VALUES (NULL, 1, N'a');")]
    [InlineData("MERGE yard.depot AS t USING yard.road AS s ON s.miles = t.depot_id WHEN MATCHED THEN UPDATE SET $from_id = NULL;")]
    [InlineData("UPDATE yard.road SET miles = 1 OUTPUT inserted.miles INTO yard.depot ($from_id)")]
    [InlineData("DECLARE @t TABLE (a int); UPDATE @t SET $from_id = 1")]
    [InlineData("DECLARE @t TABLE (a int); INSERT INTO @t ($node_id) VALUES (1)")]
    [InlineData("DECLARE @t TABLE (a int); DELETE yard.road OUTPUT deleted.miles INTO @t ($from_id)")]
    // Through a view, a CTE or a derived table of plain columns, which has none (207), and through a synonym.
    [InlineData("INSERT INTO yard.roads ($from_id, miles) VALUES (NULL, 1)")]
    [InlineData("MERGE yard.roads AS t USING yard.depot AS s ON s.depot_id = t.miles WHEN NOT MATCHED THEN INSERT (miles, $to_id) VALUES (1, NULL);")]
    [InlineData("WITH lane AS (SELECT m FROM dbo.lane) INSERT INTO lane ($from_id, m) VALUES (NULL, 1)")]
    [InlineData("WITH c AS (SELECT miles FROM yard.road) UPDATE c SET $from_id = NULL")]
    [InlineData("WITH road AS (SELECT n FROM yard.plain) UPDATE road SET $from_id = NULL")]
    [InlineData("WITH c AS (SELECT 1 AS n) UPDATE yard.road SET $from_id = NULL")]
    [InlineData("UPDATE q SET $from_id = NULL FROM (SELECT miles FROM yard.road) AS q")]
    [InlineData("UPDATE yard.joined SET $from_id = NULL")]
    [InlineData("UPDATE yard.other_road SET $from_id = NULL")]
    [InlineData("INSERT INTO yard.other_road ($node_id, miles) VALUES (NULL, 1)")]
    [InlineData("INSERT INTO yard.other_roads ($from_id, miles) VALUES (NULL, 1)")]
    public void A_write_that_sets_or_names_a_pseudo_column_the_server_refuses_is_not_typed(string write)
    {
        var outcome = InferProcedure.Inferred("yard.p", ("tables.sql", Tables), ("views.sql", Views), ("p.sql", $"CREATE PROCEDURE yard.p AS\n{write};\nSELECT 5 AS z;"));
        var doc = outcome.Expected();

        Assert.True(
            doc.Objects.Single().Results is null || outcome.Diagnostics.Any(d => d.Code == InferenceCodes.RefusedObject),
            "a module the server refuses is typed");
    }

    [Theory]
    // A target that may not be there says nothing: the server creates a write to a table it doesn't have, or a temporary table. An edge listing its own ids, and
    // a node its own, are created, through a synonym too and through a view that selects them.
    [InlineData("INSERT INTO yard.other_road ($from_id, $to_id, miles) VALUES (NULL, NULL, 1)")]
    [InlineData("INSERT INTO yard.ends ($from_id, $to_id, miles) VALUES (NULL, NULL, 1)")]
    [InlineData("INSERT INTO yard.everything ($from_id, $to_id, miles) VALUES (NULL, NULL, 1)")]
    [InlineData("UPDATE yard.nowhere SET $from_id = NULL")]
    [InlineData("INSERT INTO yard.nowhere ($from_id, a) VALUES (NULL, 1)")]
    [InlineData("INSERT INTO v ($from_id, $to_id) SELECT a.$node_id, b.$node_id FROM yard.depot AS a CROSS JOIN yard.depot AS b CROSS APPLY (SELECT 1 AS q) AS v")]
    [InlineData("CREATE TABLE #x (a int); UPDATE #x SET $from_id = NULL")]
    [InlineData("INSERT INTO yard.road ($edge_id, miles) VALUES (NULL, 1)")]
    [InlineData("INSERT INTO yard.depot ($node_id, depot_id, name) VALUES (NULL, 1, N'a')")]
    public void A_pseudo_column_written_where_the_server_may_take_it_claims_nothing(string write)
    {
        var outcome = InferProcedure.Inferred("yard.p", ("tables.sql", Tables), ("views.sql", Views), ("p.sql", $"CREATE PROCEDURE yard.p AS\n{write};\nSELECT 5 AS z;"));

        Assert.DoesNotContain(outcome.Diagnostics, d => d.Code == InferenceCodes.RefusedObject);
        Assert.DoesNotContain("pseudo column", Record.Exception(() => Typed(outcome.Expected(), "z"))?.Message ?? "", StringComparison.Ordinal);
    }

    [Theory]
    // $rowguid and $identity have no name of their own either, but name a column of the table: the server creates each (observed
    // at 100 and 170), so none is taken for a graph table's pseudo column. One set twice is left to the server (264), unclaimed.
    [InlineData("UPDATE yard.tag SET $rowguid = NEWID()")]
    [InlineData("UPDATE yard.tag SET $rowguid = NEWID(), v = 1")]
    [InlineData("INSERT INTO yard.tag ($rowguid, v) VALUES (NEWID(), 1)")]
    [InlineData("INSERT INTO yard.tags ($rowguid, v) VALUES (NEWID(), 1)")]
    [InlineData("INSERT INTO yard.tag ($identity, v) VALUES (1, 1)")]
    [InlineData("MERGE yard.tag AS t USING yard.depot AS s ON s.depot_id = t.v WHEN MATCHED THEN UPDATE SET $rowguid = NEWID();")]
    [InlineData("DECLARE @t TABLE (g uniqueidentifier ROWGUIDCOL, v int); UPDATE @t SET $rowguid = NEWID()")]
    public void A_write_that_sets_or_lists_a_row_guid_or_identity_the_server_creates_is_typed(string write)
    {
        var outcome = InferProcedure.Inferred("yard.p", ("tables.sql", Tables), ("views.sql", Views), ("p.sql", $"CREATE PROCEDURE yard.p AS\n{write};\nSELECT 5 AS z;"));

        Assert.DoesNotContain(outcome.Diagnostics, d => d.Code == InferenceCodes.RefusedObject);
        Assert.StartsWith("IrScalar { Kind = Number", Typed(outcome.Expected(), "z"), StringComparison.Ordinal);
    }

    [Theory]
    // The server refuses each with 264, as both name one column (observed): haruspex compares no name it lacks, so it claims nothing,
    // and the run goes on.
    [InlineData("UPDATE yard.tag SET $rowguid = NEWID(), g = NEWID()")]
    [InlineData("INSERT INTO yard.tag ($identity, id) VALUES (1, 1)")]
    public void A_row_guid_or_identity_beside_its_own_column_claims_nothing(string write) =>
        Assert.DoesNotContain(
            InferProcedure.Inferred("yard.p", ("tables.sql", Tables), ("views.sql", Views), ("p.sql", $"CREATE PROCEDURE yard.p AS\n{write};\nSELECT 5 AS z;")).Diagnostics,
            d => d.Code == InferenceCodes.RefusedObject);

    [Fact]
    public void An_output_into_an_edge_s_ids_is_typed_as_the_server_creates_it() =>
        Assert.StartsWith(
            "IrScalar { Kind = Number",
            Typed(Procedure("UPDATE yard.road SET miles = 1 OUTPUT inserted.miles, NULL, NULL INTO yard.road (miles, $from_id, $to_id);\nSELECT 5 AS z;"), "z"),
            StringComparison.Ordinal);
}
