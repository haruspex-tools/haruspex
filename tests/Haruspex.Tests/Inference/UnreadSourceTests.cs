using Haruspex.Cli;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A view, table or function that the source doesn't hold may compute its column by a CLR function, whose value SQL Server may compute again after a filter
/// tested it, so a filter proves nothing of a value computed from one. What the server does is observed in <c>ComputedAgainObservationTests</c>.
/// </summary>
public class UnreadSourceTests
{
    /// <summary>What a query reads that the source doesn't hold, and what the reason says of it.</summary>
    private static readonly (string From, string Named)[] Unread =
    [
        ("dbo.gone AS r", "dbo.gone"),
        ("gone AS r", "gone"),
        ("far.dbo.v AS r", "far.dbo.v"),
        ("far..v AS r", "far..v"),
        ("away.far.dbo.v AS r", "away.far.dbo.v"),
        ("far.dbo.i(1) AS r", "far.dbo.i"),
        ("dbo.gone_rows(1) AS r", "dbo.gone_rows"),
        ("OPENDATASOURCE('MSOLEDBSQL', 'Server=away').far.dbo.v AS r", "OPENDATASOURCE(…).far.dbo.v"),
        ("OPENROWSET('MSOLEDBSQL', 'Server=away', far.dbo.v) AS r", "OPENROWSET(…, far.dbo.v)"),
        ("dbo.far_named AS r", "dbo.far_named, which stands for far.dbo.v"),
        ("dbo.gone_named AS r", "dbo.gone_named, which stands for dbo.gone"),
        ("dbo.far_rows_named(1) AS r", "dbo.far_rows_named, which stands for far.dbo.i"),
    ];

    private static IrDocument Infer(string query) => InferProcedure.Infer(
        "dbo.p",
        ("t.sql", "CREATE TABLE dbo.held (id int NOT NULL PRIMARY KEY, g int NULL, doc xml NOT NULL);"),
        ("s1.sql", "CREATE SYNONYM dbo.far_named FOR far.dbo.v;"),
        ("s2.sql", "CREATE SYNONYM dbo.gone_named FOR dbo.gone;"),
        ("s3.sql", "CREATE SYNONYM dbo.far_rows_named FOR far.dbo.i;"),
        ("s4.sql", "CREATE SYNONYM dbo.held_named FOR dbo.held;"),
        ("star.sql", "CREATE VIEW dbo.star AS SELECT * FROM far.dbo.v AS q;"),
        ("listed.sql", "CREATE VIEW dbo.listed AS SELECT CASE WHEN q.g = 1 THEN 1 END AS g FROM far.dbo.v AS q;"),
        ("rows.sql", "CREATE FUNCTION dbo.held_rows () RETURNS TABLE AS RETURN SELECT CASE WHEN q.g = 1 THEN 1 END AS g FROM far.dbo.v AS q;"),
        ("p.sql", $"CREATE PROCEDURE dbo.p AS {query};"));

    private static IrNullReason? Again(IrField field) => field.NullableBecause.SingleOrDefault(r => r.Rule == IrNullRule.ComputedAgain);

