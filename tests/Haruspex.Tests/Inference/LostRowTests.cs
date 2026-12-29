using Haruspex.Cli;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.Tests.Sources;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A query whose scalar subquery reads an <c>UNPIVOT</c> of a row that is always there, and finds nothing, loses its own row on SQL Server
/// (observed: <c>LostRowObservationTests</c>), so it is not claimed to have one.
/// </summary>
public class LostRowTests
{
    private const string Tables = """
        CREATE TABLE dbo.k (id int NOT NULL PRIMARY KEY, a int NULL, b int NULL);
        GO
        CREATE VIEW dbo.k_max AS SELECT MAX(k.a) AS n FROM dbo.k AS k;
        GO
        CREATE VIEW dbo.k_values AS SELECT u.q FROM (SELECT MAX(k.a) AS n FROM dbo.k AS k) AS s UNPIVOT (q FOR w IN (n)) AS u;
        GO
        CREATE FUNCTION dbo.k_inline () RETURNS TABLE AS RETURN (SELECT v.q FROM dbo.k_values AS v);
        GO
        CREATE FUNCTION dbo.k_scalar () RETURNS int AS BEGIN RETURN ISNULL((SELECT v.q FROM dbo.k_inline() AS v), 0) END;
        GO
        CREATE FUNCTION dbo.k_calls () RETURNS int AS BEGIN DECLARE @r int; SET @r = dbo.k_scalar(); RETURN @r END;
        GO
        CREATE FUNCTION dbo.k_json () RETURNS nvarchar(max) AS BEGIN RETURN JSON_QUERY(ISNULL((SELECT u.w FROM (SELECT MAX(k.a) AS n FROM dbo.k AS k) AS s UNPIVOT (q FOR w IN (n)) AS u), N'{"a":1}')) END;
        GO
        CREATE FUNCTION dbo.plain () RETURNS int AS BEGIN RETURN 1 END;
        GO
        CREATE SYNONYM dbo.k_other FOR dbo.k_values;
        GO
        CREATE SYNONYM dbo.k_rows FOR dbo.k_inline;
        GO
        CREATE SYNONYM dbo.k_table FOR dbo.k;
        GO
        CREATE VIEW dbo.k_through AS SELECT o.q FROM dbo.k_other AS o;
        GO
        """;

    /// <summary>An <c>UNPIVOT</c> of one row, whose one value may be NULL.</summary>
    private const string Lost = "SELECT u.q FROM (SELECT MAX(k.a) AS n FROM dbo.k AS k) AS s UNPIVOT (q FOR w IN (n)) AS u";

    private static IrDocument Procedure(string body) => InferProcedure.Infer("dbo.p", ("t.sql", Tables), ("p.sql", $"CREATE PROCEDURE dbo.p AS\n{body}"));

    private static IrCardinality Rows(string body) => Assert.Single(Results(Procedure(body))).Cardinality;

