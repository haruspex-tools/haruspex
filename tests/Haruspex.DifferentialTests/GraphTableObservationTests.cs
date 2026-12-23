using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Graph tables (<c>AS NODE</c>, <c>AS EDGE</c>): which source a pseudo-column binds to, which <c>Binder.Columns</c> follows, and
/// what an id is, where it is NULL, how it nests and what the graph functions give. Decision 0186 rests on these, and inference's
/// README.md, "Graph tables", gives the rules. Observed on SQL Server 2025 RTM-CU10 with the mssql driver the emit-check package
/// pins.
/// </summary>
public partial class GraphTableObservationTests(SqlServerFixture server)
{
    /// <summary>Two node tables and an edge table, with rows: depots 1 and 2, a road from 1 to 2, and a plain table.</summary>
    private const string Graph = """
        CREATE TABLE dbo.obs_depot (id int NOT NULL, label nvarchar(20) NULL) AS NODE;
        CREATE TABLE dbo.obs_yard (id int NOT NULL) AS NODE;
        CREATE TABLE dbo.obs_road (km int NULL) AS EDGE;
        CREATE TABLE dbo.obs_plain (id int NOT NULL);
        INSERT INTO dbo.obs_depot VALUES (1, N'a'), (2, NULL);
        INSERT INTO dbo.obs_yard VALUES (1);
        INSERT INTO dbo.obs_plain VALUES (1);
        INSERT INTO dbo.obs_road ($from_id, $to_id, km) SELECT a.$node_id, b.$node_id, 5 FROM dbo.obs_depot AS a, dbo.obs_depot AS b WHERE a.id = 1 AND b.id = 2;
        CREATE SYNONYM dbo.obs_depot_syn FOR dbo.obs_depot;
        """;

    private Task<CallOutcome> Run(string[] setup, string call) => ObservedCall.Run(server, setup, call);

    [Theory]
    // Unqualified, the one table in scope of its kind: a node table's $node_id beside an edge table, an edge table's beside nodes.
    [InlineData("SELECT $node_id AS n FROM dbo.obs_depot AS d, dbo.obs_road AS r, dbo.obs_plain AS p WHERE d.id = 1;", "n: {\"type\":\"node\",\"schema\":\"dbo\",\"table\":\"obs_depot\",\"id\":0}")]
    [InlineData("SELECT $edge_id AS e, $from_id AS f FROM dbo.obs_depot AS d, dbo.obs_road AS r WHERE d.id = 2;", "e,f: {\"type\":\"edge\",\"schema\":\"dbo\",\"table\":\"obs_road\",\"id\":0},{\"type\":\"node\",\"schema\":\"dbo\",\"table\":\"obs_depot\",\"id\":0}")]
    // Qualified by alias, by name, by full name and through a synonym, in any case.
    [InlineData("SELECT d.$NODE_ID AS n FROM dbo.obs_depot AS d WHERE d.id = 1;", "n: {\"type\":\"node\",\"schema\":\"dbo\",\"table\":\"obs_depot\",\"id\":0}")]
    [InlineData("SELECT obs_depot.$node_id AS n, dbo.obs_depot.$node_id AS m FROM dbo.obs_depot WHERE id = 1;", "n,m: {\"type\":\"node\",\"schema\":\"dbo\",\"table\":\"obs_depot\",\"id\":0},{\"type\":\"node\",\"schema\":\"dbo\",\"table\":\"obs_depot\",\"id\":0}")]
    [InlineData("SELECT s.$node_id AS n FROM dbo.obs_depot_syn AS s WHERE s.id = 1;", "n: {\"type\":\"node\",\"schema\":\"dbo\",\"table\":\"obs_depot\",\"id\":0}")]
    // A subquery without a source reads its enclosing query's.
    [InlineData("SELECT (SELECT $node_id) AS n FROM dbo.obs_depot WHERE id = 1;", "n: {\"type\":\"node\",\"schema\":\"dbo\",\"table\":\"obs_depot\",\"id\":0}")]
    // Two of its kind are ambiguous; a table not of its kind, a derived table, a CTE and a table variable have none.
    [InlineData("SELECT $node_id AS n FROM dbo.obs_depot AS d, dbo.obs_yard AS y;", " ! 209")]
    [InlineData("SELECT $node_id AS n FROM dbo.obs_depot AS a JOIN dbo.obs_depot AS b ON a.id = b.id;", " ! 209")]
    [InlineData("SELECT $from_id AS f FROM dbo.obs_road AS a, dbo.obs_road AS b;", " ! 209")]
    [InlineData("SELECT r.$node_id AS n FROM dbo.obs_road AS r;", " ! 207")]
    [InlineData("SELECT d.$edge_id AS e FROM dbo.obs_depot AS d;", " ! 207")]
    [InlineData("SELECT p.$node_id AS n FROM dbo.obs_plain AS p;", " ! 207")]
    [InlineData("SELECT x.$node_id AS n FROM (SELECT * FROM dbo.obs_depot) AS x;", " ! 207")]
    [InlineData("WITH c AS (SELECT id FROM dbo.obs_depot) SELECT c.$node_id AS n FROM c;", " ! 207")]
    [InlineData("DECLARE @t TABLE (id int); SELECT t.$node_id AS n FROM @t AS t;", " ! 207")]
    public async Task A_graph_pseudo_column_binds_to_the_one_table_in_scope_of_its_kind(string query, string outcome) =>
        Assert.Equal(outcome, (await Run([Graph], query)).ToString());

