using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A graph table's ids (decision 0186): JSON text holding <c>{"type", "schema", "table", "id"}</c> where a rowset carries one, the
/// object where <c>FOR JSON</c> nests one, and unknown in <c>json_object</c> and <c>json_array</c>, which nest it as the object or as
/// escaped text as the plan decides. Each claim rests on an observation in the differential tests' <c>GraphTableObservationTests</c>,
/// named where it matters.
/// </summary>
public partial class GraphIdTests
{
    private const string Tables = """
        CREATE TABLE yard.depot (depot_id int NOT NULL PRIMARY KEY, name nvarchar(40) NOT NULL) AS NODE;
        GO
        CREATE TABLE yard.road (miles int NULL) AS EDGE;
        GO
        CREATE TABLE yard.plain (n int NOT NULL, big bigint NOT NULL);
        GO
        """;

    private static IrDocument Procedure(string body) =>
        InferProcedure.Infer("yard.p", ("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE yard.p AS\n{body}"));

    /// <summary>
    /// What an id's field is: <c>text node</c> or <c>text edge</c> for JSON text holding an id, <c>live node</c> or <c>live edge</c>
    /// for the object itself, <c>unknown</c> with the reason's detail, or the type as it is for anything else.
    /// </summary>
    private static string Typed(IrDocument doc, IrField field) => field.Type switch
    {
        IrJsonText { Content: { } content } => "text " + Kind(doc, content),
        IrRef => "live " + Kind(doc, field.Type),
        IrUnknownType => "unknown: " + string.Join("; ", doc.Unknowns.Where(u => u.Path.EndsWith("." + field.Name, StringComparison.Ordinal)).Select(u => u.Detail)),
        var other => other.ToString(),
    };

    private static string Typed(IrDocument doc, string name, int result = 0) => Typed(doc, Field(doc, name, result));

    /// <summary>The kind of id an object is, asserting every other fact of its shape.</summary>
    private static string Kind(IrDocument doc, IrType type)
    {
        var fields = Fields(doc, type);
        Assert.Equal(["type", "schema", "table", "id"], fields.Select(f => f.Name));
        Assert.All(fields, f => Assert.Equal((IrPresence.Always, false), (f.Presence, f.Nullable)));
        foreach (var name in fields.Skip(1).Take(2))
        {
            var text = Assert.IsType<IrScalar>(name.Type);
            Assert.Equal((IrScalarKind.String, 128, IrLengthUnit.Utf16), (text.Kind, text.Facets?.Length?.Value, text.Facets?.Length?.Unit));
        }

        // The id is typed as a bigint column is, in FOR JSON (An_ids_bigint_is_written_in_full_past_two_to_the_fifty_third).
        var id = Assert.IsType<IrScalar>(fields[3].Type);
        Assert.Equal((IrScalarKind.Number, IrFormat.Int64, "bigint"), (id.Kind, id.Format, id.Sql));
        var kind = Assert.IsType<IrScalar>(fields[0].Type).Facets!.Values!;
        Assert.Equal(IrValueMatch.Exact, kind.Match);
        return Assert.Single(kind.Items).Text;
    }

    [Fact]
    public void An_id_is_json_text_holding_its_object_in_a_rowset_never_null_but_where_it_points_at_a_dropped_table()
    {
        // An_id_reaches_the_driver_as_json_text_holding_its_object_and_for_json_nests_the_object;
        // An_edges_from_and_to_id_are_null_once_its_node_table_is_dropped.
        var doc = Procedure("SELECT d.$node_id AS n, r.$edge_id AS e, r.$from_id AS f, r.$to_id AS t FROM yard.depot AS d JOIN yard.road AS r ON r.$from_id = d.$node_id;");

        Assert.Equal(("text node", "text edge", "text node", "text node"), (Typed(doc, "n"), Typed(doc, "e"), Typed(doc, "f"), Typed(doc, "t")));
        Assert.Empty(Field(doc, "n").NullableBecause);
        Assert.Empty(Field(doc, "e").NullableBecause);
        Assert.Equal([IrNullRule.NullableColumn], Rules(doc, "f"));
        Assert.Equal([IrNullRule.NullableColumn], Rules(doc, "t"));
    }

