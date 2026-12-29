using Haruspex.Diagnostics;
using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>
/// What a key bounds over a table that has a columnstore index or that an indexed view reads, which the server may scan for a key compared with a variable
/// (docs/decisions/0242-a-scan-can-repeat-or-miss-a-row.md). What the server does is observed in <c>GuaranteeObservationTests</c>.
/// </summary>
public class KeyScanTests
{
    private const string Columnstore = "CREATE NONCLUSTERED COLUMNSTORE INDEX cs ON dbo.stock (id);";
    private const string IndexedView = "CREATE VIEW dbo.stocked WITH SCHEMABINDING AS SELECT s.id, s.code, s.qty FROM dbo.stock AS s;\nGO\nCREATE UNIQUE CLUSTERED INDEX ix_stocked ON dbo.stocked (qty, code);";
    private const string Joined = "CREATE VIEW dbo.paired WITH SCHEMABINDING AS SELECT s.id, s.code, s.qty, p.name FROM dbo.stock AS s JOIN dbo.pair AS p ON p.id = s.kind;\nGO\nCREATE UNIQUE CLUSTERED INDEX ix_paired ON dbo.paired (qty, code);";
    private const string JoinedAndColumnstore = Joined + "\nGO\n" + Columnstore;
    private const string Unread = "CREATE UNIQUE CLUSTERED INDEX ix_unread ON dbo.unread (qty, code);";

    private static string Tables(string index, string column = "") => $"""
        CREATE TABLE dbo.stock (id int NOT NULL PRIMARY KEY, code int NOT NULL CONSTRAINT uq_stock UNIQUE, kind int NOT NULL, qty int NOT NULL{column});
        CREATE TABLE dbo.link (id int NOT NULL PRIMARY KEY, ref int NOT NULL);
        CREATE TABLE dbo.pair (id int NOT NULL PRIMARY KEY, name int NOT NULL);
        GO
        CREATE FUNCTION dbo.qty_of (@c int) RETURNS int AS BEGIN RETURN (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @c); END;
        GO
        CREATE FUNCTION dbo.count_links (@c int) RETURNS int AS BEGIN RETURN (SELECT COUNT(*) FROM dbo.link AS l WHERE l.ref = @c); END;
        GO
        CREATE FUNCTION dbo.next_of (@c int) RETURNS int AS BEGIN RETURN @c + 1; END;
        GO
        CREATE FUNCTION dbo.one (@c int) RETURNS TABLE AS RETURN SELECT s.id, s.qty FROM dbo.stock AS s WHERE s.code = @c;
        GO
        CREATE FUNCTION dbo.one_counted (@c int) RETURNS TABLE AS RETURN SELECT s.id, s.qty, (SELECT COUNT(*) FROM dbo.link) AS n FROM dbo.stock AS s WHERE s.code = @c;
        GO
        CREATE VIEW dbo.every AS SELECT s.id, s.code, s.qty FROM dbo.stock AS s;
        GO
        CREATE VIEW dbo.counted AS SELECT s.id, s.code, s.qty, (SELECT COUNT(*) FROM dbo.link) AS n FROM dbo.stock AS s;
        GO
        CREATE SYNONYM dbo.same FOR dbo.stock;
        GO
        CREATE FUNCTION dbo.sees (@i int) RETURNS TABLE WITH SCHEMABINDING AS RETURN SELECT 1 AS ok FROM dbo.link AS l WHERE l.id = @i;
        GO
        {index}
        """;

    private static IrResult Last(string tables, string body) =>
        (InferProcedure.Infer("dbo.p", [("tables.sql", tables), ("p.sql", $"CREATE PROCEDURE dbo.p @id int AS BEGIN {body} END")]).Objects[0].Results ?? throw new InvalidOperationException("Unknown results."))[^1];

    private static IrCardinality Rows(string index, string body)
    {
        var rows = Last(Tables(index), body).Cardinality;
        AssumedScans.ComesBack(rows, ("tables.sql", Tables(index)), ("p.sql", $"CREATE PROCEDURE dbo.p @id int AS BEGIN {body} END"));
        return rows;
    }

