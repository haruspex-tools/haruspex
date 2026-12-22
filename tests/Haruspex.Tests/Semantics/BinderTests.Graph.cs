using Haruspex.SqlServer.Semantics;

namespace Haruspex.Tests.Semantics;

// A graph table's pseudo-columns: the source each binds to, each rule observed in GraphTableObservationTests
// (A_graph_pseudo_column_binds_to_the_one_table_in_scope_of_its_kind).
public partial class BinderTests
{
    private const string Graphs = """
        CREATE TABLE dbo.depot (id int NOT NULL) AS NODE;
        GO
        CREATE TABLE dbo.yard (id int NOT NULL) AS NODE;
        GO
        CREATE TABLE dbo.road (km int NULL) AS EDGE;
        GO
        CREATE SYNONYM dbo.depot_syn FOR dbo.depot;
        GO
        CREATE VIEW dbo.depots AS SELECT * FROM dbo.depot;
        GO
        """;

    [Theory]
    [InlineData("SELECT $node_id FROM dbo.depot AS d, dbo.road AS r, dbo.t AS t;", "$node_id", "dbo.depot", GraphPseudoColumn.NodeId)]
    [InlineData("SELECT $edge_id FROM dbo.depot AS d, dbo.road AS r;", "$edge_id", "dbo.road", GraphPseudoColumn.EdgeId)]
    [InlineData("SELECT $from_id FROM dbo.depot AS d, dbo.road AS r;", "$from_id", "dbo.road", GraphPseudoColumn.FromId)]
    [InlineData("SELECT r.$to_id FROM dbo.road AS r;", "r.$to_id", "dbo.road", GraphPseudoColumn.ToId)]
    [InlineData("SELECT depot.$node_id FROM dbo.depot;", "depot.$node_id", "dbo.depot", GraphPseudoColumn.NodeId)]
    [InlineData("SELECT dbo.depot.$node_id FROM dbo.depot;", "dbo.depot.$node_id", "dbo.depot", GraphPseudoColumn.NodeId)]
    [InlineData("SELECT D.$NODE_ID FROM dbo.depot AS d;", "D.$NODE_ID", "dbo.depot", GraphPseudoColumn.NodeId)]
    [InlineData("SELECT s.$node_id FROM dbo.depot_syn AS s;", "s.$node_id", "dbo.depot", GraphPseudoColumn.NodeId)]
    [InlineData("SELECT (SELECT $node_id) AS n FROM dbo.depot;", "$node_id", "dbo.depot", GraphPseudoColumn.NodeId)]
    public void A_graph_pseudo_column_binds_to_the_one_table_of_its_kind_it_names_or_that_is_in_scope(string statement, string reference, string table, GraphPseudoColumn column)
    {
        var bound = Assert.IsType<GraphColumn>(new Sample(statement, Graphs).Resolve(reference));

        Assert.Equal(table, bound.Table.Name.ToString());
        Assert.Equal(column, bound.Column);
    }

    [Fact]
    public void A_qualifier_that_may_be_an_outer_sources_name_leaves_a_pseudo_column_unresolved()
    {
        // Under a case-sensitive collation A is the outer table, under another the inner, and the project gives neither
        // (observed: A_pseudo_columns_qualifier_names_the_outer_source_under_a_case_sensitive_collation).
        var sample = new Sample("SELECT (SELECT TOP (1) A.$node_id FROM dbo.depot AS a ORDER BY a.id) AS nid FROM dbo.depot AS A;", Graphs);

        Assert.IsType<AmbiguousColumn>(sample.Resolve("A.$node_id"));
    }

    [Theory]
    [InlineData("SELECT $node_id FROM dbo.depot AS d, dbo.yard AS y;", "$node_id")]
    [InlineData("SELECT $node_id FROM dbo.depot AS a JOIN dbo.depot AS b ON a.id = b.id;", "$node_id")]
    public void Two_tables_of_its_kind_make_an_unqualified_pseudo_column_ambiguous(string statement, string reference) =>
        Assert.Contains("(Msg 209)", Assert.IsType<AmbiguousColumn>(new Sample(statement, Graphs).Resolve(reference)).Problem.Detail, StringComparison.Ordinal);

    [Theory]
    [InlineData("SELECT r.$node_id FROM dbo.road AS r;", "r.$node_id")]
    [InlineData("SELECT d.$edge_id FROM dbo.depot AS d;", "d.$edge_id")]
    [InlineData("SELECT t.$node_id FROM dbo.t AS t;", "t.$node_id")]
    [InlineData("SELECT $from_id FROM dbo.depot AS d;", "$from_id")]
    public void A_table_not_of_its_kind_has_no_pseudo_column(string statement, string reference) =>
        Assert.Contains("(Msg 207)", Assert.IsType<MissingColumn>(new Sample(statement, Graphs).Resolve(reference)).Problem.Detail, StringComparison.Ordinal);

    [Theory]
    // A view may carry the pseudo-column's column (A_views_pseudo_column_is_there_when_its_star_carried_the_column); a derived
    // table, a CTE and a table variable don't, which is left unknown too, claiming less; so is an unqualified one in a scope with
    // any of them or a FOR PATH table, and one named with its database.
    [InlineData("SELECT v.$node_id FROM dbo.depots AS v;", "v.$node_id")]
    [InlineData("SELECT x.$node_id FROM (SELECT * FROM dbo.depot) AS x;", "x.$node_id")]
    [InlineData("SELECT $node_id FROM dbo.depot AS d, (SELECT 1 AS a) AS x;", "$node_id")]
    [InlineData("SELECT db.dbo.depot.$node_id FROM db.dbo.depot;", "db.dbo.depot.$node_id")]
    [InlineData("SELECT COUNT($edge_id) WITHIN GROUP (GRAPH PATH) FROM dbo.depot AS a, dbo.road FOR PATH AS r, dbo.depot FOR PATH AS p WHERE MATCH(SHORTEST_PATH(a(-(r)->p)+));", "$edge_id")]
    public void A_pseudo_column_of_anything_but_a_node_or_edge_table_read_directly_is_not_modelled(string statement, string reference) =>
        Assert.IsType<UnmodelledReference>(new Sample(statement, Graphs).Resolve(reference));

    [Theory]
    // A FOR PATH table's, qualified, binds as any table's; inference reads it only in an aggregate over a path's steps, as the
    // server does (A_for_path_tables_column_is_read_only_in_a_graph_path_aggregate).
    [InlineData("SELECT LAST_VALUE(r.$edge_id) WITHIN GROUP (GRAPH PATH) FROM dbo.depot AS a, dbo.road FOR PATH AS r, dbo.depot FOR PATH AS p WHERE MATCH(SHORTEST_PATH(a(-(r)->p)+));", "r.$edge_id")]
    [InlineData("SELECT LAST_VALUE(p.$node_id) WITHIN GROUP (GRAPH PATH) FROM dbo.depot AS a, dbo.road FOR PATH AS r, dbo.depot FOR PATH AS p WHERE MATCH(SHORTEST_PATH(a(-(r)->p)+));", "p.$node_id")]
    public void A_for_path_tables_pseudo_column_binds_to_its_table(string statement, string reference) =>
        Assert.IsType<GraphColumn>(new Sample(statement, Graphs).Resolve(reference));
}