    [Theory]
    [InlineData($"SELECT ({Lost}) AS n")]
    [InlineData($"SELECT 5 AS z, ({Lost}) AS n")]
    [InlineData($"SELECT ISNULL(({Lost}), 0) AS n")]
    [InlineData($"SELECT CASE WHEN ({Lost}) IS NULL THEN 1 ELSE 2 END AS n")]
    [InlineData($"SELECT COUNT(*) AS c, ({Lost}) AS n FROM dbo.k")]
    [InlineData($"SELECT COUNT(*) AS c FROM dbo.k ORDER BY ({Lost})")]
    [InlineData($"SELECT ISNULL((SELECT MAX(k.id) + ISNULL(({Lost}), 0) FROM dbo.k AS k), 0) AS n")]
    [InlineData($"SELECT d.n FROM (SELECT ({Lost}) AS n) AS d")]
    [InlineData($"WITH d AS ({Lost}) SELECT (SELECT d.q FROM d) AS n")]
    [InlineData($"SELECT v.n FROM (VALUES (({Lost}))) AS v (n)")]
    [InlineData("SELECT (SELECT TOP (1) u.q FROM (SELECT CAST(NULL AS int) AS n) AS s UNPIVOT (q FOR w IN (n)) AS u) AS n")]
    [InlineData("SELECT (SELECT u.q FROM (VALUES (CAST(NULL AS int))) AS s (n) UNPIVOT (q FOR w IN (n)) AS u) AS n")]
    [InlineData("SELECT (SELECT u.q FROM dbo.k_max AS s UNPIVOT (q FOR w IN (n)) AS u) AS n")]
    // A table on the side of a join that may find nothing doesn't take the row away.
    [InlineData("SELECT (SELECT u.q FROM (SELECT k.a AS n FROM (SELECT 1 AS i) AS o LEFT JOIN dbo.k AS k ON k.id = o.i) AS s UNPIVOT (q FOR w IN (n)) AS u) AS n")]
    [InlineData("SELECT (SELECT v.q FROM dbo.k_values AS v) AS n")]
    [InlineData("SELECT (SELECT v.q FROM dbo.k_inline() AS v) AS n")]
    [InlineData("SELECT (SELECT v.q FROM dbo.k_other AS v) AS n")]
    [InlineData("SELECT (SELECT v.q FROM dbo.k_through AS v) AS n")]
    [InlineData("SELECT (SELECT v.q FROM dbo.k_rows() AS v) AS n")]
    [InlineData("SELECT dbo.k_scalar() AS n")]
    [InlineData("SELECT dbo.k_calls() AS n")]
    // A group for no column is a group all the same: over no rows it gives none.
    [InlineData("SELECT (SELECT MAX(u.q) FROM (SELECT MAX(k.a) AS n FROM dbo.k AS k) AS s UNPIVOT (q FOR w IN (n)) AS u GROUP BY ()) AS n")]
    public void A_query_whose_subquery_reads_an_unpivot_of_one_row_may_have_none(string query)
    {
        // Many for most: a subquery over an UNPIVOT is taken to look a row up by a key, which may give the row twice (docs/decisions/0242-a-scan-can-repeat-or-miss-a-row.md).
        Assert.NotEqual(IrCardinality.One, Rows(query));
        Assert.True(MayHaveNoRow(query));
    }

    /// <summary>A subquery of <c>TOP (1)</c> never gives the row twice.</summary>
    [Theory]
    [InlineData("SELECT (SELECT TOP (1) u.q FROM (SELECT MAX(k.a) AS n FROM dbo.k AS k) AS s UNPIVOT (q FOR w IN (n)) AS u) AS n")]
    [InlineData("SELECT ISNULL((SELECT TOP (1) u.q FROM (SELECT MAX(k.a) AS n FROM dbo.k AS k) AS s UNPIVOT (q FOR w IN (n)) AS u), 0) AS n")]
    [InlineData("SELECT (SELECT TOP (1) v.q FROM dbo.k_values AS v) AS n")]
    [InlineData("SELECT COUNT(*) AS c, (SELECT TOP (1) v.q FROM dbo.k_values AS v) AS n FROM dbo.k")]
    public void One_whose_subquery_stops_at_a_row_has_at_most_one(string query) => Assert.Equal(IrCardinality.AtMostOne, Rows(query));

    /// <summary>Whether <c>FOR JSON</c> over the query may be NULL, as it is over no row, however many it may have. A CTE stands before the statement.</summary>
    private static bool MayHaveNoRow(string query)
    {
        const string cte = $"WITH d AS ({Lost}) ";
        var isCte = query.StartsWith(cte, StringComparison.Ordinal);
        return Field(Procedure($"{(isCte ? cte : "")}SELECT ({(isCte ? query[cte.Length..] : query)} FOR JSON PATH) AS r"), "r").NullableBecause.Count > 0;
    }