    /// <summary>The kinds that leave the clustered key a claim, and those that don't: a view that joins the table to another, or that may.</summary>
    private static readonly string[] Alone = [Columnstore, IndexedView];
    private static readonly string[] Paired = [Joined, JoinedAndColumnstore, Unread];
    private static readonly string[] Kinds = [.. Alone, .. Paired];

    /// <summary>The body's rows over each kind of table, and over one with neither index.</summary>
    private static void Are(IrCardinality over, IrCardinality ordinary, string body)
    {
        Assert.Equal(ordinary, Rows("", body));
        Assert.All(Kinds, index => Assert.Equal(over, Rows(index, body)));
    }

    [Theory]
    [InlineData("SELECT s.id, s.qty FROM dbo.stock AS s WHERE s.code = @id;")]
    [InlineData("SELECT * FROM dbo.stock AS s WHERE s.code = 7;")]
    [InlineData("SELECT DISTINCT s.id, ISNULL(s.qty, 0) + 1 AS more FROM dbo.stock AS s WHERE s.code = @id AND (s.qty > 0 OR s.kind IN (1, 2)) ORDER BY s.qty;")]
    [InlineData("SELECT s.id, MAX(s.qty) AS qty FROM dbo.stock AS s WHERE s.code = @id GROUP BY s.id HAVING MAX(s.qty) > 0;")]
    [InlineData("SELECT TOP (5) s.id FROM dbo.stock AS s WHERE s.code = @id ORDER BY s.qty OPTION (RECOMPILE);")]
    [InlineData("SELECT s.id, s.qty FROM dbo.stock AS s WHERE s.code = @id FOR JSON PATH;")]
    [InlineData("(SELECT s.id, s.qty FROM dbo.stock AS s WHERE s.code = @id);")]
    [InlineData("SELECT e.qty FROM dbo.every AS e WHERE e.code = @id;")]
    [InlineData("SELECT d.qty FROM (SELECT e.qty FROM dbo.every AS e WHERE e.code = @id) AS d;")]
    [InlineData("SELECT s.qty FROM dbo.same AS s WHERE s.code = @id;")]
    [InlineData("SELECT o.qty FROM dbo.one(@id) AS o;")]
    [InlineData("SELECT d.qty FROM (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @id) AS d WHERE d.qty > 0;")]
    [InlineData("WITH c AS (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @id) SELECT c.qty FROM c;")]
    [InlineData("WITH b AS (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @id), c AS (SELECT b.qty FROM b) SELECT c.qty FROM c WHERE c.qty > 0;")]
    public void A_plain_lookup_keeps_its_bound(string body) => Are(IrCardinality.AtMostOne, IrCardinality.AtMostOne, body);

    [Theory]

    // A subquery of any kind, though it reads no table.
    [InlineData("SELECT s.id, (SELECT COUNT(*) FROM dbo.link) AS n FROM dbo.stock AS s WHERE s.code = @id;")]
    [InlineData("SELECT s.id, (SELECT 1) AS n FROM dbo.stock AS s WHERE s.code = @id;")]
    [InlineData("SELECT s.id FROM dbo.stock AS s WHERE s.code = @id AND EXISTS (SELECT 1 FROM dbo.link AS l WHERE l.ref = s.code);")]
    [InlineData("SELECT s.id FROM dbo.stock AS s WHERE s.code = @id AND s.qty IN (SELECT l.ref FROM dbo.link AS l);")]

    // Another source.
    [InlineData("SELECT s.id FROM dbo.stock AS s CROSS JOIN dbo.link AS l WHERE s.code = @id AND l.id = 1;")]
    [InlineData("SELECT l.id, s.qty FROM dbo.link AS l LEFT JOIN dbo.stock AS s ON s.code = @id WHERE l.id = 1;")]
    [InlineData("SELECT l.id, x.qty FROM dbo.link AS l OUTER APPLY (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @id) AS x WHERE l.id = 1;")]
    [InlineData("SELECT s.id FROM dbo.stock AS s, (VALUES (1)) AS v (n) WHERE s.code = @id;")]

