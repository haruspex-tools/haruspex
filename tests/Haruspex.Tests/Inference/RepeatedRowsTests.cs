using Haruspex.Diagnostics;

namespace Haruspex.Tests.Inference;

/// <summary>
/// Where the note HAR2112 says that a scan costs a result the claim of one row at most (docs/decisions/0242-a-scan-can-repeat-or-miss-a-row.md), and what it points at.
/// </summary>
public class RepeatedRowsTests
{
    private const string Tables = """
        CREATE TABLE dbo.stock (id int NOT NULL PRIMARY KEY, code int NOT NULL CONSTRAINT uq_stock UNIQUE, kind int NOT NULL, qty int NOT NULL, INDEX ix_qty (qty));
        GO
        CREATE TABLE dbo.link (id int NOT NULL PRIMARY KEY, ref int NOT NULL, n int NOT NULL);
        GO
        CREATE VIEW dbo.first_thousand AS SELECT TOP (1000) s.code, s.qty FROM dbo.stock AS s ORDER BY s.qty;
        GO
        CREATE VIEW dbo.first_one AS SELECT TOP (1) s.code, s.qty FROM dbo.stock AS s;
        GO
        CREATE FUNCTION dbo.first_of (@code int) RETURNS TABLE AS RETURN SELECT f.qty FROM dbo.first_one AS f WITH (FORCESCAN) WHERE f.code = @code;
        GO
        CREATE FUNCTION dbo.largest (@code int) RETURNS TABLE AS RETURN SELECT (SELECT MAX(s.qty) FROM dbo.stock AS s WHERE s.code = @code) AS qty;
        GO
        CREATE VIEW dbo.every AS SELECT s.code, s.qty FROM dbo.stock AS s;
        GO
        CREATE VIEW dbo.with_qty AS SELECT l.id, (SELECT s.qty FROM dbo.stock AS s WHERE s.code = l.ref) AS qty FROM dbo.link AS l;
        GO
        CREATE FUNCTION dbo.found (@c int) RETURNS TABLE AS RETURN SELECT s.qty FROM dbo.stock AS s WHERE s.code = @c;
        GO
        CREATE FUNCTION dbo.qty_of (@c int) RETURNS int AS BEGIN RETURN (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @c); END;
        GO
        CREATE PROCEDURE dbo.inner_one @id int AS SELECT l.id, s.qty FROM dbo.link AS l LEFT JOIN dbo.stock AS s ON s.code = l.ref WHERE l.id = @id;
        GO
        """;

    /// <summary>The text each note of the procedure's body points at, up to the end of its line, with the reason it gives.</summary>
    private static List<string> Notes(string body)
    {
        var text = $"CREATE PROCEDURE dbo.p @id int AS\n{body}";
        var lines = text.Split('\n');
        return [.. InferProcedure.Inferred("dbo.p", [("tables.sql", Tables), ("p.sql", text)]).Diagnostics
            .Where(d => d.Code.ToString() == "HAR2112" && d.At is SourceLocation { File: "p.sql" })
            .Select(d => (d.Message, At: (SourceLocation)d.At!))
            .Select(d => $"{lines[d.At.Line - 1][(d.At.Column - 1)..]} | {d.Message.Split(": ")[1].Split(", which finds")[0]}")];
    }