    [Theory]
    [InlineData("SELECT (SELECT TOP (1) u.q FROM dbo.k UNPIVOT (q FOR w IN (a, b)) AS u) AS n")]
    [InlineData("SELECT (SELECT TOP (1) u.q FROM (SELECT k.a, k.b FROM dbo.k AS k WHERE k.id = 1) AS s UNPIVOT (q FOR w IN (a, b)) AS u) AS n")]
    [InlineData("SELECT (SELECT TOP (1) u.q FROM (SELECT k.a, o.i FROM dbo.k AS k CROSS JOIN (SELECT CAST(NULL AS int) AS i) AS o) AS s UNPIVOT (q FOR w IN (a, i)) AS u) AS n")]
    [InlineData("WITH d AS (SELECT k.a FROM dbo.k AS k) SELECT (SELECT TOP (1) u.q FROM d UNPIVOT (q FOR w IN (a)) AS u) AS n")]
    [InlineData("SELECT (SELECT TOP (1) u.q FROM (SELECT k.a FROM dbo.k AS k GROUP BY k.a) AS s UNPIVOT (q FOR w IN (a)) AS u) AS n")]
    [InlineData($"SELECT COUNT(*) AS c FROM dbo.k WHERE ({Lost}) IS NULL")]
    [InlineData($"SELECT COUNT(*) AS c FROM dbo.k AS k JOIN dbo.k AS o ON ({Lost}) IS NULL")]
    [InlineData($"SELECT COUNT(*) AS c FROM ({Lost}) AS d")]
    [InlineData($"SELECT 1 AS k, (SELECT ({Lost}) AS n FOR JSON PATH) AS j")]
    [InlineData($"SELECT 1 AS k, ({Lost} FOR JSON PATH) AS j")]
    [InlineData($"SELECT (SELECT TOP (1) ISNULL(({Lost}), 0) FROM dbo.k) AS n")]
    [InlineData($"SELECT (SELECT TOP (1) v.q FROM dbo.k CROSS JOIN dbo.k_values AS v) AS n")]
    [InlineData("SELECT (SELECT TOP (1) t.a FROM dbo.k_table AS t) AS n")]
    [InlineData("DECLARE @t TABLE (n int NULL); INSERT @t VALUES (NULL); SELECT (SELECT TOP (1) u.q FROM @t UNPIVOT (q FOR w IN (n)) AS u) AS n")]
    [InlineData("SELECT dbo.plain() AS n")]
    // An aggregate gives a row over the one that is lost, and one whatever it reads twice (observed: An_aggregate_over_the_lost_row_keeps_the_row_that_reads_it).
    [InlineData("SELECT (SELECT MAX(u.q) FROM (SELECT MAX(k.a) AS n FROM dbo.k AS k) AS s UNPIVOT (q FOR w IN (n)) AS u) AS n")]
    public void One_that_loses_nothing_has_exactly_one(string query) => Assert.Equal(IrCardinality.One, Rows(query));

    /// <summary>This is taken for a lookup that may repeat the row, but it doesn't lose it.</summary>
    [Theory]
    [InlineData($"SELECT CASE WHEN EXISTS ({Lost}) THEN 1 ELSE 0 END AS n")]
    public void One_that_loses_nothing_but_may_be_repeated_has_at_least_one(string query)
    {
        Assert.Equal(IrCardinality.Many, Rows(query));
        Assert.False(MayHaveNoRow(query));
    }

