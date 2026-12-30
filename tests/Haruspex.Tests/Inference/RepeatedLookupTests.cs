using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>
/// Which lookups of a row by a whole key, for each row of the query they are in, bound no rows, since the server may make them by a scan that meets the
/// row twice (docs/decisions/0242-a-scan-can-repeat-or-miss-a-row.md). What the server does is observed in <c>GuaranteeObservationTests</c>.
/// </summary>
public class RepeatedLookupTests
{
    private const string Tables = """
        CREATE TABLE dbo.stock (id int NOT NULL PRIMARY KEY, code int NOT NULL CONSTRAINT uq_stock UNIQUE, kind int NOT NULL, qty int NOT NULL, INDEX ix_qty (qty));
        CREATE TABLE dbo.link (id int NOT NULL PRIMARY KEY, ref int NOT NULL, n int NOT NULL);
        CREATE TABLE dbo.part (a int NOT NULL, b int NOT NULL, qty int NOT NULL, PRIMARY KEY (a, b));
        """;

    private static IrCardinality Rows(string body, params string[] others)
    {
        (string, string)[] files = [("tables.sql", Tables), .. others.Select((o, i) => ($"o{i}.sql", o)), ("p.sql", $"CREATE PROCEDURE dbo.p @id int AS BEGIN {body} END")];
        var rows = (InferProcedure.Infer("dbo.p", files).Objects[0].Results ?? throw new InvalidOperationException("Unknown results."))[^1].Cardinality;
        AssumedScans.ComesBack(rows, files);
        return rows;
    }

    private static void Bounded(bool bounded, string body, params string[] others) => Assert.Equal(bounded ? IrCardinality.AtMostOne : IrCardinality.Many, Rows(body, others));

    [Theory]
    [InlineData("dbo.link AS l LEFT JOIN dbo.stock AS s ON s.code = l.ref", false)]
    [InlineData("dbo.link AS l LEFT JOIN dbo.stock AS s ON l.ref = s.code", false)]
    [InlineData("dbo.stock AS s RIGHT JOIN dbo.link AS l ON s.code = l.ref", false)]
    [InlineData("dbo.link AS l LEFT JOIN dbo.stock AS s ON s.code = @id", true)]
    [InlineData("dbo.link AS l LEFT JOIN dbo.stock AS s ON s.code = 7", true)]
    [InlineData("dbo.link AS l LEFT JOIN dbo.stock AS s ON s.code = l.ref AND s.code = @id", true)]
    [InlineData("dbo.link AS l LEFT JOIN dbo.stock AS s WITH (HOLDLOCK) ON s.code = l.ref", true)]
    [InlineData("dbo.link AS l LEFT JOIN dbo.stock AS s WITH (UPDLOCK) ON s.code = l.ref", false)]
    [InlineData("dbo.link AS l LEFT JOIN dbo.stock AS s WITH (INDEX(uq_stock)) ON s.code = l.ref", true)]
    [InlineData("dbo.link AS l LEFT JOIN dbo.part AS s ON s.a = @id AND s.b = l.ref", false)]
    [InlineData("dbo.link AS l LEFT JOIN (dbo.stock AS s JOIN dbo.link AS k ON k.id = s.kind) ON s.code = l.ref", false)]
    [InlineData("dbo.link AS l LEFT JOIN dbo.stock AS s ON s.code = l.ref JOIN dbo.link AS k ON k.id = l.n", false)]
    [InlineData("dbo.link AS l LEFT JOIN dbo.every AS s ON s.code = l.ref", false)]
    public void An_outer_join_by_a_key_compared_with_a_column_bounds_nothing(string from, bool bounded) =>
        Bounded(bounded, $"SELECT l.id, s.qty FROM {from} WHERE l.id = @id;", "CREATE VIEW dbo.every AS SELECT s.code, s.qty FROM dbo.stock AS s;");

    [Theory]
    [InlineData("dbo.link AS l JOIN dbo.stock AS s ON s.code = l.ref", false)]
    [InlineData("dbo.stock AS s JOIN dbo.link AS l ON l.ref = s.code", false)]
    [InlineData("dbo.link AS l JOIN dbo.stock AS s ON s.code = l.ref JOIN dbo.link AS k ON k.id = l.n", false)]
    [InlineData("dbo.link AS l CROSS JOIN dbo.stock AS s", false)]
    [InlineData("dbo.link AS l JOIN dbo.stock AS s ON s.code = @id", true)]
    [InlineData("dbo.link AS l JOIN dbo.stock AS s ON s.code = 7", true)]
    [InlineData("dbo.link AS l JOIN dbo.stock AS s ON s.code = l.ref AND s.id = @id", true)]
    [InlineData("dbo.link AS l JOIN dbo.stock AS s WITH (HOLDLOCK) ON s.code = l.ref", true)]
    [InlineData("dbo.link AS l JOIN dbo.stock AS s WITH (INDEX(uq_stock)) ON s.code = l.ref", true)]
    [InlineData("dbo.link AS l JOIN dbo.part AS s ON s.a = l.ref AND s.b = @id", false)]
    public void An_inner_join_by_a_key_compared_with_a_column_bounds_nothing(string from, bool bounded) =>
        Bounded(bounded, $"SELECT l.id, s.qty FROM {from} WHERE l.id = @id;");

    [Theory]
    [InlineData("OUTER APPLY (SELECT s.qty FROM dbo.stock AS s WHERE s.code = l.ref) AS x", false)]
    [InlineData("OUTER APPLY (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @id) AS x", true)]
    [InlineData("OUTER APPLY (SELECT TOP (1) s.qty FROM dbo.stock AS s WHERE s.code = l.ref) AS x", true)]
    [InlineData("OUTER APPLY (SELECT s.qty FROM dbo.stock AS s WITH (HOLDLOCK) WHERE s.code = l.ref) AS x", true)]
    [InlineData("OUTER APPLY (SELECT MAX(s.qty) AS qty FROM dbo.stock AS s WHERE s.code = l.ref) AS x", false)]
    [InlineData("CROSS APPLY (SELECT MAX(s.qty) AS qty FROM dbo.stock AS s WHERE s.code = l.ref) AS x", false)]
    [InlineData("CROSS APPLY (SELECT MAX(s.qty) AS qty FROM dbo.stock AS s WHERE s.kind = l.ref) AS x", true)]
    [InlineData("OUTER APPLY (SELECT MAX(s.qty) AS qty FROM dbo.stock AS s WHERE s.kind = l.ref) AS x", true)]
    [InlineData("OUTER APPLY (SELECT s.qty FROM dbo.stock AS s WHERE s.code = l.ref EXCEPT SELECT 0) AS x", false)]
    [InlineData("OUTER APPLY dbo.one(l.ref) AS x", false)]
    [InlineData("OUTER APPLY dbo.one(@id) AS x", true)]
    [InlineData("OUTER APPLY dbo.top_one(l.ref) AS x", true)]
    [InlineData("OUTER APPLY dbo.most_of_a_kind(l.ref) AS x", true)]
    [InlineData("CROSS APPLY dbo.most(l.ref) AS x", false)]
    [InlineData("CROSS APPLY (SELECT s.qty FROM dbo.stock AS s WHERE s.code = l.ref) AS x", false)]
    [InlineData("CROSS APPLY (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @id) AS x", true)]
    [InlineData("CROSS APPLY (SELECT TOP (1) s.qty FROM dbo.stock AS s WHERE s.code = l.ref) AS x", true)]
    [InlineData("CROSS APPLY dbo.one(l.ref) AS x", false)]
    [InlineData("CROSS APPLY dbo.one(@id) AS x", true)]
    public void An_apply_by_a_key_compared_with_a_column_bounds_nothing(string apply, bool bounded) =>
        Bounded(
            bounded,
            $"SELECT l.id, x.qty FROM dbo.link AS l {apply} WHERE l.id = @id;",
            "CREATE FUNCTION dbo.one (@c int) RETURNS TABLE AS RETURN SELECT s.qty FROM dbo.stock AS s WHERE s.code = @c;",
            "CREATE FUNCTION dbo.top_one (@c int) RETURNS TABLE AS RETURN SELECT TOP (1) s.qty FROM dbo.stock AS s WHERE s.code = @c;",
            "CREATE FUNCTION dbo.most (@c int) RETURNS TABLE AS RETURN SELECT MAX(s.qty) AS qty FROM dbo.stock AS s WHERE s.code = @c;",
            "CREATE FUNCTION dbo.most_of_a_kind (@c int) RETURNS TABLE AS RETURN SELECT MAX(s.qty) AS qty FROM dbo.stock AS s WHERE s.kind = @c;");