    [Theory]
    [InlineData("SELECT l.id, s.qty FROM dbo.link AS l LEFT JOIN\n dbo.stock AS s\nON s.code = l.ref WHERE l.id = @id;", "dbo.stock AS s | dbo.stock may be read by a scan here")]
    [InlineData("SELECT l.id FROM dbo.link AS l WHERE l.id = @id AND\n far.dbo.qty_of(l.ref) > 0;", "far.dbo.qty_of(l.ref) > 0; | the row that far.dbo.qty_of reads may be looked up by a scan")]
    [InlineData("SELECT s.qty FROM\n dbo.stock AS s WITH (INDEX(ix_qty))\nWHERE s.code = @id;", "dbo.stock AS s WITH (INDEX(ix_qty)) | a hint has dbo.stock read by a scan")]
    [InlineData("SELECT f.qty FROM\n dbo.first_thousand AS f\nWHERE f.code = @id;", "dbo.first_thousand AS f | dbo.first_thousand may be read by a scan here")]
    [InlineData("SELECT f.qty FROM\n dbo.every AS f WITH (NOEXPAND)\nWHERE f.code = @id;", "dbo.every AS f WITH (NOEXPAND) | a hint has dbo.every read by a scan")]
    [InlineData("SELECT f.qty FROM\n dbo.with_qty AS f\nWHERE f.id = @id;", "dbo.with_qty AS f | dbo.with_qty may be read by a scan here")]
    [InlineData("SELECT l.id,\n(SELECT s.qty FROM dbo.stock AS s WHERE s.code = l.ref)\nAS qty FROM dbo.link AS l WHERE l.id = @id;", "(SELECT s.qty FROM dbo.stock AS s WHERE s.code = l.ref) | this subquery's row may be looked up by a scan")]
    [InlineData("SELECT l.id,\n dbo.qty_of(l.ref)\nAS qty FROM dbo.link AS l WHERE l.id = @id;", "dbo.qty_of(l.ref) | the row that dbo.qty_of reads may be looked up by a scan")]
    [InlineData("SELECT l.id, x.qty FROM dbo.link AS l OUTER APPLY\n(SELECT s.qty FROM dbo.stock AS s WHERE s.code = l.ref) AS x\nWHERE l.id = @id;", "(SELECT s.qty FROM dbo.stock AS s WHERE s.code = l.ref) AS x | x may be read by a scan here")]
    [InlineData("SELECT l.id, s.qty FROM dbo.link AS l LEFT JOIN\n dbo.stock AS s\nON s.code = l.ref WHERE l.id = @id FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;", "dbo.stock AS s | dbo.stock may be read by a scan here")]
    public void A_result_of_one_row_that_a_scan_may_repeat_gets_a_note_where_the_scan_is(string body, string note) => Assert.Equal([note], Notes(body));

    [Theory]
    [InlineData("WITH c AS (SELECT l.id, s.qty FROM dbo.link AS l LEFT JOIN dbo.stock AS s ON s.code = l.ref WHERE l.id = @id) SELECT c.id, c.qty FROM c;", "SELECT c.id, c.qty FROM (SELECT l.id, s.qty FROM dbo.link AS l LEFT JOIN dbo.stock AS s ON s.code = l.ref WHERE l.id = @id) AS c;")]
    [InlineData("WITH c AS (SELECT s.qty FROM dbo.stock AS s WITH (INDEX(ix_qty)) WHERE s.code = @id) SELECT c.qty FROM c;", "SELECT c.qty FROM (SELECT s.qty FROM dbo.stock AS s WITH (INDEX(ix_qty)) WHERE s.code = @id) AS c;")]
    public void A_result_read_through_a_cte_gets_the_note_that_it_gets_through_a_derived_table(string cte, string derived)
    {
        static IEnumerable<string> Reasons(string body) => Notes(body).Select(n => n.Split(" | ")[1]);

        Assert.Single(Reasons(cte));
        Assert.Equal(Reasons(derived), Reasons(cte));
    }

    /// <summary>A hint on a CTE's name that scans costs the one row whatever the CTE looks it up through, there or in a CTE before it.</summary>
    [Theory]
    [InlineData("WITH c AS (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @id)")]
    [InlineData("WITH c AS (SELECT e.qty FROM dbo.every AS e WHERE e.code = @id)")]
    [InlineData("WITH c AS (SELECT f.qty FROM dbo.found(@id) AS f)")]
    [InlineData("WITH b AS (SELECT f.qty FROM dbo.found(@id) AS f), c AS (SELECT b.qty FROM b)")]
    public void A_scan_hint_on_a_ctes_name_gets_the_note_whatever_the_cte_reads(string with)
    {
        Assert.Equal(["c WITH (FORCESCAN); | a hint has c read by a scan"], Notes($"{with} SELECT c.qty FROM\nc WITH (FORCESCAN);"));
        Assert.Empty(Notes($"{with} SELECT c.qty FROM c;"));
        Assert.Empty(Notes($"{with} SELECT c.qty FROM c WITH (NOLOCK);"));
    }

