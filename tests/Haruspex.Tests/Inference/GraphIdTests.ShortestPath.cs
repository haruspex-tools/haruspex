using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// <c>SHORTEST_PATH</c> and its aggregates, <c>WITHIN GROUP (GRAPH PATH)</c>, which compute a value over each path's steps: a row
/// per path, never the one row of an aggregate without <c>GROUP BY</c>. The observations are in the differential tests'
/// <c>GraphTableObservationTests</c> (<c>GraphTableObservationTests.ShortestPath.cs</c>).
/// </summary>
public partial class GraphIdTests
{
    /// <summary>A path from each depot along roads to every depot it reaches, as <c>MATCH</c> writes it.</summary>
    private const string Paths = "FROM yard.depot AS d, yard.road FOR PATH AS r, yard.depot FOR PATH AS n WHERE MATCH(SHORTEST_PATH(d(-(r)->n)+))";

    private static IrDocument WithParameter(string body) =>
        InferProcedure.Infer("yard.p", ("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE yard.p @x int AS\n{body}"));

    [Theory]
    // A_graph_path_aggregate_gives_a_row_per_path_and_refuses_group_by_beside_it: an aggregate over a path's steps is computed for
    // each path, so the query returns a row per path, none for a depot that reaches nothing.
    [InlineData($"SELECT d.name, COUNT(n.depot_id) WITHIN GROUP (GRAPH PATH) AS hops {Paths};", IrCardinality.Many)]
    [InlineData($"SELECT d.name, STRING_AGG(n.name, '->') WITHIN GROUP (GRAPH PATH) AS route {Paths} AND d.depot_id = @x;", IrCardinality.Many)]
    [InlineData($"SELECT SUM(r.miles) WITHIN GROUP (GRAPH PATH) AS miles {Paths};", IrCardinality.Many)]
    [InlineData($"SELECT TOP (1) d.name, MAX(r.miles) WITHIN GROUP (GRAPH PATH) AS longest {Paths};", IrCardinality.AtMostOne)]
    // An ordinary aggregate over the same rows is still one row.
    [InlineData($"SELECT COUNT(*) AS paths {Paths};", IrCardinality.One)]
    public void A_graph_path_aggregate_gives_a_row_per_path(string query, IrCardinality expected) =>
        Assert.Equal(expected, Assert.Single(Results(WithParameter(query))).Cardinality);

    [Fact]
    public void For_json_over_graph_path_aggregates_may_have_no_rows()
    {
        // For_json_over_an_aggregate_without_group_by_always_returns_its_one_object holds only of a grouping aggregate: a path
        // query matches no rows where no depot reaches another.
        var doc = WithParameter($"SELECT COUNT(n.depot_id) WITHIN GROUP (GRAPH PATH) AS hops {Paths} FOR JSON PATH;");

        Assert.Equal([IrNullRule.NoRows], Assert.Single(Results(doc)).AbsentBecause.Select(r => r.Rule));
    }
}
