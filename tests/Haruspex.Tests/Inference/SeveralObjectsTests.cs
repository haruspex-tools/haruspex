using Haruspex.Diagnostics;
using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A query <c>FOR JSON … WITHOUT_ARRAY_WRAPPER</c> that may return more than one row is warned of (HAR2111, decision 0240): the claim stays one
/// object, and two rows are text that isn't JSON. What SQL Server writes, and what each reader makes of it, is observed in
/// <c>SeveralObjectsObservationTests</c>.
/// </summary>
public class SeveralObjectsTests
{
    private const string Tables = """
        CREATE TABLE shop.item (id int NOT NULL PRIMARY KEY, code int NOT NULL UNIQUE, qty int NOT NULL);
        GO
        CREATE TABLE shop.line (item_id int NOT NULL, n int NOT NULL, PRIMARY KEY (item_id, n));
        GO
        CREATE TABLE shop.box (id int NOT NULL PRIMARY KEY, doc nvarchar(max) NULL);
        GO
        CREATE TABLE shop.tag (k varchar(9) NOT NULL PRIMARY KEY, big bigint NOT NULL UNIQUE);
        GO
        CREATE TABLE shop.place (id int NOT NULL PRIMARY KEY, g geography NULL, m geometry NULL, h hierarchyid NULL);
        GO
        CREATE SYNONYM shop.elsewhere FOR other.dbo.item;
        GO
        CREATE VIEW shop.first_item AS SELECT TOP (1) i.id FROM shop.item AS i ORDER BY i.id;
        GO
        """;

    private static List<Diagnostic> Warnings(string body, int? level = null)
    {
        (string, string)[] files = [("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE shop.p @id int, @n int AS SET NOCOUNT ON; {body}")];
        var run = level is { } at ? InferProcedure.InferredAtLevel(at, files) : InferProcedure.Inferred("*.*", files);
        _ = run.Expected();
        return [.. run.Diagnostics.Where(d => d.Code.ToString() == "HAR2111")];
    }

    // ---- FOR JSON AUTO, which nests a join's rows -------------------------------------------------------------------

    [Theory]
    [InlineData("SELECT i.id, l.n FROM shop.item AS i JOIN shop.line AS l ON l.item_id = i.id WHERE i.id = @id")]
    [InlineData("SELECT i.id, l.n FROM shop.item AS i LEFT JOIN shop.line AS l ON l.item_id = i.id WHERE i.id = @id")]
    [InlineData("SELECT 1 AS one, i.id, l.n FROM shop.line AS l JOIN shop.item AS i ON l.item_id = i.id WHERE i.code = @id")]
    [InlineData("SELECT i.id, l.n FROM shop.item AS i WITH (NOLOCK) JOIN shop.line AS l ON l.item_id = i.id WHERE i.id = @id")]
    [InlineData("SELECT x.id, l.n FROM (SELECT TOP (1) i.id FROM shop.item AS i ORDER BY i.id) AS x JOIN shop.line AS l ON l.item_id = x.id")]
    [InlineData("WITH x AS (SELECT i.id FROM shop.item AS i WHERE i.id = @id) SELECT x.id, l.n FROM x JOIN shop.line AS l ON l.item_id = x.id")]
    public void Auto_over_a_join_whose_outermost_table_is_one_row_is_one_object(string query) =>
        Assert.Empty(Warnings($"{query} FOR JSON AUTO, WITHOUT_ARRAY_WRAPPER;"));

    [Theory]
    [InlineData("SELECT l.n, i.id FROM shop.item AS i JOIN shop.line AS l ON l.item_id = i.id WHERE i.id = @id")]
    [InlineData("SELECT l.n FROM shop.item AS i JOIN shop.line AS l ON l.item_id = i.id WHERE i.id = @id")]
    [InlineData("SELECT i.id, l.n FROM shop.item AS i JOIN shop.line AS l ON l.item_id = i.id")]
    [InlineData("SELECT i.id, l.n FROM shop.line AS l LEFT JOIN shop.item AS i ON i.id = @id AND l.n = 1")]
    [InlineData("SELECT x.id, l.n FROM shop.line AS l CROSS APPLY (SELECT TOP (1) i.id FROM shop.item AS i WHERE i.id = l.item_id) AS x")]
    [InlineData("SELECT i.id FROM shop.item AS i JOIN shop.line AS l ON l.item_id = i.id WHERE i.id = @id")]
    [InlineData("SELECT i.id, 1 AS one FROM shop.item AS i JOIN shop.line AS l ON l.item_id = i.id WHERE i.id = @id")]
    [InlineData("SELECT i.id, l.n * 2 AS d FROM shop.item AS i JOIN shop.line AS l ON l.item_id = i.id WHERE i.id = @id")]
    public void Auto_over_a_join_whose_outermost_table_may_be_several_rows_is_warned_of(string query) =>
        Assert.Single(Warnings($"{query} FOR JSON AUTO, WITHOUT_ARRAY_WRAPPER;"));

    [Fact]
    public void Path_over_the_same_join_is_warned_of() =>
        Assert.Single(Warnings("SELECT i.id, l.n FROM shop.item AS i JOIN shop.line AS l ON l.item_id = i.id WHERE i.id = @id FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;"));

    // ---- how many rows ------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("SELECT i.id FROM shop.item AS i")]
    [InlineData("SELECT i.id FROM shop.item AS i WHERE i.qty = @id")]
    [InlineData("SELECT l.n FROM shop.line AS l WHERE l.item_id = @id")]
    [InlineData("WITH m AS (SELECT i.qty FROM shop.item AS i) SELECT m.qty FROM m")]
    [InlineData("SELECT i.id FROM shop.item AS i WHERE i.id = ISNULL(i.qty, @id)")]
    [InlineData("SELECT i.id FROM shop.item AS i WHERE i.id = (SELECT MAX(k.id) FROM shop.item AS k WHERE k.qty = i.qty)")]
    [InlineData("SELECT i.id FROM shop.item AS i WHERE i.id = ABS(CHECKSUM(NEWID()))")]
    [InlineData("SELECT i.id FROM shop.item AS i WHERE i.id IN (@id, @n)")]
    [InlineData("SELECT TOP (@n) i.id FROM shop.item AS i ORDER BY i.id")]
    [InlineData("SELECT TOP (1) WITH TIES i.id FROM shop.item AS i ORDER BY i.qty")]
    [InlineData("SELECT 1 AS a UNION ALL SELECT 2")]
    // FOR JSON writes what these give, or may: a method's text, a hierarchyid, and a value whose type isn't known.
    [InlineData("SELECT p.g.STAsText() AS b, (p.g).Lat AS c FROM shop.place AS p")]
    [InlineData("SELECT p.h.GetAncestor(1) AS b FROM shop.place AS p")]
    [InlineData("SELECT CAST(p.g.STBuffer(1) AS nvarchar(max)) AS b FROM shop.place AS p")]
    [InlineData("SELECT COALESCE(m.a, 'a') AS b FROM shop.missing AS m")]
    [InlineData("SELECT m.a.Nearest(1) AS b, m.c.STAsText() AS c FROM shop.missing AS m")]
    public void A_query_that_may_return_several_rows_is_warned_of(string query)
    {
        var warning = Assert.Single(Warnings($"{query} FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;"));

        Assert.Equal(DiagnosticSeverity.Warning, warning.Code.Severity);
        Assert.Contains("may return more than one row", warning.Message, StringComparison.Ordinal);
        Assert.Contains("{…},{…}, which isn't JSON", warning.Message, StringComparison.Ordinal);
        Assert.Contains("For a list, remove WITHOUT_ARRAY_WRAPPER", warning.Message, StringComparison.Ordinal);
        Assert.Contains("TOP (1)", warning.Message, StringComparison.Ordinal);
        Assert.Empty(Warnings($"{query} FOR JSON PATH;"));
    }