    // A window, a function of the project's, and a clause the list doesn't have.
    [InlineData("SELECT s.id, COUNT(*) OVER () AS n FROM dbo.stock AS s WHERE s.code = @id;")]
    [InlineData("SELECT s.id, dbo.next_of(s.code) AS n FROM dbo.stock AS s WHERE s.code = @id;")]
    [InlineData("SELECT TOP (50) PERCENT s.id FROM dbo.stock AS s WHERE s.code = @id;")]
    [InlineData("SELECT TOP (5) WITH TIES s.id FROM dbo.stock AS s WHERE s.code = @id ORDER BY s.qty;")]
    [InlineData("SELECT s.id FROM dbo.stock AS s WITH (UPDLOCK) WHERE s.code = @id;")]

    // The same inside a name, and a plain name in a query that isn't.
    [InlineData("SELECT c.id FROM dbo.counted AS c WHERE c.code = @id;")]
    [InlineData("SELECT o.id FROM dbo.one_counted(@id) AS o;")]
    [InlineData("SELECT d.id FROM (SELECT s.id, (SELECT 1) AS n FROM dbo.stock AS s WHERE s.code = @id) AS d;")]
    [InlineData("SELECT e.id, (SELECT 1) AS n FROM dbo.every AS e WHERE e.code = @id;")]
    [InlineData("SELECT o.id FROM dbo.one(@id) AS o CROSS JOIN dbo.link AS l WHERE l.id = 1;")]
    [InlineData("WITH c AS (SELECT s.id, (SELECT 1) AS n FROM dbo.stock AS s WHERE s.code = @id) SELECT c.id FROM c;")]
    [InlineData("WITH c AS (SELECT s.id FROM dbo.stock AS s WHERE s.code = @id) SELECT c.id, (SELECT 1) AS n FROM c;")]
    [InlineData("WITH c AS (SELECT s.id FROM dbo.stock AS s WHERE s.code = @id) SELECT c.id FROM c CROSS JOIN c AS d;")]
    [InlineData("WITH c AS (SELECT s.id FROM dbo.stock AS s WHERE s.code = @id) SELECT c.id FROM c WITH (UPDLOCK);")]
    public void A_lookup_in_a_query_that_is_more_than_plain_bounds_nothing(string body) => Are(IrCardinality.Many, IrCardinality.AtMostOne, body);

    [Theory]
    [InlineData("SELECT l.id, (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @id) AS qty FROM dbo.link AS l WITH (HOLDLOCK) WHERE l.id = 1;")]
    [InlineData("SELECT l.id FROM dbo.link AS l WITH (HOLDLOCK) WHERE l.id = 1 AND (SELECT s.qty FROM dbo.stock AS s WHERE s.code = 7) > 0;")]
    [InlineData("SELECT l.id, dbo.qty_of(@id) AS qty FROM dbo.link AS l WITH (HOLDLOCK) WHERE l.id = 1;")]
    [InlineData("SELECT l.id, (SELECT o.qty FROM dbo.one(@id) AS o) AS qty FROM dbo.link AS l WITH (HOLDLOCK) WHERE l.id = 1;")]
    [InlineData("SELECT l.id, (SELECT e.qty FROM dbo.every AS e WHERE e.code = @id) AS qty FROM dbo.link AS l WITH (HOLDLOCK) WHERE l.id = 1;")]
    [InlineData("SELECT l.id, (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @id AND s.id > @id) AS qty FROM dbo.link AS l WITH (HOLDLOCK) WHERE l.id = 1;")]

    // The clustered key named, but not sought: by a list, by a value that converts it, and in an ON that keeps the rows it doesn't match.
    [InlineData("SELECT l.id, (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @id AND s.id IN (1, 2)) AS qty FROM dbo.link AS l WITH (HOLDLOCK) WHERE l.id = 1;")]
    [InlineData("DECLARE @f float = 1; SELECT l.id, (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @id AND s.id = @f) AS qty FROM dbo.link AS l WITH (HOLDLOCK) WHERE l.id = 1;")]
    [InlineData("SELECT l.id, (SELECT s.qty FROM dbo.stock AS s LEFT JOIN dbo.link AS k ON s.id = 1 AND k.id = 1 WHERE s.code = @id) AS qty FROM dbo.link AS l WITH (HOLDLOCK) WHERE l.id = 1;")]
    public void A_nested_lookup_by_a_variable_bounds_nothing_of_the_outer_query(string body) => Are(IrCardinality.Many, IrCardinality.AtMostOne, body);