    [Theory]
    [InlineData("(SELECT s.qty FROM dbo.stock AS s WHERE s.code = l.ref)", false)]
    [InlineData("ISNULL((SELECT s.qty FROM dbo.stock AS s WHERE s.code = l.ref), 0)", false)]
    [InlineData("CASE WHEN l.n = 1 THEN (SELECT s.qty FROM dbo.stock AS s WHERE s.code = l.ref) END", false)]
    [InlineData("(SELECT s.qty FROM dbo.stock AS s WHERE s.code IN (l.ref))", false)]
    [InlineData("(SELECT s.qty FROM dbo.stock AS s WHERE s.code = l.ref + 1)", false)]
    [InlineData("(SELECT MAX(s.qty) FROM dbo.stock AS s WHERE s.code = l.ref)", false)]
    [InlineData("(SELECT DISTINCT s.qty FROM dbo.stock AS s WHERE s.code = l.ref)", false)]
    [InlineData("(SELECT s.qty FROM dbo.stock AS s WHERE s.code = l.ref GROUP BY s.qty)", false)]
    [InlineData("(SELECT s.qty FROM dbo.link AS k JOIN dbo.stock AS s ON s.code = k.ref WHERE k.id = l.n)", false)]
    [InlineData("(SELECT d.qty FROM (SELECT s.qty FROM dbo.stock AS s WHERE s.code = l.ref) AS d)", false)]
    [InlineData("(SELECT d.qty FROM (SELECT s.code, MAX(s.qty) AS qty FROM dbo.stock AS s GROUP BY s.code) AS d WHERE d.code = l.ref)", false)]
    [InlineData("(SELECT (SELECT s.qty FROM dbo.stock AS s WHERE s.code = l.ref))", false)]
    [InlineData("(SELECT l.q FROM (SELECT s.qty AS q, s.code FROM dbo.stock AS s WHERE s.code = l.ref) AS l)", false)]
    [InlineData("(SELECT MAX(ref) FROM (SELECT s.qty AS ref FROM dbo.stock AS s WHERE s.code = ref) AS x)", false)]
    [InlineData("(SELECT s.qty FROM dbo.stock AS s WHERE s.code = (SELECT k.ref FROM dbo.link AS k WHERE k.id = l.n))", false)]
    [InlineData("(SELECT s.qty FROM dbo.stock AS s WHERE s.code = @id AND EXISTS (SELECT 1 FROM dbo.link AS l WHERE l.ref = s.kind))", true)]
    [InlineData("(SELECT s.qty FROM dbo.stock AS s WHERE s.code = @id)", true)]
    [InlineData("(SELECT s.qty + l.n FROM dbo.stock AS s WHERE s.code = @id)", true)]
    [InlineData("(SELECT TOP (1) s.qty FROM dbo.stock AS s WHERE s.code = l.ref)", true)]
    [InlineData("(SELECT s.qty FROM dbo.stock AS s WITH (HOLDLOCK) WHERE s.code = l.ref)", true)]
    [InlineData("(SELECT MAX(s.qty) FROM dbo.stock AS s WHERE s.kind = l.ref)", true)]
    [InlineData("(SELECT s.qty FROM dbo.stock AS s WHERE s.kind = l.ref)", true)]
    [InlineData("(SELECT s.qty FROM dbo.stock AS s WHERE s.code = l.ref FOR JSON PATH)", true)]
    [InlineData("CASE WHEN EXISTS (SELECT 1 FROM dbo.stock AS s WHERE s.code = l.ref) THEN 1 ELSE 0 END", true)]
    public void A_scalar_subquery_by_a_key_compared_with_a_column_bounds_nothing(string subquery, bool bounded) =>
        Bounded(bounded, $"SELECT l.id, {subquery} AS v FROM dbo.link AS l WHERE l.id = @id;");

    [Theory]
    [InlineData("SELECT l.id FROM dbo.link AS l WHERE l.id = @id ORDER BY (SELECT s.qty FROM dbo.stock AS s WHERE s.code = l.ref);")]
    [InlineData("SELECT l.id FROM dbo.link AS l WHERE l.id = @id AND ISNULL((SELECT s.qty FROM dbo.stock AS s WHERE s.code = l.ref), 1) > 0;")]
    [InlineData("SELECT l.id FROM dbo.link AS l JOIN dbo.link AS k ON k.id = l.n AND k.n < (SELECT s.qty FROM dbo.stock AS s WHERE s.code = l.ref) WHERE l.id = @id;")]
    [InlineData("SELECT MAX(l.n) AS n, (SELECT s.qty FROM dbo.stock AS s WHERE s.code = MAX(l.ref)) AS qty FROM dbo.link AS l;")]
    [InlineData("SELECT l.id, COUNT(*) AS n FROM dbo.link AS l WHERE l.id = @id AND ISNULL((SELECT s.qty FROM dbo.stock AS s WHERE s.code = l.ref), 1) > 0 GROUP BY l.id;")]
    [InlineData("SELECT l.id FROM dbo.link AS l WHERE l.id = @id AND ISNULL((SELECT s.qty FROM dbo.stock AS s WHERE s.code = l.ref), 1) > 0 GROUP BY l.id, l.n HAVING MAX(l.n) > 0;")]
    [InlineData("SELECT l.id, MAX(x.qty) AS qty FROM dbo.link AS l CROSS APPLY (SELECT ISNULL((SELECT s.qty FROM dbo.stock AS s WHERE s.code = l.ref), 0) AS qty) AS x WHERE l.id = @id GROUP BY l.id;")]
    [InlineData("SELECT x.id, x.qty FROM dbo.with_stock AS x WHERE x.id = @id;")]
    [InlineData("SELECT x.id, x.qty FROM dbo.one_with_stock(@id) AS x;")]
    public void A_scalar_subquery_bounds_nothing_wherever_it_is_written(string body) =>
        Bounded(
            false,
            body,
            "CREATE VIEW dbo.with_stock AS SELECT l.id, (SELECT s.qty FROM dbo.stock AS s WHERE s.code = l.ref) AS qty FROM dbo.link AS l;",
            "CREATE FUNCTION dbo.one_with_stock (@i int) RETURNS TABLE AS RETURN SELECT l.id, (SELECT s.qty FROM dbo.stock AS s WHERE s.code = l.ref) AS qty FROM dbo.link AS l WHERE l.id = @i;");