    // {0} is what is read.
    [Theory]
    [InlineData("SELECT x.v FROM (SELECT CASE WHEN r.g = 1 THEN 1 END AS v FROM {0}) AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM (SELECT CASE WHEN g = 1 THEN 1 END AS v FROM {0}) AS x WHERE x.v IS NOT NULL")]
    [InlineData("WITH x AS (SELECT CASE WHEN r.g = 1 THEN 1 END AS v FROM {0}) SELECT x.v FROM x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM (SELECT (SELECT MAX(CASE WHEN r.g = 1 THEN 1 END) FROM {0}) AS v) AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM (SELECT (SELECT MAX(CASE WHEN d.g = 1 THEN 1 END) FROM (SELECT r.g FROM {0}) AS d) AS v) AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM (SELECT CASE WHEN h.g = (SELECT MAX(r.g) FROM {0}) THEN 1 END AS v FROM dbo.held AS h) AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM (SELECT CASE WHEN q.g = 1 THEN 1 END AS v FROM (SELECT * FROM {0}) AS q) AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM (SELECT CASE WHEN q.g = 1 THEN 1 END AS v FROM (SELECT r.g FROM {0}) AS q) AS x WHERE x.v IS NOT NULL")]
    [InlineData("WITH q AS (SELECT * FROM {0}) SELECT x.v FROM (SELECT CASE WHEN q.g = 1 THEN 1 END AS v FROM q) AS x WHERE x.v IS NOT NULL")]
    [InlineData("WITH q AS (SELECT * FROM {0}) SELECT x.v FROM (SELECT (SELECT MAX(CASE WHEN q.g = 1 THEN 1 END) FROM q) AS v) AS x WHERE x.v IS NOT NULL")]
    [InlineData("WITH o AS (SELECT * FROM {0}), q AS (SELECT * FROM o) SELECT x.v FROM (SELECT (SELECT MAX(CASE WHEN q.g = 1 THEN 1 END) FROM q) AS v) AS x WHERE x.v IS NOT NULL")]
    [InlineData("WITH o AS (SELECT * FROM {0}), q AS (SELECT * FROM o) SELECT x.v FROM (SELECT CASE WHEN q.g = 1 THEN 1 END AS v FROM q) AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM (SELECT CASE WHEN r.g = 1 THEN 1 END AS v FROM dbo.held AS h CROSS APPLY (SELECT q.g FROM (SELECT * FROM {0}) AS q) AS r) AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM (SELECT TOP (9) CASE WHEN r.g = 1 THEN 1 END AS v FROM {0} ORDER BY r.g) AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM (SELECT CASE WHEN EXISTS (SELECT 1 FROM {0} WHERE r.g = 1) THEN 1 END AS v) AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM (SELECT CASE WHEN h.g IN (SELECT r.g FROM {0}) THEN 1 END AS v FROM dbo.held AS h) AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM (SELECT CASE WHEN h.g = 1 THEN 1 WHEN r.g = 1 THEN 2 END AS v FROM dbo.held AS h LEFT JOIN {0} ON r.id = h.id) AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM (SELECT CASE WHEN p.a = 1 THEN 1 END AS v FROM (SELECT * FROM {0}) AS q PIVOT (MAX(g) FOR k IN (a, b)) AS p) AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM (SELECT CASE WHEN p.val = 1 THEN 1 END AS v FROM (SELECT * FROM {0}) AS q UNPIVOT (val FOR k IN (g, h)) AS p) AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM (SELECT CASE WHEN p.val = 1 THEN 1 END AS v FROM (SELECT r.g, r.h FROM {0}) AS q UNPIVOT (val FOR k IN (g, h)) AS p) AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM (SELECT CASE WHEN q.g = 1 THEN 1 END AS v FROM (SELECT h.g FROM dbo.held AS h UNION ALL SELECT r.g FROM {0}) AS q) AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT COALESCE(x.v, -1) AS v FROM (SELECT CASE WHEN r.g = 1 THEN 1 END AS v FROM {0}) AS x")]
    [InlineData("SELECT x.v FROM (SELECT (SELECT MAX(CASE WHEN r.g = h.id THEN 1 END) FROM dbo.held AS h) AS v FROM {0}) AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM (SELECT CASE WHEN q.g = 1 THEN 1 END AS v FROM {0} CROSS APPLY (SELECT z.*, r.g FROM (SELECT * FROM {0}) AS z) AS q) AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT CASE WHEN x.v IS NOT NULL THEN x.v ELSE 0 END AS v FROM (SELECT CASE WHEN r.g = 1 THEN 1 END AS v FROM {0}) AS x")]
    public void A_test_proves_nothing_of_a_value_computed_from_what_the_source_does_not_hold(string query)
    {
        var missed = Unread.Where(unread =>
        {
            var field = Field(Infer(query.Replace("{0}", unread.From, StringComparison.Ordinal)), "v");
            return !(field.Nullable && Again(field) is { Detail: { } why } && why.Contains($" reaches {unread.Named}", StringComparison.Ordinal)
                && why.Contains(", whose definition isn't surely known here and which may call a CLR function. ", StringComparison.Ordinal));
        });

        Assert.DoesNotContain("Server=away", string.Concat(Unread.Select(u => Again(Field(Infer(query.Replace("{0}", u.From, StringComparison.Ordinal)), "v"))?.Detail)), StringComparison.Ordinal);
        Assert.Equal([], missed.Select(m => m.From));
    }

