using Haruspex.Diagnostics;
using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A derived table, CTE, view or inline function whose key is fixed outside it is read as one object, so HAR2111 isn't given for it. Its cardinality
/// stays what it was: the keys serve the warning alone. What SQL Server returns for each form is observed in <c>SeveralObjectsObservationTests</c>.
/// </summary>
public class SeveralObjectsNamedKeyTests
{
    private const string Tables = """
        CREATE TABLE shop.item (id int NOT NULL PRIMARY KEY, code varchar(9) NOT NULL UNIQUE, qty int NOT NULL);
        GO
        CREATE TABLE shop.line (id int NOT NULL PRIMARY KEY, item_id int NOT NULL, n int NOT NULL);
        GO
        CREATE TABLE shop.stored (code int NOT NULL PRIMARY KEY NONCLUSTERED, qty int NOT NULL, INDEX cci CLUSTERED COLUMNSTORE);
        GO
        CREATE TABLE shop.part (a int NOT NULL, b int NOT NULL, n int NOT NULL, PRIMARY KEY (a, b));
        GO
        CREATE TABLE shop.aged (id int NOT NULL PRIMARY KEY, qty int NOT NULL, f datetime2 GENERATED ALWAYS AS ROW START NOT NULL, t datetime2 GENERATED ALWAYS AS ROW END NOT NULL, PERIOD FOR SYSTEM_TIME (f, t)) WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE = shop.aged_before));
        GO
        CREATE VIEW shop.v_item AS SELECT i.id, i.qty FROM shop.item AS i;
        GO
        CREATE VIEW shop.v_view AS SELECT v.id, v.qty FROM shop.v_item AS v;
        GO
        CREATE VIEW shop.v_line AS SELECT l.id, l.n, i.qty FROM shop.line AS l JOIN shop.item AS i ON i.id = l.item_id;
        GO
        CREATE VIEW shop.v_group AS SELECT l.item_id, SUM(l.n) AS n FROM shop.line AS l GROUP BY l.item_id;
        GO
        CREATE VIEW shop.v_aged AS SELECT a.id, a.qty, i.code FROM shop.aged AS a JOIN shop.item AS i ON i.id = a.qty;
        GO
        CREATE FUNCTION shop.f_line (@n int) RETURNS TABLE AS RETURN SELECT l.id, i.qty FROM shop.line AS l JOIN shop.item AS i ON i.id = l.item_id WHERE l.n = @n;
        GO
        CREATE FUNCTION shop.f_sum (@i int) RETURNS TABLE AS RETURN SELECT SUM(l.n) AS n FROM shop.line AS l WHERE l.item_id = @i;
        GO
        CREATE TABLE shop.doc (id int NOT NULL PRIMARY KEY, x xml NOT NULL, s int NOT NULL, g geography NOT NULL, h hierarchyid NOT NULL);
        GO
        CREATE TABLE shop.own (k int NOT NULL PRIMARY KEY, y xml NOT NULL);
        GO
        CREATE FUNCTION shop.twice (@i int) RETURNS int AS BEGIN RETURN @i * 2; END
        GO
        CREATE FUNCTION shop.look (@i int) RETURNS int AS BEGIN RETURN (SELECT i.qty FROM shop.item AS i WHERE i.id = @i); END
        GO
        CREATE VIEW shop.v_top AS SELECT TOP (9) i.id, i.qty FROM shop.item AS i ORDER BY i.qty;
        GO
        CREATE VIEW shop.v_offset AS SELECT i.id, i.qty FROM shop.item AS i ORDER BY i.qty OFFSET 1 ROWS;
        GO
        CREATE VIEW shop.v_over AS SELECT i.id, i.qty, SUM(i.qty) OVER (ORDER BY i.qty) AS total FROM shop.item AS i;
        GO
        CREATE VIEW shop.v_indexed WITH SCHEMABINDING AS SELECT p.a, p.b, p.n FROM shop.part AS p;
        GO
        CREATE UNIQUE CLUSTERED INDEX ix_indexed ON shop.v_indexed (a, b);
        GO
        CREATE FUNCTION shop.same (@i int) RETURNS TABLE AS RETURN SELECT @i AS x;
        GO
        """;

