using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// How many rows a query over a CTE returns. SQL Server reads a CTE as its query put in place, so it has the rows of the same query as a derived table
/// (observed: <c>A_cte_has_as_many_rows_as_its_query</c>).
/// </summary>
public partial class RefinementTests
{
    private const string OneOf = "SELECT t.id, t.n FROM dbo.t AS t WHERE t.id = @x";

    /// <summary>What a body begins with to hold the row that <see cref="OneOf"/> reads.</summary>
    private const string RowHeld = """
        SET XACT_ABORT ON; SET TRANSACTION ISOLATION LEVEL READ COMMITTED; BEGIN TRANSACTION;
        IF NOT EXISTS (SELECT 1 FROM dbo.t WITH (HOLDLOCK) WHERE id = @x) THROW 50000, 'none', 1;
        """;

    /// <summary>The ways of reading a query, each with the CTE or the derived table for <c>{r}</c>, and how many rows it gives of a query that is one, at most one or many.</summary>
    private static readonly (string Reader, Func<IrCardinality, IrCardinality> Gives)[] ReadersOfOne =
    [
        ("SELECT r.n FROM {r} AS r;", q => q),
        ("SELECT r.n FROM {r} AS r WHERE r.n > 0;", Fewer),
        ("SELECT TOP (1) r.n FROM {r} AS r;", q => q == IrCardinality.Many ? IrCardinality.AtMostOne : q),
        ("SELECT r.n FROM {r} AS r CROSS JOIN {r} AS s;", q => q),
        ("SELECT r.n FROM {r} AS r FULL JOIN {r} AS s ON s.n = r.n;", _ => IrCardinality.Many),
        ("SELECT r.n FROM {r} AS r JOIN {r} AS s ON s.n = r.n;", Fewer),
        ("SELECT r.n FROM {r} AS r LEFT JOIN {r} AS s ON s.n = r.n;", Fewer),
        ("SELECT r.n FROM {r} AS r INTERSECT SELECT u.id FROM dbo.u AS u;", Fewer),
        ("SELECT r.n FROM {r} AS r EXCEPT SELECT u.id FROM dbo.u AS u;", Fewer),
        ("SELECT r.n FROM {r} AS r CROSS JOIN dbo.u AS u;", _ => IrCardinality.Many),
        ("SELECT COUNT(*) AS n FROM {r} AS r;", _ => IrCardinality.One),
    ];

    private static IrCardinality Fewer(IrCardinality query) => query == IrCardinality.One ? IrCardinality.AtMostOne : query;

    [Theory]
    [InlineData("SELECT COUNT(*) AS n FROM dbo.t AS t", IrCardinality.One)]
    [InlineData("SELECT 1 AS n", IrCardinality.One)]
    [InlineData("SELECT 1 AS n WHERE @x = 1", IrCardinality.AtMostOne)]
    [InlineData("SELECT t.n FROM dbo.t AS t WHERE t.id = @x", IrCardinality.AtMostOne)]
    [InlineData("SELECT TOP (1) t.n FROM dbo.t AS t ORDER BY t.id", IrCardinality.AtMostOne)]
    [InlineData("SELECT t.n FROM dbo.t AS t WHERE t.id = @x INTERSECT SELECT u.id FROM dbo.u AS u", IrCardinality.AtMostOne)]
    [InlineData("SELECT t.n FROM dbo.t AS t WITH (NOLOCK) WHERE t.id = @x", IrCardinality.Many)]
    [InlineData("SELECT t.n FROM dbo.u AS u JOIN dbo.t AS t ON t.id = u.t_id WHERE u.id = @x", IrCardinality.Many)]
    [InlineData("SELECT t.n FROM dbo.t AS t", IrCardinality.Many)]
    public void A_cte_has_as_many_rows_as_its_query(string query, IrCardinality rows) => Assert.All(ReadersOfOne, reader =>
    {
        var expected = reader.Gives(rows);
        string Reads(string relation) => reader.Reader.Replace("{r}", relation, StringComparison.Ordinal);

        Assert.Equal(expected, Rows($"WITH c AS ({query}) {Reads("c")}", "@x int"));
        Assert.Equal(expected, Rows($"WITH b AS ({query}), c AS (SELECT b.n FROM b) {Reads("c")}", "@x int"));
        Assert.Equal(expected, Rows($"WITH c AS ({query}) {Reads("(SELECT c.n FROM c)")}", "@x int"));
        Assert.Equal(expected, Rows(Reads($"({query})"), "@x int"));
    });