    [Theory]
    [InlineData("SELECT x.v FROM (SELECT CASE WHEN r.g = 1 THEN 1 END AS v FROM dbo.star AS r) AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM (SELECT (SELECT MAX(CASE WHEN r.g = 1 THEN 1 END) FROM dbo.star AS r) AS v) AS x WHERE x.v IS NOT NULL")]
    [InlineData("WITH q AS (SELECT * FROM dbo.star) SELECT x.v FROM (SELECT CASE WHEN q.g = 1 THEN 1 END AS v FROM q) AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT r.g AS v FROM dbo.listed AS r WHERE r.g IS NOT NULL")]
    [InlineData("SELECT r.g AS v FROM dbo.held_rows() AS r WHERE r.g IS NOT NULL")]
    public void A_view_or_function_over_what_the_source_does_not_hold_is_no_different(string query) =>
        Assert.Contains("far.dbo.v, whose definition isn't surely known here", Again(Field(Infer(query), "v"))?.Detail, StringComparison.Ordinal);

    /// <summary><c>PIVOT</c>'s aggregate was not computed again, and a value computed from what the source holds is none of these, whatever is read beside it.</summary>
    [Theory]
    [InlineData("SELECT x.v FROM (SELECT CASE WHEN p.a = 1 THEN 1 END AS v FROM (SELECT r.g, r.k FROM {0}) AS q PIVOT (MAX(g) FOR k IN (a, b)) AS p) AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM (SELECT CASE WHEN h.g = 1 THEN 1 END AS v FROM dbo.held AS h CROSS JOIN {0}) AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM (SELECT CASE WHEN h.g = (SELECT MAX(i.g) FROM dbo.held AS i) THEN 1 END AS v FROM dbo.held AS h CROSS JOIN {0}) AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM (SELECT CASE WHEN h.g = (SELECT MAX(q.g) FROM (SELECT i.g FROM dbo.held AS i) AS q) THEN 1 END AS v FROM dbo.held AS h CROSS JOIN {0}) AS x WHERE x.v IS NOT NULL")]
    [InlineData("SELECT x.v FROM (SELECT h.g AS v FROM dbo.held AS h CROSS JOIN {0}) AS x WHERE x.v IS NOT NULL")]
    public void A_pivots_value_and_one_computed_from_what_the_source_holds_keep_the_claim(string query)
    {
        foreach (var (from, _) in Unread)
            Assert.False(Field(Infer(query.Replace("{0}", from, StringComparison.Ordinal)), "v").Nullable, from);
    }

    /// <summary>An <c>ISNULL</c> of such a value may be left out by the server, whatever tests it (decision 0150).</summary>
    [Fact]
    public void Isnull_of_a_value_the_source_does_not_hold_can_be_null()
    {
        foreach (var (from, _) in Unread)
            Assert.NotNull(Again(Field(Infer($"SELECT ISNULL(x.v, -1) AS v FROM (SELECT CASE WHEN r.g = 1 THEN 1 END AS v FROM {from}) AS x"), "v")));
    }

    /// <summary>
    /// The rows of a query sent to another server as text come back once (observed: <c>A_value_from_another_server_is_computed_again_unless_its_query_is_sent_as_text</c>), as a file's do, and change
    /// tracking gives a table's stored key.
    /// </summary>
    [Theory]
    [InlineData("OPENQUERY(away, 'SELECT g FROM far.dbo.v') AS r")]
    [InlineData("OPENROWSET('MSOLEDBSQL', 'Server=away', 'SELECT g FROM far.dbo.v') AS r")]
    [InlineData("OPENROWSET(BULK 'a.csv', FORMATFILE = 'a.fmt') AS r")]
    [InlineData("CHANGETABLE(CHANGES dbo.held, 0) AS r")]
    public void A_rowset_that_comes_back_once_keeps_the_claim(string from)
    {
        Assert.False(Field(Infer($"SELECT x.v FROM (SELECT CASE WHEN r.g = 1 THEN 1 END AS v FROM {from}) AS x WHERE x.v IS NOT NULL"), "v").Nullable);
        Assert.False(Field(Infer($"SELECT x.v FROM (SELECT (SELECT MAX(CASE WHEN r.g = 1 THEN 1 END) FROM {from}) AS v) AS x WHERE x.v IS NOT NULL"), "v").Nullable);
    }