    [Theory]
    [InlineData("SELECT i.id FROM shop.item AS i WHERE i.id = @id")]
    [InlineData("SELECT i.id FROM shop.item AS i WHERE i.code = @id")]
    [InlineData("SELECT TOP (1) i.id FROM shop.item AS i ORDER BY i.id")]
    [InlineData("SELECT i.id FROM shop.item AS i ORDER BY i.id OFFSET 0 ROWS FETCH NEXT 1 ROWS ONLY")]
    [InlineData("SELECT COUNT_BIG(*) AS n FROM shop.item AS i")]
    [InlineData("SELECT 1 AS a")]
    [InlineData("SELECT f.id FROM shop.first_item AS f")]
    [InlineData("WITH m AS (SELECT MAX(i.qty) AS most FROM shop.item AS i) SELECT m.most FROM m")]
    [InlineData("WITH m AS (SELECT i.qty FROM shop.item AS i WHERE i.id = @id) SELECT m.qty FROM m")]
    [InlineData("SELECT l.n, i.qty FROM shop.line AS l LEFT JOIN shop.item AS i ON i.id = l.item_id WHERE l.item_id = @id AND l.n = 1")]
    [InlineData("SELECT i.id FROM shop.item AS i WITH (NOLOCK) WHERE i.id = @id")]
    [InlineData("SELECT d.id FROM (SELECT i.id FROM shop.item AS i WITH (NOLOCK) WHERE i.id = @id) AS d")]
    [InlineData("WITH d AS (SELECT i.id FROM shop.item AS i WITH (NOLOCK) WHERE i.id = @id) SELECT d.id FROM d")]
    [InlineData("SELECT i.id FROM shop.item AS i WHERE i.id = SCOPE_IDENTITY()")]
    [InlineData("SELECT i.id FROM shop.item AS i WHERE i.id = ISNULL(@id, 0)")]
    [InlineData("SELECT i.id FROM shop.item AS i WHERE CAST(@id AS int) = i.id")]
    [InlineData("SELECT i.id FROM shop.item AS i WHERE i.id = @id + 1")]
    [InlineData("SELECT i.id FROM shop.item AS i WHERE i.id IN (@id)")]
    [InlineData("SELECT i.id FROM shop.item AS i WHERE i.id = (SELECT MAX(k.id) FROM shop.item AS k)")]
    [InlineData("SELECT i.id FROM shop.item AS i WHERE i.id = (SELECT MAX(id) FROM shop.item)")]
    public void A_query_of_one_row_at_most_is_not(string query) =>
        Assert.Empty(Warnings($"{query} FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;"));

    // The key is converted to the value's type, in which two keys can be one value.
    [Theory]
    [InlineData("k", "UPPER(@v)", false)]
    [InlineData("k", "ISNULL(@v, '')", false)]
    [InlineData("k", "UPPER(@w)", true)]
    [InlineData("k", "CONCAT(@v, N'b')", true)]
    [InlineData("k", "ISNULL(@n, 0)", true)]
    [InlineData("k", "CAST(@n AS int)", true)]
    [InlineData("k", "(SELECT MIN(i.id) FROM shop.item AS i)", true)]
    [InlineData("big", "ISNULL(@n, 0)", false)]
    [InlineData("big", "SCOPE_IDENTITY()", false)]
    [InlineData("big", "CAST(@n AS float)", true)]
    [InlineData("big", "ISNULL(@f, 0)", true)]
    public void A_key_the_comparison_converts_is_warned_of(string key, string value, bool warned) => Assert.Equal(warned ? 1 : 0, Warnings(
        $"DECLARE @v varchar(9) = 'a', @w nvarchar(9) = N'a', @f float = 1; SELECT t.k FROM shop.tag AS t WHERE t.{key} = {value} FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;").Count);

    [Fact]
    public void A_whole_key_read_uncommitted_by_the_procedure_s_own_level_is_not() =>
        Assert.Empty(Warnings("SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED; SELECT i.id FROM shop.item AS i WHERE i.id = @id FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;"));

    [Fact]
    public void A_result_after_set_rowcount_1_is_not() =>
        Assert.Empty(Warnings("SET ROWCOUNT 1; SELECT i.id FROM shop.item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;"));

    // A guard proves that a row is there, not that there is one only.
    [Fact]
    public void A_guard_that_finds_a_row_changes_nothing() =>
        Assert.Single(Warnings("IF NOT EXISTS (SELECT 1 FROM shop.item WHERE qty = @n) THROW 50000, 'none', 1; SELECT i.id FROM shop.item AS i WHERE i.qty = @n FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;"));

    // ---- content that isn't known (decision 0275) ---------------------------------------------------------------------

    private const string Namespaces = "WITH XMLNAMESPACES ('urn:q' AS q)";