    [Fact]
    public void An_id_is_null_on_the_optional_side_of_an_outer_join_whatever_the_metadata_says()
    {
        // An_id_on_the_optional_side_of_an_outer_join_is_null_though_the_metadata_says_not_null.
        var doc = Procedure("""
            SELECT d.$node_id AS n, r.$edge_id AS e FROM yard.depot AS d LEFT JOIN yard.road AS r ON r.$from_id = d.$node_id;
            SELECT d.$node_id AS n, r.$edge_id AS e FROM yard.depot AS d RIGHT JOIN yard.road AS r ON r.$to_id = d.$node_id;
            SELECT p.n, a.n AS id FROM yard.plain AS p OUTER APPLY (SELECT d.$node_id AS n FROM yard.depot AS d WHERE d.depot_id = p.n) AS a;
            """);

        Assert.Empty(Field(doc, "n").NullableBecause);
        Assert.Equal([IrNullRule.UnmatchedRow], Rules(doc, "e"));
        Assert.Equal([IrNullRule.UnmatchedRow], Rules(Field(doc, "n", 1)));
        Assert.Empty(Field(doc, "e", 1).NullableBecause);
        Assert.Equal("text node", Typed(doc, "id", 2));
        Assert.Equal([IrNullRule.UnmatchedLateralRow], Rules(Field(doc, "id", 2)));
    }

    [Fact]
    public void For_json_nests_an_id_as_its_object()
    {
        var doc = Procedure("SELECT d.$node_id AS n, x.e FROM yard.depot AS d CROSS JOIN (SELECT r.$edge_id AS e FROM yard.road AS r) AS x FOR JSON PATH;");

        Assert.Equal("live node", Typed(doc, "n"));
        Assert.Equal("live edge", Typed(doc, "e"));
    }

    [Theory]
    // An_id_nests_as_its_object_or_as_escaped_text_as_observed_in_each_place.
    [InlineData("(SELECT TOP (1) d.$node_id FROM yard.depot AS d)", "live node")]
    [InlineData("CAST(r.$from_id AS json)", "live node")]
    [InlineData("ISNULL(r.$from_id, r.$to_id)", "live node")]
    [InlineData("CAST(r.$from_id AS nvarchar(1000))", "IrScalar")]
    // A string beside an id is written into FOR JSON unquoted
    // (A_string_beside_an_id_in_coalesce_or_isnull_is_written_into_for_json_as_it_is), so the text may not be JSON.
    [InlineData("ISNULL(r.$from_id, N'{}')", "unlisted")]
    [InlineData("COALESCE(r.$from_id, N'x')", "unlisted")]
    // Observed as the object, but the JSON rules beside it were observed over JSON of other types, which claim less here.
    [InlineData("COALESCE(r.$from_id, r.$to_id)", "unknown")]
    [InlineData("JSON_QUERY(r.$from_id)", "unknown")]
    // Not observed, or text whose length the string rules don't model for live JSON.
    [InlineData("LEN(r.$from_id)", "unknown")]
    [InlineData("JSON_VALUE(r.$from_id, '$.id')", "unknown")]
    [InlineData("r.$from_id + N''", "unknown")]
    public void An_id_nests_as_observed_through_each_expression_and_is_unknown_through_any_other(string expression, string typed)
    {
        var doc = Procedure($"SELECT {expression} AS v FROM yard.road AS r FOR JSON PATH;");
        if (Assert.Single(doc.Objects).Results is null)
        {
            Assert.Equal("unlisted", typed);
            return;
        }

        var actual = Typed(doc, "v");
        Assert.StartsWith(typed, actual.StartsWith("Haruspex.Ir.IrScalar", StringComparison.Ordinal) ? "IrScalar" : actual, StringComparison.Ordinal);
    }