    [Theory]
    [InlineData("SELECT l.id, (SELECT TOP (1) s.qty FROM dbo.stock AS s WHERE s.code = @id) AS qty FROM dbo.link AS l WITH (HOLDLOCK) WHERE l.id = 1;")]
    [InlineData("SELECT l.id, (SELECT s.qty FROM dbo.stock AS s WITH (HOLDLOCK) WHERE s.code = @id) AS qty FROM dbo.link AS l WITH (HOLDLOCK) WHERE l.id = 1;")]
    [InlineData("SELECT l.id, (SELECT s.qty FROM dbo.stock AS s WITH (INDEX(uq_stock)) WHERE s.code = @id) AS qty FROM dbo.link AS l WITH (HOLDLOCK) WHERE l.id = 1;")]
    [InlineData("SELECT l.id, (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @id FOR JSON PATH) AS qty FROM dbo.link AS l WITH (HOLDLOCK) WHERE l.id = 1;")]
    [InlineData("SELECT l.id FROM dbo.link AS l WITH (HOLDLOCK) WHERE l.id = 1 AND EXISTS (SELECT 1 FROM dbo.stock AS s WHERE s.code = @id);")]
    [InlineData("SELECT s.id, (SELECT 1) AS n FROM dbo.stock AS s WITH (HOLDLOCK) WHERE s.code = @id;")]
    [InlineData("SELECT s.id, (SELECT 1) AS n FROM dbo.stock AS s WITH (INDEX(uq_stock)) WHERE s.code = @id;")]
    [InlineData("SET TRANSACTION ISOLATION LEVEL SERIALIZABLE; SELECT s.id, (SELECT 1) AS n FROM dbo.stock AS s WHERE s.code = @id;")]
    [InlineData("SELECT TOP (1) s.id, (SELECT 1) AS n FROM dbo.stock AS s WHERE s.code = @id;")]
    [InlineData("WITH c AS (SELECT TOP (1) s.id, (SELECT 1) AS n FROM dbo.stock AS s WHERE s.code = @id) SELECT c.id FROM c;")]
    [InlineData("WITH c AS (SELECT s.id FROM dbo.stock AS s WITH (HOLDLOCK) WHERE s.code = @id) SELECT c.id, (SELECT 1) AS n FROM c;")]
    [InlineData("SELECT s.id, (SELECT 1) AS n FROM dbo.stock AS s WHERE s.code = @id ORDER BY s.id OFFSET 0 ROWS FETCH NEXT 1 ROW ONLY;")]
    public void Rows_that_are_held_the_key_s_own_index_and_the_first_row_alone_keep_the_bound(string body) => Are(IrCardinality.AtMostOne, IrCardinality.AtMostOne, body);

    /// <summary>The server may read an indexed view of a join in place of both tables, whatever key each is looked up by. A view of one table it never read for the clustered key.</summary>
    [Theory]
    [InlineData("SELECT l.id, (SELECT s.qty FROM dbo.stock AS s WHERE s.id = @id) AS qty FROM dbo.link AS l WITH (HOLDLOCK) WHERE l.id = 1;")]
    [InlineData("SELECT l.id, (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @id AND 7 = s.id) AS qty FROM dbo.link AS l WITH (HOLDLOCK) WHERE l.id = 1;")]
    [InlineData("SELECT s.id, (SELECT 1) AS n FROM dbo.stock AS s WHERE s.id = @id;")]
    [InlineData("SELECT s.id, p.name FROM dbo.stock AS s JOIN dbo.pair AS p WITH (HOLDLOCK) ON p.id = s.kind WHERE s.id = @id AND p.id = 1;")]
    [InlineData("SELECT d.id FROM (SELECT s.id, s.qty FROM dbo.stock AS s JOIN dbo.pair AS p WITH (HOLDLOCK) ON p.id = s.kind AND p.id = 1 WHERE s.id = @id) AS d;")]
    [InlineData("SELECT s.id, p.name FROM dbo.stock AS s JOIN dbo.pair AS p WITH (HOLDLOCK) ON p.id = s.kind WHERE s.id = @id AND p.id = 1 FOR JSON PATH;")]
    public void The_clustered_key_keeps_its_bound_unless_an_indexed_view_may_join_the_table_to_another(string body)
    {
        Assert.Equal(IrCardinality.AtMostOne, Rows("", body));
        Assert.All(Alone, index => Assert.Equal(IrCardinality.AtMostOne, Rows(index, body)));
        Assert.All(Paired, index => Assert.Equal(IrCardinality.Many, Rows(index, body)));
    }