    private static Outcome<IrDocument> Read(string query) =>
        InferProcedure.Inferred("shop.p", [("tables.sql", Tables), ("p.sql", $"CREATE PROCEDURE shop.p @id int, @a int, @code varchar(9), @wide nvarchar(9) AS SET NOCOUNT ON; {query}")]);

    private static List<Diagnostic> Warnings(string query)
    {
        var run = Read($"{query} FOR JSON PATH, WITHOUT_ARRAY_WRAPPER;");
        _ = run.Expected();
        return [.. run.Diagnostics.Where(d => d.Code.ToString() == "HAR2111")];
    }

    [Theory]
    [InlineData("SELECT d.qty FROM (SELECT i.id, i.qty FROM shop.item AS i) AS d WHERE d.id = @id")]
    [InlineData("SELECT d.qty FROM (SELECT * FROM shop.item) AS d WHERE d.id = @id")]
    [InlineData("SELECT d.qty FROM (SELECT i.id, i.qty FROM shop.item AS i) AS d (k, qty) WHERE d.k = @id")]
    [InlineData("SELECT d.qty FROM (SELECT i.code, i.qty FROM shop.item AS i WITH (NOLOCK)) AS d WHERE d.code = @code")]
    [InlineData("SELECT d.n FROM (SELECT p.a, p.b, p.n FROM shop.part AS p) AS d WHERE d.a = @a AND d.b = @id")]
    [InlineData("WITH c AS (SELECT i.id, i.qty FROM shop.item AS i) SELECT c.qty FROM c WHERE c.id = @id")]
    [InlineData("WITH b AS (SELECT i.id, i.qty FROM shop.item AS i), c AS (SELECT b.id, b.qty FROM b WHERE b.qty > 1) SELECT c.qty FROM c WHERE c.id = @id")]
    [InlineData("SELECT v.qty FROM shop.v_view AS v WHERE v.id = @id")]
    [InlineData("SELECT f.id, f.qty FROM shop.f_line(@a) AS f WHERE f.id = @id")]
    [InlineData("SELECT DISTINCT d.qty FROM (SELECT DISTINCT i.id, i.qty FROM shop.item AS i) AS d WHERE d.id = @id")]
    public void One_filtered_by_its_tables_key_is_not_warned_of(string query) => Assert.Empty(Warnings(query));

    [Theory]
    [InlineData("SELECT v.qty FROM shop.v_line AS v WHERE v.id = @id")]
    [InlineData("WITH c AS (SELECT l.id, l.n, i.qty FROM shop.line AS l JOIN shop.item AS i ON i.id = l.item_id) SELECT c.qty FROM c WHERE c.id = @id")]
    [InlineData("SELECT d.qty FROM (SELECT l.id, i.qty FROM shop.line AS l LEFT JOIN shop.item AS i ON i.id = l.item_id) AS d WHERE d.id = @id")]
    [InlineData("SELECT d.qty FROM (SELECT l.id, v.qty FROM shop.line AS l LEFT JOIN shop.v_view AS v ON v.id = l.item_id) AS d WHERE d.id = @id")]
    [InlineData("SELECT d.n FROM (SELECT i.id, x.n FROM shop.item AS i CROSS APPLY shop.f_sum(i.id) AS x) AS d WHERE d.id = @id")]
    [InlineData("SELECT d.n FROM (SELECT i.id, x.n FROM shop.item AS i OUTER APPLY (SELECT TOP (1) l.n FROM shop.line AS l WHERE l.item_id = i.id ORDER BY l.n) AS x) AS d WHERE d.id = @id")]
    public void One_that_joins_one_row_to_each_of_the_keys_is_not_warned_of(string query) => Assert.Empty(Warnings(query));

    [Theory]
    [InlineData("SELECT v.n FROM shop.v_group AS v WHERE v.item_id = @id")]
    [InlineData("SELECT i.id, v.n FROM shop.item AS i LEFT JOIN shop.v_group AS v ON v.item_id = i.id WHERE i.id = @id")]
    [InlineData("SELECT i.id, d.n FROM shop.item AS i JOIN (SELECT l.item_id, COUNT(*) AS n FROM shop.line AS l GROUP BY l.item_id) AS d ON d.item_id = i.id WHERE i.id = @id")]
    [InlineData("SELECT d.n FROM (SELECT l.item_id, l.n FROM shop.line AS l GROUP BY l.item_id, l.n) AS d WHERE d.item_id = @id AND d.n = @a")]
    public void One_filtered_by_the_columns_it_groups_by_is_not_warned_of(string query) => Assert.Empty(Warnings(query));

