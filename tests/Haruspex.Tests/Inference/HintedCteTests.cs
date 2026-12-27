using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A table hint on a CTE's name reaches every table its query reads, those of the subqueries in its columns too, so what such a column holds is what it holds with the hint on the table.
/// What the server does is observed in the differential tests' <c>GuaranteeObservationTests</c> (<c>A_scan_hint_on_a_cte_s_name_reaches_a_lookup_in_its_columns</c>,
/// <c>Nolock_on_a_cte_s_name_reads_what_is_not_committed_in_its_columns</c>).
/// </summary>
public class HintedCteTests
{
    private const string Tables = """
        CREATE TABLE dbo.stock (id int NOT NULL PRIMARY KEY, code int NOT NULL CONSTRAINT uq_stock UNIQUE, qty int NOT NULL, INDEX ix_qty (qty) INCLUDE (code));
        GO
        CREATE TABLE dbo.pick (id int NOT NULL PRIMARY KEY, code int NOT NULL);
        GO
        CREATE VIEW dbo.looked AS SELECT p.id, (SELECT s.id, s.qty FROM dbo.stock AS s WHERE s.code = 7 FOR JSON PATH) AS j FROM dbo.pick AS p;
        GO
        CREATE FUNCTION dbo.look (@code int) RETURNS TABLE AS RETURN SELECT (SELECT p.id, p.code FROM dbo.pick AS p WHERE p.id = 1 FOR JSON PATH) AS j;
        GO
        """;

    /// <summary>A column of JSON that a lookup by a whole key gives, with <c>{h}</c> where the table's hint goes.</summary>
    private const string Look = "(SELECT s.id, s.qty FROM dbo.stock AS s{h} WHERE s.code = @code FOR JSON PATH)";

    private static string Column(string hint) => Look.Replace("{h}", hint.Length == 0 ? "" : $" WITH ({hint})", StringComparison.Ordinal);

    private static string On(string hint) => hint.Length == 0 ? "" : $" WITH ({hint})";

    /// <summary>The most items that each column of the last result has.</summary>
    private static int?[] Most(string body)
    {
        var document = InferProcedure.Infer("dbo.p", ("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE dbo.p @code int AS\n{body}"));
        var row = document.Types[((IrRef)((IrArray)Results(document)[^1].Type).Items).Name];
        return [.. row.Fields.Select(f => ((IrArray)((IrJsonText)f.Type).Content!).MaxItems)];
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("FORCESCAN", false)]
    [InlineData("NOLOCK", false)]
    [InlineData("READUNCOMMITTED", false)]
    [InlineData("FORCESCAN, NOLOCK", false)]
    [InlineData("INDEX(ix_qty)", false)]
    [InlineData("FORCESCAN, HOLDLOCK", true)]
    [InlineData("HOLDLOCK", true)]
    [InlineData("ROWLOCK", true)]
    [InlineData("UPDLOCK", true)]
    [InlineData("READPAST", true)]
    [InlineData("FORCESEEK", true)]
    public void A_column_of_a_cte_is_bounded_as_with_the_hint_on_the_table(string hint, bool bounded)
    {
        int?[] most = [bounded ? 1 : null];

        Assert.Equal(most, Most($"SELECT {Column(hint)} AS r;"));
        Assert.Equal(most, Most($"WITH c AS (SELECT {Column("")} AS r) SELECT c.r FROM c{On(hint)};"));
        Assert.Equal(most, Most($"WITH c AS (SELECT {Column("")} AS r FROM dbo.pick AS p) SELECT c.r FROM c{On(hint)};"));
        Assert.Equal(most, Most($"WITH b AS (SELECT {Column("")} AS r), c AS (SELECT b.r FROM b) SELECT c.r FROM c{On(hint)};"));
        Assert.Equal(most, Most($"WITH b AS (SELECT {Column("")} AS r), c AS (SELECT b.r FROM b{On(hint)}) SELECT c.r FROM c;"));
        Assert.Equal(most, Most($"WITH c AS (SELECT d.r FROM (SELECT {Column("")} AS r) AS d) SELECT c.r FROM c{On(hint)};"));
    }

    [Theory]
    [InlineData("SELECT v.j AS r FROM dbo.looked AS v")]
    [InlineData("SELECT f.j AS r FROM dbo.look(@code) AS f")]
    [InlineData("SELECT f.j AS r FROM dbo.pick AS p CROSS APPLY dbo.look(@code) AS f")]
    public void The_hint_reaches_a_view_or_a_function_that_the_cte_reads(string query)
    {
        Assert.Equal([1], Most($"{query};"));
        Assert.Equal([1], Most($"WITH c AS ({query}) SELECT c.r FROM c;"));
        Assert.Equal([null], Most($"WITH c AS ({query}) SELECT c.r FROM c WITH (FORCESCAN);"));
        Assert.Equal([null], Most($"WITH c AS ({query}) SELECT c.r FROM c WITH (NOLOCK);"));
    }

