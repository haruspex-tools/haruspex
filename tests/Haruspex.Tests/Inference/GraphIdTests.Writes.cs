using Haruspex.SqlServer.Inference;

namespace Haruspex.Tests.Inference;

// A graph table's pseudo columns in what a write sets or lists: they have no name of their own, so nothing that compares names is
// claimed of them, and no write that names one ends the run.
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
        """;

    [Theory]
    // Each is refused at CREATE, which haruspex doesn't claim here; what matters is that none ends the run.
    [InlineData("UPDATE yard.road SET $from_id = NULL, miles = 1")]
    [InlineData("UPDATE yard.road SET miles = 1, $to_id = NULL")]
    [InlineData("UPDATE yard.road SET $from_id = NULL, $from_id = NULL")]
    [InlineData("MERGE yard.road AS t USING yard.depot AS s ON s.depot_id = t.miles WHEN MATCHED THEN UPDATE SET miles = 1, $from_id = NULL;")]
    [InlineData("INSERT INTO yard.roads ($from_id, miles) VALUES (NULL, 1)")]
    [InlineData("INSERT INTO yard.joined ($from_id, miles) VALUES (NULL, 1)")]
    [InlineData("MERGE yard.joined AS t USING yard.depot AS s ON s.depot_id = t.miles WHEN NOT MATCHED THEN INSERT ($from_id, miles) VALUES (NULL, 1);")]
    [InlineData("DECLARE @t TABLE (a int); UPDATE @t SET $from_id = 1")]
    [InlineData("DECLARE @t TABLE (a int); INSERT INTO @t ($node_id) VALUES (1)")]
    [InlineData("DECLARE @t TABLE (a int); DELETE yard.road OUTPUT deleted.miles INTO @t ($from_id)")]
    public void A_write_that_sets_or_names_a_pseudo_column_ends_no_run(string write) =>
        Assert.DoesNotContain(
            InferProcedure.Inferred("yard.p", ("tables.sql", Tables), ("views.sql", Views), ("p.sql", $"CREATE PROCEDURE yard.p AS\n{write};\nSELECT 5 AS z;")).Diagnostics,
            d => d.Code == InferenceCodes.RefusedObject);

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