    [Theory]
    [InlineData("SELECT d.qty FROM (SELECT i.id, i.qty FROM shop.item AS i) AS d")]
    [InlineData("SELECT d.id FROM (SELECT i.id, i.qty FROM shop.item AS i) AS d WHERE d.qty = @id")]
    [InlineData("SELECT d.n FROM (SELECT p.a, p.b, p.n FROM shop.part AS p) AS d WHERE d.a = @a")]
    [InlineData("SELECT d.n FROM (SELECT p.a, p.n FROM shop.part AS p) AS d WHERE d.a = @a")]
    [InlineData("SELECT d.qty FROM (SELECT i.id + 0 AS id, i.qty FROM shop.item AS i) AS d WHERE d.id = @id")]
    [InlineData("SELECT d.qty FROM (SELECT i.id / 2 AS id, i.qty FROM shop.item AS i) AS d WHERE d.id = @id")]
    [InlineData("SELECT d.qty FROM (SELECT i.code COLLATE Latin1_General_CI_AI AS code, i.qty FROM shop.item AS i) AS d WHERE d.code = @code")]
    [InlineData("SELECT d.qty FROM (SELECT i.code, i.qty FROM shop.item AS i) AS d WHERE d.code = @wide")]
    [InlineData("SELECT d.qty FROM (SELECT i.code, i.qty FROM shop.item AS i) AS d WHERE d.code = @id")]
    [InlineData("SELECT d.qty FROM (SELECT i.id, i.qty FROM shop.item AS i) AS d WHERE d.id = @id OR d.qty = 1")]
    [InlineData("SELECT d.qty FROM (SELECT i.id, i.qty FROM shop.item AS i UNION ALL SELECT i.id, i.qty FROM shop.item AS i) AS d WHERE d.id = @id")]
    public void One_whose_key_is_not_fixed_or_not_selected_is_warned_of(string query) => Assert.Single(Warnings(query));

    [Theory]
    [InlineData("SELECT d.n FROM (SELECT i.id, l.n FROM shop.item AS i JOIN shop.line AS l ON l.item_id = i.id) AS d WHERE d.id = @id")]
    [InlineData("SELECT d.n FROM (SELECT i.id, l.n FROM shop.item AS i LEFT JOIN shop.line AS l ON l.item_id = i.id) AS d WHERE d.id = @id")]
    [InlineData("SELECT d.n FROM (SELECT i.id, l.n FROM shop.item AS i CROSS JOIN shop.line AS l) AS d WHERE d.id = @id")]
    [InlineData("SELECT d.n FROM (SELECT i.id, l.n FROM shop.line AS l LEFT JOIN shop.item AS i ON i.id = l.item_id) AS d WHERE d.id IS NULL")]
    [InlineData("SELECT d.n FROM (SELECT i.id, l.n FROM shop.line AS l FULL JOIN shop.item AS i ON i.id = l.item_id) AS d WHERE d.id = @id")]
    [InlineData("SELECT d.n FROM (SELECT x.id, l.n FROM shop.line AS l CROSS APPLY (SELECT i.id FROM shop.item AS i WHERE i.qty = l.n) AS x) AS d WHERE d.id = @id")]
    [InlineData("SELECT d.n FROM (SELECT i.id, x.n FROM shop.item AS i CROSS APPLY (SELECT l.n FROM shop.line AS l WHERE l.item_id = i.id) AS x) AS d WHERE d.id = @id")]
    [InlineData("SELECT d.n FROM (SELECT x.id, l.n FROM shop.line AS l CROSS APPLY (SELECT i.id, l.id AS line_id FROM shop.item AS i) AS x WHERE l.id = x.line_id) AS d WHERE d.id = @id")]
    [InlineData("SELECT d.n FROM (SELECT l.item_id, SUM(l.n) AS n FROM shop.line AS l GROUP BY ROLLUP (l.item_id)) AS d WHERE d.item_id IS NULL")]
    [InlineData("SELECT d.n FROM (SELECT l.item_id, SUM(l.n) AS n FROM shop.line AS l GROUP BY l.item_id WITH ROLLUP) AS d WHERE d.item_id IS NULL")]
    [InlineData("SELECT d.n FROM (SELECT l.item_id, SUM(l.n) AS n FROM shop.line AS l GROUP BY l.item_id WITH CUBE) AS d WHERE d.item_id IS NULL")]
    [InlineData("SELECT d.n FROM (SELECT l.item_id, l.n FROM shop.line AS l GROUP BY l.item_id, l.n) AS d WHERE d.item_id = @id")]
    [InlineData("SELECT d.n FROM (SELECT l.item_id / 2 AS item_id, SUM(l.n) AS n FROM shop.line AS l GROUP BY l.item_id) AS d WHERE d.item_id = @id")]
    public void One_whose_rows_repeat_the_key_is_warned_of(string query) => Assert.Single(Warnings(query));