    [Theory]
    [InlineData($"{Namespaces} SELECT 0 AS c FROM shop.item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData($"{Namespaces}, x AS (SELECT i.qty FROM shop.item AS i) SELECT x.qty FROM x FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData($"{Namespaces} SELECT {Many} AS d;")]
    [InlineData($"{Namespaces} SELECT i.id, {Many} AS d FROM shop.item AS i FOR JSON PATH;")]
    [InlineData($"{Namespaces} INSERT shop.box (id, doc) VALUES (@id, {Many});")]
    [InlineData($"{Namespaces} INSERT shop.box (id, doc) SELECT i.id, {Many} FROM shop.item AS i;")]
    [InlineData($"DECLARE @b TABLE (id int, doc nvarchar(max)); {Namespaces} INSERT @b (id, doc) VALUES (@id, {Many}); SELECT b.doc FROM @b AS b;")]
    [InlineData($"CREATE TABLE #b (id int, doc nvarchar(max)); {Namespaces} INSERT #b (id, doc) VALUES (@id, {Many}); SELECT b.doc FROM #b AS b;")]
    [InlineData($"{Namespaces} UPDATE shop.box SET doc = {Many} WHERE id = @id;")]
    [InlineData($"{Namespaces} MERGE shop.box AS b USING (SELECT @id AS id) AS s ON b.id = s.id WHEN NOT MATCHED THEN INSERT (id, doc) VALUES (s.id, {Many});")]
    [InlineData($"DECLARE @j nvarchar(max); {Namespaces} SELECT @j = {Many}; SELECT @j AS d;")]
    [InlineData($"{Namespaces} SELECT 1 AS id, {Many} AS doc INTO #x; SELECT x.doc FROM #x AS x;")]
    [InlineData("SELECT NULLIF(v.c, N'') AS d FROM shop.item AS i CROSS JOIN (VALUES (N'')) AS v (c) FOR JSON AUTO, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData("SELECT (SELECT NULLIF(v.c, N'') AS d FROM shop.item AS i CROSS JOIN (VALUES (N'')) AS v (c) FOR JSON AUTO, WITHOUT_ARRAY_WRAPPER) AS d;")]
    [InlineData("SELECT i.qty AS a FROM shop.item AS i UNION ALL SELECT 2 FOR JSON AUTO, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData("(SELECT i.qty AS a FROM shop.item AS i UNION ALL SELECT 2) UNION ALL SELECT 3 FOR JSON AUTO, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData("SELECT i.id AS a, i.qty AS a FROM shop.item AS i FOR JSON AUTO, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData("SELECT * FROM shop.missing FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData("SELECT (SELECT m.a FROM shop.missing AS m FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS d;")]
    [InlineData("SELECT i.id AS [$(Label)] FROM shop.item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData("SELECT i.id FROM shop.item AS i WHERE i.id = @id GROUP BY ALL i.id FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData("SELECT (SELECT i.id FROM shop.item AS i GROUP BY ALL i.id FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS d;")]
    [InlineData("SELECT x.d FROM (SELECT i.id FROM shop.item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS x (d);")]
    [InlineData("WITH x (d) AS (SELECT i.id FROM shop.item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) SELECT x.d FROM x;")]
    [InlineData("SELECT x.d FROM shop.box AS b CROSS APPLY (SELECT i.id FROM shop.item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS x (d);")]
    [InlineData("SELECT p.h FROM shop.place AS p FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData("SELECT p.g.STAsText() AS t FROM shop.place AS p FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData("SELECT i.qty AS a, 2 AS b FROM shop.item AS i UNION ALL SELECT * FROM shop.missing AS m FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData("SELECT m.*, 1 AS z, 2 AS z FROM shop.missing AS m FOR JSON AUTO, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData("SELECT *, 1 AS id FROM shop.item AS i GROUP BY ALL i.id, i.code, i.qty FOR JSON AUTO, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData("SELECT *, 1 AS z FROM shop.item AS i GROUP BY ALL i.id, i.code, i.qty FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData("SELECT d.n FROM (SELECT i.id AS n FROM shop.item AS i) AS d GROUP BY ALL d.n FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData("SELECT MAX(m.a) AS m FROM shop.missing AS m GROUP BY GROUPING SETS ((), ()) FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData("SELECT MAX(m.a) OVER () AS m FROM shop.missing AS m FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData("SELECT m.a, (SELECT MAX(i.id) FROM shop.item AS i) AS b FROM shop.missing AS m FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData("SELECT m.a, (SELECT COUNT(1) FROM shop.item AS i) AS b FROM shop.missing AS m FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData("SELECT m.a FROM shop.missing AS m ORDER BY m.a FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]
    public void Rows_whose_content_is_not_known_are_warned_of_too(string body) => Assert.Single(Warnings(body));

    // One row at most, a list, or text that FOR JSON never writes.
    [Theory]
    [InlineData($"{Namespaces} SELECT i.qty FROM shop.item AS i WHERE i.id = @id FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData($"{Namespaces} SELECT TOP (1) i.qty FROM shop.item AS i ORDER BY i.id FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData($"{Namespaces}, x AS (SELECT MAX(i.qty) AS q FROM shop.item AS i) SELECT x.q FROM x FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData($"{Namespaces} SELECT 1 AS a UNION ALL SELECT 2 ORDER BY a OFFSET 0 ROWS FETCH NEXT 1 ROWS ONLY FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData($"{Namespaces} SELECT i.qty FROM shop.item AS i FOR JSON PATH;")]
    [InlineData($"{Namespaces} SELECT '[' + {Many} + ']' AS d;")]
    [InlineData($"{Namespaces} SELECT o.id, (SELECT i.qty FROM shop.item AS i WHERE i.id = o.id FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS d FROM shop.item AS o;")]
    [InlineData("SET ROWCOUNT 1; SELECT i.id AS a, i.qty AS a FROM shop.item AS i FOR JSON AUTO, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData("SELECT TOP (1) i.id FROM shop.item AS i GROUP BY ALL i.id FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData("SELECT d.n FROM (SELECT 1 AS n) AS d GROUP BY ALL d.n FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData("SELECT * FROM (SELECT 1 AS a, 2 AS b) AS d GROUP BY ALL d.a, d.b FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData("SELECT d.id FROM (SELECT TOP (1) i.id FROM shop.item AS i) AS d GROUP BY ALL d.id FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData("SELECT x.d FROM (SELECT i.id FROM shop.item AS i WHERE i.id = 1 FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS x (d);")]
    [InlineData("SELECT i.qty + 1 FROM shop.item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData("SELECT i.id AS a, i.qty AS a FROM shop.item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData("SELECT i.id AS [a..b] FROM shop.item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData("SELECT 1 AS a UNION ALL SELECT 2 FOR JSON AUTO, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData("SELECT 1 AS a UNION ALL SELECT i.qty FROM shop.item AS i FOR JSON AUTO, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData("SELECT o.value AS a FROM OPENJSON('[1,2]') AS o UNION ALL SELECT N'3' FOR JSON AUTO, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData("(SELECT 1 AS a UNION ALL SELECT 2) UNION ALL SELECT i.qty FROM shop.item AS i FOR JSON AUTO, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData($"{Namespaces} SELECT 1 AS a UNION ALL SELECT i.qty FROM shop.item AS i FOR JSON AUTO, WITHOUT_ARRAY_WRAPPER;")]
    public void One_row_or_a_document_that_is_refused_is_not_whatever_it_holds(string body) => Assert.Empty(Warnings(body));

    private const string Undone = "CREATE TABLE #t (n int NULL); BEGIN TRAN; INSERT #t (n) VALUES (1); ROLLBACK; INSERT #t (n) VALUES (2);";

    // The names are checked whatever is known of the values, by the first query of a set operation.
    [Theory]
    [InlineData("SELECT COUNT(*) FROM shop.item AS i GROUP BY ALL i.qty FOR JSON PATH")]
    [InlineData("SELECT COUNT(*) FROM shop.item AS i GROUP BY ALL i.qty FOR JSON AUTO")]
    [InlineData("SELECT TOP (5) COUNT(*) FROM shop.item AS i GROUP BY ALL i.qty FOR JSON PATH")]
    [InlineData("SELECT i.qty AS a, COUNT(*) AS a FROM shop.item AS i GROUP BY ALL i.qty FOR JSON PATH")]
    [InlineData("SELECT i.qty AS [a..b] FROM shop.item AS i GROUP BY ALL i.qty FOR JSON PATH")]
    [InlineData("SELECT o.value AS n FROM OPENJSON('[1,2]') AS o GROUP BY ALL o.value FOR JSON AUTO")]
    [InlineData("SELECT COUNT(*) FROM shop.item AS i GROUP BY ALL i.id UNION ALL SELECT 9 FOR JSON PATH")]
    [InlineData("SELECT 9 UNION ALL SELECT i.id FROM shop.item AS i GROUP BY ALL i.id FOR JSON PATH")]
    [InlineData("SELECT m.a AS z, m.b AS z FROM shop.missing AS m FOR JSON PATH")]
    [InlineData("SELECT m.a AS [z..y] FROM shop.missing AS m FOR JSON PATH")]
    [InlineData("SELECT m.*, 1 AS z, 2 AS z FROM shop.missing AS m FOR JSON PATH")]
    [InlineData("SELECT m.*, 1 AS [z..y] FROM shop.missing AS m FOR JSON PATH")]
    [InlineData("SELECT i.qty + 1, 2 FROM shop.item AS i UNION ALL SELECT * FROM shop.missing AS m FOR JSON PATH")]
    [InlineData("SELECT i.qty AS a, 2 AS a FROM shop.item AS i UNION ALL SELECT * FROM shop.missing AS m FOR JSON PATH")]
    [InlineData("SELECT p.g FROM shop.place AS p FOR JSON PATH")]
    [InlineData("SELECT p.g FROM shop.place AS p FOR JSON AUTO")]
    [InlineData("SELECT p.m FROM shop.place AS p FOR JSON PATH")]
    [InlineData("SELECT p.*, 1 AS id FROM shop.place AS p FOR JSON PATH")]
    [InlineData("SELECT d.g FROM (SELECT p.g FROM shop.place AS p) AS d FOR JSON PATH")]
    [InlineData("SELECT *, 1 AS id FROM shop.item AS i GROUP BY ALL i.id, i.code, i.qty FOR JSON PATH")]
    [InlineData("SELECT i.*, 1 AS id FROM shop.item AS i GROUP BY ALL i.id, i.code, i.qty FOR JSON PATH")]
    [InlineData("SELECT * FROM shop.item AS i JOIN shop.item AS k ON k.id = i.id GROUP BY ALL i.id, i.code, i.qty, k.id, k.code, k.qty FOR JSON PATH")]
    [InlineData("SELECT m.*, 1 AS z FROM shop.missing AS m FOR JSON PATH")]
    [InlineData("SELECT * FROM shop.missing AS m CROSS JOIN shop.item AS i FOR JSON PATH")]
    [InlineData("SELECT geography::UnionAggregate(p.g) AS g FROM shop.place AS p GROUP BY ALL p.id FOR JSON PATH")]
    [InlineData("SELECT geography::UnionAggregate(p.g) AS g FROM shop.place AS p GROUP BY p.id FOR JSON PATH")]
    [InlineData("SELECT m.a, CAST(NULL AS geography) AS g FROM shop.missing AS m FOR JSON PATH")]
    [InlineData("SELECT m.a, CONVERT(geometry, m.b) AS g FROM shop.missing AS m FOR JSON PATH")]
    [InlineData("SELECT m.a, TRY_CAST(m.b AS sys.geography) AS g FROM shop.missing AS m FOR JSON PATH")]
    [InlineData("SELECT d.g FROM (SELECT CAST(m.b AS geography) AS g FROM shop.missing AS m) AS d FOR JSON PATH")]
    [InlineData("SELECT p.id, p.g.STBuffer(1) AS b FROM shop.place AS p FOR JSON PATH")]
    [InlineData("SELECT p.id, g.STBuffer(1) AS b FROM shop.place AS p FOR JSON PATH")]
    [InlineData("SELECT p.id, (p.m).STEnvelope().STCentroid() AS b FROM shop.place AS p FOR JSON AUTO")]
    [InlineData("SELECT p.id, geography::[Null] AS b FROM shop.place AS p FOR JSON PATH")]
    [InlineData("SELECT p.id, COALESCE(p.g, 'POINT(1 1)') AS b FROM shop.place AS p FOR JSON PATH")]
    [InlineData("SELECT d.b FROM (SELECT p.g.STBuffer(1) AS b FROM shop.place AS p) AS d FOR JSON PATH")]
    [InlineData("SELECT d.* FROM (SELECT p.g.STBuffer(1) AS b FROM shop.place AS p) AS d FOR JSON PATH")]
    [InlineData("SELECT v.b FROM shop.place AS p CROSS APPLY (VALUES ('POINT(1 1)'), (p.g)) AS v (b) FOR JSON PATH")]
    [InlineData("SELECT 'POINT(1 1)' AS b FROM shop.item AS i UNION ALL SELECT p.g FROM shop.place AS p FOR JSON PATH")]
    [InlineData("SELECT p.g.STBuffer(1) AS b FROM shop.place AS p UNION ALL SELECT p.g FROM shop.place AS p FOR JSON PATH")]
    // A method that isn't there (6506), and one that gives a spatial value whichever of the two types it is on.
    [InlineData("SELECT p.id, p.g.stBuffer(1) AS b FROM shop.place AS p FOR JSON PATH")]
    [InlineData("SELECT p.id, p.h.STBuffer(1) AS b FROM shop.place AS p FOR JSON PATH")]
    [InlineData("SELECT m.a.STBuffer(1) AS b FROM shop.missing AS m FOR JSON PATH")]
    [InlineData("SELECT (m.a).STBuffer(1).Reduce(1) AS b FROM shop.missing AS m FOR JSON PATH")]
    [InlineData("SELECT i.nope FROM shop.item AS i FOR JSON PATH")]
    [InlineData("SELECT i.nope FROM shop.item AS i GROUP BY ALL i.nope FOR JSON PATH")]
    [InlineData("SELECT m.a FROM shop.missing AS m JOIN shop.item AS i ON i.nope = m.a FOR JSON PATH")]
    [InlineData("SELECT p.g FROM shop.place AS p UNION ALL SELECT q.g FROM shop.place AS q FOR JSON PATH")]
    [InlineData("SELECT i.id AS a, i.qty AS b FROM shop.item AS i UNION ALL SELECT 1 FOR JSON PATH")]
    [InlineData("SELECT i.id AS a, i.qty AS b FROM shop.item AS i UNION ALL SELECT m.a FROM shop.missing AS m FOR JSON PATH")]
    public void A_query_that_is_refused_is_not_warned_of_whatever_is_known_of_its_values(string query)
    {
        Assert.Empty(Warnings($"{query}, WITHOUT_ARRAY_WRAPPER;"));
        Assert.Empty(Warnings($"{Namespaces} {query}, WITHOUT_ARRAY_WRAPPER;"));
        Assert.Empty(Warnings($"SELECT 1 AS one; {query}, WITHOUT_ARRAY_WRAPPER;"));
    }

    [Theory]
    [InlineData($"{Undone} SELECT t.n AS a, t.n AS a FROM #t AS t FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]
    [InlineData("SELECT (SELECT COUNT(*) FROM shop.item AS i GROUP BY ALL i.qty FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS d;")]
    [InlineData("SELECT (SELECT m.a AS z, m.b AS z FROM shop.missing AS m FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS d;")]
    [InlineData("SELECT (SELECT p.g FROM shop.place AS p FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS d;")]
    [InlineData($"SELECT * FROM {Many} AS c;")]
    [InlineData($"SELECT 1 AS a FROM {Many} AS c;")]
    [InlineData($"SELECT * FROM {Many} AS c (a, b);")]
    [InlineData($"WITH c AS {Many} SELECT * FROM c;")]
    [InlineData($"{Namespaces}, c AS {Many} SELECT * FROM c;")]
    [InlineData($"WITH c (d) AS {Many} SELECT 1 AS a;")]
    [InlineData($"WITH c (d) AS (SELECT {Many}) SELECT 1 AS a;")]
    [InlineData($"WITH c AS {Many} SELECT 1 AS a;")]
    [InlineData("DECLARE @g geography; SELECT i.id, @g AS g FROM shop.item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]
    // A column that isn't there refuses the procedure, whichever statement reads it.
    [InlineData($"SELECT {Many} AS d; SELECT 1 AS a FROM shop.item AS i WHERE i.nope = 1;")]
    // Another query of a procedure that is never created.
    [InlineData($"SELECT {Many} AS d; SELECT 1 AS a FROM (SELECT 1) AS x;")]
    public void Nor_is_one_that_stands_in_a_statement_that_is_refused(string body) => Assert.Empty(Warnings(body));

    [Theory]
    [InlineData("SELECT * FROM (SELECT i.id FROM shop.item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS c;", false)]
    [InlineData("SELECT i.id AS a, i.qty AS a FROM shop.item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;", false)]
    [InlineData("SELECT p.g FROM shop.place AS p FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;", false)]
    [InlineData("SELECT MAX(m.a) AS m FROM shop.missing AS m FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;", false)]
    [InlineData("SELECT m.a FROM shop.missing AS m FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;", true)]
    public void A_query_file_is_warned_of_as_a_procedure_is(string text, bool warned) =>
        Assert.Equal(warned, InferQuery.Inferred(Tables, text).Diagnostics.Any(d => d.Code.ToString() == "HAR2111"));

    // ---- a call in FROM that gives no row, or that is refused ----------------------------------------------------------

    /// <summary>
    /// <c>OPENJSON</c> fails at its first document for a path it can't read, <c>STRING_SPLIT</c> at its first string for a separator that isn't one
    /// character and a regular expression's function for a flag there isn't, so none ever gives a row (observed: A_call_with_a_path_or_a_separator_it_can_t_take_never_gives_a_row).
    /// </summary>
    [Theory]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, 1) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, (-1)) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, 1.5) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, NULL) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, N'a') AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, '$a' COLLATE Latin1_General_BIN2) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, 'LAX $') WITH (a int) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY STRING_SPLIT(t.doc, 'ab') AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY STRING_SPLIT(t.doc, '') AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY STRING_SPLIT(t.doc, NULL) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY STRING_SPLIT(NULL, ',') AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY STRING_SPLIT((NULL), ',') AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY REGEXP_MATCHES(NULL, 'a') AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY REGEXP_SPLIT_TO_TABLE((NULL), 'a') AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY REGEXP_MATCHES(t.doc, (NULL)) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, N'\ta') AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY STRING_SPLIT(t.doc, (N',,'), 1) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY REGEXP_MATCHES(t.doc, 'a', 'z') AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY REGEXP_MATCHES(t.doc, NULL) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY REGEXP_SPLIT_TO_TABLE(t.doc, 'a', 'I') AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY REGEXP_SPLIT_TO_TABLE(t.doc, 'a', NULL) AS j")]
    [InlineData("SELECT {0} FROM {1} INNER JOIN STRING_SPLIT(@s, 'ab') AS j ON j.value = t.doc")]
    [InlineData("SELECT {0} FROM {1}, OPENJSON(@s, 1) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, 1) AS j GROUP BY t.id")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, 1) AS j GROUP BY ROLLUP (t.id)")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY (SELECT o.value FROM OPENJSON(t.doc, 1) AS o) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, 1) AS j WHERE t.id > 0 GROUP BY ALL t.id")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, 1) AS j GROUP BY ALL t.id HAVING COUNT(*) >= 0")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, 1) AS j GROUP BY t.id HAVING COUNT(*) >= 0")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY STRING_SPLIT(t.doc, 'ab') AS j GROUP BY ALL t.id")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY (SELECT o.value FROM OPENJSON(t.doc, 1) AS o) AS j GROUP BY ALL t.id")]
    [InlineData("SELECT {0} FROM {1} CROSS JOIN OPENJSON(NULL, 1) AS j CROSS JOIN shop.item AS i GROUP BY ALL t.id")]
    [InlineData("SELECT d.id FROM (SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, 1) AS j GROUP BY ALL t.id) AS d")]
    [InlineData("SELECT i.id FROM shop.item AS i CROSS JOIN (SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, 1) AS j GROUP BY ALL t.id) AS d")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, 1) AS j GROUP BY ALL t.id UNION ALL SELECT 1")]
    [InlineData("SELECT 1 AS id FROM {1} CROSS APPLY OPENJSON(t.doc, 1) AS j HAVING 1 = 1")]
    [InlineData("SELECT COUNT(*) AS n FROM {1} CROSS APPLY OPENJSON(t.doc, 1) AS j GROUP BY ()")]
    [InlineData("SELECT COUNT(*) AS n FROM {1} CROSS APPLY OPENJSON(t.doc, 1) AS j GROUP BY GROUPING SETS ((), (t.id))")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, 1) AS j UNION ALL SELECT 1")]
    [InlineData("SELECT 1 AS id UNION SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, 1) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, 1) AS j INTERSECT SELECT i.id FROM shop.item AS i")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, 1) AS j EXCEPT SELECT i.id FROM shop.item AS i")]
    public void A_call_that_never_gives_a_row_leaves_none_to_warn_of(string query) => NeverWarned(query);

    [Theory]
    [InlineData("WITH c AS (SELECT o.value FROM OPENJSON(@s, 1) AS o) SELECT c.value FROM c")]
    [InlineData("WITH c AS (SELECT m.a FROM shop.missing AS m CROSS APPLY OPENJSON(m.b, 1) AS o) SELECT 1 AS one FROM c JOIN shop.item AS i ON i.qty = c.a")]
    [InlineData("SELECT * FROM shop.missing AS m CROSS APPLY OPENJSON(m.b, 1) AS o UNION ALL SELECT 1, 2")]
    public void Nor_does_one_in_a_name_or_under_a_star(string query) => Assert.Empty(Warnings($"DECLARE @s nvarchar(99); {query} FOR JSON AUTO, WITHOUT_ARRAY_WRAPPER;"));

    /// <summary>An outer join keeps the rows a <c>NULL</c> gives nothing for, a path or a separator may be one it takes, and another query's rows are its own.</summary>
    [Theory]
    [InlineData("SELECT {0} FROM {1} OUTER APPLY OPENJSON(t.doc, 1) AS j")]
    [InlineData("SELECT {0} FROM {1} WHERE t.id > 9 GROUP BY ALL t.id")]
    [InlineData("SELECT {0} FROM {1} WHERE t.id > 9 GROUP BY ALL t.id HAVING COUNT(*) = 0")]
    [InlineData("SELECT {0} FROM {1} OUTER APPLY OPENJSON(t.doc, 1) AS j GROUP BY ALL t.id")]
    [InlineData("SELECT {0} FROM {1} OUTER APPLY OPENJSON(t.doc, 1) AS j WHERE t.id > 9 GROUP BY ALL t.id")]
    [InlineData("SELECT {0} FROM {1} LEFT JOIN OPENJSON(NULL, 1) AS j ON 1 = 1 CROSS JOIN shop.item AS i GROUP BY ALL t.id")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY (SELECT COUNT(*) AS n FROM OPENJSON(t.doc, 1) AS o) AS j GROUP BY ALL t.id")]
    [InlineData("SELECT i.id FROM shop.item AS i LEFT JOIN (SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, 1) AS j GROUP BY ALL t.id) AS d ON 1 = 1")]
    [InlineData("SELECT i.id FROM shop.item AS i CROSS APPLY (SELECT COUNT(*) AS n FROM (SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, 1) AS j GROUP BY ALL t.id) AS e) AS d")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, 1) AS j GROUP BY ALL t.id UNION ALL SELECT i.id FROM shop.item AS i")]
    [InlineData("SELECT {0} FROM {1} OUTER APPLY STRING_SPLIT(t.doc, 'ab') AS j")]
    [InlineData("SELECT {0} FROM {1} LEFT JOIN OPENJSON(NULL, 1) AS j ON 1 = 1")]
    [InlineData("SELECT {0} FROM {1} FULL JOIN OPENJSON(NULL, 1) AS j ON 1 = 1")]
    [InlineData("SELECT {0} FROM {1} LEFT JOIN (shop.item AS i CROSS JOIN OPENJSON(NULL, 1) AS j) ON 1 = 1")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY (SELECT MAX(o.value) AS m FROM OPENJSON(t.doc, 1) AS o) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, '$') AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, ' lax $.a') AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, N'\t$') AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, N'$\n.a') AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, N'lax\t$') AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, N'$.a\t') AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, N'$\r\n.a') AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, N'$. a') AS j")]
    [InlineData("SELECT {0} FROM {1} OUTER APPLY STRING_SPLIT(NULL, ',') AS j")]
    [InlineData("SELECT {0} FROM {1} OUTER APPLY STRING_SPLIT((NULL), ',') AS j")]
    [InlineData("SELECT {0} FROM {1} OUTER APPLY REGEXP_MATCHES(NULL, 'a') AS j")]
    [InlineData("SELECT {0} FROM {1} OUTER APPLY REGEXP_SPLIT_TO_TABLE((NULL), 'a') AS j")]
    [InlineData("SELECT {0} FROM {1} OUTER APPLY REGEXP_MATCHES(t.doc, (NULL)) AS j")]
    [InlineData("SELECT {0} FROM {1} OUTER APPLY REGEXP_MATCHES(t.doc, 'a', (NULL)) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY STRING_SPLIT(t.doc, ',', - -1) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY STRING_SPLIT(t.doc, ',', -(-1)) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY STRING_SPLIT(t.doc, ',', -0) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY (SELECT COUNT(*) AS n FROM STRING_SPLIT(t.doc, NULL) AS o) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY (SELECT COUNT(*) AS n FROM STRING_SPLIT(NULL, ',') AS o) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, '$(Path)') AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, @s) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, 0x24) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, '$.a[*]') WITH (a int) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY STRING_SPLIT(t.doc, ' ') AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY STRING_SPLIT(t.doc, '$(Separator)') AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY STRING_SPLIT(t.doc, @s) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY STRING_SPLIT(t.doc, ',', 1 - 0) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY STRING_SPLIT(t.doc, ',', 01) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY STRING_SPLIT(t.doc, ',', NULL) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY STRING_SPLIT(t.doc, N'\U0001F600') AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY REGEXP_MATCHES(t.doc, 'a', 'is') AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY REGEXP_MATCHES(t.doc, 'a', '') AS j")]
    [InlineData("SELECT {0} FROM {1} OUTER APPLY REGEXP_MATCHES(t.doc, 'a', 'z') AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY GENERATE_SERIES(1, 3, 10) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY GENERATE_SERIES(1.0, 3.0, 0.1) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY GENERATE_SERIES(1.0, CAST(3 AS decimal(5, 2))) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, 1) AS j UNION ALL SELECT i.id FROM shop.item AS i")]
    [InlineData("SELECT i.id FROM shop.item AS i EXCEPT SELECT {0} FROM {1} CROSS APPLY OPENJSON(t.doc, 1) AS j")]
    [InlineData("SELECT {0} FROM {1} WHERE EXISTS (SELECT 1 FROM OPENJSON(t.doc) AS j)")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY GENERATE_SERIES(1, 3) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY GENERATE_SERIES(1, t.id) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY GENERATE_SERIES(1.0, 3.00) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY GENERATE_SERIES(@id, 3, NULL) AS j")]
    public void One_that_may_give_rows_is_warned_of(string query) => Assert.All(Bodies(query), b => Assert.Single(Warnings(b)));

    /// <summary>
    /// A call SQL Server refuses for its arguments' types refuses the statement, and most often the procedure, wherever in it the call stands (observed:
    /// A_call_in_from_is_refused_for_the_types_it_is_given).
    /// </summary>
    [Theory]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY GENERATE_SERIES(1, 'x') AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY GENERATE_SERIES(1, '3') AS j")]
    [InlineData("SELECT {0} FROM {1} OUTER APPLY GENERATE_SERIES(1, 3, '1') AS j")]
    [InlineData("SELECT {0} FROM {1} OUTER APPLY GENERATE_SERIES(1, 3, 0) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY GENERATE_SERIES(1.0, 3.0, (0.0)) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY STRING_SPLIT(t.doc, ',', -1) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY STRING_SPLIT(t.doc, ',', - - -1) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY STRING_SPLIT(t.doc, ',', -(+1)) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY GENERATE_SERIES(t.id, 'x') AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY GENERATE_SERIES(1, @s) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY GENERATE_SERIES(1, CAST(3 AS bigint)) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY GENERATE_SERIES(1e0, 3e0) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY STRING_SPLIT(@id, ',') AS j")]
    [InlineData("SELECT {0} FROM {1} OUTER APPLY STRING_SPLIT(t.doc, 1) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY STRING_SPLIT(t.doc, @id) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY STRING_SPLIT(t.doc, ',', 2) AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY STRING_SPLIT(t.doc, ',', '1') AS j")]
    [InlineData("SELECT {0} FROM {1} CROSS APPLY REGEXP_MATCHES(@id, 'x') AS j")]
    [InlineData("SELECT {0} FROM {1} WHERE EXISTS (SELECT 1 FROM GENERATE_SERIES(1, 'x') AS j)")]
    [InlineData("SELECT {0} FROM {1} WHERE t.id IN (SELECT s.value FROM GENERATE_SERIES(1, 'x') AS s)")]
    public void One_that_is_refused_for_its_types_leaves_no_statement_to_warn_of(string query) => NeverWarned(query);

    /// <summary>A caller's temporary table refuses the call for that caller alone (observed: A_caller_s_table_refuses_a_call_for_that_caller_alone); the procedure's own refuses it for all.</summary>
    /// <param name="first">What the first caller's table holds.</param>
    /// <param name="second">What the second's does.</param>
    /// <param name="call">The call over it.</param>
    [Theory]
    [InlineData("int", "bigint", "GENERATE_SERIES(1, n.n)")]
    [InlineData("bigint", "int", "GENERATE_SERIES(1, n.n)")]
    [InlineData("nvarchar(9)", "int", "STRING_SPLIT(n.n, ',')")]
    [InlineData("int", "varchar(9)", "REGEXP_MATCHES(n.n, 'a')")]
    [InlineData("xml", "int", "n.n.nodes('/a') AS j(x)")]
    [InlineData("int", "xml", "n.n.nodes('/a') AS j(x)")]
    public void A_caller_s_table_refuses_a_call_for_that_caller_alone(string first, string second, string call)
    {
        var read = $"SELECT t.id FROM shop.item AS t CROSS JOIN #c AS n CROSS APPLY {call}{(call.Contains(" AS j", StringComparison.Ordinal) ? "" : " AS j")} FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;";
        var run = InferProcedure.Inferred("*.*", [
            ("tables.sql", Tables),
            ("reads.sql", $"CREATE PROCEDURE shop.reads AS {read}"),
            ("one.sql", $"CREATE PROCEDURE shop.one AS CREATE TABLE #c (n {first} NOT NULL); EXEC shop.reads;"),
            ("two.sql", $"CREATE PROCEDURE shop.two AS CREATE TABLE #c (n {second} NOT NULL); EXEC shop.reads;")]);

        Assert.Single(run.Diagnostics, d => d.Code.ToString() == "HAR2111");
        string[] types = [first, second];
        Assert.Single(types, t => Warnings($"CREATE TABLE #c (n {t} NOT NULL); {read}").Count == 0);
    }

    /// <summary>A level without the function doesn't find it, so the statement fails whenever it runs (HAR2113), and one before it is as it was.</summary>
    [Theory]
    [InlineData("SELECT 1 AS id FROM GENERATE_SERIES(1, 3) AS s", 150, 0)]
    [InlineData("SELECT 1 AS id FROM GENERATE_SERIES(1, 3) AS s", 160, 1)]
    [InlineData("SELECT t.id FROM shop.missing AS t CROSS APPLY OPENJSON(t.doc) AS j", 120, 0)]
    [InlineData("SELECT t.id FROM shop.missing AS t CROSS APPLY OPENJSON(t.doc) AS j", 130, 1)]
    [InlineData("SELECT t.id FROM shop.item AS t WHERE EXISTS (SELECT 1 FROM STRING_SPLIT(@s, ',') AS j)", 120, 0)]
    [InlineData("SELECT t.id FROM shop.item AS t WHERE EXISTS (SELECT 1 FROM STRING_SPLIT(@s, ',') AS j)", 130, 1)]
    public void One_the_level_lacks_leaves_its_statement_out_alone(string query, int level, int warned)
    {
        var body = $"DECLARE @s nvarchar(99); {query} FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;";
        Assert.Equal(warned, Warnings(body, level).Count);
        Assert.Equal(warned + 1, Warnings($"SELECT i.qty FROM shop.item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER; {body}", level).Count);
    }

    private static readonly string[] Sources = ["shop.box AS t", "shop.missing AS t"];

    /// <summary>The same query over a table of the project and over one it doesn't have, whose types aren't known.</summary>
    private static string[] Bodies(string query) => [.. Sources
        .Select(t => $"DECLARE @s nvarchar(99); {query.Replace("{0}", "t.id", StringComparison.Ordinal).Replace("{1}", t, StringComparison.Ordinal)} FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")];

    private static void NeverWarned(string query) => Assert.All(Bodies(query), b => Assert.Empty(Warnings(b)));

    // An aggregate without a GROUP BY gives one row whatever it reads (observed: An_aggregate_is_one_object_whatever_it_reads).
    [Theory]
    [InlineData("SELECT MAX(m.a) AS m FROM shop.missing AS m")]
    [InlineData("SELECT MAX(a) AS m FROM shop.missing")]
    [InlineData("SELECT MAX(m.a) + 1 AS m FROM shop.missing AS m")]
    [InlineData("SELECT COUNT(1) AS m FROM shop.item AS i")]
    [InlineData("SELECT MAX(m.a) AS m FROM shop.missing AS m GROUP BY ()")]
    [InlineData("SELECT MAX(m.a) AS m FROM shop.missing AS m GROUP BY (), ()")]
    [InlineData("SELECT (SELECT MAX(m.b)) AS m FROM shop.missing AS m")]
    [InlineData("SELECT (SELECT (SELECT MAX(m.b))) AS m FROM shop.missing AS m")]
    [InlineData("SELECT (SELECT MAX(i.qty)) AS m FROM shop.item AS i")]
    [InlineData("SELECT 1 AS m FROM shop.item AS i ORDER BY MAX(i.qty)")]
    [InlineData("SELECT MAX(i.qty) AS m FROM shop.item AS i GROUP BY ()")]
    [InlineData("SELECT d.m FROM (SELECT MAX(m.a) AS m FROM shop.missing AS m) AS d")]
    [InlineData("WITH c AS (SELECT MAX(m.a) AS m FROM shop.missing AS m) SELECT c.m FROM c")]
    [InlineData("SELECT MAX(e.id) AS m FROM shop.elsewhere AS e")]
    [InlineData("CREATE TABLE ##t (n int NULL); INSERT ##t (n) VALUES (1), (2); SELECT MAX(t.n) AS m FROM ##t AS t")]
    [InlineData($"{Undone} SELECT MAX(t.n) AS m FROM #t AS t")]
    [InlineData($"{Undone} SELECT d.m FROM (SELECT MAX(t.n) AS m FROM #t AS t) AS d")]
    [InlineData($"{Namespaces} SELECT MAX(m.a) AS m FROM shop.missing AS m")]
    [InlineData("SELECT (SELECT d.x FROM (SELECT MAX(m.b) AS x) AS d) AS m FROM shop.missing AS m")]
    [InlineData("SELECT (SELECT d.x FROM (SELECT MAX(i.qty) AS x) AS d) AS m FROM shop.item AS i")]
    [InlineData("SELECT (SELECT p.[1] FROM (SELECT MAX(m.b) AS q, 1 AS k) AS s PIVOT (MAX(q) FOR k IN ([1])) AS p) AS m FROM shop.missing AS m")]
    [InlineData("SELECT (SELECT p.[1] FROM (SELECT MAX(i.qty) AS q, 1 AS k) AS s PIVOT (MAX(q) FOR k IN ([1])) AS p) AS m FROM shop.item AS i")]
    [InlineData("SELECT (SELECT p.v FROM (SELECT MAX(m.b) AS q) AS s UNPIVOT (v FOR w IN (q)) AS p) AS m FROM shop.missing AS m")]
    [InlineData("SELECT (SELECT z.v FROM (SELECT p.[1] FROM (SELECT MAX(m.b) AS q, 1 AS k) AS s PIVOT (MAX(q) FOR k IN ([1])) AS p) AS y UNPIVOT (v FOR w IN ([1])) AS z) AS m FROM shop.missing AS m")]
    [InlineData("SELECT (SELECT d.x FROM (SELECT 1 AS one) AS o CROSS APPLY (SELECT MAX(m.b) AS x) AS d) AS m FROM shop.missing AS m")]
    public void An_aggregate_is_one_row_whatever_it_reads(string query)
    {
        Assert.Empty(Warnings($"{query} FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;"));
        Assert.Empty(Warnings($"{query} FOR JSON AUTO, WITHOUT_ARRAY_WRAPPER;"));
    }

    // One that reads the query's column where it can't be the query's own is refused (observed: An_aggregate_of_an_outer_query_s_column_is_refused_elsewhere).
    [Theory]
    [InlineData("SELECT d.x FROM shop.missing AS m CROSS APPLY (SELECT MAX(m.b) AS x) AS d")]
    [InlineData("SELECT d.x FROM shop.missing AS m OUTER APPLY (SELECT MAX(m.b) AS x) AS d")]
    [InlineData("SELECT d.x FROM shop.missing AS m CROSS APPLY (SELECT MAX(b) AS x) AS d")]
    [InlineData("SELECT d.x FROM shop.item AS i CROSS APPLY (SELECT MAX(i.qty) AS x) AS d")]
    [InlineData("SELECT v.x FROM shop.missing AS m CROSS APPLY (VALUES (MAX(m.b))) AS v (x)")]
    [InlineData("SELECT p.v FROM shop.missing AS m CROSS APPLY (SELECT MAX(m.b) AS q) AS s UNPIVOT (v FOR w IN (q)) AS p")]
    [InlineData("SELECT p.v FROM shop.missing AS m CROSS APPLY (SELECT MAX(b) AS q) AS s UNPIVOT (v FOR w IN (q)) AS p")]
    [InlineData("SELECT p.v FROM shop.item AS i CROSS APPLY (SELECT MAX(i.qty) AS q) AS s UNPIVOT (v FOR w IN (q)) AS p")]
    [InlineData("SELECT p.[1] FROM shop.missing AS m CROSS APPLY (SELECT MAX(m.b) AS q, 1 AS k) AS s PIVOT (MAX(q) FOR k IN ([1])) AS p")]
    [InlineData("SELECT z.v FROM shop.missing AS m CROSS APPLY (SELECT MAX(m.b) AS q, 1 AS k) AS s PIVOT (MAX(q) FOR k IN ([1])) AS p UNPIVOT (v FOR w IN ([1])) AS z")]
    [InlineData("SELECT p.v FROM shop.missing AS m CROSS APPLY (SELECT MAX(b) AS q FROM shop.elsewhere AS e) AS s UNPIVOT (v FOR w IN (q)) AS p")]
    [InlineData("SELECT (SELECT MAX(b) FROM shop.elsewhere AS e) AS x FROM (SELECT * FROM shop.missing) AS d")]
    [InlineData("SELECT (SELECT MAX(m.b + i.qty) FROM shop.item AS i) AS x FROM shop.missing AS m")]
    [InlineData("SELECT m.a FROM shop.missing AS m WHERE m.b = (SELECT MAX(m.b))")]
    [InlineData("SELECT m.a FROM shop.missing AS m JOIN shop.item AS i ON i.id = (SELECT MAX(m.b))")]
    public void An_aggregate_over_the_query_s_columns_anywhere_leaves_the_warning_out(string query) =>
        Assert.Empty(Warnings($"{query} FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;"));

    [Theory]
    [InlineData("SELECT d.x FROM shop.missing AS m CROSS APPLY (SELECT MAX(i.id) AS x FROM shop.item AS i) AS d")]
    [InlineData("SELECT d.x FROM shop.missing AS m CROSS APPLY (SELECT MAX(i.id) AS x FROM shop.item AS i WHERE i.qty = m.b) AS d")]
    [InlineData("SELECT d.x FROM shop.missing AS m CROSS JOIN (SELECT MAX(a) AS x FROM shop.missing) AS d")]
    [InlineData("SELECT m.a FROM shop.missing AS m WHERE m.b = (SELECT MAX(k.b) FROM shop.missing AS k)")]
    [InlineData("SELECT d.x FROM shop.missing AS m CROSS APPLY (SELECT COUNT(*) AS x) AS d")]
    [InlineData("SELECT p.[1] FROM shop.missing AS m CROSS APPLY (SELECT i.id, i.qty, 1 AS k FROM shop.item AS i) AS s PIVOT (MAX(qty) FOR k IN ([1])) AS p")]
    [InlineData("SELECT p.v FROM shop.missing AS m CROSS APPLY (SELECT MAX(i.qty) AS q FROM shop.item AS i) AS s UNPIVOT (v FOR w IN (q)) AS p")]
    [InlineData("SELECT p.v FROM shop.missing AS m CROSS APPLY (SELECT MAX(i.id) AS q FROM shop.item AS i WHERE i.id < m.b) AS s UNPIVOT (v FOR w IN (q)) AS p")]
    [InlineData("SELECT CAST(p.g AS nvarchar(99)) AS g FROM shop.place AS p")]
    [InlineData("SELECT CONVERT(varchar(99), p.g) AS g FROM shop.place AS p")]
    public void One_of_another_query_s_rows_changes_nothing_nor_does_text_made_of_a_spatial_value(string query) =>
        Assert.Single(Warnings($"{query} FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;"));

    /// <summary>
    /// A function of another database may be named like a method that gives a spatial value, and what it gives is written (observed: A_function_named_like_a_spatial_method_gives_what_for_json_writes). What a method
    /// of a CLR type of the project's own gives, whatever its name, may be a value that is refused (observed: What_a_method_of_the_project_s_own_type_gives_may_be_refused_by_for_json).
    /// </summary>
    [Theory]
    [InlineData("other.dbo.Reduce(1)", true)]
    [InlineData("[other].[dbo].Reduce(p.id)", true)]
    [InlineData("other.dbo.MakeValid()", true)]
    [InlineData("other.dbo.STBuffer(1)", true)]
    [InlineData("other.dbo.Other(1)", true)]
    [InlineData("p.c.Reduce(1)", false)]
    [InlineData("p.c.Other(1)", false)]
    [InlineData("(p.c).Other(1)", false)]
    [InlineData("(p.c).Rank", false)]
    [InlineData("@c.Other(1)", false)]
    [InlineData("p.c.Other(1).Reduce(1)", false)]
    [InlineData("dbo.own::Make()", false)]
    [InlineData("dbo.own::[Null]", false)]
    [InlineData("p.c", false)]
    [InlineData("CAST(p.c AS nvarchar(9))", true)]
    public void What_is_not_a_function_s_is_warned_of_only_where_it_is_surely_written(string value, bool warned)
    {
        foreach (var query in (string[])[$"SELECT {value} AS a FROM shop.shape AS p FOR JSON PATH", $"SELECT p.id, {value} AS a FROM shop.shape AS p FOR JSON AUTO", $"SELECT d.a FROM (SELECT {value} AS a FROM shop.shape AS p) AS d FOR JSON PATH"])
        {
            var outcome = InferProcedure.Inferred(
                "shop.reads",
                ("shop.sql", "CREATE SCHEMA shop;"),
                ("own.sql", "CREATE TYPE dbo.own EXTERNAL NAME parts.Own;"),
                ("shape.sql", "CREATE TABLE shop.shape (id int NOT NULL PRIMARY KEY, c dbo.own NULL);"),
                ("reads.sql", $"CREATE PROCEDURE shop.reads AS BEGIN DECLARE @c dbo.own; {query}, WITHOUT_ARRAY_WRAPPER; END;"));
            Assert.Equal((query, warned), (query, outcome.Diagnostics.Any(d => d.Code.ToString() == "HAR2111")));
        }
    }

    /// <summary>
    /// A temporary table's CLR columns have the system's types, whether or not the project has a type of its own, so what their methods give is known (observed: What_a_method_on_a_temporary_table_s_column_gives_is_written_by_its_type).
    /// </summary>
    [Theory]
    [InlineData("v.gg.STAsText()", true)]
    [InlineData("v.gg.STArea()", true)]
    [InlineData("(v.gg).Lat", true)]
    [InlineData("v.gg.STBuffer(1).STAsText()", true)]
    [InlineData("v.h.GetLevel()", true)]
    [InlineData("v.h.ToString()", true)]
    [InlineData("v.h.GetAncestor(1).ToString()", true)]
    [InlineData("v.x.value('(/a)[1]', 'int')", true)]
    [InlineData("v.gg", false)]
    [InlineData("v.gg.STBuffer(1)", false)]
    [InlineData("v.gg.Reduce(1).STBuffer(1)", false)]
    [InlineData("v.gg.Other(1)", false)]
    public void A_method_on_a_temporary_table_s_column_is_warned_of_by_what_it_gives(string value, bool warned)
    {
        foreach (var own in (string[])["", "CREATE TYPE dbo.own EXTERNAL NAME parts.Own;"])
        {
            foreach (var query in (string[])[
                $"SELECT {value} AS a FROM #q AS v FOR JSON PATH",
                $"SELECT {value} AS a FROM #r AS v FOR JSON PATH",
                $"SELECT {value} AS a FROM @q AS v FOR JSON PATH",
                $"SELECT {value} AS a FROM (SELECT q.gg, q.h, q.x FROM #q AS q) AS v FOR JSON PATH",
                $"WITH v AS (SELECT q.gg, q.h, q.x FROM #r AS q) SELECT {value} AS a FROM v FOR JSON PATH",
                $"SELECT d.a FROM (SELECT {value} AS a FROM #q AS v) AS d FOR JSON PATH"])
            {
                var outcome = InferProcedure.Inferred(
                    "dbo.reads",
                    ("own.sql", own),
                    ("place.sql", "CREATE TABLE dbo.place (gg geography NULL, h hierarchyid NULL, x xml NULL);"),
                    ("reads.sql", $"""
                        CREATE PROCEDURE dbo.reads AS BEGIN
                          DECLARE @q TABLE (gg geography NULL, h hierarchyid NULL, x xml NULL);
                          CREATE TABLE #q (gg geography NULL, h hierarchyid NULL, x xml NULL);
                          INSERT @q SELECT p.gg, p.h, p.x FROM dbo.place AS p;
                          INSERT #q SELECT p.gg, p.h, p.x FROM dbo.place AS p;
                          SELECT q.gg, q.h, q.x INTO #r FROM #q AS q;
                          {query}, WITHOUT_ARRAY_WRAPPER;
                        END;
                        """));
                Assert.Equal((own, query, warned), (own, query, outcome.Diagnostics.Any(d => d.Code.ToString() == "HAR2111")));
            }
        }
    }

    // In a subquery it is the query's that has the columns it reads. One that may be the subquery's own is left out, though it may be the outer query's, whose rows are then several.
    [Theory]
    [InlineData("SELECT MAX(m.a) AS m FROM shop.missing AS m", false)]
    [InlineData("SELECT MAX(m.a) AS m FROM shop.missing AS m WHERE m.b = i.id", false)]
    [InlineData("SELECT COUNT(1) AS m FROM shop.missing AS m", false)]
    [InlineData("SELECT MAX(a) AS m FROM shop.missing AS m", false)]
    [InlineData("SELECT MAX(qty) AS m FROM shop.missing AS m", false)]
    [InlineData("SELECT MAX(i.qty) AS m FROM shop.missing AS m", true)]
    [InlineData("SELECT m.a FROM shop.missing AS m", true)]
    [InlineData("SELECT MAX(m.a) AS m FROM shop.missing AS m GROUP BY m.b", true)]
    public void So_is_one_in_a_subquery_that_reads_its_own_table(string query, bool warned) =>
        Assert.Equal(warned ? 1 : 0, Warnings($"SELECT i.id, ({query} FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS d FROM shop.item AS i;").Count);

    [Fact]
    public void Rows_under_xml_namespaces_keep_an_unknown_content()
    {
        var document = InferProcedure.Inferred("*.*", [("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE shop.p AS {Namespaces} SELECT i.id FROM shop.item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]).Expected();
        var result = Assert.Single(Assert.Single(document.Objects).Results!);

        Assert.Equal(IrCardinality.Many, result.Cardinality);
        Assert.IsType<IrUnknownType>(result.Type);
    }

    // ---- where its text goes ------------------------------------------------------------------------------------------

    private const string Many = "(SELECT i.id FROM shop.item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER)";

    [Theory]
    [InlineData($"SELECT {Many} AS d;", null)]
    [InlineData($"SELECT {Many} AS d FOR JSON PATH;", null)]
    [InlineData($"DECLARE @j nvarchar(max) = {Many}; SELECT @j AS d;", null)]
    [InlineData($"DECLARE @j nvarchar(max) = {Many}; SELECT json_query(@j, '$') AS d;", "The SQL also reads @j: json_query reads the first object")]
    [InlineData($"DECLARE @j nvarchar(max); SELECT @j = {Many}; SELECT o.[key] FROM OPENJSON(@j) AS o;", "The SQL also reads @j: openjson reads the first object")]
    [InlineData($"SELECT json_query({Many}) AS d;", "json_query reads the first object and drops the rest without an error")]
    [InlineData($"SELECT JSON_QUERY(ISNULL({Many}, '[]'), '$') AS d;", "json_query reads the first object and drops the rest without an error")]
    [InlineData($"SELECT o.[key] FROM OPENJSON({Many}) AS o;", "openjson reads the first object and drops the rest without an error")]
    [InlineData($"SELECT json_value({Many}, '$.id') AS d;", "json_value reads the first object alone, and fails (13609) for a key that object doesn't have")]
    [InlineData($"SELECT json_modify({Many}, '$.id', 1) AS d;", "json_modify fails (13609)")]
    [InlineData($"SELECT CAST({Many} AS json) AS d;", "Converting it to json fails (13609)")]
    [InlineData($"SELECT CONVERT(json, {Many}) AS d;", "Converting it to json fails (13609)")]
    [InlineData($"DECLARE @d json = {Many}; SELECT @d AS d;", "Converting it to json fails (13609)")]
    [InlineData($"SELECT TRY_CAST({Many} AS json) AS d;", "Converting it to json gives NULL")]
    [InlineData($"SELECT TRY_CONVERT(json, {Many}) AS d;", "Converting it to json gives NULL")]
    public void A_subquery_is_warned_of_once_with_what_reads_it(string body, string? reader)
    {
        var warning = Assert.Single(Warnings(body));

        if (reader is null)
            Assert.DoesNotContain("json_query", warning.Message, StringComparison.Ordinal);
        else
            Assert.Contains(reader, warning.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData($"INSERT shop.box (id, doc) VALUES (@id, {Many});")]
    [InlineData($"INSERT shop.box (id, doc) SELECT i.id, {Many} FROM shop.item AS i;")]
    [InlineData($"INSERT shop.box (id, doc) OUTPUT inserted.doc VALUES (@id, {Many});")]
    [InlineData($"MERGE shop.box AS b USING (SELECT @id AS id) AS s ON b.id = s.id WHEN NOT MATCHED THEN INSERT (id, doc) VALUES (s.id, {Many});")]
    [InlineData($"UPDATE shop.box SET doc = {Many} WHERE id = @id;")]
    public void Text_written_to_a_table_is_warned_of(string body) => Assert.Single(Warnings(body));

    [Theory]
    [InlineData($"SELECT REPLACE({Many}, '/', '-') AS d;")]
    [InlineData($"SELECT LTRIM({Many}) AS d;")]
    [InlineData($"SELECT COMPRESS({Many}) AS d;")]
    [InlineData($"DECLARE @j nvarchar(max) = {Many}; SET @j = REPLACE(@j, '/', '-'); SELECT @j AS d;")]
    public void Text_a_function_changes_is_warned_of(string body) => Assert.Single(Warnings(body));

    // What stands before the text says what it is a part of: an array, or an object with one value there.
    [Theory]
    [InlineData($$"""SELECT N'{"item":' + {{Many}} + N'}' AS d;""")]
    [InlineData($$"""SELECT N'{"id":' + CAST(@id AS nvarchar(9)) + N',"item":' + {{Many}} + N'}' AS d;""")]
    [InlineData($$"""SELECT CONCAT(N'{"ok":true,"item":', {{Many}}, N'}') AS d;""")]
    [InlineData($$"""DECLARE @j nvarchar(max) = {{Many}}; SELECT N'{"items":[],"item":' + @j + N'}' AS d;""")]
    [InlineData($"SELECT {Many} + N'' AS d;")]
    [InlineData($"SELECT CONCAT({Many}, N'') AS d;")]
    [InlineData($"DECLARE @j nvarchar(max) = {Many}; PRINT N'sent ' + @j; SELECT @j AS d;")]
    [InlineData($"DECLARE @j nvarchar(max) = {Many}; SELECT '[' + @j + ']' AS a, @j AS d;")]
    public void Text_joined_to_text_that_opens_no_array_is_warned_of(string body) => Assert.Single(Warnings(body));

    // Brackets around it are an array of every row, isjson asks whether it is JSON, and a test for NULL reads no object. Where a value that
    // isn't a literal stands before it, the array may be open already.
    [Theory]
    [InlineData($"SELECT '[' + {Many} + ']' AS d;")]
    [InlineData($"SELECT CONCAT('[', {Many}, ']') AS d;")]
    [InlineData($$"""SELECT N'{"items":[' + {{Many}} + N']}' AS d;""")]
    [InlineData($$"""SELECT N'[{"id":0},' + {{Many}} + N']' AS d;""")]
    [InlineData($"SELECT '[' + CAST({Many} AS nvarchar(max)) + ']' AS d;")]
    [InlineData($"SELECT '[' + REPLACE({Many}, '/', '-') + ']' AS d;")]
    [InlineData($"DECLARE @j nvarchar(max) = {Many}; SELECT '[' + @j + ']' AS d;")]
    [InlineData($"DECLARE @j nvarchar(max) = {Many}; SELECT '[' + ISNULL(@j, '') + ']' AS d;")]
    [InlineData($"DECLARE @j nvarchar(max) = {Many}; SELECT CONCAT('[', COALESCE(@j, ''), ']') AS d;")]
    [InlineData($"DECLARE @j nvarchar(max) = {Many}; IF @j IS NULL SET @j = ''; SET @j = '[' + @j + ']'; SELECT @j AS d;")]
    [InlineData($"DECLARE @j nvarchar(max); SET @j = {Many}; SELECT json_query(concat('[', @j, ']')) AS d;")]
    [InlineData($"DECLARE @j nvarchar(max) = '['; SET @j += {Many}; SELECT @j + ']' AS d;")]
    [InlineData($"DECLARE @h nvarchar(9) = '['; SELECT @h + {Many} + ']' AS d;")]
    [InlineData($"SELECT ISJSON({Many}) AS d;")]
    [InlineData($"SELECT LEN({Many}) AS d;")]
    [InlineData($"SELECT IIF({Many} IS NULL, 0, 1) AS d;")]
    public void Text_that_is_put_in_brackets_or_asked_about_is_not(string body) => Assert.Empty(Warnings(body));

    [Fact]
    public void A_whole_key_compared_with_a_parameter_the_query_file_leaves_undeclared_is_not_warned_of()
    {
        static bool Warned(string column) => InferQuery.Inferred(
            Tables, $"SELECT i.id FROM shop.item AS i WHERE i.{column} = @x FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;").Diagnostics.Any(d => d.Code.ToString() == "HAR2111");

        Assert.False(Warned("id"));
        Assert.True(Warned("qty"));
    }

    [Fact]
    public void The_claim_stays_one_object_of_many_rows()
    {
        var document = InferProcedure.Inferred("*.*", [("tables.sql", Tables), ("p.sql", "CREATE PROCEDURE shop.p AS SELECT i.id FROM shop.item AS i FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]).Expected();
        var result = Assert.Single(Assert.Single(document.Objects).Results!);

        Assert.Equal(IrCardinality.Many, result.Cardinality);
        Assert.IsType<IrRef>(result.Type);
    }
}
