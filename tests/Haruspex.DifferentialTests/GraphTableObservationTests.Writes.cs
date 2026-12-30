namespace Haruspex.DifferentialTests;

// What the server does at CREATE with a write that sets or lists a graph table's pseudo column, which haruspex compares by no name
// (GraphIdTests.Writes.cs): it refuses one set with 271 and one listed where the target has none with 207, and takes one listed for an
// edge table it writes, by a synonym too, or through a view that has it. A column named twice beside them is still refused with 264. $rowguid and $identity name a column of the table, so
// a write that sets or lists one is created, and refused with 264 beside that column. A pseudo column of another kind of table is refused
// with 207, a write to a table that isn't there is created, and a SET's first refusal, 264 or 271, follows the text.
public partial class GraphTableObservationTests
{
    [Fact]
    public async Task A_write_that_sets_a_pseudo_column_or_lists_one_its_target_lacks_is_refused_at_create()
    {
        string[] setup =
        [
            Graph,
            "CREATE VIEW dbo.obs_roads AS SELECT km FROM dbo.obs_road;",
            "CREATE TABLE dbo.obs_tag (g uniqueidentifier ROWGUIDCOL NOT NULL DEFAULT NEWID(), v int NULL, id int IDENTITY);",
            "CREATE VIEW dbo.obs_tags AS SELECT g, v FROM dbo.obs_tag;",
            "CREATE VIEW dbo.obs_ends AS SELECT km, $from_id AS f, $to_id AS t FROM dbo.obs_road;",
            "CREATE VIEW dbo.obs_all AS SELECT * FROM dbo.obs_road;",
            "CREATE SYNONYM dbo.obs_other_road FOR dbo.obs_road;",
            "CREATE SYNONYM dbo.obs_other_roads FOR dbo.obs_roads;",
        ];
        string[] writes =
        [
            "UPDATE dbo.obs_road SET $from_id = NULL, km = 1",
            "UPDATE dbo.obs_road SET km = 1, $to_id = NULL",
            "UPDATE dbo.obs_depot SET $node_id = NULL",
            "MERGE dbo.obs_road AS t USING dbo.obs_depot AS s ON s.id = t.km WHEN MATCHED THEN UPDATE SET km = 1, $from_id = NULL;",
            "WITH c AS (SELECT km FROM dbo.obs_road) UPDATE c SET $from_id = NULL",
            "INSERT INTO dbo.obs_roads ($from_id, km) VALUES (NULL, 1)",
            "DECLARE @t TABLE (a int); INSERT INTO @t ($node_id) VALUES (1)",
            "DECLARE @t TABLE (a int); DELETE dbo.obs_road OUTPUT deleted.km INTO @t ($from_id)",
            "INSERT INTO dbo.obs_road ($from_id, $to_id, km) SELECT a.$node_id, b.$node_id, 1 FROM dbo.obs_depot AS a, dbo.obs_depot AS b",
            "UPDATE dbo.obs_road SET km = 1 OUTPUT inserted.km, NULL, NULL INTO dbo.obs_road (km, $from_id, $to_id)",
            "INSERT INTO dbo.obs_road ($from_id, $to_id, km, km) SELECT a.$node_id, b.$node_id, 1, 2 FROM dbo.obs_depot AS a, dbo.obs_depot AS b",
            "UPDATE dbo.obs_tag SET $rowguid = NEWID(), v = 1",
            "INSERT INTO dbo.obs_tags ($rowguid, v) VALUES (NEWID(), 1)",
            "INSERT INTO dbo.obs_tag ($identity, v) VALUES (1, 1)",
            "MERGE dbo.obs_tag AS t USING dbo.obs_depot AS s ON s.id = t.v WHEN MATCHED THEN UPDATE SET $rowguid = NEWID();",
            "UPDATE dbo.obs_tag SET $rowguid = NEWID(), g = NEWID()",
            "INSERT INTO dbo.obs_tag ($identity, id) VALUES (1, 1)",
            "UPDATE r SET $from_id = NULL FROM dbo.obs_depot AS d JOIN dbo.obs_road AS r ON r.km = d.id",
            "UPDATE dbo.obs_road SET $node_id = NULL",
            "UPDATE dbo.obs_depot SET $from_id = NULL",
            "UPDATE dbo.obs_plain SET $from_id = NULL",
            "INSERT INTO dbo.obs_depot ($from_id, id) VALUES (NULL, 1)",
            "INSERT INTO dbo.obs_road ($node_id, $from_id, $to_id) VALUES (NULL, NULL, NULL)",
            "INSERT INTO dbo.obs_road ($edge_id, km) VALUES (NULL, 1)",
            "INSERT INTO dbo.obs_depot ($node_id, id) VALUES (NULL, 1)",
            "UPDATE dbo.obs_road SET km = 1 OUTPUT inserted.km INTO dbo.obs_depot ($from_id)",
            "UPDATE dbo.obs_nowhere SET $from_id = NULL",
            "INSERT INTO v ($from_id, $to_id) SELECT a.$node_id, b.$node_id FROM dbo.obs_depot AS a CROSS JOIN dbo.obs_depot AS b CROSS APPLY (SELECT 1 AS q) AS v",
            "CREATE TABLE #obs_x (a int); UPDATE #obs_x SET $from_id = NULL",
            "UPDATE dbo.obs_road SET km = 1, km = 2, $to_id = NULL",
            "UPDATE dbo.obs_road SET $to_id = NULL, km = 1, km = 2",

            // Through a view, a CTE, a derived table and a synonym. A view that selects one, or a graph table's *, has it.
            "UPDATE dbo.obs_roads SET $from_id = NULL",
            "MERGE dbo.obs_roads AS t USING (SELECT 1 AS k) AS s ON s.k = t.km WHEN NOT MATCHED THEN INSERT (km, $to_id) VALUES (1, NULL);",
            "WITH c AS (SELECT km FROM dbo.obs_road) INSERT INTO c (km, $edge_id) VALUES (1, NULL)",
            "UPDATE q SET $from_id = NULL FROM (SELECT km FROM dbo.obs_road) AS q",
            "UPDATE dbo.obs_other_road SET $from_id = NULL",
            "INSERT INTO dbo.obs_other_road ($node_id, km) VALUES (NULL, 1)",
            "INSERT INTO dbo.obs_other_roads ($from_id, km) VALUES (NULL, 1)",
            "INSERT INTO dbo.obs_other_road ($from_id, $to_id, km) VALUES (NULL, NULL, 1)",
            "INSERT INTO dbo.obs_ends ($from_id, $to_id, km) VALUES (NULL, NULL, 1)",
            "INSERT INTO dbo.obs_all ($from_id, $to_id, km) VALUES (NULL, NULL, 1)",
        ];

        Assert.Equal(
            [" ! 271", " ! 271", " ! 271", " ! 271", " ! 207", " ! 207", " ! 207", " ! 207", "", "", " ! 264", "", "", "", "", " ! 264", " ! 264",
             " ! 271", " ! 207", " ! 207", " ! 207", " ! 207", " ! 207", "", "", " ! 207", "", "", "", " ! 264", " ! 271",
             " ! 207", " ! 207", " ! 207", " ! 207", " ! 271", " ! 207", " ! 207", "", "", ""],
            await AtBothLevels(setup, [.. writes.Select((w, i) => $"CREATE OR ALTER PROCEDURE dbo.obs_pseudo_{i} AS {w};")]));
    }
}