    /// <summary>A row an <c>APPLY</c> reads for each outer row fixes nothing until the outer row is one: here it is the outer row's own column.</summary>
    [Fact]
    public void One_that_the_column_of_an_apply_would_fix_is_warned_of() =>
        Assert.Single(Warnings("SELECT d.b FROM (SELECT l.id, i.id AS b FROM shop.line AS l CROSS JOIN shop.item AS i CROSS APPLY shop.same(i.id) AS x WHERE i.id = x.x) AS d WHERE d.id = @id"));

    /// <summary>The key of an outer join's optional side is never taken, though here it is one row: each row the side is left out of has NULL in it.</summary>
    [Fact]
    public void One_whose_key_is_of_an_optional_side_is_warned_of() =>
        Assert.Single(Warnings("SELECT d.m FROM (SELECT i.id, o.m FROM (SELECT MAX(l.n) AS m FROM shop.line AS l) AS o LEFT JOIN shop.item AS i ON i.qty > o.m) AS d WHERE d.id = @id"));

    /// <summary>What an <c>APPLY</c> reads is one row, by its key or by its own query, for one row of the source it is read from, so a column it hands back doesn't fix that source.</summary>
    [Theory]
    [InlineData("SELECT l.id FROM shop.line AS l CROSS APPLY (SELECT i.id, l.id AS lid FROM shop.item AS i) AS d WHERE d.id = @id AND l.id = d.lid")]
    [InlineData("SELECT l.id FROM shop.line AS l OUTER APPLY (SELECT i.id, l.id AS lid FROM shop.item AS i) AS d WHERE d.id = @id AND l.id = d.lid")]
    [InlineData("SELECT l.id FROM shop.line AS l CROSS APPLY (SELECT v.id, l.id AS lid FROM shop.v_view AS v) AS d WHERE d.id = @id AND l.id = d.lid")]
    [InlineData("SELECT l.id FROM shop.line AS l CROSS APPLY (SELECT i.qty, MAX(i.id) AS m, l.id AS lid, l.id AS own FROM shop.item AS i GROUP BY i.qty) AS d WHERE d.qty = @id AND l.id = d.lid AND d.own = l.id")]
    [InlineData("SELECT l.id FROM shop.line AS l CROSS APPLY (SELECT i.id, id_of = l.id FROM shop.item AS i WHERE n > 0) AS d WHERE d.id = @id AND l.id = d.id_of")]
    [InlineData("SELECT l.id FROM shop.line AS l CROSS APPLY (SELECT i.id, l.* FROM shop.item AS i) AS d (k, lid, item_id, n) WHERE d.k = @id AND l.id = d.lid")]
    [InlineData("SELECT l.id FROM shop.line AS l CROSS APPLY shop.same(l.id) AS d WHERE l.id = d.x")]
    [InlineData("SELECT l.id FROM shop.line AS l CROSS APPLY (SELECT l.id AS x) AS d WHERE l.id = d.x")]
    [InlineData("SELECT l.id FROM shop.line AS l CROSS APPLY (SELECT l.id AS x) AS d CROSS APPLY (SELECT d.x AS y) AS e WHERE l.id = e.y")]
    [InlineData("SELECT l.id FROM shop.line AS l CROSS APPLY (SELECT i.id, n AS ln FROM shop.item AS i) AS d JOIN shop.line AS k ON k.id = l.id WHERE d.id = @id AND l.id = d.ln")]
    public void An_outer_row_that_only_an_apply_column_fixes_is_warned_of(string query) => Assert.Single(Warnings(query));

