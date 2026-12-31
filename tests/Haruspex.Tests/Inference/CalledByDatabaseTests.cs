using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A scalar function called with its database's name before its schema, <c>far.dbo.f(p.code)</c>, claims no more than one called by its schema alone. haruspex can't tell which database
/// the name means, so it takes the call for one of a function it doesn't have. A column's method, <c>p.place.STNumPoints()</c>, is written alike and is none. What the server does is
/// observed in <c>GuaranteeObservationTests</c> and <c>ComputedAgainObservationTests</c>.
/// </summary>
public class CalledByDatabaseTests
{
    private const string Tables = """
        CREATE TABLE dbo.stock (id int NOT NULL PRIMARY KEY, code int NOT NULL CONSTRAINT uq_stock UNIQUE, qty int NOT NULL);
        CREATE TABLE dbo.pick (id int NOT NULL PRIMARY KEY, code int NOT NULL, doc xml NOT NULL, place geography NOT NULL, spot hierarchyid NOT NULL);
        """;

    private const string Lookup = "(@c int) RETURNS int AS BEGIN RETURN (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @c); END;";

    private static IrDocument Procedure(string body) => InferProcedure.Infer(
        "dbo.p",
        ("t.sql", Tables),
        ("f.sql", $"CREATE FUNCTION dbo.f {Lookup}"),
        ("v.sql", $"CREATE FUNCTION dbo.value {Lookup}"),
        ("through.sql", "CREATE FUNCTION dbo.through (@c int) RETURNS int AS BEGIN RETURN far.dbo.f(@c); END;"),
        ("twice.sql", "CREATE FUNCTION dbo.twice (@c int) RETURNS int AS BEGIN RETURN @c * 2; END;"),
        ("clr.sql", "CREATE FUNCTION dbo.clr (@c int) RETURNS int AS EXTERNAL NAME a.b.c;"),
        ("syn.sql", "CREATE SYNONYM dbo.named FOR far.dbo.f;"),
        ("p.sql", $"CREATE PROCEDURE dbo.p @id int, @x int AS {body}"));

    private static IrCardinality Rows(string body) => Assert.Single(Object(Procedure(body), "dbo.p").Results!).Cardinality;

    [Theory]
    [InlineData("dbo.f(p.code)")]
    [InlineData("here.dbo.f(p.code)")]
    [InlineData("far.dbo.f(p.code)")]
    [InlineData("[far].[dbo].[f](p.code)")]
    [InlineData("far.dbo.f(1)")]
    [InlineData("far.dbo.value(p.code)")]
    [InlineData("p.code.value(p.code)")]
    [InlineData("dbo.value(p.code)")]
    [InlineData("dbo.through(p.code)")]
    [InlineData("dbo.named(p.code)")]
    [InlineData("(SELECT MAX(s.id) FROM dbo.stock AS s WHERE far.dbo.f(p.code) = s.qty)")]
    [InlineData("(SELECT MAX(s.id) FROM dbo.stock AS s WHERE dbo.value(p.code) = s.qty)")]
    public void A_function_that_may_look_a_row_up_bounds_nothing_however_it_is_called(string call)
    {
        Assert.Equal(IrCardinality.Many, Rows($"SELECT p.id FROM dbo.pick AS p WHERE p.id = @id AND {call} > 0;"));
        Assert.Equal(IrCardinality.Many, Rows($"SELECT p.id, {call} AS q FROM dbo.pick AS p WHERE p.id = @id;"));
    }

    [Theory]
    [InlineData("p.doc.value('(/a)[1]', 'int')")]
    [InlineData("doc.value('(/a)[1]', 'int')")]
    [InlineData("p.place.STNumPoints()")]
    [InlineData("place.STNumPoints()")]
    [InlineData("p.spot.GetLevel()")]
    [InlineData("dbo.twice(p.code)")]
    [InlineData("(SELECT MAX(n.a.value('.', 'int')) FROM p.doc.nodes('/a') AS n (a))")]
    [InlineData("(SELECT TOP (1) p.place.STNumPoints() FROM (VALUES (1)) AS v (n))")]
    [InlineData("(SELECT MAX(d.doc.value('(/a)[1]', 'int')) FROM (SELECT q.doc FROM dbo.pick AS q WHERE q.id = 7) AS d)")]
    public void A_columns_method_and_a_function_that_reads_no_row_keep_the_bound(string call)
    {
        Assert.Equal(IrCardinality.AtMostOne, Rows($"SELECT p.id FROM dbo.pick AS p WHERE p.id = @id AND {call} > 0;"));
        Assert.Equal(IrCardinality.AtMostOne, Rows($"SELECT p.id, {call} AS q FROM dbo.pick AS p WHERE p.id = @id;"));
    }