    [Theory]
    // Json_object_and_json_array_nest_an_id_as_its_object_or_as_escaped_text_as_the_plan_decides.
    [InlineData("SELECT JSON_OBJECT('n': d.$node_id) AS v FROM yard.depot AS d;")]
    [InlineData("SELECT JSON_ARRAY(d.$node_id) AS v FROM yard.depot AS d;")]
    [InlineData("SELECT JSON_OBJECT('n': x.n) AS v FROM (SELECT d.$node_id AS n FROM yard.depot AS d) AS x;")]
    [InlineData("SELECT JSON_ARRAY(ISNULL(r.$from_id, r.$to_id)) AS v FROM yard.road AS r;")]
    [InlineData("SELECT JSON_OBJECT('n': NODE_ID_FROM_PARTS(1, 2)) AS v;")]
    public void Json_object_and_json_array_over_an_id_are_unknown(string query)
    {
        var doc = Procedure(query);

        Assert.StartsWith("unknown", Typed(doc, "v"), StringComparison.Ordinal);
    }

    [Fact]
    public void An_id_stored_as_text_is_a_string_of_its_type()
    {
        // An nvarchar variable and a table variable hold the text, which FOR JSON escapes.
        var doc = Procedure("""
            DECLARE @v nvarchar(1000);
            DECLARE @t TABLE (x nvarchar(1000) NOT NULL);
            SELECT TOP (1) @v = d.$node_id FROM yard.depot AS d;
            INSERT INTO @t SELECT d.$node_id FROM yard.depot AS d;
            SELECT @v AS v, (SELECT TOP (1) x FROM @t) AS t FOR JSON PATH;
            """);

        Assert.Equal(("nvarchar(1000)", "nvarchar(1000)"), (Assert.IsType<IrScalar>(Field(doc, "v").Type).Sql, Assert.IsType<IrScalar>(Field(doc, "t").Type).Sql));
    }

    [Fact]
    public void The_functions_that_read_an_id_are_int_and_bigint_null_for_text_that_is_no_id()
    {
        // The_functions_that_read_an_id_are_null_for_text_that_is_no_id_of_an_existing_table_of_their_kind;
        // The_functions_that_read_an_id_refuse_an_integer_and_a_max_string.
        var doc = Procedure("""
            SELECT OBJECT_ID_FROM_NODE_ID(d.$node_id) AS a, GRAPH_ID_FROM_NODE_ID(d.$node_id) AS b, OBJECT_ID_FROM_EDGE_ID('x') AS c,
                   GRAPH_ID_FROM_EDGE_ID(NULL) AS d
            FROM yard.depot AS d;
            """);

        Assert.Equal(("int", "bigint", "int", "bigint"), (Sql("a"), Sql("b"), Sql("c"), Sql("d")));
        Assert.Equal([IrNullRule.OutOfRange], Rules(doc, "a"));
        Assert.Equal([IrNullRule.OutOfRange], Rules(doc, "c"));
        Assert.Contains(IrNullRule.NullLiteral, Rules(doc, "d"));
        AssertRefused(Procedure("SELECT OBJECT_ID_FROM_NODE_ID(5) AS e, 5 AS five;"), "OBJECT_ID_FROM_NODE_ID(5)", "int", 8116);
        AssertRefused(Procedure("SELECT OBJECT_ID_FROM_NODE_ID(CAST(N'x' AS nvarchar(max))) AS f, 5 AS five;"), "OBJECT_ID_FROM_NODE_ID(CAST(N'x' AS nvarchar(max)))", "nvarchar(max)", 536);

        string? Sql(string name) => Assert.IsType<IrScalar>(Field(doc, name).Type).Sql;
    }