    [Theory]
    [InlineData("SELECT s.id, s.qty FROM dbo.stock AS s WHERE s.id = @id;")]
    [InlineData("SELECT s.id, p.name FROM dbo.stock AS s WITH (HOLDLOCK) JOIN dbo.pair AS p WITH (HOLDLOCK) ON p.id = s.kind WHERE s.id = @id AND p.id = 1;")]
    [InlineData("SELECT TOP (1) s.id, p.name FROM dbo.stock AS s JOIN dbo.pair AS p ON p.id = s.kind WHERE s.id = @id AND p.id = 1;")]
    public void A_plain_lookup_by_the_clustered_key_held_rows_and_the_first_row_alone_keep_the_bound_under_a_view_of_a_join(string body) => Are(IrCardinality.AtMostOne, IrCardinality.AtMostOne, body);

    [Fact]
    public void A_view_of_a_join_takes_the_clustered_key_of_each_table_it_joins()
    {
        const string body = "SELECT s.id, p.name FROM dbo.stock AS s WITH (HOLDLOCK) JOIN dbo.pair AS p ON p.id = s.kind WHERE s.id = @id AND p.id = 1;";

        Assert.Equal(IrCardinality.AtMostOne, Rows(IndexedView, body));
        Assert.Equal(IrCardinality.Many, Rows(Joined, body));
    }

    private static string Guarded(string body) =>
        $"SET XACT_ABORT ON; SET TRANSACTION ISOLATION LEVEL READ COMMITTED; BEGIN TRANSACTION; IF NOT EXISTS (SELECT 1 FROM dbo.stock WITH (HOLDLOCK) WHERE code = @id) THROW 50000, 'none', 1; {body} COMMIT;";

    [Theory]
    [InlineData("SELECT s.id FROM dbo.stock AS s WHERE s.code = @id;", IrCardinality.One)]
    [InlineData("SELECT s.id, (SELECT 1) AS n FROM dbo.stock AS s WHERE s.code = @id;", IrCardinality.Many)]
    [InlineData("WITH c AS (SELECT s.id FROM dbo.stock AS s WHERE s.code = @id) SELECT c.id FROM c;", IrCardinality.AtMostOne)]
    [InlineData("SELECT d.id FROM (SELECT s.id FROM dbo.stock AS s WHERE s.code = @id) AS d;", IrCardinality.AtMostOne)]
    [InlineData("WITH c AS (SELECT s.id FROM dbo.stock AS s WHERE s.code = @id) SELECT c.id, (SELECT 1) AS n FROM c;", IrCardinality.Many)]
    [InlineData("SELECT TOP (1) s.id, (SELECT 1) AS n FROM dbo.stock AS s WHERE s.code = @id;", IrCardinality.AtMostOne)]
    public void After_a_guard_only_a_plain_lookup_is_exactly_one_row_since_a_scan_may_miss_it(string body, IrCardinality rows) => Are(rows, IrCardinality.One, Guarded(body));

    /// <summary>A hint on the CTE's name that reads uncommitted or scans leaves the lookup no bound, in the row a plain lookup is counted by too.</summary>
    [Theory]
    [InlineData("NOLOCK")]
    [InlineData("FORCESCAN")]
    public void After_a_guard_a_plain_lookup_through_a_cte_whose_name_has_a_hint_that_scans_bounds_nothing(string hint) =>
        Are(IrCardinality.Many, IrCardinality.Many, Guarded($"WITH c AS (SELECT s.id FROM dbo.stock AS s WHERE s.code = @id) SELECT c.id FROM c WITH ({hint});"));