    [Theory]
    [InlineData("SELECT TOP (1) l.id, s.qty FROM dbo.link AS l LEFT JOIN dbo.stock AS s ON s.code = l.ref WHERE l.id = @id;")]
    [InlineData("SET TRANSACTION ISOLATION LEVEL SERIALIZABLE; SELECT l.id, s.qty FROM dbo.link AS l LEFT JOIN dbo.stock AS s ON s.code = l.ref WHERE l.id = @id;")]
    [InlineData("SET TRANSACTION ISOLATION LEVEL SNAPSHOT; SELECT l.id, (SELECT s.qty FROM dbo.stock AS s WHERE s.code = l.ref) AS qty FROM dbo.link AS l WHERE l.id = @id;")]
    [InlineData("CREATE TABLE #s (code int NOT NULL PRIMARY KEY, qty int NOT NULL); SELECT l.id, s.qty FROM dbo.link AS l LEFT JOIN #s AS s ON s.code = l.ref WHERE l.id = @id;")]
    [InlineData("DECLARE @s TABLE (code int NOT NULL PRIMARY KEY, qty int NOT NULL); SELECT l.id, (SELECT s.qty FROM @s AS s WHERE s.code = l.ref) AS qty FROM dbo.link AS l WHERE l.id = @id;")]
    public void What_holds_the_rows_or_stops_at_one_keeps_the_bound(string body) => Bounded(true, body);

    [Theory]
    [InlineData("SET TRANSACTION ISOLATION LEVEL SERIALIZABLE; SELECT l.id, v.qty FROM dbo.link AS l LEFT JOIN dbo.not_held AS v ON v.code = l.ref WHERE l.id = @id;")]
    [InlineData("SET TRANSACTION ISOLATION LEVEL SERIALIZABLE; SELECT l.id, (SELECT v.qty FROM dbo.not_held AS v WHERE v.code = l.ref) AS qty FROM dbo.link AS l WHERE l.id = @id;")]
    [InlineData("SET TRANSACTION ISOLATION LEVEL SNAPSHOT; SELECT l.id, (SELECT v.qty FROM dbo.not_held AS v WHERE v.code = l.ref) AS qty FROM dbo.link AS l WHERE l.id = @id;")]
    public void A_level_does_not_hold_what_a_view_reads_with_a_hint_of_its_own(string body) =>
        Bounded(false, body, "CREATE VIEW dbo.not_held AS SELECT s.code, s.qty FROM dbo.stock AS s WITH (READCOMMITTEDLOCK);");

    private const string InAFunction = "(SELECT s.qty FROM dbo.stock AS s WHERE s.code = @c)";

    [Theory]
    [InlineData($"SELECT 1 AS qty WHERE ISNULL({InAFunction}, 1) > 0", "l.ref", false)]
    [InlineData($"SELECT {InAFunction} AS qty", "l.ref", false)]
    [InlineData($"SELECT x.qty FROM (SELECT 1 AS qty WHERE ISNULL({InAFunction}, 1) > 0) AS x", "l.ref", false)]
    [InlineData("SELECT x.qty FROM dbo.kept(@c) AS x", "l.ref", false)]
    [InlineData($"SELECT 1 AS qty WHERE ISNULL({InAFunction}, 1) > 0 EXCEPT SELECT 0", "l.ref", false)]
    [InlineData($"SELECT 1 AS qty WHERE ISNULL({InAFunction}, 1) > 0", "@id", true)]
    [InlineData($"SELECT TOP (1) 1 AS qty WHERE ISNULL({InAFunction}, 1) > 0", "l.ref", true)]
    [InlineData($"SELECT COUNT(*) AS qty WHERE ISNULL({InAFunction}, 1) > 0", "l.ref", false)]
    [InlineData($"SELECT COUNT(*) AS qty WHERE ISNULL({InAFunction}, 1) > 0", "@id", true)]
    [InlineData($"SELECT MAX(k.n) AS qty FROM dbo.link AS k WHERE {InAFunction} > 0", "l.ref", false)]
    [InlineData("WITH c AS (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @c) SELECT MAX(c.qty) AS qty FROM c", "l.ref", false)]
    [InlineData("WITH c AS (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @c) SELECT 1 AS qty WHERE ISNULL((SELECT c.qty FROM c), 1) > 0", "l.ref", false)]
    [InlineData("WITH c AS (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @c) SELECT MAX(c.qty) AS qty FROM c", "@id", true)]
    [InlineData("WITH c AS (SELECT s.qty FROM dbo.stock AS s WHERE s.kind = @c) SELECT MAX(d.qty) AS qty FROM (SELECT 1 AS qty UNION ALL SELECT 2) AS d WHERE EXISTS (SELECT 1 FROM c)", "l.ref", true)]
    [InlineData($"SELECT 1 AS qty WHERE EXISTS (SELECT 1 FROM dbo.link AS k WHERE {InAFunction} > 0)", "l.ref", false)]
    [InlineData("SELECT 1 AS qty WHERE EXISTS (SELECT 1 FROM dbo.stock AS s WHERE s.code = @c)", "l.ref", true)]
    [InlineData("SELECT dbo.qty_of(@c) AS qty", "l.ref", false)]
    [InlineData("SELECT dbo.qty_of(@c) AS qty", "@id", true)]
    public void An_inline_function_with_a_lookup_by_its_argument_counts_as_the_same_query_applied(string body, string argument, bool bounded)
    {
        foreach (var apply in (string[])["CROSS", "OUTER"])
        {
            Bounded(
                bounded,
                $"SELECT l.id, f.qty FROM dbo.link AS l {apply} APPLY dbo.looked({argument}) AS f WHERE l.id = @id;",
                $"CREATE FUNCTION dbo.looked (@c int) RETURNS TABLE AS RETURN {body};",
                $"CREATE FUNCTION dbo.kept (@c int) RETURNS TABLE AS RETURN SELECT 1 AS qty WHERE ISNULL({InAFunction}, 1) > 0;",
                $"CREATE FUNCTION dbo.qty_of (@c int) RETURNS int AS BEGIN RETURN {InAFunction}; END;");
        }
    }

    [Theory]
    [InlineData($"SELECT k.id, 1 AS qty FROM dbo.link AS k WHERE {InAFunction} > 0", "l.ref", false)]
    [InlineData($"SELECT k.id, {InAFunction} AS qty FROM dbo.link AS k", "l.ref", false)]
    [InlineData("SELECT k.id, dbo.qty_of(@c) AS qty FROM dbo.link AS k", "l.ref", false)]
    [InlineData($"SELECT k.id, 1 AS qty FROM dbo.link AS k WHERE {InAFunction} > 0", "@id", true)]
    [InlineData("SELECT k.id, k.n AS qty FROM dbo.link AS k WHERE k.ref = @c", "l.ref", true)]
    [InlineData("SELECT k.id, k.n AS qty FROM dbo.link AS k WHERE EXISTS (SELECT 1 FROM dbo.stock AS s WHERE s.code = @c)", "l.ref", true)]
    public void An_inline_function_passes_on_no_key_where_its_lookup_may_repeat_a_row(string body, string argument, bool bounded)
    {
        foreach (var apply in (string[])["CROSS", "OUTER"])
        {
            Bounded(
                bounded,
                $"SELECT l.id, f.qty FROM dbo.link AS l {apply} APPLY dbo.looked({argument}) AS f WHERE l.id = @id AND f.id = 1;",
                $"CREATE FUNCTION dbo.looked (@c int) RETURNS TABLE AS RETURN {body};",
                $"CREATE FUNCTION dbo.qty_of (@c int) RETURNS int AS BEGIN RETURN {InAFunction}; END;");
        }
    }