    [Theory]
    [InlineData("SELECT CASE WHEN r.g = 1 THEN 1 END AS v FROM dbo.held AS r")]
    [InlineData("SELECT CASE WHEN r.g = 1 THEN 1 END AS v FROM dbo.held_named AS r")]
    [InlineData("SELECT CASE WHEN q.g = 1 THEN 1 END AS v FROM (SELECT * FROM dbo.held) AS q")]
    [InlineData("SELECT CASE WHEN p.a = 1 THEN 1 END AS v FROM (SELECT h.id, h.g FROM dbo.held AS h) AS q PIVOT (MAX(g) FOR id IN (a, b)) AS p")]
    [InlineData("SELECT CASE WHEN o.name = N'a' THEN 1 END AS v FROM sys.objects AS o")]
    [InlineData("SELECT (SELECT MAX(CASE WHEN o.name = N'a' THEN 1 END) FROM sys.objects AS o) AS v")]
    [InlineData("SELECT CASE WHEN j.value = N'a' THEN 1 END AS v FROM OPENJSON(N'[1]') AS j")]
    [InlineData("SELECT (SELECT MAX(CASE WHEN n.a.value('.', 'int') = 1 THEN 1 END) FROM h.doc.nodes('/a') AS n (a)) AS v FROM dbo.held AS h")]
    [InlineData("SELECT (SELECT MAX(CASE WHEN n.a.value('.', 'int') = 1 THEN 1 END) FROM d.doc.nodes('/a') AS n (a)) AS v FROM (SELECT h.doc FROM dbo.held AS h) AS d")]
    [InlineData("SELECT (SELECT MAX(CASE WHEN r.g = 1 THEN 1 END) FROM dbo.held AS r WHERE r.id = h.id) AS v FROM dbo.held AS h")]
    public void What_the_source_holds_and_what_the_server_supplies_keep_the_claim(string query) =>
        Assert.False(Field(Infer($"SELECT x.v FROM ({query}) AS x WHERE x.v IS NOT NULL"), "v").Nullable);

    /// <summary>A derived table whose columns can't be listed is looked in once, by its own query's names, not those of the query that reads it.</summary>
    [Theory]
    [InlineData("SELECT * FROM {0} WHERE r.id = 1")]
    [InlineData("SELECT * FROM {0} WHERE id = 1")]
    [InlineData("SELECT * FROM (SELECT * FROM {0} WHERE id = 1) AS i WHERE i.id = 1")]
    public void A_derived_table_whose_columns_are_not_known_is_looked_in_once(string query)
    {
        foreach (var from in new[] { "#given AS r", "sys.dm_exec_requests AS r", "sys.dm_exec_sql_text(0x01) AS r", "OPENQUERY(away, 'SELECT 1 AS id') AS r", "OPENROWSET(BULK 'a.csv', FORMATFILE = 'a.fmt') AS r", "CHANGETABLE(CHANGES dbo.held, 0) AS r" })
        {
            var inner = query.Replace("{0}", from, StringComparison.Ordinal);
            Assert.NotNull(Field(Infer($"SELECT q.g AS v FROM ({inner}) AS q"), "v"));
            Assert.False(Field(Infer($"SELECT x.v FROM (SELECT CASE WHEN q.g = 1 THEN 1 END AS v FROM ({inner}) AS q) AS x WHERE x.v IS NOT NULL"), "v").Nullable, from);
            Assert.False(Field(Infer($"SELECT x.v FROM (SELECT (SELECT MAX(CASE WHEN q.g = 1 THEN 1 END) FROM ({inner}) AS q) AS v) AS x WHERE x.v IS NOT NULL"), "v").Nullable, from);
        }
    }

    /// <summary>A CTE that reads itself, and whose columns can't be listed, holds nothing to find, so only having looked in it ends the search.</summary>
    [Theory]
    [InlineData("SELECT CASE WHEN q.g = 1 THEN 1 END AS v FROM q")]
    [InlineData("SELECT (SELECT MAX(CASE WHEN q.g = 1 THEN 1 END) FROM q) AS v")]
    public void A_recursive_cte_whose_columns_are_not_known_is_looked_in_once(string query)
    {
        var document = Infer($"WITH q AS (SELECT * FROM OPENQUERY(away, 'SELECT 1 AS g') AS r UNION ALL SELECT q.* FROM q) SELECT x.v FROM ({query}) AS x WHERE x.v IS NOT NULL");

        Assert.False(Field(document, "v").Nullable);
    }

    /// <summary>One of its columns has no name and the other isn't there, in its own query or in the one that reads it.</summary>
    [Theory]
    [InlineData("SELECT d.a FROM (SELECT nope, 1 FROM dbo.held) AS d")]
    [InlineData("SELECT a FROM (SELECT nope, 1 FROM dbo.held) AS d")]
    [InlineData("SELECT (SELECT MAX(a) FROM (SELECT nope, 1 FROM dbo.held) AS d) AS a")]
    public void A_column_that_no_query_has_ends_the_search(string query) => Assert.NotNull(Infer(query));