    [Theory]
    [InlineData("d.doc.value('(/a)[1]', 'int')")]
    [InlineData("d.place.STNumPoints()")]
    public void A_method_of_a_derived_tables_column_keeps_the_bound(string call) =>
        Assert.Equal(IrCardinality.AtMostOne, Rows($"SELECT d.id, {call} AS q FROM (SELECT p.id, p.doc, p.place FROM dbo.pick AS p WHERE p.id = @id) AS d;"));

    /// <summary>It may be a CLR aggregate, whose one row is there though the filter keeps none.</summary>
    [Theory]
    [InlineData("SELECT @x AS x, {0} AS n FROM dbo.pick AS p WHERE @x IS NOT NULL;")]
    [InlineData("SELECT @x AS x FROM dbo.pick AS p WHERE @x IS NOT NULL ORDER BY {0};")]
    public void A_filter_proves_nothing_beside_a_function_that_may_be_an_aggregate(string query)
    {
        foreach (var call in new[] { "dbo.gone(p.id)", "far.dbo.gone(p.id)", "far.dbo.twice(p.id)" })
            Assert.True(Field(Procedure(query.Replace("{0}", call, StringComparison.Ordinal)), "x").Nullable, call);
        foreach (var call in new[] { "dbo.twice(p.id)", "p.place.STNumPoints()", "p.doc.value('(/a)[1]', 'int')" })
            Assert.False(Field(Procedure(query.Replace("{0}", call, StringComparison.Ordinal)), "x").Nullable, call);
    }

    /// <summary>It may be a CLR function marked deterministic, which the server runs again after the filter.</summary>
    [Fact]
    public void A_filter_proves_nothing_of_a_value_that_a_function_not_in_the_source_computes()
    {
        const string query = "SELECT d.v FROM (SELECT CASE WHEN {0} = 1 THEN 1 END AS v FROM dbo.pick AS p) AS d WHERE d.v IS NOT NULL;";
        foreach (var call in new[] { "dbo.clr(p.id)", "far.dbo.clr(p.id)", "far.dbo.gone(p.id)", "dbo.gone(p.id)", "dbo.named(p.id)", "(SELECT far.dbo.gone(p.id))" })
        {
            var field = Field(Procedure(query.Replace("{0}", call, StringComparison.Ordinal)), "v");
            Assert.True(field.NullableBecause.Any(r => r.Rule == IrNullRule.ComputedAgain), call);
        }

        foreach (var call in new[] { "dbo.twice(p.id)", "p.place.STNumPoints()", "p.doc.value('(/a)[1]', 'int')", "(SELECT p.place.STNumPoints())", "(SELECT MAX(q.spot.GetLevel()) FROM dbo.pick AS q)" })
            Assert.False(Field(Procedure(query.Replace("{0}", call, StringComparison.Ordinal)), "v").Nullable, call);
    }