    [Theory]
    [InlineData($"SELECT (SELECT ({Lost}) AS n, 1 AS k FOR JSON PATH) AS r")]
    [InlineData($"SELECT (SELECT ({Lost}) AS n, 1 AS k FOR JSON PATH, WITHOUT_ARRAY_WRAPPER) AS r")]
    [InlineData($"SELECT (SELECT ({Lost}) AS n, 1 AS k FOR XML PATH('')) AS r")]
    [InlineData($"DECLARE @r int = ISNULL(({Lost}), 0); SELECT @r AS r")]
    [InlineData($"DECLARE @r int; SET @r = ISNULL(({Lost}), 0); SELECT @r AS r")]
    [InlineData($"DECLARE @r int; SELECT @r = ISNULL(({Lost}), 0); SELECT @r AS r")]
    [InlineData($"DECLARE @r int; SELECT @r = COUNT(*) + ISNULL(({Lost}), 0) FROM dbo.k; SELECT @r AS r")]
    [InlineData("DECLARE @r int; SET @r = ISNULL((SELECT v.q FROM dbo.k_other AS v), 0); SELECT @r AS r")]
    [InlineData("SELECT dbo.k_json() AS r")]
    public void What_it_would_have_given_may_be_null(string body) => Assert.NotEmpty(Field(Procedure(body), "r").NullableBecause);

    /// <summary>A subquery that looks up a key may repeat the row, and one over the <c>UNPIVOT</c> may still lose it: neither rule hides the other.</summary>
    [Theory]
    [InlineData("SELECT MAX(k.a) FROM dbo.k AS k", false)]
    [InlineData(Lost, true)]
    public void A_row_that_may_be_repeated_may_be_lost_too(string subquery, bool lost)
    {
        var rows = $"SELECT ({subquery}) AS n, (SELECT k.b FROM dbo.k AS k WHERE k.id = d.i) AS m FROM (SELECT 1 AS i) AS d";

        Assert.Equal(IrCardinality.Many, Rows(rows));
        Assert.Equal(lost, Field(Procedure($"SELECT ({rows} FOR JSON PATH) AS r"), "r").NullableBecause.Count > 0);
    }

    [Theory]
    [InlineData("DECLARE @r int = 5; SET @r = ISNULL((SELECT MAX(k.a) FROM dbo.k AS k), 0); SELECT @r AS r")]
    [InlineData($"DECLARE @r int = 5; SET @r = ISNULL(({Lost}), 0); SELECT @r AS r")]
    [InlineData("DECLARE @r int = ISNULL((SELECT MAX(k.a) FROM dbo.k AS k), 0); SELECT @r AS r")]
    public void A_variable_that_holds_a_value_either_way_is_not_null(string body) => Assert.Empty(Field(Procedure(body), "r").NullableBecause);

    /// <summary>SET leaves the variable as it was, so what it held before is one of its values.</summary>
    [Fact]
    public void A_variable_keeps_what_it_held()
    {
        var doc = Procedure($"DECLARE @j nvarchar(max) = (SELECT 1 AS old FOR JSON PATH); SET @j = ISNULL((SELECT ({Lost}) AS n, 1 AS new FOR JSON PATH), (SELECT 2 AS new FOR JSON PATH)); SELECT @j AS r;");
        var sure = Procedure("DECLARE @j nvarchar(max) = (SELECT 1 AS old FOR JSON PATH); SET @j = (SELECT 1 AS new FOR JSON PATH); SELECT @j AS r;");

        Assert.NotEqual(Field(sure, "r").Type, Field(doc, "r").Type);
    }

    /// <summary>The ELSE arm may be taken whatever the condition holds, so it proves nothing of <c>@x</c>.</summary>
    [Theory]
    [InlineData($"@x IS NULL OR ({Lost}) IS NULL", true)]
    [InlineData("@x IS NULL OR dbo.k_scalar() = 0", true)]
    [InlineData("@x IS NULL OR (SELECT MAX(k.a) FROM dbo.k AS k) IS NULL", false)]
    public void An_else_whose_condition_may_lose_its_row_proves_nothing(string condition, bool nullable)
    {
        var doc = InferProcedure.Infer("dbo.p", ("t.sql", Tables), ("p.sql", $"CREATE PROCEDURE dbo.p @x int AS\nIF {condition} RETURN; SELECT @x AS r;"));

        Assert.Equal(nullable, Field(doc, "r").NullableBecause.Count > 0);
    }