    [Fact]
    public void A_cte_read_in_a_subquery_and_rows_already_stored_keep_the_claim()
    {
        Assert.False(Field(Infer("WITH q AS (SELECT h.g FROM dbo.held AS h) SELECT x.v FROM (SELECT (SELECT MAX(CASE WHEN q.g = 1 THEN 1 END) FROM q) AS v) AS x WHERE x.v IS NOT NULL"), "v").Nullable);
        Assert.False(Field(Infer("CREATE TABLE #t (g int NULL); INSERT #t SELECT r.g FROM far.dbo.v AS r; SELECT x.v FROM (SELECT CASE WHEN t.g = 1 THEN 1 END AS v FROM #t AS t) AS x WHERE x.v IS NOT NULL"), "v").Nullable);
        Assert.False(Field(Infer("SELECT * INTO #t FROM far.dbo.v; SELECT x.v FROM (SELECT CASE WHEN t.g = 1 THEN 1 END AS v FROM #t AS t) AS x WHERE x.v IS NOT NULL"), "v").Nullable);
    }

    /// <summary>A name that several objects have, and a table that a statement may alter, aren't surely what the source defines.</summary>
    [Theory]
    [InlineData("v", "CREATE VIEW one.v AS SELECT dbo.clr(1) AS g;", "CREATE VIEW two.v AS SELECT 1 AS g;")]
    [InlineData("one.t", "CREATE TABLE one.t (id int NOT NULL);", "IF 1 = 1 ALTER TABLE one.t ADD g AS dbo.clr(id);")]
    public void What_is_not_surely_the_definition_in_effect_proves_nothing(string named, string first, string second)
    {
        var document = InferQuery.Infer(
            $"CREATE SCHEMA one;\nGO\nCREATE SCHEMA two;\nGO\nCREATE FUNCTION dbo.clr (@a int) RETURNS int AS EXTERNAL NAME a.b.c;\nGO\n{first}\nGO\n{second}",
            $"SELECT x.v FROM (SELECT CASE WHEN r.g = 1 THEN 1 END AS v FROM {named} AS r) AS x WHERE x.v IS NOT NULL;");

        Assert.Contains($"reaches {named}, whose definition isn't surely known here", Again(Field(document, "v"))?.Detail, StringComparison.Ordinal);
    }

    /// <summary>A recursive CTE is looked in once, and a CTE's values are found where a subquery reads them through <c>UNPIVOT</c>.</summary>
    [Theory]
    [InlineData("WITH q AS (SELECT * FROM far.dbo.v AS r UNION ALL SELECT q.* FROM q) SELECT x.v FROM (SELECT CASE WHEN q.g = 1 THEN 1 END AS v FROM q) AS x WHERE x.v IS NOT NULL")]
    [InlineData("WITH q AS (SELECT * FROM far.dbo.v AS r UNION ALL SELECT q.* FROM q) SELECT x.v FROM (SELECT (SELECT MAX(CASE WHEN q.g = 1 THEN 1 END) FROM q) AS v) AS x WHERE x.v IS NOT NULL")]
    [InlineData("WITH q AS (SELECT r.g, r.h FROM far.dbo.v AS r) SELECT x.v FROM (SELECT (SELECT MAX(CASE WHEN p.val = 1 THEN 1 END) FROM q UNPIVOT (val FOR k IN (g, h)) AS p) AS v) AS x WHERE x.v IS NOT NULL")]
    public void A_cte_over_what_the_source_does_not_hold_is_read_through(string query) =>
        Assert.Contains("far.dbo.v, whose definition isn't surely known here", Again(Field(Infer(query), "v"))?.Detail, StringComparison.Ordinal);