    [Fact]
    public void A_recursive_cte_has_any_number_of_rows()
    {
        const string counted = "WITH c AS (SELECT 1 AS n UNION ALL SELECT c.n + 1 FROM c WHERE c.n < 5)";

        Assert.Equal(IrCardinality.Many, Rows($"{counted} SELECT c.n FROM c;"));
        Assert.Equal(IrCardinality.One, Rows($"{counted} SELECT MAX(c.n) AS n FROM c;"));
        Assert.Equal(IrCardinality.One, Rows($"{counted}, m AS (SELECT MAX(c.n) AS n FROM c) SELECT m.n FROM m;"));
    }

    [Theory]

    // Hints that scan, or read what isn't committed: the lookup's key bounds nothing. The server was seen to ignore an INDEX there, which is read as on the table and claims less.
    [InlineData("NOLOCK", IrCardinality.Many)]
    [InlineData("READUNCOMMITTED", IrCardinality.Many)]
    [InlineData("FORCESCAN", IrCardinality.Many)]
    [InlineData("INDEX(1)", IrCardinality.Many)]
    [InlineData("HOLDLOCK", IrCardinality.AtMostOne)]
    [InlineData("ROWLOCK", IrCardinality.AtMostOne)]
    [InlineData("UPDLOCK", IrCardinality.AtMostOne)]
    [InlineData("READPAST", IrCardinality.AtMostOne)]
    [InlineData("FORCESEEK", IrCardinality.AtMostOne)]
    public void A_hint_on_a_cte_s_name_counts_for_the_tables_it_reads(string hint, IrCardinality lookup)
    {
        Assert.Equal(lookup, Rows($"WITH c AS ({OneOf}) SELECT c.n FROM c WITH ({hint});", "@x int"));
        Assert.Equal(IrCardinality.One, Rows($"WITH c AS (SELECT COUNT(*) AS n FROM dbo.t AS t) SELECT c.n FROM c WITH ({hint});"));
    }

    /// <summary>
    /// The row a guard holds is still there for a read of it, but not for one that skips locked rows, reads what isn't committed or scans, and a hint on the CTE's name reaches the
    /// table (observed: <c>A_read_with_readpast_skips_the_row_a_guard_holds_where_another_session_has_it_locked</c>).
    /// </summary>
    [Theory]
    [InlineData("", IrCardinality.One, false)]
    [InlineData("WITH (READPAST)", IrCardinality.AtMostOne, true)]
    [InlineData("WITH (ROWLOCK, READPAST)", IrCardinality.AtMostOne, true)]
    [InlineData("WITH (READCOMMITTEDLOCK)", IrCardinality.AtMostOne, true)]
    [InlineData("WITH (NOLOCK)", IrCardinality.Many, true)]
    [InlineData("WITH (FORCESCAN)", IrCardinality.Many, true)]
    public void A_hint_on_a_cte_s_name_may_miss_the_row_a_guard_holds(string hint, IrCardinality rows, bool nullable)
    {
        Assert.All(
            (string[])[$"WITH c AS ({OneOf}) SELECT c.n FROM c {hint}", $"WITH b AS ({OneOf}), c AS (SELECT b.n FROM b) SELECT c.n FROM c {hint}", $"WITH b AS ({OneOf}), c AS (SELECT b.n FROM b {hint}) SELECT c.n FROM c", $"WITH c AS (SELECT d.n FROM ({OneOf}) AS d) SELECT c.n FROM c {hint}"],
            query => Assert.Equal(rows, Results(Procedure($"{RowHeld}\n{query}; COMMIT;", "@x int"))[^1].Cardinality));

        // An APPLY of the CTE leaves the outer row alone where the CTE has none.
        var applied = Field(Procedure($"{RowHeld}\nWITH c AS (SELECT t.id FROM dbo.t AS t WHERE t.id = @x) SELECT c.id FROM dbo.u AS u OUTER APPLY c {hint}; COMMIT;", "@x int"), "id");
        Assert.Equal(nullable, applied.NullableBecause.Count > 0);

        // So where the CTE's row may also come twice, for a subquery of its own that looks a row up.
        var twice = Field(Procedure($"{RowHeld}\nWITH c AS (SELECT t.id, (SELECT s.note FROM dbo.u AS s WHERE s.id = t.n) AS note FROM dbo.t AS t WHERE t.id = @x) SELECT c.id FROM dbo.u AS u OUTER APPLY c {hint}; COMMIT;", "@x int"), "id");
        Assert.Equal(nullable, twice.NullableBecause.Count > 0);

        // An aggregate is one row whatever the guard found, over the guard's row too.
        Assert.Equal(IrCardinality.One, Results(Procedure($"{RowHeld}\nWITH b AS ({OneOf}), c AS (SELECT COUNT(*) AS n FROM b) SELECT c.n FROM c {hint}; COMMIT;", "@x int"))[^1].Cardinality);
    }