    /// <summary>A method or a property of the outer row's column names that row, though the parser reads the name as no column.</summary>
    [Theory]
    [InlineData("SELECT l.id FROM shop.doc AS l CROSS APPLY (SELECT i.id, l.x.value('(/r)[1]', 'int') AS lid FROM shop.item AS i) AS d WHERE l.id = d.lid AND d.id = @id")]
    [InlineData("SELECT l.id FROM shop.doc AS l CROSS APPLY (SELECT i.id, x.value('(/r)[1]', 'int') AS lid FROM shop.item AS i) AS d WHERE l.id = d.lid AND d.id = @id")]
    [InlineData("SELECT l.id FROM shop.doc AS l CROSS APPLY (SELECT (SELECT l.x.value('(/r)[1]', 'int')) AS lid) AS d WHERE l.id = d.lid")]
    [InlineData("SELECT l.id FROM shop.doc AS l CROSS APPLY (SELECT CAST(CAST(l.x.query('/r/text()') AS varchar(9)) AS int) AS lid) AS d WHERE l.id = d.lid")]
    [InlineData("SELECT l.id FROM shop.doc AS l CROSS APPLY (SELECT TOP (1) i.id AS lid FROM shop.item AS i WHERE l.x.exist('/r[. = sql:column(\"i.id\")]') = 1) AS d WHERE l.id = d.lid")]
    [InlineData("SELECT l.id FROM shop.doc AS l CROSS APPLY (SELECT TOP (1) n.c.value('.', 'int') AS lid FROM l.x.nodes('/r') AS n(c)) AS d WHERE l.id = d.lid")]
    [InlineData("SELECT l.id FROM shop.doc AS l CROSS APPLY (SELECT l.x.query('/r') AS y) AS e CROSS APPLY (SELECT e.y.value('(/r)[1]', 'int') AS lid) AS d WHERE l.id = d.lid")]
    [InlineData("SELECT l.id FROM shop.doc AS l CROSS APPLY (SELECT TOP (1) o.k AS lid FROM shop.own AS o WHERE o.y.exist('/r[. = sql:column(\"l.id\")]') = 1) AS d WHERE l.id = d.lid")]
    [InlineData("SELECT l.id FROM shop.doc AS l CROSS APPLY (SELECT CAST(l.g.Lat AS int) AS lid) AS d WHERE l.id = d.lid")]
    [InlineData("SELECT l.id FROM shop.doc AS l CROSS APPLY (SELECT CAST(g.Lat AS int) AS lid) AS d WHERE l.id = d.lid")]
    [InlineData("SELECT l.id FROM shop.doc AS l CROSS APPLY (SELECT CAST(l.h.GetLevel() AS int) AS lid) AS d WHERE l.id = d.lid")]
    [InlineData("SELECT l.id FROM shop.doc AS l CROSS APPLY (SELECT i.id, CAST('' AS xml).value('declare default function namespace \"urn:schemas-microsoft-com:xml-sql\"; column(\"l.id\")', 'int') AS lid FROM shop.item AS i) AS d WHERE d.id = @id AND l.id = d.lid")]
    [InlineData("SELECT l.id FROM shop.doc AS l CROSS APPLY (SELECT TOP (1) o.id AS lid FROM shop.doc AS o WHERE o.x.exist('declare default function namespace \"urn:schemas-microsoft-com:xml-sql\"; /r[. = column(\"l.id\")]') = 1) AS d WHERE l.id = d.lid")]
    public void An_outer_row_that_an_apply_names_by_a_method_is_warned_of(string query) => Assert.Single(Warnings(query));

    [Theory]
    [InlineData("SELECT l.id FROM shop.line AS l CROSS APPLY (SELECT i.id, l.id AS lid FROM shop.item AS i) AS d WHERE d.id = @id AND l.id = @a")]
    [InlineData("SELECT l.id FROM shop.line AS l CROSS APPLY (SELECT shop.twice(@id) AS x) AS d WHERE l.id = d.x")]
    [InlineData("SELECT l.id FROM shop.line AS l CROSS APPLY (SELECT TOP (1) o.k, o.y.value('(/r)[1]', 'int') AS x FROM shop.own AS o ORDER BY o.k) AS d WHERE l.id = d.x")]
    [InlineData("SELECT l.id FROM shop.line AS l CROSS APPLY shop.same(l.id) AS d WHERE l.id = @id")]
    [InlineData("SELECT l.id FROM shop.line AS l CROSS APPLY shop.same(@id) AS d WHERE l.id = d.x")]
    [InlineData("SELECT l.id FROM shop.line AS l CROSS APPLY (SELECT @id AS x) AS d WHERE l.id = d.x")]
    [InlineData("SELECT l.id FROM shop.line AS l CROSS APPLY (SELECT i.id, i.qty FROM shop.item AS i) AS d WHERE d.id = @id AND l.id = d.qty")]
    public void An_outer_row_that_something_else_fixes_is_not_warned_of(string query) => Assert.Empty(Warnings(query));