    /// <summary>What bounds the rows inside the name is no key, so no scan repeats the row, whatever hint the name is read with.</summary>
    [Theory]
    [InlineData("WITH c AS (SELECT TOP (1) s.qty FROM dbo.stock AS s) SELECT c.qty FROM c WITH (FORCESCAN);")]
    [InlineData("WITH c AS (SELECT TOP (1) s.qty FROM dbo.stock AS s WHERE s.code = @id) SELECT c.qty FROM c WITH (FORCESCAN);")]
    [InlineData("WITH c AS (SELECT s.qty FROM dbo.stock AS s ORDER BY s.qty OFFSET 0 ROWS FETCH NEXT 1 ROWS ONLY) SELECT c.qty FROM c WITH (FORCESCAN);")]
    [InlineData("WITH c AS (SELECT TOP (1) f.qty FROM dbo.found(@id) AS f) SELECT c.qty FROM c WITH (FORCESCAN);")]
    [InlineData("WITH c AS (SELECT MAX(s.qty) AS qty FROM dbo.stock AS s HAVING COUNT(*) > 1) SELECT c.qty FROM c WITH (FORCESCAN);")]
    [InlineData("WITH b AS (SELECT TOP (1) s.qty FROM dbo.stock AS s), c AS (SELECT b.qty FROM b WITH (FORCESCAN)) SELECT c.qty FROM c;")]
    [InlineData("SELECT f.qty FROM dbo.first_one AS f WITH (FORCESCAN);")]
    [InlineData("SELECT f.qty FROM dbo.first_one AS f WITH (FORCESCAN) WHERE f.code = @id;")]
    [InlineData("SELECT d.qty FROM (SELECT f.qty FROM dbo.first_one AS f WITH (FORCESCAN)) AS d;")]
    [InlineData("SELECT l.id, x.qty FROM dbo.link AS l CROSS APPLY (SELECT f.qty FROM dbo.first_one AS f WITH (FORCESCAN) WHERE f.code = l.ref) AS x WHERE l.id = @id;")]
    [InlineData("SELECT l.id, x.qty FROM dbo.link AS l OUTER APPLY (SELECT f.qty FROM dbo.first_one AS f WITH (FORCESCAN) WHERE f.code = l.ref) AS x WHERE l.id = @id;")]
    [InlineData("SELECT l.id, x.qty FROM dbo.link AS l CROSS APPLY (SELECT TOP (1) s.qty FROM dbo.stock AS s WHERE s.code = l.ref) AS x WHERE l.id = @id;")]
    [InlineData("SELECT l.id, x.qty FROM dbo.link AS l OUTER APPLY (SELECT s.qty FROM dbo.stock AS s WHERE s.code = l.ref ORDER BY s.qty OFFSET 0 ROWS FETCH NEXT 1 ROWS ONLY) AS x WHERE l.id = @id;")]
    [InlineData("SELECT l.id, x.qty FROM dbo.link AS l CROSS APPLY (SELECT TOP (1) MAX(s.qty) AS qty FROM dbo.stock AS s WHERE s.code = l.ref HAVING COUNT(*) > 0) AS x WHERE l.id = @id;")]
    [InlineData("SELECT l.id, x.qty FROM dbo.link AS l CROSS APPLY (SELECT TOP (1) (SELECT MAX(s.qty) FROM dbo.stock AS s WHERE s.code = l.ref) AS qty FROM dbo.link AS k) AS x WHERE l.id = @id;")]
    [InlineData("SELECT l.id, x.qty FROM dbo.link AS l CROSS APPLY dbo.first_of(l.ref) AS x WHERE l.id = @id;")]
    [InlineData("WITH b AS (SELECT s.qty AS n FROM dbo.stock AS s WHERE s.code = @id), c AS (SELECT (SELECT MAX(b.n) FROM b) AS n) SELECT x.n FROM c AS a OUTER APPLY (SELECT y.n FROM c AS y WHERE y.n = a.n) AS x;")]
    public void Rows_that_something_other_than_a_key_bounds_get_no_note(string body) => Assert.Empty(Notes(body));