    private const string By = "FROM dbo.stock AS s WHERE s.code = l.ref";
    private const string Lookup = $"(SELECT s.qty {By})";
    private const string OfItsOwn = "(SELECT s.qty FROM dbo.stock AS s WHERE s.code = k.ref)";

    [Theory]
    [InlineData($"(SELECT COUNT(*) FROM dbo.part AS g WHERE {Lookup} > 0)")]
    [InlineData($"(SELECT MAX(1) WHERE {Lookup} > 0)")]
    [InlineData("(SELECT COUNT(*) FROM dbo.part AS g, dbo.stock AS s WHERE s.code = l.ref AND s.qty > 0)")]
    [InlineData("(SELECT MAX(g.qty) FROM dbo.part AS g JOIN dbo.stock AS s ON s.code = l.ref)")]
    [InlineData("(SELECT MAX(s.qty) FROM dbo.link AS k JOIN dbo.stock AS s ON s.code = k.ref WHERE k.id = l.n)")]
    [InlineData($"(SELECT MAX(k.n) FROM dbo.link AS k WHERE k.id = l.n AND {OfItsOwn} > 0)")]
    [InlineData("(SELECT MAX(x.qty) FROM (SELECT s.qty FROM dbo.stock AS s WHERE s.code = l.ref UNION ALL SELECT 1) AS x)")]
    [InlineData("(SELECT s.qty FROM dbo.link AS k LEFT JOIN dbo.stock AS s ON s.code = k.ref WHERE k.id = @id)")]
    [InlineData("(SELECT x.qty FROM dbo.link AS k CROSS APPLY (SELECT s.qty FROM dbo.stock AS s WHERE s.code = k.ref) AS x WHERE k.id = @id)")]
    [InlineData("(SELECT x.qty FROM dbo.link AS k OUTER APPLY (SELECT s.qty FROM dbo.stock AS s WHERE s.code = k.ref) AS x WHERE k.id = 1)")]
    [InlineData($"(SELECT {OfItsOwn} FROM dbo.link AS k WHERE k.id = @id)")]
    [InlineData("dbo.qty_of(l.ref)")]
    [InlineData("dbo.qty_through(l.ref)")]
    [InlineData("dbo.qty_assigned(l.ref) + 1")]
    [InlineData("dbo.not_in_the_project(l.ref)")]
    [InlineData("(SELECT MAX(g.qty) FROM dbo.part AS g WHERE dbo.qty_of(l.ref) > 0)")]
    [InlineData($"CASE WHEN EXISTS (SELECT 1 FROM dbo.part AS g WHERE {Lookup} > 0) THEN 1 END")]
    [InlineData($"CASE WHEN EXISTS (SELECT TOP (1) 1 FROM dbo.part AS g WHERE {Lookup} > 0) THEN 1 END")]
    [InlineData($"CASE WHEN l.n IN (SELECT g.a FROM dbo.part AS g WHERE {Lookup} > 0) THEN 1 END")]
    [InlineData($"CASE WHEN l.n = ANY (SELECT g.a FROM dbo.part AS g WHERE {Lookup} > 0) THEN 1 END")]
    [InlineData("CASE WHEN EXISTS (SELECT 1 FROM dbo.part AS g WHERE dbo.qty_of(l.ref) > 0) THEN 1 END")]
    public void A_lookup_at_any_depth_of_a_query_read_for_an_outer_row_bounds_nothing(string value)
    {
        Bounded(false, $"SELECT l.id, {value} AS v FROM dbo.link AS l WHERE l.id = @id;", Functions);
        Bounded(false, $"SELECT l.id FROM dbo.link AS l WHERE l.id = @id AND {value} > 0;", Functions);
        Bounded(false, $"SELECT l.id, x.v FROM dbo.link AS l CROSS APPLY (SELECT MAX(1) AS v WHERE l.n > 0 AND {value} > 0) AS x WHERE l.id = @id;", Functions);
    }

    [Theory]
    [InlineData("(SELECT COUNT(*) FROM dbo.part AS g, dbo.stock AS s WHERE s.code = @id AND g.a = l.n)")]
    [InlineData("(SELECT COUNT(*) FROM dbo.link AS k JOIN dbo.stock AS s ON s.code = k.ref WHERE k.n = l.n)")]
    [InlineData($"(SELECT COUNT(*) FROM dbo.link AS k WHERE k.n = l.n AND {OfItsOwn} > 0)")]
    [InlineData($"(SELECT MAX(k.n) FROM dbo.link AS k WHERE k.id = 1 AND {OfItsOwn} > 0)")]
    [InlineData("(SELECT MAX(1) WHERE (SELECT s.qty FROM dbo.link AS k LEFT JOIN dbo.stock AS s ON s.code = k.ref WHERE k.id = @id) > 0)")]
    [InlineData($"(SELECT TOP (1) g.qty FROM dbo.part AS g WHERE {Lookup} > 0)")]
    [InlineData($"(SELECT s.qty {By} ORDER BY s.qty OFFSET 0 ROWS FETCH NEXT 1 ROW ONLY)")]
    [InlineData($"LEN((SELECT g.qty FROM dbo.part AS g WHERE {Lookup} > 0 FOR JSON PATH))")]
    [InlineData($"LEN((SELECT g.qty FROM dbo.part AS g WHERE {Lookup} > 0 FOR XML PATH('')))")]
    [InlineData("(SELECT COUNT(*) FROM dbo.part AS g WHERE (SELECT s.qty FROM dbo.stock AS s WITH (HOLDLOCK) WHERE s.code = l.ref) > 0)")]
    [InlineData("(SELECT COUNT(*) FROM dbo.part AS g WHERE EXISTS (SELECT 1 FROM dbo.stock AS s WHERE s.code = l.ref))")]
    [InlineData("CASE WHEN l.ref IN (SELECT s.code FROM dbo.stock AS s) THEN 1 END")]
    [InlineData($"CASE WHEN EXISTS (SELECT 1 FROM dbo.link AS k WHERE k.n = l.n AND {OfItsOwn} > 0) THEN 1 END")]
    [InlineData("dbo.qty_of(@id)")]
    [InlineData("dbo.twice(l.ref)")]
    [InlineData("LEN(dbo.listed(l.ref))")]
    [InlineData("LEN(dbo.listed_below(l.ref))")]
    public void What_was_seen_to_give_an_outer_row_once_keeps_its_bound(string value) =>
        Bounded(true, $"SELECT l.id, {value} AS v FROM dbo.link AS l WHERE l.id = @id;", Functions);

    private const string Joined = "FROM dbo.first_by(@id) AS s";