    /// <summary>A function is told from a method by its column wherever the call is, and not by its name, which a function of any schema may have.</summary>
    [Theory]
    [InlineData("(SELECT CASE WHEN {0} = 1 THEN 1 END)")]
    [InlineData("(SELECT MAX(CASE WHEN {0} = 1 THEN 1 END) FROM (VALUES (1)) AS n (n))")]
    [InlineData("(SELECT d.r FROM (SELECT CASE WHEN {0} = 1 THEN 1 END AS r) AS d)")]
    [InlineData("(SELECT (SELECT CASE WHEN {0} = 1 THEN 1 END))")]
    [InlineData("CASE WHEN EXISTS (SELECT 1 FROM dbo.stock AS s WHERE s.id = {0}) THEN 1 END")]
    public void A_function_named_as_a_method_is_taken_for_none_inside_a_subquery(string within)
    {
        string Filtered(string call) => $"SELECT x.v FROM (SELECT {within.Replace("{0}", call, StringComparison.Ordinal)} AS v FROM dbo.pick AS p) AS x WHERE x.v IS NOT NULL;";
        foreach (var call in new[] { "rep.query(p.id)", "far.rep.query(p.id)", "rep.STNumPoints()", "far.rep.STNumPoints()", "p.id.query('a')" })
            Assert.True(Field(Procedure(Filtered(call)), "v").NullableBecause.Any(r => r.Rule == IrNullRule.ComputedAgain), call);
        foreach (var call in new[] { "p.place.STNumPoints()", "place.STNumPoints()", "p.doc.value('(/a)[1]', 'int')" })
            Assert.False(Field(Procedure(Filtered(call)), "v").Nullable, call);
    }

    /// <summary>A call in the query under an <c>UNPIVOT</c> is told from a method's as one beside it is.</summary>
    [Theory]
    [InlineData("rep.query(p.id)", true)]
    [InlineData("p.place.STNumPoints()", false)]
    public void A_call_in_a_query_that_is_unpivoted_is_a_methods_where_its_column_has_one(string call, bool again)
    {
        var doc = Procedure($"""
            SELECT x.v FROM (SELECT (SELECT CASE WHEN MAX(u.r) = 1 THEN 1 END FROM (SELECT {call} AS a, 1 AS b) AS d UNPIVOT (r FOR n IN (a, b)) AS u) AS v FROM dbo.pick AS p) AS x WHERE x.v IS NOT NULL;
            """);

        Assert.Equal(again, Field(doc, "v").NullableBecause.Any(r => r.Rule == IrNullRule.ComputedAgain));
        Assert.Equal(again, Field(doc, "v").Nullable);
    }

    [Theory]
    [InlineData("rep.query(id)", true)]
    [InlineData("far.rep.query(id)", true)]
    [InlineData("rep.STNumPoints()", true)]
    [InlineData("place.STNumPoints()", false)]
    [InlineData("doc.value('(/a)[1]', 'int')", false)]
    public void A_function_named_as_a_method_is_taken_for_none_in_a_computed_column(string call, bool again)
    {
        var doc = InferProcedure.Infer(
            "dbo.p",
            ("t.sql", $"CREATE TABLE dbo.dial (id int NOT NULL PRIMARY KEY, doc xml NOT NULL, place geography NOT NULL, c AS CASE WHEN {call} = 1 THEN 1 END);"),
            ("p.sql", "CREATE PROCEDURE dbo.p AS SELECT x.c FROM (SELECT d.c FROM dbo.dial AS d) AS x WHERE x.c IS NOT NULL;"));

        Assert.Equal(again, Field(doc, "c").Nullable);
    }

    /// <summary>A guard whose query may be of an aggregate finds its one row though there is none in the table.</summary>
    [Theory]
    [InlineData("i.id", false)]
    [InlineData("i.place.STNumPoints()", false)]
    [InlineData("place.STNumPoints()", false)]
    [InlineData("rep.value(i.id)", true)]
    [InlineData("far.rep.value(i.id)", true)]
    [InlineData("rep.STNumPoints()", true)]
    public void A_guard_that_may_read_an_aggregate_holds_no_row(string selected, bool nullable)
    {
        var doc = Procedure($"""
            SET TRANSACTION ISOLATION LEVEL READ COMMITTED; SET XACT_ABORT ON; BEGIN TRAN;
            IF NOT EXISTS (SELECT {selected} FROM dbo.pick AS i WITH (UPDLOCK, HOLDLOCK) WHERE i.id = @id) RETURN;
            SELECT (SELECT i.code FROM dbo.pick AS i WHERE i.id = @id) AS v;
            COMMIT;
            """);

        Assert.Equal(nullable, Field(doc, "v").Nullable);
    }
}