    [Fact]
    public void The_functions_that_build_an_id_give_one_null_for_an_object_that_is_no_table_of_their_kind()
    {
        // The_functions_that_build_an_id_are_null_for_an_object_that_is_no_table_of_their_kind;
        // The_functions_that_build_an_id_take_integers_only.
        var doc = Procedure("""
            SELECT NODE_ID_FROM_PARTS(1, 2) AS a, EDGE_ID_FROM_PARTS(CAST(1 AS smallint), CAST(2 AS bigint)) AS b;
            """);

        Assert.Equal(("text node", "text edge"), (Typed(doc, "a"), Typed(doc, "b")));
        Assert.Equal([IrNullRule.OutOfRange], Rules(doc, "a"));
        AssertRefused(Procedure("SELECT NODE_ID_FROM_PARTS(1.5, 2) AS c, 5 AS five;"), "NODE_ID_FROM_PARTS(1.5, 2)", "numeric as argument 1", 8116);
        AssertRefused(Procedure("SELECT NODE_ID_FROM_PARTS(1, N'2') AS d, 5 AS five;"), "NODE_ID_FROM_PARTS(1, N'2')", "nvarchar as argument 2", 8116);
    }

    [Fact]
    public void Output_reads_the_ids_a_write_inserts_and_deletes_and_a_merge_s_stay_unknown()
    {
        // Output_reads_the_ids_of_the_rows_a_write_inserts_and_deletes.
        var doc = Procedure("""
            INSERT INTO yard.depot (depot_id, name) OUTPUT inserted.$node_id AS n VALUES (1, N'a');
            DELETE FROM yard.road OUTPUT deleted.$edge_id AS e, deleted.$from_id AS f;
            MERGE yard.depot AS t USING (VALUES (1)) AS s (k) ON t.depot_id = s.k
            WHEN MATCHED THEN DELETE WHEN NOT MATCHED THEN INSERT (depot_id, name) VALUES (s.k, N'b')
            OUTPUT inserted.$node_id AS n;
            """);

        Assert.Equal("text node", Typed(doc, "n"));
        Assert.Empty(Field(doc, "n").NullableBecause);
        Assert.Equal(("text edge", "text node"), (Typed(doc, "e", 1), Typed(doc, "f", 1)));
        Assert.Equal([IrNullRule.NullableColumn], Rules(Field(doc, "f", 1)));
        Assert.StartsWith("unknown", Typed(doc, "n", 2), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("INSERT INTO yard.road ($from_id, $to_id, miles) SELECT a.$node_id, b.$node_id, 1 FROM yard.depot AS a, yard.depot AS b")]
    [InlineData("INSERT INTO yard.road ($from_id, $to_id, miles) OUTPUT inserted.miles INTO yard.road ($from_id, miles) SELECT a.$node_id, a.$node_id, 1 FROM yard.depot AS a")]
    [InlineData("MERGE yard.road AS t USING yard.depot AS s ON 1 = 0 WHEN NOT MATCHED THEN INSERT ($from_id, $to_id) VALUES (s.$node_id, s.$node_id)")]
    public void A_write_that_lists_an_edge_s_ids_is_read_and_its_results_typed(string write)
    {
        // A pseudo column in a column list has no name of its own: it isn't checked for one named twice (264), and is no reason to stop.
        var doc = Procedure($"{write};\nSELECT 5 AS z;");

        Assert.Empty(doc.Unknowns);
        Assert.StartsWith("IrScalar { Kind = Number", Typed(doc, "z"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_graph_tables_star_stays_unknown()
    {
        // The server names the ids' columns with a suffix it chooses when it creates the table, which no source holds
        // (A_graph_pseudo_column_without_an_alias_is_named_after_a_column_the_server_names_when_it_creates_the_table).
        var doc = Procedure("SELECT * FROM yard.depot;");

        Assert.Contains(doc.Unknowns, u => u.Detail.Contains("is a graph table", StringComparison.Ordinal));
    }
}