    /// <summary>With a reference, a table's own definition says whether it computes a column; a view's or function's body isn't read.</summary>
    [Theory]
    [InlineData("far.dbo.plain AS r", false)]
    [InlineData("dbo.plain_named AS r", false)]
    [InlineData("far.dbo.v AS r", true)]
    [InlineData("far.dbo.i(1) AS r", true)]
    [InlineData("far.dbo.summed AS r", true)]
    [InlineData("dbo.summed_named AS r", true)]
    public void A_referenced_databases_table_with_no_computed_column_keeps_the_claim(string from, bool again)
    {
        string[] queries =
        [
            "SELECT x.v FROM (SELECT CASE WHEN r.g = 1 THEN 1 END AS v FROM {0}) AS x WHERE x.v IS NOT NULL",
            "SELECT x.v FROM (SELECT CASE WHEN q.g = 1 THEN 1 END AS v FROM (SELECT * FROM {0}) AS q) AS x WHERE x.v IS NOT NULL",
            "WITH c AS (SELECT * FROM {0}) SELECT x.v FROM (SELECT CASE WHEN c.g = 1 THEN 1 END AS v FROM c) AS x WHERE x.v IS NOT NULL",
            "SELECT x.v FROM (SELECT (SELECT CASE WHEN r.g = 1 THEN 1 END FROM {0} WHERE r.g = z.id) AS v FROM dbo.item AS z) AS x WHERE x.v IS NOT NULL",
            "SELECT x.v FROM (SELECT (SELECT TOP (1) CASE WHEN r.g = 1 THEN 1 END FROM {0}) AS v FROM dbo.item AS z) AS x WHERE x.v IS NOT NULL",
            "SELECT x.v FROM (SELECT (SELECT MAX(CASE WHEN r.g = 1 THEN 1 END) FROM {0}) AS v FROM dbo.item AS z) AS x WHERE x.v IS NOT NULL",
            "SELECT x.v FROM (SELECT CASE WHEN EXISTS (SELECT 1 FROM {0} WHERE r.g = z.id) THEN 1 END AS v FROM dbo.item AS z) AS x WHERE x.v IS NOT NULL",
            "SELECT x.v FROM (SELECT CASE WHEN z.id IN (SELECT r.g FROM {0}) THEN 1 END AS v FROM dbo.item AS z) AS x WHERE x.v IS NOT NULL",
            "SELECT x.v FROM (SELECT CASE WHEN z.id > (SELECT MAX(r.g) FROM {0}) THEN 1 END AS v FROM dbo.item AS z) AS x WHERE x.v IS NOT NULL",
            "SELECT x.v FROM (SELECT (SELECT MAX(CASE WHEN d.g = 1 THEN 1 END) FROM (SELECT * FROM {0}) AS d) AS v FROM dbo.item AS z) AS x WHERE x.v IS NOT NULL",
            "WITH c AS (SELECT * FROM {0}) SELECT x.v FROM (SELECT (SELECT MAX(CASE WHEN c.g = 1 THEN 1 END) FROM c) AS v FROM dbo.item AS z) AS x WHERE x.v IS NOT NULL",
            "SELECT x.v FROM (SELECT (SELECT MAX(CASE WHEN r.g = 1 THEN 1 END) FROM dbo.item AS i CROSS JOIN {0}) AS v FROM dbo.item AS z) AS x WHERE x.v IS NOT NULL",
        ];
        using var dir = new TempDirectory();
        static string Sdk(string items) =>
            $"""<Project Sdk="Microsoft.Build.Sql/2.3.0"><PropertyGroup><DSP>Microsoft.Data.Tools.Schema.Sql.Sql170DatabaseSchemaProvider</DSP></PropertyGroup>{items}</Project>""";
        dir.File("far/far.sqlproj", Sdk(""));
        dir.File("far/all.sql", """
            CREATE TABLE dbo.plain (id int NOT NULL PRIMARY KEY, g int NULL);
            GO
            CREATE FUNCTION dbo.clr (@a int) RETURNS int AS EXTERNAL NAME a.b.c;
            GO
            CREATE TABLE dbo.summed (id int NOT NULL PRIMARY KEY, g AS dbo.clr(id));
            GO
            CREATE VIEW dbo.v AS SELECT p.g FROM dbo.plain AS p;
            GO
            CREATE FUNCTION dbo.i (@a int) RETURNS TABLE AS RETURN SELECT p.g FROM dbo.plain AS p;
            """);
        dir.File("here/all.sql", $"""
            CREATE SYNONYM dbo.plain_named FOR far.dbo.plain;
            GO
            CREATE SYNONYM dbo.summed_named FOR far.dbo.summed;
            GO
            CREATE TABLE dbo.item (id int NOT NULL PRIMARY KEY);
            GO
            {string.Join("\nGO\n", queries.Select((q, at) => $"CREATE PROCEDURE dbo.p{at} AS {q.Replace("{0}", from, StringComparison.Ordinal)};"))}
            """);
        var project = SqlProject.LoadProject(
            dir.File("here/here.sqlproj", Sdk("""<ItemGroup><ProjectReference Include="../far/far.sqlproj" DatabaseVariableLiteralValue="far" /></ItemGroup>""")), []);

        Assert.All(queries, (query, at) => Assert.Equal((query, again), (query, Field(project.Infer([new ObjectName("dbo", $"p{at}")]).Expected(), "v").Nullable)));
    }
}