    /// <summary>Under <c>AUTO</c> the outermost source has to be one row by itself, which a key that holds for each outer row doesn't make it.</summary>
    [Theory]
    [InlineData("SELECT d.id, d.lid, k.n FROM shop.line AS l CROSS APPLY (SELECT i.id, l.id AS lid FROM shop.item AS i) AS d JOIN shop.line AS k ON k.item_id = l.item_id WHERE d.id = @id", 1)]
    [InlineData("SELECT d.id, d.qty, l.n FROM shop.line AS l CROSS APPLY (SELECT i.id, i.qty FROM shop.item AS i) AS d WHERE d.id = @id", 0)]
    [InlineData("SELECT d.id, d.lid, l.s FROM shop.doc AS l CROSS APPLY (SELECT i.id, l.x.value('(/r)[1]', 'int') AS lid FROM shop.item AS i) AS d WHERE d.id = @id", 1)]
    public void Auto_counts_what_an_apply_reads_by_each_outer_row(string query, int warnings)
    {
        var run = Read($"{query} FOR JSON AUTO, WITHOUT_ARRAY_WRAPPER;");
        _ = run.Expected();
        Assert.Equal(warnings, run.Diagnostics.Count(d => d.Code.ToString() == "HAR2111"));
    }

    /// <summary>A key repeats through a table's history, whichever name is read by it.</summary>
    [Theory]
    [InlineData("SELECT v.qty FROM shop.v_aged FOR SYSTEM_TIME ALL AS v WHERE v.id = @id", 1)]
    [InlineData("SELECT v.qty FROM shop.v_aged AS v WHERE v.id = @id", 0)]
    [InlineData("SELECT d.qty FROM (SELECT a.id, a.qty FROM shop.aged FOR SYSTEM_TIME ALL AS a) AS d WHERE d.id = @id", 1)]
    [InlineData("SELECT d.qty FROM (SELECT v.id, v.qty FROM shop.v_aged FOR SYSTEM_TIME ALL AS v) AS d WHERE d.id = @id", 1)]
    [InlineData("SELECT d.qty FROM (SELECT l.id, a.qty FROM shop.line AS l JOIN shop.aged FOR SYSTEM_TIME ALL AS a ON a.id = l.item_id) AS d WHERE d.id = @id", 1)]
    [InlineData("SELECT v.qty FROM shop.v_aged FOR SYSTEM_TIME AS OF '2026-01-01' AS v WHERE v.id = @id", 0)]
    [InlineData("SELECT d.qty FROM (SELECT a.id, a.qty FROM shop.aged FOR SYSTEM_TIME AS OF '2026-01-01' AS a) AS d WHERE d.id = @id", 0)]
    [InlineData("SELECT d.qty FROM (SELECT v.id, v.qty FROM shop.v_aged FOR SYSTEM_TIME AS OF '2026-01-01' AS v) AS d WHERE d.id = @id", 0)]
    [InlineData("SELECT d.qty FROM (SELECT l.id, a.qty FROM shop.line AS l JOIN shop.aged FOR SYSTEM_TIME AS OF '2026-01-01' AS a ON a.id = l.item_id) AS d WHERE d.id = @id", 0)]
    public void One_read_with_its_history_is_warned_of(string query, int warnings) => Assert.Equal(warnings, Warnings(query).Count);