    /// <summary>
    /// What reads it is known whatever the view gives, but whether there is a row to read isn't: the object may be one of an <c>UNPIVOT</c>
    /// (observed: <c>A_view_or_function_changed_to_an_unpivot_loses_the_row_that_reads_it</c>).
    /// </summary>
    [Theory]
    [InlineData("SELECT v.q FROM dbo.one AS v", $"EXEC ('ALTER VIEW dbo.one AS {Lost}');")]
    [InlineData("SELECT v.q FROM dbo.one AS v", $"DROP VIEW dbo.one; EXEC ('CREATE VIEW dbo.one AS {Lost}');")]
    [InlineData("SELECT v.q FROM dbo.one AS v", "EXEC sp_rename 'dbo.one', 'was'; EXEC sp_rename 'dbo.k_values', 'one';")]
    [InlineData("SELECT v.q FROM dbo.one_inline() AS v", $"EXEC ('ALTER FUNCTION dbo.one_inline () RETURNS TABLE AS RETURN ({Lost})');")]
    [InlineData("dbo.plain()", $"EXEC ('ALTER FUNCTION dbo.plain () RETURNS int AS BEGIN RETURN ({Lost}) END');")]
    [InlineData("SELECT v.q FROM dbo.k_new AS v", "EXEC sp_rename 'dbo.k_values', 'k_new';")]
    [InlineData("SELECT v.q FROM dbo.k_new AS v", $"EXEC ('CREATE VIEW dbo.k_new AS {Lost}');")]
    [InlineData("SELECT v.q FROM dbo.rows_of AS v", $"DROP TABLE dbo.rows_of; EXEC ('CREATE VIEW dbo.rows_of AS {Lost}');")]
    [InlineData("SELECT v.q FROM dbo.rows_of AS v", "EXEC sp_rename 'dbo.rows_of', 'was'; EXEC sp_rename 'dbo.k_values', 'rows_of';")]
    // Through a view or a synonym that isn't changed itself.
    [InlineData("SELECT v.q FROM dbo.over_one AS v", $"EXEC ('ALTER VIEW dbo.one AS {Lost}');")]
    [InlineData("SELECT v.q FROM dbo.other_one AS v", $"EXEC ('ALTER VIEW dbo.one AS {Lost}');")]
    [InlineData("SELECT v.q FROM one AS v", $"EXEC ('ALTER VIEW dbo.one AS {Lost}');")]
    // One the source doesn't hold.
    [InlineData("SELECT v.q FROM dbo.elsewhere AS v", "")]
    [InlineData("SELECT v.q FROM elsewhere AS v", "")]
    [InlineData("SELECT v.q FROM dbo.elsewhere() AS v", "")]
    [InlineData("dbo.elsewhere()", "")]
    // Named as a method is, where what stands before it is a schema's name.
    [InlineData("dbo.value()", "")]
    [InlineData("dbo.ToString()", "")]
    [InlineData("SELECT v.q FROM dbo.nodes() AS v", "")]
    [InlineData("SELECT v.q FROM ledger.dbo.one AS v", "")]
    [InlineData("SELECT v.q FROM far.ledger.dbo.one AS v", "")]
    [InlineData("SELECT v.q FROM dbo.far_one AS v", "")]
    public void One_that_reads_an_object_not_surely_known_may_be_lost(string read, string change)
    {
        var condition = $"CASE WHEN ({read}) IS NULL THEN 1 ELSE 2 END";
        Assert.NotEmpty(Field(Changed($"SELECT (SELECT {condition} AS b FOR JSON PATH) AS r", change), "r").NullableBecause);
        Assert.NotEmpty(Field(Changed($"DECLARE @r int; SET @r = {condition}; SELECT @r AS r", change), "r").NullableBecause);
    }

