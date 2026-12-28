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

    /// <summary>A stop of each column type the rules read, and the legs between stops.</summary>
    private const string Stops = """
        CREATE TABLE yard.stop (id int NOT NULL, label nvarchar(20) NULL, code char(3) NOT NULL, small tinyint NOT NULL, price decimal(5,2) NULL,
            weight real NULL, staffed bit NOT NULL, notes nvarchar(max) NULL, tag varchar(10) NULL, seen datetime2(3) NULL, doc xml NULL, ref uniqueidentifier NULL) AS NODE;
        GO
        CREATE TABLE yard.leg (minutes int NULL, km tinyint NOT NULL, toll money NULL) AS EDGE;
        GO
        CREATE TABLE yard.town (town_id int NOT NULL, label varchar(10) NOT NULL) AS NODE;
        GO
        CREATE TABLE yard.ferry (fare int NOT NULL) AS EDGE;
        GO
        """;

    /// <summary>Every shortest path from a stop along legs.</summary>
    private const string Legs = "FROM yard.stop AS p, yard.leg FOR PATH AS l, yard.stop FOR PATH AS f WHERE MATCH(SHORTEST_PATH(p(-(l)->f)+))";

    private static IrDocument WithParameter(string body) =>
        InferProcedure.Infer("yard.p", ("tables.sql", Tables), ("stops.sql", Stops), ("p.sql", $"CREATE PROCEDURE yard.p @x int AS\n{body}"));

    /// <summary>The one field of a query over the stops, as its SQL type and its reasons, or unknown with the reason's detail.</summary>
    private static string Over(string expression, string from = Legs)
    {
        var doc = WithParameter($"SELECT {expression} AS v {from};");
        var field = Field(doc, "v");
        return field.Type switch
        {
            IrUnknownType => "unknown: " + Unknown(doc, "results[0][].v").Detail,
            IrScalar { Sql: var sql } => $"{sql} [{string.Join(", ", field.NullableBecause.Select(r => r.Rule))}]",
            _ => Typed(doc, field) + $" [{string.Join(", ", field.NullableBecause.Select(r => r.Rule))}]",
        };
    }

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

    [Theory]
    // A_graph_paths_last_value_counts_the_digits_of_what_its_argument_folds_to_but_min_and_max_their_types: LAST_VALUE is
    // still what its argument folds to, one digit. Whether an IIF over a literal is folded isn't told, so it is unknown there.
    [InlineData("LAST_VALUE(f.id)", "numeric(13,12)")]
    [InlineData("MIN(IIF(1 = 1, 3, f.id))", "numeric(13,12)")]
    [InlineData("MAX(IIF(1 = 1, 3, f.id))", "numeric(13,12)")]
    [InlineData("LAST_VALUE(IIF(1 = 1, 3, f.id))", "unknown")]
    public void A_graph_paths_last_value_counts_the_digits_of_what_its_argument_folds_to(string picked, string type) =>
        Assert.StartsWith(type, Over($"1.0 / {picked} WITHIN GROUP (GRAPH PATH)"), StringComparison.Ordinal);

    [Theory]
    // A_graph_path_aggregate_has_the_ordinary_aggregates_type, A_graph_path_aggregate_is_null_only_where_its_argument_is: the
    // ordinary aggregate's type, NULL only where the argument is (a path has a step), with the reasons the caller's settings give.
    [InlineData("COUNT(f.label) WITHIN GROUP (GRAPH PATH)", "int [CountOverflow]")]
    [InlineData("COUNT_BIG(f.label) WITHIN GROUP (GRAPH PATH)", "bigint []")]
    [InlineData("SUM(l.km) WITHIN GROUP (GRAPH PATH)", "int [ArithmeticOverflow]")]
    [InlineData("SUM(f.price) WITHIN GROUP (GRAPH PATH)", "decimal(38,2) [NullableColumn]")]
    [InlineData("SUM(f.weight) WITHIN GROUP (GRAPH PATH)", "float [NullableColumn, ArithmeticOverflow]")]
    [InlineData("SUM(l.toll) WITHIN GROUP (GRAPH PATH)", "money [NullableColumn, ArithmeticOverflow]")]
    [InlineData("AVG(f.small) WITHIN GROUP (GRAPH PATH)", "int [ArithmeticOverflow]")]
    [InlineData("AVG(f.price) WITHIN GROUP (GRAPH PATH)", "decimal(38,6) [NullableColumn, PrecisionLoss]")]
    [InlineData("MIN(f.code) WITHIN GROUP (GRAPH PATH)", "char(3) []")]
    [InlineData("MAX(f.seen) WITHIN GROUP (GRAPH PATH)", "datetime2(3) [NullableColumn]")]
    [InlineData("MAX(l.km) WITHIN GROUP (GRAPH PATH)", "tinyint []")]
    [InlineData("STRING_AGG(f.code, ',') WITHIN GROUP (GRAPH PATH)", "varchar(8000) []")]
    [InlineData("STRING_AGG(f.label, N'->') WITHIN GROUP (GRAPH PATH)", "nvarchar(4000) [NullableColumn]")]
    [InlineData("STRING_AGG(f.notes, ',') WITHIN GROUP (GRAPH PATH)", "nvarchar(max) [NullableColumn]")]
    [InlineData("STRING_AGG(f.id, ',') WITHIN GROUP (GRAPH PATH)", "nvarchar(4000) []")]
    [InlineData("LAST_VALUE(f.code) WITHIN GROUP (GRAPH PATH)", "char(3) []")]
    [InlineData("LAST_VALUE(f.staffed) WITHIN GROUP (GRAPH PATH)", "bit []")]
    [InlineData("LAST_VALUE(l.minutes) WITHIN GROUP (GRAPH PATH)", "int [NullableColumn]")]
    [InlineData("LAST_VALUE(ISNULL(f.label, N'x')) WITHIN GROUP (GRAPH PATH)", "nvarchar(20) []")]
    // The product may overflow as the sum may.
    [InlineData("SUM(l.km * 2) WITHIN GROUP (GRAPH PATH)", "int [ArithmeticOverflow, ArithmeticOverflow]")]
    public void A_graph_path_aggregate_is_the_ordinary_aggregate_over_at_least_one_step(string expression, string typed) =>
        Assert.Equal(typed, Over(expression));

    [Theory]
    // A_scalar_function_over_a_graph_path_aggregate_is_accepted_and_run: a FOR PATH table's column read inside the aggregate is
    // read where the server allows it, however deep the aggregate is in the expression.
    [InlineData("LEN(STRING_AGG(f.code, ',') WITHIN GROUP (GRAPH PATH))", "int []")]
    [InlineData("ISNULL(MAX(f.label) WITHIN GROUP (GRAPH PATH), N'-')", "nvarchar(20) []")]
    [InlineData("UPPER(LAST_VALUE(f.label) WITHIN GROUP (GRAPH PATH))", "nvarchar(20) [NullableColumn]")]
    public void A_scalar_function_over_a_graph_path_aggregate_is_typed(string expression, string typed) =>
        Assert.Equal(typed, Over(expression));

    [Theory]
    // The_server_refuses_what_a_graph_path_aggregate_cannot_read.
    [InlineData("STDEV(f.id) WITHIN GROUP (GRAPH PATH)", "SQL Server refuses STDEV WITHIN GROUP (GRAPH PATH) (13951).")]
    [InlineData("CHECKSUM_AGG(f.id) WITHIN GROUP (GRAPH PATH)", "SQL Server refuses CHECKSUM_AGG WITHIN GROUP (GRAPH PATH) (13951).")]
    [InlineData("FIRST_VALUE(f.id) WITHIN GROUP (GRAPH PATH)", "SQL Server refuses FIRST_VALUE WITHIN GROUP (GRAPH PATH) (10753).")]
    [InlineData("COUNT(1) WITHIN GROUP (GRAPH PATH)", "SQL Server refuses an aggregate WITHIN GROUP (GRAPH PATH) that reads no FOR PATH table's column (13952).")]
    [InlineData("SUM(l.km + p.small) WITHIN GROUP (GRAPH PATH)", "SQL Server refuses p.small in an aggregate WITHIN GROUP (GRAPH PATH), since it is no FOR PATH table's (13954).")]
    [InlineData("MIN(f.staffed) WITHIN GROUP (GRAPH PATH)", "SQL Server refuses MIN of bit.")]
    [InlineData("STRING_AGG(f.ref, ',') WITHIN GROUP (GRAPH PATH)", "SQL Server refuses STRING_AGG of uniqueidentifier.")]
    [InlineData("MAX(f.doc) WITHIN GROUP (GRAPH PATH)", "SQL Server refuses MAX of xml.")]
    // A_for_path_tables_column_is_read_only_in_a_graph_path_aggregate.
    [InlineData("f.id", "SQL Server refuses f.id outside an aggregate WITHIN GROUP (GRAPH PATH), since it is a FOR PATH table's (13961).")]
    [InlineData("COUNT(f.id)", "SQL Server refuses f.id outside an aggregate WITHIN GROUP (GRAPH PATH), since it is a FOR PATH table's (13961).")]
    public void What_the_server_refuses_over_a_path_is_unknown(string expression, string detail) =>
        Assert.Equal("unknown: " + detail, Over(expression).Replace("unknown: " + Shown(expression) + ": ", "unknown: ", StringComparison.Ordinal));

    [Theory]
    // A_graph_path_aggregate_of_an_id_is_the_id_only_in_last_value: LAST_VALUE gives the last step's id; COUNT counts ids; any
    // other aggregate of one makes it text, which is not modelled here.
    [InlineData("LAST_VALUE(f.$node_id) WITHIN GROUP (GRAPH PATH)", "text node []")]
    [InlineData("LAST_VALUE(l.$edge_id) WITHIN GROUP (GRAPH PATH)", "text edge []")]
    [InlineData("LAST_VALUE(l.$to_id) WITHIN GROUP (GRAPH PATH)", "text node [NullableColumn]")]
    [InlineData("COUNT(f.$node_id) WITHIN GROUP (GRAPH PATH)", "int [CountOverflow]")]
    public void A_graph_path_aggregate_of_an_id(string expression, string typed) =>
        Assert.Equal(typed, Over(expression));

    [Theory]
    [InlineData("MAX(f.$node_id) WITHIN GROUP (GRAPH PATH)")]
    [InlineData("STRING_AGG(f.$node_id, ',') WITHIN GROUP (GRAPH PATH)")]
    public void Any_other_aggregate_of_an_id_over_a_path_is_unknown(string expression) =>
        Assert.StartsWith("unknown: ", Over(expression), StringComparison.Ordinal);

    [Fact]
    public void Last_value_of_an_id_nests_as_its_object_under_for_json()
    {
        // A_graph_path_aggregate_of_an_id_is_the_id_only_in_last_value.
        var doc = WithParameter($"SELECT LAST_VALUE(f.$node_id) WITHIN GROUP (GRAPH PATH) AS n {Legs} FOR JSON PATH;");

        Assert.Equal("live node", Typed(doc, "n"));
    }

    [Fact]
    public void For_json_auto_over_a_path_is_unknown()
    {
        // For_json_auto_nests_a_graph_path_aggregate_under_its_for_path_table.
        var doc = WithParameter($"SELECT p.id, COUNT(f.id) WITHIN GROUP (GRAPH PATH) AS c {Legs} FOR JSON AUTO;");

        Assert.Contains(doc.Unknowns, u => u.Detail.Contains("FOR JSON AUTO's nesting of the FOR PATH table", StringComparison.Ordinal));
    }

    [Fact]
    public void String_agg_over_a_path_claims_nothing_of_its_items()
    {
        // A_graph_path_string_agg_past_its_limit_is_cut_short_without_an_error: the text may end inside an item, so text built
        // around it is a string, never JSON whose items were traced.
        var doc = WithParameter($"SELECT '[' + STRING_AGG('\"' + f.code + '\"', ',') WITHIN GROUP (GRAPH PATH) + ']' AS v {Legs};");

        Assert.IsType<IrScalar>(Field(doc, "v").Type);
    }

    [Fact]
    public void Json_query_over_string_agg_over_a_path_claims_nothing_of_its_items()
    {
        // The ordinary STRING_AGG's items, each a quoted escaped string, make this an array of strings; over a path the text may end
        // inside an item (A_graph_path_string_agg_past_its_limit_is_cut_short_without_an_error), so nothing is claimed of it.
        var doc = WithParameter($"SELECT JSON_QUERY(N'[\"' + STRING_AGG(STRING_ESCAPE(f.code, 'json'), N'\",\"') WITHIN GROUP (GRAPH PATH) + N'\"]') AS v {Legs};");

        Assert.IsType<IrUnknownType>(Field(doc, "v").Type);
    }

    [Theory]
    // The_anchor_and_every_other_match_tables_not_null_column_is_never_null: the describe calls them nullable; the rows never are.
    [InlineData($"SELECT p.code AS v {Legs};")]
    [InlineData("SELECT p.code AS v FROM yard.stop AS p, yard.leg FOR PATH AS l, yard.stop FOR PATH AS f WHERE MATCH(SHORTEST_PATH(p(<-(l)-f)+));")]
    [InlineData("SELECT p.code AS v, COUNT(f.id) WITHIN GROUP (GRAPH PATH) AS c FROM yard.stop AS p, yard.leg FOR PATH AS l, yard.stop FOR PATH AS f WHERE MATCH(SHORTEST_PATH((f-(l)->)+p));")]
    [InlineData("SELECT t.label AS v, COUNT(f.id) WITHIN GROUP (GRAPH PATH) AS c FROM yard.stop AS p, yard.leg FOR PATH AS l, yard.stop FOR PATH AS f, yard.ferry AS e, yard.town AS t WHERE MATCH(SHORTEST_PATH(p(-(l)->f)+) AND LAST_NODE(f)-(e)->t);")]
    [InlineData("SELECT q.code AS v, COUNT(f.id) WITHIN GROUP (GRAPH PATH) AS c FROM yard.stop AS q, yard.leg AS e, yard.stop AS p, yard.leg FOR PATH AS l, yard.stop FOR PATH AS f WHERE MATCH(q-(e)->p AND SHORTEST_PATH(p(-(l)->f)+));")]
    public void The_match_tables_columns_keep_their_declared_nullability(string query) =>
        Assert.Empty(Field(WithParameter(query), "v").NullableBecause);

    [Fact]
    public void A_graph_path_aggregate_through_a_cte_is_null_on_an_outer_joins_optional_side()
    {
        // A_cte_over_a_path_passes_its_aggregates_on_and_an_outer_join_over_it_makes_them_null.
        var doc = WithParameter($"""
            WITH r AS (SELECT p.id, COUNT(f.id) WITHIN GROUP (GRAPH PATH) AS hops {Legs})
            SELECT s.id, r.hops FROM yard.stop AS s LEFT JOIN r ON r.id = s.id;
            """);

        Assert.Equal([IrNullRule.CountOverflow, IrNullRule.UnmatchedRow], Rules(doc, "hops"));
    }
}