    /// <summary>A lookup that a scan may repeat, under one aggregate in a subquery of a query with no FROM: no outer row's key can make the aggregate needless.</summary>
    [Theory]
    [InlineData($"(SELECT MAX(s.qty) {Joined})")]
    [InlineData($"(SELECT COUNT(*) {Joined})")]
    [InlineData($"((SELECT COUNT_BIG(s.qty) {Joined}))")]
    [InlineData($"(SELECT ISNULL(MAX(s.qty), 0) {Joined})")]
    [InlineData($"ISNULL((SELECT STRING_AGG(CONVERT(varchar(12), s.qty), ',') {Joined}), '')")]
    [InlineData($"CASE WHEN (SELECT MIN(s.qty) {Joined}) IS NOT NULL THEN 1 ELSE 0 END")]
    [InlineData($"(SELECT APPROX_COUNT_DISTINCT(s.qty) {Joined}) + 1")]
    [InlineData("(SELECT SUM(s.qty) FROM dbo.link AS k JOIN dbo.first_by(@id) AS s ON s.qty = k.n)")]
    [InlineData("(SELECT MAX(s.qty) FROM (SELECT MAX(k.ref) AS ref FROM dbo.link AS k) AS m LEFT JOIN dbo.stock AS s WITH (INDEX(ix_qty)) ON s.code = m.ref)")]
    [InlineData("(SELECT MAX(s.qty) FROM dbo.link AS k JOIN dbo.stock AS s WITH (FORCESCAN) ON s.code = k.ref WHERE k.id = @id)")]
    [InlineData($"(SELECT MAX(1) WHERE {OverAll} > 0)")]
    [InlineData($"(SELECT MAX(u.v) FROM (SELECT {OverAll} AS a, {OverAll} AS b FROM dbo.link AS l) AS d UNPIVOT (v FOR n IN (a, b)) AS u)")]
    public void An_aggregate_in_a_query_with_no_from_keeps_its_one_row(string value)
    {
        Assert.Equal(IrCardinality.One, Rows($"SELECT {value} AS v;", FirstBy));
        Assert.Equal(IrCardinality.One, Rows($"SELECT {value} AS v FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;", FirstBy));
        Assert.Equal(IrCardinality.Many, Rows($"SELECT {value} AS v, {OverAll} AS w;", FirstBy));
        Assert.Equal(IrCardinality.Many, Rows($"SELECT k.id, {value} AS v FROM dbo.link AS k WHERE k.id = 1;", FirstBy));
        Assert.Equal(IrCardinality.Many, Rows($"SELECT d.v FROM (SELECT {value} AS v) AS d;", FirstBy));
    }

    private const string OverAll = $"(SELECT s.qty {Joined})";
    private const string FirstBy = "CREATE FUNCTION dbo.first_by (@i int) RETURNS TABLE AS RETURN SELECT TOP (5) s.qty FROM dbo.link AS k JOIN dbo.stock AS s ON s.code = k.ref WHERE k.id = @i ORDER BY s.qty;";

    [Theory]
    [InlineData($"SELECT 1 AS one WHERE (SELECT MAX(s.qty) {Joined}) > 0;", IrCardinality.AtMostOne)]
    [InlineData($"SELECT 1 AS one WHERE (SELECT COUNT(*) {Joined}) > 0;", IrCardinality.Many)]
    [InlineData($"SELECT 1 AS one WHERE (SELECT COUNT_BIG(*) {Joined}) = 1;", IrCardinality.Many)]
    [InlineData($"SELECT CASE WHEN (SELECT COUNT(*) {Joined}) > 0 THEN 1 END AS v;", IrCardinality.Many)]
    [InlineData($"SELECT ISNULL((SELECT COUNT(*) {Joined}), 0) AS v;", IrCardinality.Many)]
    [InlineData($"SELECT (SELECT CASE WHEN COUNT(*) > 0 THEN 1 ELSE 0 END {Joined}) AS v;", IrCardinality.Many)]
    [InlineData($"SELECT (SELECT s.qty {Joined}) AS v;", IrCardinality.Many)]
    [InlineData($"SELECT (SELECT MAX(s.qty) {Joined} GROUP BY s.qty) AS v;", IrCardinality.Many)]
    [InlineData($"SELECT (SELECT MAX(s.qty) {Joined} GROUP BY ()) AS v;", IrCardinality.Many)]
    [InlineData($"SELECT (SELECT MAX(s.qty) {Joined} HAVING MAX(s.qty) > 0) AS v;", IrCardinality.Many)]
    [InlineData($"SELECT (SELECT TOP (5) MAX(l.n) FROM dbo.link AS l ORDER BY {OverAll}) AS v;", IrCardinality.Many)]
    [InlineData($"SELECT (SELECT TOP (5) MAX(l.n) FROM dbo.link AS l ORDER BY ISNULL({OverAll}, 0)) AS v;", IrCardinality.Many)]
    [InlineData($"SELECT 1 AS one WHERE (SELECT TOP (5) MAX(l.n) FROM dbo.link AS l ORDER BY {OverAll}) IS NOT NULL;", IrCardinality.Many)]
    [InlineData($"SELECT (SELECT MAX(l.n) FROM dbo.link AS l ORDER BY {OverAll} OFFSET 0 ROWS) AS v;", IrCardinality.Many)]
    [InlineData($"SELECT (SELECT MAX(l.n) FROM dbo.link AS l ORDER BY {OverAll} OFFSET 0 ROWS FETCH NEXT 5 ROWS ONLY) AS v;", IrCardinality.Many)]
    [InlineData("SELECT (SELECT TOP (5) MAX(l.n) FROM dbo.link AS l ORDER BY dbo.of_its_own()) AS v;", IrCardinality.Many)]
    [InlineData($"SELECT (SELECT TOP (5) MAX(s.qty) {Joined}) AS v;", IrCardinality.Many)]
    [InlineData($"SELECT (SELECT MAX(s.qty) {Joined} ORDER BY MAX(s.qty) OFFSET 0 ROWS) AS v;", IrCardinality.Many)]
    [InlineData($"SELECT (SELECT TOP (1) MAX(l.n) FROM dbo.link AS l ORDER BY {OverAll}) AS v;", IrCardinality.One)]
    [InlineData($"SELECT (SELECT MAX(s.qty) OVER () {Joined}) AS v;", IrCardinality.Many)]
    [InlineData($"SELECT (SELECT MAX(l.n) + {OverAll} FROM dbo.link AS l) AS v;", IrCardinality.Many)]
    [InlineData("SELECT (SELECT MAX(l.n) + dbo.of_its_own() FROM dbo.link AS l) AS v;", IrCardinality.Many)]
    [InlineData($"SELECT (SELECT (SELECT MAX(s.qty) {Joined})) AS v;", IrCardinality.Many)]
    [InlineData($"SELECT (SELECT MAX(s.qty) {Joined} UNION ALL SELECT 1 WHERE 1 = 0) AS v;", IrCardinality.Many)]
    [InlineData("SELECT l.id, x.v FROM dbo.link AS l CROSS APPLY (SELECT (SELECT MAX(s.qty) FROM dbo.stock AS s WHERE s.code = l.ref) AS v) AS x WHERE l.id = @id;", IrCardinality.Many)]
    [InlineData("SELECT l.id, x.v FROM dbo.link AS l CROSS APPLY dbo.most(l.ref) AS x WHERE l.id = @id;", IrCardinality.Many)]
    [InlineData("SELECT x.v FROM dbo.most(@id) AS x;", IrCardinality.One)]
    [InlineData("SELECT x.v FROM dbo.most_joined(@id) AS x;", IrCardinality.Many)]
    public void Only_an_aggregate_that_the_server_has_to_compute_does(string body, IrCardinality rows) =>
        Assert.Equal(rows, Rows(
            body,
            [
                .. Functions, FirstBy,
                "CREATE FUNCTION dbo.of_its_own () RETURNS int AS BEGIN RETURN (SELECT s.qty FROM dbo.link AS k JOIN dbo.stock AS s ON s.code = k.ref WHERE k.id = 1); END;",
                "CREATE FUNCTION dbo.most (@c int) RETURNS TABLE AS RETURN SELECT (SELECT MAX(s.qty) FROM dbo.stock AS s WHERE s.code = @c) AS v;",
                "CREATE FUNCTION dbo.most_joined (@c int) RETURNS TABLE AS RETURN SELECT (SELECT MAX(s.qty) FROM dbo.first_by(@c) AS s) AS v;",
            ]));