    // A scan may read the row twice (docs/decisions/0242-a-scan-can-repeat-or-miss-a-row.md), but the key is compared already, inside a name as outside one. HAR2111's page lists every form.
    [Theory]
    [InlineData("SELECT i.qty FROM shop.item AS i WITH (FORCESCAN) WHERE i.id = @id")]
    [InlineData("SELECT d.qty FROM (SELECT i.id, i.qty FROM shop.item AS i WITH (FORCESCAN)) AS d WHERE d.id = @id")]
    [InlineData("SELECT d.qty FROM (SELECT TOP (9) i.id, i.qty FROM shop.item AS i ORDER BY i.qty) AS d WHERE d.id = @id")]
    [InlineData("SELECT d.qty FROM (SELECT l.id, i.qty FROM shop.line AS l INNER HASH JOIN shop.item AS i ON i.id = l.item_id) AS d WHERE d.id = @id")]
    [InlineData("SELECT s.qty FROM shop.stored AS s WHERE s.code = @a AND EXISTS (SELECT 1 FROM shop.item)")]
    [InlineData("SELECT d.qty FROM (SELECT s.code, s.qty FROM shop.stored AS s) AS d WHERE d.code = @a AND EXISTS (SELECT 1 FROM shop.item)")]
    [InlineData("SELECT d.qty, (SELECT i.qty FROM shop.item AS i WHERE i.id = d.qty) AS other FROM (SELECT i.id, i.qty FROM shop.item AS i) AS d WHERE d.id = @id")]
    [InlineData("SELECT v.qty FROM shop.v_top AS v WHERE v.id = @id")]
    [InlineData("SELECT v.qty FROM shop.v_offset AS v WHERE v.id = @id")]
    [InlineData("SELECT v.total FROM shop.v_over AS v WHERE v.id = @id")]
    [InlineData("SELECT v.n FROM shop.v_indexed AS v WITH (NOEXPAND) WHERE v.a = @a AND v.b = @id")]
    [InlineData("SELECT p.n FROM shop.part AS p WHERE p.a = @a AND p.b = @id AND EXISTS (SELECT 1 FROM shop.item)")]
    [InlineData("SELECT l.n, i.qty FROM shop.line AS l JOIN shop.item AS i ON i.id = l.item_id WHERE l.id = @id")]
    [InlineData("SELECT l.n, d.qty FROM shop.line AS l CROSS APPLY (SELECT i.qty FROM shop.item AS i WHERE i.id = l.item_id) AS d WHERE l.id = @id")]
    [InlineData("SELECT l.n, (SELECT i.qty FROM shop.item AS i WHERE i.id = l.item_id) AS qty FROM shop.line AS l WHERE l.id = @id")]
    [InlineData("SELECT l.id, (SELECT i.qty FROM shop.item AS i WHERE i.id = l.item_id FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS item FROM shop.line AS l WHERE l.id = @id")]
    [InlineData("SELECT l.n, shop.look(l.item_id) AS qty FROM shop.line AS l WHERE l.id = @id")]
    public void One_that_a_scan_may_read_twice_by_its_key_is_not_warned_of(string query) => Assert.Empty(Warnings(query));

    [Theory]
    [InlineData("SELECT d.qty FROM (SELECT i.id, i.qty FROM shop.item AS i WITH (FORCESCAN)) AS d WHERE d.qty = @id")]
    [InlineData("SELECT d.v FROM (SELECT u.a AS id, u.v FROM shop.part AS p UNPIVOT (v FOR c IN (b, n)) AS u) AS d WHERE d.id = @id")]
    [InlineData("SELECT d.v FROM (SELECT u.id, u.v FROM (SELECT i.id, i.qty, i.qty AS other FROM shop.item AS i) AS s UNPIVOT (v FOR c IN (qty, other)) AS u) AS d WHERE d.id = @id")]
    [InlineData("SELECT u.id, u.v FROM (SELECT i.id, i.qty, i.qty AS other FROM shop.item AS i) AS s UNPIVOT (v FOR c IN (qty, other)) AS u WHERE u.id = @id")]
    public void One_that_no_key_makes_one_row_is_warned_of_whatever_scans_it(string query) => Assert.Single(Warnings(query));

    [Theory]
    [InlineData("SELECT d.qty FROM (SELECT i.id, i.qty FROM shop.item AS i) AS d WHERE d.id = @id;")]
    [InlineData("SELECT v.qty FROM shop.v_line AS v WHERE v.id = @id;")]
    [InlineData("SELECT v.n FROM shop.v_group AS v WHERE v.item_id = @id;")]
    public void Its_rows_are_claimed_as_any_number_still(string query) =>
        Assert.Equal(IrCardinality.Many, Assert.Single(Assert.Single(Read(query).Expected().Objects).Results!).Cardinality);
}
