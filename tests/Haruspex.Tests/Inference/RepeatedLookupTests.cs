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
        return (InferProcedure.Infer("dbo.p", files).Objects[0].Results ?? throw new InvalidOperationException("Unknown results."))[^1].Cardinality;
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
    [InlineData($"SELECT COUNT(*) AS qty WHERE ISNULL({InAFunction}, 1) > 0", "l.ref", true)]
    [InlineData("SELECT 1 AS qty WHERE EXISTS (SELECT 1 FROM dbo.stock AS s WHERE s.code = @c)", "l.ref", true)]
    [InlineData("SELECT dbo.qty_of(@c) AS qty", "l.ref", true)]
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

    private const string By = "FROM dbo.stock AS s WHERE s.code = l.ref";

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