    private static readonly string[] Functions =
    [
        $"CREATE FUNCTION dbo.qty_of (@c int) RETURNS int AS BEGIN RETURN {InAFunction}; END;",
        "CREATE FUNCTION dbo.qty_through (@c int) RETURNS int AS BEGIN RETURN dbo.qty_of(@c); END;",
        "CREATE FUNCTION dbo.qty_assigned (@c int) RETURNS int AS BEGIN DECLARE @q int; SELECT @q = s.qty FROM dbo.stock AS s WHERE s.code = @c; RETURN @q; END;",
        "CREATE FUNCTION dbo.twice (@c int) RETURNS int AS BEGIN RETURN @c * 2; END;",
        "CREATE FUNCTION dbo.listed (@c int) RETURNS nvarchar(max) AS BEGIN RETURN (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @c FOR JSON PATH); END;",
        "CREATE FUNCTION dbo.listed_below (@c int) RETURNS nvarchar(max) AS BEGIN RETURN (SELECT s.qty, JSON_QUERY(dbo.listed_below(s.kind)) AS below FROM dbo.stock AS s WHERE s.code = @c FOR JSON PATH); END;",
    ];

    private const string Joining = "SELECT k.id, s.qty AS q FROM dbo.link AS k LEFT JOIN dbo.stock AS s ON s.code = k.ref";

    [Theory]
    [InlineData("NOT (s.code <> l.ref)", false)]
    [InlineData("NOT (s.code <> l.ref OR s.id < 0)", false)]
    [InlineData("s.code BETWEEN l.ref AND l.ref", false)]
    [InlineData("s.code >= l.ref AND s.code <= l.ref", false)]
    [InlineData("s.code = l.ref OR s.code = l.ref", false)]
    [InlineData("l.ref IN (s.code)", false)]
    [InlineData("s.code IS NOT DISTINCT FROM l.ref", false)]
    [InlineData("NOT (s.code IS DISTINCT FROM l.ref)", false)]
    [InlineData("NOT (NOT (s.code = l.ref))", false)]
    [InlineData("s.same_code = l.ref", false)]
    [InlineData("s.code + 0 = l.ref", false)]
    [InlineData("CASE WHEN s.code = l.ref THEN 1 ELSE 0 END = 1", false)]
    [InlineData("EXISTS (SELECT s.code INTERSECT SELECT l.ref)", false)]
    [InlineData("NOT (s.code <> @id)", true)]
    [InlineData("s.code BETWEEN @id AND @id", true)]
    [InlineData("s.same_code = 7", true)]
    [InlineData("s.kind = l.ref", true)]
    [InlineData("NOT (s.kind <> l.ref)", true)]
    public void A_key_named_in_any_condition_with_a_column_is_looked_up(string condition, bool bounded)
    {
        Bounded(bounded, $"SELECT l.id, (SELECT s.qty FROM dbo.keyed AS s WHERE {condition}) AS v FROM dbo.link AS l WHERE l.id = @id;", Keyed);
        Bounded(bounded, $"SELECT l.id FROM dbo.link AS l WHERE l.id = @id AND (SELECT s.qty FROM dbo.link AS k JOIN dbo.keyed AS s ON {condition}) > 0;", Keyed);
    }

    private const string Keyed = "CREATE TABLE dbo.keyed (id int NOT NULL PRIMARY KEY, code int NOT NULL CONSTRAINT uq_keyed UNIQUE, kind int NOT NULL, qty int NOT NULL, same_code AS code);";

    [Theory]
    [InlineData("(SELECT MAX(s.qty) FROM dbo.stock AS s GROUP BY s.code HAVING s.code = l.ref)")]
    [InlineData("(SELECT s.qty FROM dbo.stock AS s CROSS APPLY (VALUES (s.code)) AS v (c) WHERE v.c = l.ref)")]
    [InlineData("(SELECT s.qty FROM dbo.stock AS s CROSS APPLY (SELECT s.code AS c) AS v WHERE v.c = l.ref)")]
    [InlineData("(SELECT MAX(1) FROM (VALUES (l.ref)) AS v (c) WHERE (SELECT s.qty FROM dbo.stock AS s WHERE s.code = v.c) > 0)")]
    [InlineData("(SELECT COUNT(*) FROM (VALUES (l.ref)) AS v (c) WHERE (SELECT s.qty FROM dbo.stock AS s WHERE s.code = v.c) > 0)")]
    [InlineData("(SELECT s.code FROM dbo.stock AS s INTERSECT SELECT l.ref)")]
    [InlineData("(SELECT MAX(s.qty) FROM (SELECT TOP (1) k.ref FROM dbo.link AS k) AS g JOIN dbo.stock AS s ON s.code = g.ref WHERE l.n > 0)")]
    [InlineData("(SELECT MAX(s.qty) FROM dbo.single AS g JOIN dbo.stock AS s ON s.code = g.v WHERE l.n > 0)")]
    [InlineData("(SELECT MAX(s.qty) FROM dbo.narrow AS g JOIN dbo.stock AS s ON s.code = g.v WHERE l.n > 0)")]
    [InlineData("(SELECT s.qty FROM dbo.link AS g LEFT JOIN (dbo.stock AS s CROSS APPLY (VALUES (s.code)) AS v (c)) ON v.c = g.ref WHERE g.id = 7)")]
    [InlineData("(SELECT s.qty FROM dbo.link AS g LEFT JOIN (dbo.stock AS s CROSS APPLY (VALUES (s.code)) AS w (c) CROSS APPLY (VALUES (w.c)) AS v (c)) ON v.c = g.ref WHERE g.id = 7)")]
    [InlineData("(SELECT s.qty FROM dbo.link AS g OUTER APPLY dbo.one(g.ref) AS s WHERE g.id = 7)")]
    [InlineData("(SELECT s.qty FROM dbo.link AS g CROSS APPLY dbo.one(g.ref) AS s WHERE g.id = 7)")]
    [InlineData("(SELECT s.qty FROM dbo.link AS g OUTER APPLY dbo.through_one(g.ref) AS s WHERE g.id = @id)")]
    [InlineData("(SELECT MAX(s.qty) FROM OPENJSON(CONCAT('[', l.ref, ']')) AS j JOIN dbo.stock AS s ON s.code = CONVERT(int, j.value))")]
    public void A_key_handed_on_by_another_name_or_from_another_source_is_looked_up(string value) =>
        Bounded(
            false,
            $"SELECT l.id, {value} AS v FROM dbo.link AS l WHERE l.id = @id;",
            "CREATE TABLE dbo.single (id int NOT NULL PRIMARY KEY CHECK (id = 1), v int NOT NULL);",
            "CREATE TABLE dbo.narrow (id int NOT NULL PRIMARY KEY CHECK (id > 0 AND id < 2), v int NOT NULL);",
            "CREATE FUNCTION dbo.one (@c int) RETURNS TABLE AS RETURN SELECT s.qty FROM dbo.stock AS s WHERE s.code = @c;",
            "CREATE FUNCTION dbo.through_one (@c int) RETURNS TABLE AS RETURN SELECT o.qty FROM dbo.one(@c) AS o;");