    /// <summary>An object known as it stands loses nothing, nor does one of the server's own or a method of a column.</summary>
    [Theory]
    [InlineData("SELECT v.q FROM dbo.one AS v", "")]
    [InlineData("SELECT v.q FROM one AS v", "")]
    [InlineData("SELECT v.q FROM dbo.one_inline() AS v", "")]
    [InlineData("SELECT v.q FROM dbo.over_one AS v", "")]
    [InlineData("SELECT v.q FROM dbo.other_one AS v", "")]
    [InlineData("SELECT TOP (1) v.q FROM dbo.rows_of AS v", "")]
    [InlineData("SELECT TOP (1) v.q FROM dbo.many() AS v", "")]
    [InlineData("dbo.plain()", "")]
    // A change of another object.
    [InlineData("SELECT v.q FROM dbo.one AS v", $"EXEC ('ALTER VIEW dbo.over_one AS {Lost}');")]
    [InlineData("SELECT TOP (1) o.name FROM sys.objects AS o", "")]
    [InlineData("SELECT TOP (1) t.TABLE_NAME FROM INFORMATION_SCHEMA.TABLES AS t", "")]
    [InlineData("SELECT x.c.value('.', 'int') FROM (SELECT CAST('<a/>' AS xml) AS c) AS x", "")]
    [InlineData("SELECT TOP (1) n.c.value('.', 'int') FROM (SELECT CAST('<a/>' AS xml) AS c) AS x CROSS APPLY x.c.nodes('/a') AS n (c)", "")]
    [InlineData("SELECT h.c.GetLevel() FROM (SELECT hierarchyid::GetRoot() AS c) AS h", "")]
    [InlineData("SELECT TOP (1) t.n FROM #t AS t", "")]
    public void One_that_reads_only_what_is_known_is_kept(string read, string change)
    {
        var condition = $"CASE WHEN ({read}) IS NULL THEN 1 ELSE 2 END";
        Assert.Empty(Field(Changed($"CREATE TABLE #t (n int NULL); SELECT (SELECT {condition} AS b FOR JSON PATH) AS r", change), "r").NullableBecause);
    }

    /// <summary>A package lists an encrypted view or function without its text, which may be an <c>UNPIVOT</c>'s; an assembly's code is none.</summary>
    [Theory]
    [InlineData("SELECT v.q FROM dbo.kept AS v", "SqlView", true)]
    [InlineData("SELECT v.q FROM dbo.kept() AS v", "SqlInlineTableValuedFunction", true)]
    [InlineData("SELECT v.q FROM dbo.kept() AS v", "SqlMultiStatementTableValuedFunction", true)]
    [InlineData("dbo.kept()", "SqlScalarFunction", true)]
    [InlineData("dbo.kept()", "SqlScalarFunction", false)]
    public void One_that_reads_a_packages_object_without_its_text_may_be_lost(string read, string type, bool encrypted)
    {
        const string assembly = """<Element Type="SqlClrFunctionImplementation"><Property Name="MethodName" Value="M" /><Property Name="ClassName" Value="C" /><Relationship Name="Assembly"><Entry><References Name="[Lib]" /></Entry></Relationship></Element>""";
        using var dir = new TempDirectory();
        var path = Path.Combine(dir.Path, "kept.dacpac");
        TestPackage.Write(path, $"""
            <Element Type="{type}" Name="[dbo].[kept]">{(encrypted ? """<Property Name="IsEncrypted" Value="True" />""" : "")}
              <Relationship Name="Type"><Entry><Element Type="SqlTypeSpecifier"><Relationship Name="Type"><Entry><References ExternalSource="BuiltIns" Name="[int]" /></Entry></Relationship></Element></Entry></Relationship>
              {(encrypted ? "" : $"""<Relationship Name="FunctionBody"><Entry>{assembly}</Entry></Relationship>""")}
            </Element>
            """ + TestPackage.Procedure("dbo", "p", $"SELECT (SELECT CASE WHEN ({read}) IS NULL THEN 1 ELSE 2 END AS b FOR JSON PATH) AS r;"));

        Assert.Equal(encrypted, Field(SqlProject.LoadPackage(path, []).Infer([new ObjectName("dbo", "p")]).Expected(), "r").NullableBecause.Count > 0);
    }