    [Fact]
    public async Task A_views_pseudo_column_is_there_when_its_star_carried_the_column()
    {
        // A view over SELECT * has the node table's $node_id_ column, and $node_id names it; one that lists its columns hasn't. Either
        // way the model can't tell, so haruspex leaves a view's pseudo-column unknown.
        string[] setup =
        [
            Graph,
            "CREATE VIEW dbo.obs_all AS SELECT * FROM dbo.obs_depot;",
            "CREATE VIEW dbo.obs_listed AS SELECT id FROM dbo.obs_depot;",
        ];
        Assert.Equal(
            "n: {\"type\":\"node\",\"schema\":\"dbo\",\"table\":\"obs_depot\",\"id\":0}",
            (await Run(setup, "SELECT v.$node_id AS n FROM dbo.obs_all AS v WHERE v.id = 1;")).ToString());
        Assert.Equal(207, (await Run(setup, "SELECT v.$node_id AS n FROM dbo.obs_listed AS v;")).Error);
    }

    [Theory]
    [InlineData("(a int NOT NULL, INDEX ix UNIQUE ($node_id)) AS NODE", 0)]
    [InlineData("(a int NOT NULL, UNIQUE ($node_id)) AS NODE", 0)]
    [InlineData("(a int NOT NULL, PRIMARY KEY ($node_id)) AS NODE", 0)]
    [InlineData("(a int NOT NULL, INDEX ix UNIQUE ($edge_id)) AS EDGE", 0)]
    [InlineData("(a int NOT NULL, INDEX ix UNIQUE ($from_id, $to_id)) AS EDGE", 0)]
    [InlineData("(a int NOT NULL, UNIQUE ($from_id, $to_id)) AS EDGE", 0)]
    [InlineData("(a int NOT NULL, INDEX ix UNIQUE ($edge_id)) AS NODE", 13929)]
    [InlineData("(a int NOT NULL, INDEX ix UNIQUE ($node_id)) AS EDGE", 13929)]
    [InlineData("(a int NOT NULL, INDEX ix UNIQUE ($node_id))", 13929)]
    public async Task An_index_may_hold_a_graph_table_s_own_ids(string table, int error) =>
        Assert.Equal(error, (await Run([], $"CREATE TABLE dbo.obs_ids {table};")).Error ?? 0);

    [Fact]
    public async Task A_graph_table_s_own_id_may_be_a_later_index_s_or_constraint_s_key()
    {
        const string Node = "CREATE TABLE dbo.obs_ids (a int NOT NULL) AS NODE;";
        Assert.Null((await Run([Node], "CREATE UNIQUE INDEX ix ON dbo.obs_ids ($node_id);")).Error);
        Assert.Null((await Run([Node], "ALTER TABLE dbo.obs_ids ADD CONSTRAINT uq UNIQUE ($node_id);")).Error);
    }
}