    [Fact]
    public void A_check_that_leaves_a_key_many_values_leaves_a_join_under_an_aggregate_its_bound() =>
        Bounded(true, "SELECT l.id, (SELECT MAX(s.qty) FROM dbo.above AS g JOIN dbo.stock AS s ON s.code = g.v WHERE l.n > 0) AS v FROM dbo.link AS l WHERE l.id = @id;", "CREATE TABLE dbo.above (id int NOT NULL PRIMARY KEY CHECK (id > 0), v int NOT NULL);");

    [Theory]
    [InlineData("dbo.joined AS x", false)]
    [InlineData("dbo.through AS x", false)]
    [InlineData("dbo.another_name AS x", false)]
    [InlineData("dbo.with_stock AS x", false)]
    [InlineData("dbo.grouped AS x", false)]
    [InlineData("dbo.joined_in_function() AS x", false)]
    [InlineData("dbo.not_in_the_project AS x", false)]
    [InlineData($"({Joining}) AS x", false)]
    [InlineData("c AS x", false)]
    [InlineData("dbo.plain AS x", true)]
    [InlineData("dbo.plain AS x WITH (NOLOCK)", false)]
    [InlineData("dbo.tested AS x", true)]
    public void A_relation_with_a_lookup_of_its_own_is_looked_up_where_its_row_is_fixed(string relation, bool bounded) =>
        Bounded(bounded, $"WITH c AS ({Joining}) SELECT l.id FROM dbo.link AS l WHERE l.id = @id AND (SELECT x.q FROM {relation} WHERE x.id = 1) > 0;", Relations);

    [Theory]
    [InlineData("(SELECT x.q FROM dbo.joined_by(@id) AS x)", false)]
    [InlineData("(SELECT x.q FROM dbo.joined_by(1) AS x)", false)]
    [InlineData("(SELECT MAX(x.q) FROM dbo.joined AS x)", false)]
    [InlineData("(SELECT TOP (1) x.q FROM dbo.joined AS x WHERE x.id = 1)", true)]
    [InlineData("CASE WHEN EXISTS (SELECT 1 FROM dbo.joined AS x WHERE x.id = 1) THEN 1 END", true)]
    [InlineData("CASE WHEN EXISTS (SELECT 1 FROM dbo.with_stock AS x WHERE x.id = 1) THEN 1 END", false)]
    [InlineData("dbo.joins(@id)", false)]
    [InlineData("dbo.joins(1)", false)]
    [InlineData("dbo.joins_one()", false)]
    [InlineData("dbo.reads_view()", false)]
    [InlineData("dbo.keeps()", false)]
    [InlineData("dbo.passes_on()", false)]
    [InlineData("dbo.selects(1)", false)]
    [InlineData("dbo.sets(1)", false)]
    [InlineData("dbo.sets_a_null(NULL)", false)]
    [InlineData("dbo.passes_changed(1)", false)]
    [InlineData("dbo.sets_another(1, 2)", true)]
    [InlineData("dbo.with_cte(1)", false)]
    [InlineData("dbo.by_key(@id)", true)]
    [InlineData("dbo.by_key(7)", true)]
    [InlineData("dbo.by_key_uncommitted(7)", false)]
    public void A_function_or_relation_that_looks_a_row_up_by_itself_counts_whatever_it_is_given(string value, bool bounded) =>
        Bounded(bounded, $"SELECT l.id, {value} AS v FROM dbo.link AS l WHERE l.id = @id;", Relations);

    private static readonly string[] Relations =
    [
        $"CREATE VIEW dbo.joined AS {Joining};",
        "CREATE VIEW dbo.through AS SELECT j.id, j.q FROM dbo.joined AS j;",
        "CREATE SYNONYM dbo.another_name FOR dbo.joined;",
        "CREATE VIEW dbo.with_stock AS SELECT k.id, (SELECT s.qty FROM dbo.stock AS s WHERE s.code = k.ref) AS q FROM dbo.link AS k;",
        "CREATE VIEW dbo.grouped AS SELECT j.id, MAX(j.q) AS q FROM dbo.joined AS j GROUP BY j.id;",
        "CREATE VIEW dbo.plain AS SELECT k.id, k.n AS q FROM dbo.link AS k;",
        "CREATE VIEW dbo.tested AS SELECT k.id, k.n AS q FROM dbo.link AS k WHERE EXISTS (SELECT 1 FROM dbo.stock AS s WHERE s.code = k.ref);",
        $"CREATE FUNCTION dbo.joined_in_function () RETURNS TABLE AS RETURN {Joining};",
        $"CREATE FUNCTION dbo.joined_by (@i int) RETURNS TABLE AS RETURN {Joining} WHERE k.id = @i;",
        $"CREATE FUNCTION dbo.joins (@i int) RETURNS int AS BEGIN RETURN (SELECT x.q FROM ({Joining}) AS x WHERE x.id = @i); END;",
        $"CREATE FUNCTION dbo.joins_one () RETURNS int AS BEGIN RETURN (SELECT x.q FROM ({Joining}) AS x WHERE x.id = 1); END;",
        "CREATE FUNCTION dbo.reads_view () RETURNS int AS BEGIN RETURN (SELECT x.q FROM dbo.joined AS x WHERE x.id = 1); END;",
        "CREATE FUNCTION dbo.keeps () RETURNS int AS BEGIN DECLARE @v int = (SELECT k.ref FROM dbo.link AS k WHERE k.id = 1); RETURN (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @v); END;",
        "CREATE FUNCTION dbo.passes_on () RETURNS int AS BEGIN DECLARE @v int = (SELECT k.ref FROM dbo.link AS k WHERE k.id = 1); RETURN dbo.by_key(@v); END;",
        "CREATE FUNCTION dbo.selects (@c int) RETURNS int AS BEGIN SELECT @c = k.ref FROM dbo.link AS k WHERE k.id = @c; RETURN (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @c); END;",
        "CREATE FUNCTION dbo.sets (@c int) RETURNS int AS BEGIN SET @c = (SELECT k.ref FROM dbo.link AS k WHERE k.id = 1); RETURN (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @c); END;",
        "CREATE FUNCTION dbo.sets_a_null (@c int) RETURNS int AS BEGIN IF @c IS NULL SET @c = (SELECT k.ref FROM dbo.link AS k WHERE k.id = 1); RETURN (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @c); END;",
        "CREATE FUNCTION dbo.passes_changed (@c int) RETURNS int AS BEGIN SET @c = (SELECT k.ref FROM dbo.link AS k WHERE k.id = 1); RETURN dbo.by_key(@c); END;",
        "CREATE FUNCTION dbo.sets_another (@c int, @other int) RETURNS int AS BEGIN SET @other = 1; RETURN (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @c); END;",
        "CREATE FUNCTION dbo.with_cte (@i int) RETURNS int AS BEGIN DECLARE @q int; WITH c AS (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @i) SELECT @q = c.qty FROM c; RETURN @q; END;",
        "CREATE FUNCTION dbo.by_key (@c int) RETURNS int AS BEGIN RETURN (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @c); END;",
        "CREATE FUNCTION dbo.by_key_uncommitted (@c int) RETURNS int AS BEGIN RETURN (SELECT s.qty FROM dbo.stock AS s WITH (NOLOCK) WHERE s.code = @c); END;",
    ];