    /// <summary>
    /// A module of another database reads that database's objects by that database's rules, whatever this one has of the name: here its
    /// <c>k</c> is encrypted, or its <c>w</c> reads a view of an <c>UNPIVOT</c> in another case than it is written.
    /// </summary>
    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Another_databases_view_is_read_with_that_databases_objects(bool encrypted, bool hasOwn)
    {
        using var dir = new TempDirectory();
        const string kept = """<Element Type="SqlView" Name="[dbo].[k]"><Property Name="IsEncrypted" Value="True" /></Element>""";
        TestPackage.Write(Path.Combine(dir.Path, "other.dacpac"), (encrypted ? kept : TestPackage.View("dbo", "k", "SELECT u.q FROM (SELECT CAST(NULL AS int) AS n) AS s UNPIVOT (q FOR w IN (n)) AS u"))
            + TestPackage.View("dbo", "w", $"SELECT x.q FROM dbo.{(encrypted ? "k" : "K")} AS x"));
        var path = Path.Combine(dir.Path, "app.dacpac");
        TestPackage.Write(path, (hasOwn ? TestPackage.View("dbo", "k", "SELECT 1 AS q") : "")
            + TestPackage.Procedure("dbo", "p", "SELECT (SELECT CASE WHEN (SELECT w.q FROM other.dbo.w AS w) IS NULL THEN 1 ELSE 2 END AS b FOR JSON PATH) AS r;"),
            collation: "Latin1_General_BIN2", references: new TestPackage.Reference("other.dacpac", "other"));

        Assert.NotEmpty(Field(SqlProject.LoadPackage(path, []).Infer([new ObjectName("dbo", "p")]).Expected(), "r").NullableBecause);
    }

    /// <summary>One that reads only what its own database defines is known, though this one has no object of the name.</summary>
    [Fact]
    public void Another_databases_view_of_known_objects_keeps_the_row()
    {
        using var dir = new TempDirectory();
        TestPackage.Write(Path.Combine(dir.Path, "other.dacpac"), TestPackage.View("dbo", "k", "SELECT 1 AS q") + TestPackage.View("dbo", "w", "SELECT x.q FROM dbo.k AS x"));
        var path = Path.Combine(dir.Path, "app.dacpac");
        TestPackage.Write(path, TestPackage.Procedure("dbo", "p", "SELECT (SELECT CASE WHEN (SELECT w.q FROM other.dbo.w AS w) IS NULL THEN 1 ELSE 2 END AS b FOR JSON PATH) AS r;"),
            references: new TestPackage.Reference("other.dacpac", "other"));

        Assert.Empty(Field(SqlProject.LoadPackage(path, []).Infer([new ObjectName("dbo", "p")]).Expected(), "r").NullableBecause);
    }

    private static IrDocument Changed(string body, string change) => InferProcedure.Infer("dbo.p", ("t.sql", $"""
        {Tables}
        CREATE TABLE dbo.rows_of (q int NULL);
        GO
        CREATE VIEW dbo.one AS SELECT 1 AS q;
        GO
        CREATE VIEW dbo.over_one AS SELECT o.q FROM dbo.one AS o;
        GO
        CREATE SYNONYM dbo.other_one FOR dbo.one;
        GO
        CREATE SYNONYM dbo.far_one FOR ledger.dbo.one;
        GO
        CREATE FUNCTION dbo.one_inline () RETURNS TABLE AS RETURN (SELECT 1 AS q);
        GO
        CREATE FUNCTION dbo.many () RETURNS @r TABLE (q int NULL) AS BEGIN INSERT @r VALUES (1); DELETE d FROM @r AS d WHERE d.q = 2; RETURN END;
        GO
        """), ("p.sql", $"CREATE PROCEDURE dbo.p AS\n{body}"), ("z.sql", change.Length == 0 ? "SELECT 1 AS a;" : change));
}