    /// <summary>The parentheses' own OFFSET skips the row, in the row a plain lookup is counted by too.</summary>
    [Fact]
    public void After_a_guard_a_plain_lookup_in_parentheses_that_skips_a_row_is_not_exactly_one() =>
        Are(IrCardinality.AtMostOne, IrCardinality.AtMostOne, Guarded("(SELECT s.id FROM dbo.stock AS s WHERE s.code = @id) ORDER BY id OFFSET 1 ROWS;"));

    [Theory]
    [InlineData("DECLARE @q int; SELECT @q = s.qty FROM dbo.stock AS s WHERE s.code = @id; SELECT @q AS qty;", false)]
    [InlineData("DECLARE @q int; SELECT @q = s.qty FROM dbo.stock AS s WITH (UPDLOCK) WHERE s.code = @id; SELECT @q AS qty;", true)]
    [InlineData("SELECT (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @id) AS qty;", true)]
    public void After_a_guard_only_a_plain_lookup_is_never_null(string body, bool nullable)
    {
        bool Nullable(string index) =>
            InferProcedure.Infer("dbo.p", [("tables.sql", Tables(index)), ("p.sql", $"CREATE PROCEDURE dbo.p @id int AS BEGIN {Guarded(body)} END")]).Types.Values.Single().Fields.Single().Nullable;

        Assert.False(Nullable(""));
        Assert.All(Kinds, index => Assert.Equal(nullable, Nullable(index)));
    }

    [Theory]
    [InlineData("CREATE SECURITY POLICY dbo.guard ADD FILTER PREDICATE dbo.sees(id) ON dbo.stock;", "")]
    [InlineData("", ", links AS dbo.count_links(code)")]
    public void A_security_policy_or_a_computed_column_that_may_read_a_table_makes_no_lookup_of_the_table_plain(string policy, string column)
    {
        const string body = "SELECT s.id FROM dbo.stock AS s WHERE s.code = @id;";

        Assert.Equal(IrCardinality.AtMostOne, Last(Tables(policy, column), body).Cardinality);
        Assert.All(Kinds, index => Assert.Equal(IrCardinality.Many, Last(Tables($"{index}\nGO\n{policy}", column), body).Cardinality));
        Assert.All(Kinds, index => Assert.Equal(IrCardinality.AtMostOne, Last(Tables(index, ", twice AS qty * 2"), body).Cardinality));
    }

    [Theory]
    [InlineData(Columnstore, "dbo.stock may be read by a scan here (it has a columnstore index, cs)")]
    [InlineData(IndexedView, "dbo.stock may be read by a scan here (an indexed view, dbo.stocked, reads it)")]
    [InlineData(Joined, "dbo.stock may be read by a scan here (an indexed view, dbo.paired, reads it)")]
    [InlineData(JoinedAndColumnstore, "dbo.stock may be read by a scan here (an indexed view, dbo.paired, reads it)")]
    [InlineData(Unread, "dbo.stock may be read by a scan here (dbo.unread may be an indexed view that reads it)")]
    public void The_note_names_what_has_the_table_scanned(string index, string why)
    {
        string? Note(string body) => InferProcedure.Inferred("dbo.p", [("tables.sql", Tables(index)), ("p.sql", $"CREATE PROCEDURE dbo.p @id int AS {body}")]).Diagnostics
            .Where(d => d.Code.ToString() == "HAR2112" && d.At is SourceLocation { File: "p.sql" }).Select(d => d.Message.Split(": ")[1].Split(", which finds")[0]).SingleOrDefault();

        Assert.Equal(why, Note("SELECT s.id, (SELECT 1) AS n FROM dbo.stock AS s WHERE s.code = @id;"));
        Assert.Equal(Paired.Contains(index) ? why : null, Note("SELECT s.id, (SELECT 1) AS n FROM dbo.stock AS s WHERE s.id = @id;"));
        Assert.Equal("dbo.stock may be read by a scan here", Note("SELECT l.id, s.qty FROM dbo.link AS l WITH (HOLDLOCK) LEFT JOIN dbo.stock AS s ON s.code = l.ref WHERE l.id = @id;"));
        Assert.Null(Note("SELECT s.id FROM dbo.stock AS s WHERE s.code = @id;"));
    }
}