    [Theory]
    [InlineData("INDEX(ix_qty)", false)]
    [InlineData("FORCESCAN", false)]
    [InlineData("INDEX(0)", false)]
    [InlineData("INDEX(uq_stock)", true)]
    [InlineData("INDEX(ix_qty), HOLDLOCK", true)]
    [InlineData("NOLOCK", false)]
    [InlineData("READUNCOMMITTED", false)]
    [InlineData("ROWLOCK", true)]
    public void A_hint_that_scans_or_reads_uncommitted_leaves_no_bound_where_the_key_is_compared_with_a_variable(string hint, bool bounded)
    {
        foreach (var key in (string[])["@id", "7"])
        {
            var lookup = $"SELECT s.qty FROM dbo.stock AS s WITH ({hint}) WHERE s.code =";
            Bounded(bounded, $"SELECT l.id, ({lookup} {key}) AS v FROM dbo.link AS l WHERE l.id = @id;");
            Bounded(bounded, $"SELECT l.id FROM dbo.link AS l WHERE l.id = @id AND dbo.hinted({key}) > 0;", $"CREATE FUNCTION dbo.hinted (@c int) RETURNS int AS BEGIN RETURN ({lookup} @c); END;");
            Bounded(bounded, $"SELECT l.id FROM dbo.link AS l CROSS APPLY dbo.hinted({key}) AS x WHERE l.id = @id;", $"CREATE FUNCTION dbo.hinted (@c int) RETURNS TABLE AS RETURN {lookup} @c;");
            Bounded(true, $"SELECT l.id FROM dbo.link AS l WHERE l.id = @id AND EXISTS ({lookup} {key});");
        }
    }

    [Theory]
    [InlineData("(SELECT s.qty FROM dbo.stock AS s WHERE s.code = 7)", IrCardinality.Many)]
    [InlineData("dbo.by_key(7)", IrCardinality.Many)]
    [InlineData("(SELECT TOP (1) s.qty FROM dbo.stock AS s WHERE s.code = 7)", IrCardinality.One)]
    [InlineData("(SELECT MAX(s.qty) FROM dbo.stock AS s WHERE s.kind = 7)", IrCardinality.One)]
    public void A_body_that_reads_uncommitted_leaves_no_bound_to_a_query_with_a_lookup(string value, IrCardinality rows) =>
        Assert.Equal(rows, Rows($"SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED; SELECT {value} AS v;", Relations));

    [Fact]
    public void A_subquery_of_one_row_that_a_scan_may_repeat_is_still_never_empty()
    {
        var document = InferProcedure.Infer("dbo.p", ("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE dbo.p AS SELECT (SELECT 1 AS one, (SELECT s.qty {By}) AS qty FOR JSON PATH) AS j, (SELECT COUNT_BIG(*) {By}) AS n FROM dbo.link AS l;"));
        var row = (IrRef)((IrArray)document.Objects[0].Results![0].Type).Items;

        Assert.All(document.Types[row.Name].Fields, f => Assert.False(f.Nullable));
    }

    [Theory]
    [InlineData($"(SELECT s.qty {By} FOR JSON PATH)", null)]
    [InlineData($"(SELECT s.qty {By} FOR JSON AUTO)", null)]
    [InlineData($"JSON_QUERY((SELECT s.qty {By} FOR JSON PATH, ROOT('r')), '$.r')", null)]
    [InlineData($"(SELECT MAX(s.qty) AS qty {By} FOR JSON PATH)", null)]
    [InlineData($"(SELECT d.qty FROM (SELECT s.qty {By} EXCEPT SELECT 0) AS d FOR JSON PATH)", null)]
    [InlineData("(SELECT v.qty FROM (SELECT s.code, s.qty FROM dbo.stock AS s) AS v WHERE v.code = l.ref FOR JSON PATH)", null)]
    [InlineData("JSON_QUERY(dbo.listed(l.ref))", null)]
    [InlineData("(SELECT f.j FROM dbo.listed_inline(l.ref) AS f)", null)]
    [InlineData($"(SELECT TOP (1) s.qty {By} FOR JSON PATH)", 1)]
    [InlineData("(SELECT s.qty FROM dbo.stock AS s WITH (HOLDLOCK) WHERE s.code = l.ref FOR JSON PATH)", 1)]
    [InlineData("(SELECT s.qty FROM dbo.stock AS s WHERE s.code = @id FOR JSON PATH)", 1)]
    [InlineData("(SELECT s.qty FROM dbo.stock AS s WHERE s.code = 7 FOR JSON PATH)", 1)]
    [InlineData("(SELECT MAX(s.qty) AS qty FROM dbo.stock AS s WHERE s.kind = l.ref FOR JSON PATH)", 1)]
    public void The_json_of_a_lookup_by_a_column_may_hold_several_items(string value, int? most)
    {
        var document = InferProcedure.Infer(
            "dbo.p",
            ("tables.sql", Tables),
            ("f.sql", "CREATE FUNCTION dbo.listed (@c int) RETURNS nvarchar(max) AS BEGIN RETURN (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @c FOR JSON PATH); END"),
            ("i.sql", "CREATE FUNCTION dbo.listed_inline (@c int) RETURNS TABLE AS RETURN SELECT (SELECT s.qty FROM dbo.stock AS s WHERE s.code = @c FOR JSON PATH) AS j"),
            ("p.sql", $"CREATE PROCEDURE dbo.p @id int AS SELECT {value} AS j FROM dbo.link AS l;"));

        var row = (IrRef)((IrArray)document.Objects[0].Results![0].Type).Items;
        var type = Assert.Single(document.Types[row.Name].Fields).Type;
        var array = (IrArray)(type is IrJsonText { Content: { } content } ? content : type);
        Assert.Equal((1, most), (array.MinItems, array.MaxItems));
    }

    [Theory]
    [InlineData("l.ref", false)]
    [InlineData("@id", true)]
    public void Brackets_around_the_object_of_a_lookup_by_a_column_make_no_array_of_one(string key, bool known)
    {
        var document = InferProcedure.Infer("dbo.p", ("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE dbo.p @id int AS SELECT JSON_QUERY('[' + (SELECT s.qty FROM dbo.stock AS s WHERE s.code = {key} FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) + ']') AS j FROM dbo.link AS l;"));
        var row = (IrRef)((IrArray)document.Objects[0].Results![0].Type).Items;

        Assert.Equal(known, Assert.Single(document.Types[row.Name].Fields).Type is not IrUnknownType);
    }

    [Fact]
    public void An_aggregate_over_rows_a_subquery_repeats_is_still_one_row() =>
        Assert.Equal(IrCardinality.One, Rows("SELECT COUNT(*) AS n FROM dbo.link AS l WHERE l.id = @id AND ISNULL((SELECT s.qty FROM dbo.stock AS s WHERE s.code = l.ref), 1) > 0;"));

    [Fact]
    public void A_repeated_lookup_is_not_warned_of_as_several_objects()
    {
        var run = InferProcedure.Inferred("dbo.p", [("tables.sql", Tables), ("p.sql", "CREATE PROCEDURE dbo.p @id int AS SELECT l.id, s.qty FROM dbo.link AS l LEFT JOIN dbo.stock AS s ON s.code = l.ref WHERE l.id = @id FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;")]);

        Assert.DoesNotContain(run.Diagnostics, d => d.Code.ToString() == "HAR2111");
        Assert.Equal(IrCardinality.Many, run.Expected().Objects[0].Results?[^1].Cardinality);
    }
}