    /// <summary>One side bounded that way leaves the note on the side a scan can repeat.</summary>
    [Theory]
    [InlineData("WITH c AS (SELECT TOP (1) l.ref FROM dbo.link AS l) SELECT s.qty FROM c WITH (FORCESCAN) LEFT JOIN\n dbo.stock AS s WITH (FORCESCAN)\nON s.code = @id;", "dbo.stock AS s WITH (FORCESCAN) | a hint has dbo.stock read by a scan")]
    [InlineData("SELECT s.qty FROM dbo.first_one AS f WITH (FORCESCAN) LEFT JOIN\n dbo.stock AS s WITH (FORCESCAN)\nON s.code = @id;", "dbo.stock AS s WITH (FORCESCAN) | a hint has dbo.stock read by a scan")]
    [InlineData("WITH c AS (SELECT TOP (1) l.ref FROM dbo.link AS l) SELECT\n(SELECT s.qty FROM dbo.stock AS s WHERE s.code = c.ref)\nAS qty FROM c WITH (FORCESCAN);", "(SELECT s.qty FROM dbo.stock AS s WHERE s.code = c.ref) | this subquery's row may be looked up by a scan")]
    [InlineData("SELECT l.id, x.qty FROM dbo.link AS l CROSS APPLY\n(SELECT MAX(s.qty) AS qty FROM dbo.stock AS s WHERE s.code = l.ref HAVING COUNT(*) > 0) AS x\nWHERE l.id = @id;", "(SELECT MAX(s.qty) AS qty FROM dbo.stock AS s WHERE s.code = l.ref HAVING COUNT(*) > 0) AS x | x may be read by a scan here")]
    [InlineData("SELECT l.id, x.qty FROM dbo.link AS l CROSS APPLY\n(SELECT s.qty FROM dbo.stock AS s WHERE s.code = l.ref) AS x\nWHERE l.id = @id;", "(SELECT s.qty FROM dbo.stock AS s WHERE s.code = l.ref) AS x | x may be read by a scan here")]
    [InlineData("SELECT l.id, x.qty FROM dbo.link AS l CROSS APPLY\n(SELECT MAX(s.qty) AS qty FROM dbo.stock AS s WHERE s.code = l.ref) AS x\nWHERE l.id = @id;", "(SELECT MAX(s.qty) AS qty FROM dbo.stock AS s WHERE s.code = l.ref) AS x | x may be read by a scan here")]
    [InlineData("SELECT l.id, x.qty FROM dbo.link AS l CROSS APPLY\n(SELECT (SELECT MAX(s.qty) FROM dbo.stock AS s WHERE s.code = l.ref) AS qty) AS x\nWHERE l.id = @id;", "(SELECT (SELECT MAX(s.qty) FROM dbo.stock AS s WHERE s.code = l.ref) AS qty) AS x | x may be read by a scan here")]
    [InlineData("SELECT l.id, x.qty FROM dbo.link AS l CROSS APPLY\n dbo.largest(l.ref) AS x\nWHERE l.id = @id;", "dbo.largest(l.ref) AS x | x may be read by a scan here")]
    public void A_lookup_beside_rows_that_are_bounded_otherwise_keeps_its_note(string body, string note) => Assert.Equal([note], Notes(body));

    [Fact]
    public void Of_two_lookups_that_a_scan_may_repeat_the_first_is_named_once() =>
        Assert.Equal(
            ["dbo.stock AS s | dbo.stock may be read by a scan here"],
            Notes("SELECT l.id, s.qty, k.n FROM dbo.link AS l LEFT JOIN\n dbo.stock AS s\nON s.code = l.ref LEFT JOIN dbo.link AS k ON k.id = l.n WHERE l.id = @id;"));

    [Theory]
    [InlineData("SELECT l.id, s.qty FROM dbo.link AS l LEFT JOIN dbo.stock AS s ON s.code = l.ref WHERE l.n = @id;")]
    [InlineData("SELECT l.id, s.qty FROM dbo.link AS l LEFT JOIN dbo.stock AS s ON s.kind = l.ref WHERE l.id = @id;")]
    [InlineData("SELECT l.id, s.qty FROM dbo.link AS l WITH (NOLOCK) LEFT JOIN dbo.stock AS s ON s.code = l.ref WHERE l.id = @id;")]
    [InlineData("SELECT f.qty FROM dbo.every AS f WITH (NOLOCK) WHERE f.code = @id;")]
    [InlineData("SELECT TOP (1) l.id, s.qty FROM dbo.link AS l LEFT JOIN dbo.stock AS s ON s.code = l.ref WHERE l.id = @id;")]
    [InlineData("SELECT l.id, s.qty FROM dbo.link AS l LEFT JOIN dbo.stock AS s WITH (HOLDLOCK) ON s.code = l.ref WHERE l.id = @id;")]
    [InlineData("SET ROWCOUNT 1; SELECT l.id, s.qty FROM dbo.link AS l LEFT JOIN dbo.stock AS s ON s.code = l.ref WHERE l.id = @id;")]
    [InlineData("DECLARE @q int; SELECT @q = s.qty FROM dbo.link AS l LEFT JOIN dbo.stock AS s ON s.code = l.ref WHERE l.id = @id;")]
    [InlineData("SELECT l.id, s.qty INTO #t FROM dbo.link AS l LEFT JOIN dbo.stock AS s ON s.code = l.ref WHERE l.id = @id;")]
    [InlineData("SELECT s.qty FROM dbo.stock AS s WHERE s.code = @id;")]
    public void A_result_that_is_one_row_or_would_be_many_anyway_gets_none(string body) => Assert.Empty(Notes(body));

    [Fact]
    public void Rows_that_go_into_a_table_get_none() =>
        Assert.DoesNotContain(
            InferProcedure.Inferred("dbo.p", [("tables.sql", Tables), ("p.sql", "CREATE PROCEDURE dbo.p @id int AS CREATE TABLE #t (id int, qty int); INSERT #t EXEC dbo.inner_one @id; SELECT t.id FROM #t AS t;")]).Diagnostics,
            d => d.Code.ToString() == "HAR2112");
}