    /// <summary>The hint reaches what the CTE's own columns read too, however deep: there the row the guard holds may be missed as well.</summary>
    [Theory]
    [InlineData("SELECT (SELECT t.id FROM dbo.t AS t WHERE t.id = @x) AS r")]
    [InlineData("SELECT ISNULL((SELECT t.id FROM dbo.t AS t WHERE t.id = @x), NULL) AS r")]
    [InlineData("SELECT (SELECT t.id FROM dbo.t AS t WHERE t.id = @x) AS r FROM dbo.u AS u")]
    [InlineData("SELECT (SELECT t.id FROM dbo.t AS t WHERE t.id = @x FOR JSON PATH) AS r")]
    [InlineData("SELECT x.id AS r FROM dbo.u AS u OUTER APPLY (SELECT t.id FROM dbo.t AS t WHERE t.id = @x) AS x")]
    public void A_hint_on_a_cte_s_name_may_miss_a_guard_s_row_that_its_columns_read(string query)
    {
        static bool Nullable(string text) => Field(Procedure($"{RowHeld}\n{text}; COMMIT;", "@x int"), "r").NullableBecause.Count > 0;

        foreach (var (hint, nullable) in new[] { ("", false), ("WITH (READPAST)", true), ("WITH (UPDLOCK, READPAST)", true) })
        {
            Assert.Equal(nullable, Nullable($"WITH c AS ({query}) SELECT c.r FROM c {hint}"));
            Assert.Equal(nullable, Nullable($"WITH b AS ({query}), c AS (SELECT b.r FROM b) SELECT c.r FROM c {hint}"));
            Assert.Equal(nullable, Nullable($"WITH b AS ({query}), c AS (SELECT b.r FROM b {hint}) SELECT c.r FROM c"));
            Assert.Equal(nullable, Nullable($"WITH c AS (SELECT d.r FROM ({query}) AS d) SELECT c.r FROM c {hint}"));
            Assert.Equal(nullable, Nullable($"WITH c AS ({query}) SELECT d.r FROM (SELECT c.r FROM c {hint}) AS d"));

            // Read beside itself without the hint, it still has the row there.
            Assert.False(Nullable($"WITH c AS ({query}) SELECT c.r FROM c CROSS JOIN c AS d {hint}"));
        }
    }