    /// <summary>Each source has what its own hint gives, whichever is read first: a reading made for one is no other's.</summary>
    [Theory]
    [InlineData("", "FORCESCAN", true, false)]
    [InlineData("FORCESCAN", "", false, true)]
    [InlineData("NOLOCK", "", false, true)]
    [InlineData("", "NOLOCK", true, false)]
    [InlineData("HOLDLOCK", "FORCESCAN", true, false)]
    [InlineData("FORCESCAN", "HOLDLOCK", false, true)]
    [InlineData("FORCESCAN", "NOLOCK", false, false)]
    [InlineData("NOLOCK", "FORCESCAN", false, false)]
    public void Two_reads_of_a_cte_each_have_their_own_hint_in_either_order(string first, string second, bool firstBounded, bool secondBounded)
    {
        int?[] most = [firstBounded ? 1 : null, secondBounded ? 1 : null];

        Assert.Equal(most, Most($"WITH c AS (SELECT {Column("")} AS r) SELECT x.r AS a, y.r AS b FROM c AS x{On(first)} CROSS JOIN c AS y{On(second)};"));
        Assert.Equal(most, Most($"WITH b AS (SELECT {Column("")} AS r), c AS (SELECT b.r FROM b) SELECT x.r AS a, y.r AS b FROM c AS x{On(first)} CROSS JOIN c AS y{On(second)};"));

        // The first by one CTE and the second by another that reads it, so that the inner one is asked for by both.
        Assert.Equal(most, Most($"WITH b AS (SELECT {Column("")} AS r), c AS (SELECT b.r FROM b) SELECT x.r AS a, y.r AS b FROM b AS x{On(first)} CROSS JOIN c AS y{On(second)};"));
        Assert.Equal(most, Most($"WITH b AS (SELECT {Column("")} AS r), c AS (SELECT b.r FROM b) SELECT x.r AS a, y.r AS b FROM c AS x{On(first)} CROSS JOIN b AS y{On(second)};"));
    }

    /// <summary>A hint on a CTE's name and one on the name of a CTE that it reads both reach what the inner one reads.</summary>
    [Theory]
    [InlineData("HOLDLOCK", "FORCESCAN", false)]
    [InlineData("FORCESCAN", "ROWLOCK", false)]
    [InlineData("NOLOCK", "READPAST", false)]
    [InlineData("READPAST", "ROWLOCK", true)]
    public void The_hints_of_two_names_one_inside_the_other_are_both_read(string inner, string outer, bool bounded) =>
        Assert.Equal([bounded ? 1 : null], Most($"WITH b AS (SELECT {Column("")} AS r), c AS (SELECT b.r FROM b{On(inner)}) SELECT c.r FROM c{On(outer)};"));

    [Fact]
    public void A_recursive_cte_is_read_by_its_hint_too()
    {
        var recursive = $"WITH c AS (SELECT {Column("")} AS r, 1 AS n UNION ALL SELECT c.r, c.n + 1 FROM c WHERE c.n < 3)";

        Assert.Equal([1], Most($"{recursive} SELECT c.r FROM c;"));
        Assert.Equal([null], Most($"{recursive} SELECT c.r FROM c WITH (FORCESCAN);"));
    }

    /// <summary>A lookup inside the CTE that the hint has scanned may repeat the row that reads it, as with the hint on the table.</summary>
    [Theory]
    [InlineData("FORCESCAN")]
    [InlineData("NOLOCK")]
    public void A_row_that_reads_a_hinted_cte_in_a_subquery_may_come_twice(string hint)
    {
        static IrCardinality Rows(string body) => Results(InferProcedure.Infer("dbo.p", ("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE dbo.p @code int AS\n{body}")))[^1].Cardinality;

        Assert.Equal(IrCardinality.AtMostOne, Rows("WITH c AS (SELECT (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @code) AS q) SELECT p.id, (SELECT c.q FROM c) AS q FROM dbo.pick AS p WHERE p.id = 1;"));
        Assert.Equal(IrCardinality.Many, Rows($"WITH c AS (SELECT (SELECT s.qty FROM dbo.stock AS s{On(hint)} WHERE s.code = @code) AS q) SELECT p.id, (SELECT c.q FROM c) AS q FROM dbo.pick AS p WHERE p.id = 1;"));
        Assert.Equal(IrCardinality.Many, Rows($"WITH c AS (SELECT (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @code) AS q) SELECT p.id, (SELECT c.q FROM c{On(hint)}) AS q FROM dbo.pick AS p WHERE p.id = 1;"));

        // In a test the CTE's own rows repeat nothing, but a lookup in what its column holds may.
        Assert.Equal(IrCardinality.AtMostOne, Rows("WITH c AS (SELECT (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @code) AS q) SELECT p.id FROM dbo.pick AS p WHERE p.id = 1 AND EXISTS (SELECT 1 FROM c WHERE c.q > 0);"));
        Assert.Equal(IrCardinality.Many, Rows($"WITH c AS (SELECT (SELECT s.qty FROM dbo.stock AS s{On(hint)} WHERE s.code = @code) AS q) SELECT p.id FROM dbo.pick AS p WHERE p.id = 1 AND EXISTS (SELECT 1 FROM c WHERE c.q > 0);"));
        Assert.Equal(IrCardinality.Many, Rows($"WITH c AS (SELECT (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @code) AS q) SELECT p.id FROM dbo.pick AS p WHERE p.id = 1 AND EXISTS (SELECT 1 FROM c{On(hint)} WHERE c.q > 0);"));
    }
}