    /// <summary>A recursive CTE's anchor reads the guard's row too, and the members after it pass it on.</summary>
    [Theory]
    [InlineData("", false)]
    [InlineData("WITH (READPAST)", true)]
    public void A_hint_on_a_recursive_cte_s_name_may_miss_a_guard_s_row_that_its_anchor_reads(string hint, bool nullable) =>
        Assert.Equal(nullable, Field(Procedure($"{RowHeld}\nWITH c AS (SELECT (SELECT t.id FROM dbo.t AS t WHERE t.id = @x) AS r, 1 AS n UNION ALL SELECT c.r, c.n + 1 FROM c WHERE c.n < 3) SELECT c.r FROM c {hint}; COMMIT;", "@x int"), "r").NullableBecause.Count > 0);

    [Fact]
    public void What_reads_a_cte_of_one_row_knows_it()
    {
        // A scalar subquery, an assignment and an OUTER APPLY of a row that is always there are never null for want of one.
        Assert.Empty(Field(Procedure("WITH c AS (SELECT COUNT_BIG(*) AS n FROM dbo.t AS t) SELECT (SELECT c.n FROM c) AS v;"), "v").NullableBecause);
        Assert.Empty(Field(Procedure("DECLARE @v int; WITH c AS (SELECT 1 AS n) SELECT @v = c.n FROM c; SELECT @v AS v;"), "v").NullableBecause);
        Assert.Empty(Field(Procedure("WITH c AS (SELECT 1 AS n) SELECT c.n AS v FROM dbo.u AS u OUTER APPLY c;"), "v").NullableBecause);

        // One of at most one row may still give none.
        Assert.NotEmpty(Field(Procedure($"WITH c AS (SELECT t.id FROM dbo.t AS t WHERE t.id = @x) SELECT (SELECT c.id FROM c) AS v;", "@x int"), "v").NullableBecause);
    }

    [Theory]
    [InlineData("CREATE VIEW dbo.r AS WITH c AS (SELECT COUNT(*) AS n FROM dbo.t AS t) SELECT c.n FROM c;", "dbo.r", IrCardinality.One)]
    [InlineData("CREATE FUNCTION dbo.r (@i int) RETURNS TABLE AS RETURN WITH c AS (SELECT t.n FROM dbo.t AS t WHERE t.id = @i) SELECT c.n FROM c;", "dbo.r(@x)", IrCardinality.AtMostOne)]
    [InlineData("CREATE FUNCTION dbo.r (@i int) RETURNS TABLE AS RETURN WITH c AS (SELECT t.n FROM dbo.t AS t) SELECT c.n FROM c;", "dbo.r(@x)", IrCardinality.Many)]
    public void A_view_or_an_inline_function_passes_on_its_cte_s_rows(string create, string name, IrCardinality rows) =>
        Assert.Equal(rows, Results(InferProcedure.Infer("dbo.p", ("t.sql", "CREATE TABLE dbo.t (id int NOT NULL PRIMARY KEY, n int NOT NULL);"), ("r.sql", create), ("p.sql", $"CREATE PROCEDURE dbo.p @x int AS SELECT r.n FROM {name} AS r;")))[^1].Cardinality);

    [Fact]
    public void A_view_or_an_inline_function_with_a_cte_repeats_a_row_it_is_applied_to_as_one_with_a_derived_table_does()
    {
        const string looked = "SELECT t.n FROM dbo.t AS t WHERE t.id = @i";
        static IrCardinality Applied(string query) => Results(InferProcedure.Infer("dbo.p",
            ("t.sql", "CREATE TABLE dbo.t (id int NOT NULL PRIMARY KEY, n int NOT NULL);"),
            ("r.sql", $"CREATE FUNCTION dbo.r (@i int) RETURNS TABLE AS RETURN {query};"),
            ("p.sql", "CREATE PROCEDURE dbo.p @x int AS SELECT r.n FROM dbo.t AS o OUTER APPLY dbo.r(o.n) AS r WHERE o.id = @x;")))[^1].Cardinality;

        Assert.Equal(IrCardinality.Many, Applied($"SELECT d.n FROM ({looked}) AS d"));
        Assert.Equal(IrCardinality.Many, Applied($"WITH c AS ({looked}) SELECT c.n FROM c"));
    }
}
