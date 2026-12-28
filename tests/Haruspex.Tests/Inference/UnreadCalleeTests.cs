using Haruspex.Cli;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A function, view, inline function or computed column that calls a function the source doesn't hold may reach a CLR function, whose value SQL Server may compute
/// again after a filter tested it. What the server does is observed in <c>ComputedAgainObservationTests</c>.
/// </summary>
public class UnreadCalleeTests
{
    private const string Filtered = "SELECT x.v FROM (SELECT dbo.wrap(i.id) AS v FROM dbo.item AS i) AS x WHERE x.v IS NOT NULL;";

    private static IrField Value(string body, string query = Filtered) => Field(
        InferProcedure.Infer(
            "dbo.p",
            ("t.sql", "CREATE TABLE dbo.item (id int NOT NULL PRIMARY KEY, doc xml NOT NULL, place geography NOT NULL);"),
            ("c.sql", "CREATE TABLE dbo.counted (id int NOT NULL PRIMARY KEY, g AS dbo.gone(id));"),
            ("twice.sql", "CREATE FUNCTION dbo.twice(@a int) RETURNS int AS BEGIN RETURN @a * 2; END;"),
            ("clr.sql", "CREATE FUNCTION dbo.clr(@a int) RETURNS int AS EXTERNAL NAME a.b.c;"),
            ("inner.sql", "CREATE FUNCTION dbo.nested(@a int) RETURNS int AS BEGIN RETURN far.dbo.g(@a); END;"),
            ("v.sql", "CREATE VIEW dbo.v AS SELECT i.id, far.dbo.g(i.id) AS g FROM dbo.item AS i;"),
            ("i.sql", "CREATE FUNCTION dbo.rows_of(@a int) RETURNS TABLE AS RETURN SELECT far.dbo.g(@a) AS g;"),
            ("s1.sql", "CREATE SYNONYM dbo.far_named FOR far.dbo.g;"),
            ("s2.sql", "CREATE SYNONYM dbo.gone_named FOR dbo.gone;"),
            ("s3.sql", "CREATE SYNONYM dbo.twice_named FOR dbo.twice;"),
            ("s4.sql", "CREATE SYNONYM dbo.clr_named FOR dbo.clr;"),
            ("s5.sql", "CREATE SYNONYM dbo.wrap_named FOR dbo.wrap;"),
            ("s6.sql", "CREATE SYNONYM dbo.nested_named FOR dbo.nested;"),
            ("s7.sql", "CREATE SYNONYM dbo.far_view_named FOR far.dbo.v;"),
            ("s8.sql", "CREATE SYNONYM dbo.far_rows_named FOR far.dbo.i;"),
            ("s9.sql", "CREATE SYNONYM dbo.item_named FOR dbo.item;"),
            ("over.sql", "CREATE VIEW dbo.over_far AS SELECT t.id FROM far.dbo.t AS t;"),
            ("w.sql", $"CREATE FUNCTION dbo.wrap(@a int) RETURNS int AS BEGIN {body} END;"),
            ("p.sql", $"CREATE PROCEDURE dbo.p AS {query}")),
        "v");

    private static string? Why(IrField field) => field.NullableBecause.SingleOrDefault(r => r.Rule == IrNullRule.ComputedAgain)?.Detail;

    [Theory]
    [InlineData("RETURN dbo.gone(@a);", "dbo.gone")]
    [InlineData("RETURN far.dbo.g(@a);", "far.dbo.g")]
    [InlineData("RETURN far.dbo.twice(@a);", "far.dbo.twice")]
    [InlineData("RETURN far.dbo.twice_named(@a);", "far.dbo.twice_named")]
    [InlineData("RETURN dbo.far_named(@a);", "dbo.far_named")]
    [InlineData("RETURN dbo.gone_named(@a);", "dbo.gone_named")]
    [InlineData("RETURN dbo.nested(@a);", "far.dbo.g")]
    [InlineData("RETURN (SELECT v.g FROM dbo.v AS v WHERE v.id = @a);", "far.dbo.g")]
    [InlineData("RETURN (SELECT r.g FROM dbo.rows_of(@a) AS r);", "far.dbo.g")]
    [InlineData("RETURN (SELECT c.g FROM dbo.counted AS c WHERE c.id = @a);", "dbo.gone")]
    [InlineData("DECLARE @r int; SET @r = dbo.gone(@a); RETURN @r;", "dbo.gone")]
    [InlineData("RETURN (SELECT MAX(rep.query(i.id)) FROM dbo.item AS i);", "rep.query")]
    [InlineData("RETURN rep.STNumPoints();", "rep.STNumPoints")]
    public void A_filter_proves_nothing_of_a_function_that_calls_one_the_source_does_not_hold(string body, string unread)
    {
        var field = Value(body);

        Assert.True(field.Nullable);
        Assert.Equal(
            $"dbo.wrap(i.id) reaches the function {unread}, which the source doesn't hold and which may be a CLR function. SQL Server may run one again after a filter or test of the value, so the test proves nothing of what is read.",
            Why(field));
        Assert.True(Value(body, "SELECT COALESCE(x.v, -1) AS v FROM (SELECT dbo.wrap(i.id) AS v FROM dbo.item AS i) AS x;").Nullable);
    }

    /// <summary>A view may compute its column by a CLR function, as an inline function and a table's computed column may.</summary>
    [Theory]
    [InlineData("RETURN (SELECT v.g FROM far.dbo.v AS v WHERE v.id = @a);", "far.dbo.v")]
    [InlineData("RETURN (SELECT r.g FROM far.dbo.i(@a) AS r);", "far.dbo.i")]
    [InlineData("RETURN (SELECT i.id FROM far.dbo.item AS i WHERE i.id = @a);", "far.dbo.item")]
    [InlineData("RETURN (SELECT TOP (1) v.g FROM OPENROWSET('MSOLEDBSQL', 'Server=away', far.dbo.v) AS v);", "OPENROWSET(…, far.dbo.v)")]
    [InlineData("RETURN (SELECT TOP (1) v.g FROM OPENDATASOURCE('MSOLEDBSQL', 'Server=away').far.dbo.v AS v);", "OPENDATASOURCE(…).far.dbo.v")]
    [InlineData("RETURN (SELECT v.g FROM dbo.far_view_named AS v WHERE v.id = @a);", "dbo.far_view_named, which stands for far.dbo.v")]
    [InlineData("RETURN (SELECT v.g FROM far_view_named AS v WHERE v.id = @a);", "far_view_named, which stands for far.dbo.v")]
    [InlineData("RETURN (SELECT r.g FROM dbo.far_rows_named(@a) AS r);", "dbo.far_rows_named, which stands for far.dbo.i")]
    [InlineData("RETURN (SELECT v.g FROM dbo.gone_view AS v WHERE v.id = @a);", "dbo.gone_view")]
    [InlineData("RETURN (SELECT r.g FROM dbo.gone_rows(@a) AS r);", "dbo.gone_rows")]
    [InlineData("RETURN (SELECT o.id FROM dbo.over_far AS o WHERE o.id = @a);", "far.dbo.t")]
    [InlineData("DECLARE @r int; WITH own AS (SELECT 1 AS g) SELECT @r = own.g FROM own; SELECT @r = own.g FROM own; RETURN @r;", "own")]
    public void A_filter_proves_nothing_of_a_function_that_reads_what_the_source_does_not_hold(string body, string unread)
    {
        var field = Value(body);

        Assert.True(field.Nullable);
        Assert.Equal(
            $"dbo.wrap(i.id) reaches {unread}, whose definition isn't surely known here and which may call a CLR function. SQL Server may run one again after a filter or test of the value, so the test proves nothing of what is read.",
            Why(field));
    }

    [Theory]
    [InlineData("RETURN (SELECT i.id FROM dbo.item AS i WHERE i.id = @a);")]
    [InlineData("RETURN (SELECT i.id FROM item AS i WHERE i.id = @a);")]
    [InlineData("RETURN (SELECT i.id FROM dbo.item_named AS i WHERE i.id = @a);")]
    [InlineData("RETURN (SELECT COUNT(*) FROM sys.objects AS o WHERE o.object_id = @a);")]
    [InlineData("RETURN (SELECT COUNT(*) FROM STRING_SPLIT(N'a b', N' ') AS s);")]
    [InlineData("RETURN (SELECT COUNT(*) FROM OPENJSON(N'[1]') AS j);")]
    [InlineData("DECLARE @r int; WITH own AS (SELECT 1 AS g) SELECT @r = own.g FROM own; RETURN @r;")]
    [InlineData("DECLARE @t TABLE (n int NOT NULL); INSERT @t VALUES (@a); UPDATE t SET n = 2 FROM @t AS t; DELETE t FROM @t AS t WHERE t.n = 3; RETURN (SELECT MAX(t.n) FROM @t AS t);")]
    public void A_filter_still_proves_a_value_of_a_function_that_reads_what_the_source_holds(string body) => Assert.False(Value(body).Nullable);

    /// <summary>What the source holds, what the server supplies and a column's or variable's method aren't functions it lacks.</summary>
    [Theory]
    [InlineData("RETURN dbo.twice(@a);")]
    [InlineData("RETURN dbo.twice_named(@a);")]
    [InlineData("RETURN LEN(sys.fn_varbintohexstr(CAST(@a AS varbinary(4))));")]
    [InlineData("RETURN LEN(master.sys.fn_varbintohexstr(CAST(@a AS varbinary(4))));")]
    [InlineData("RETURN DATEPART(year, GETDATE()) + ABS(@a);")]
    [InlineData("RETURN geometry::Point(@a, 2, 0).STNumPoints();")]
    [InlineData("RETURN CAST(hierarchyid::GetRoot().GetLevel() AS int);")]
    [InlineData("DECLARE @x xml = N'<a>1</a>'; RETURN @x.value('(/a)[1]', 'int');")]
    [InlineData("RETURN (SELECT i.doc.value('(/a)[1]', 'int') FROM dbo.item AS i WHERE i.id = @a);")]
    [InlineData("RETURN (SELECT doc.value('(/a)[1]', 'int') FROM dbo.item WHERE id = @a);")]
    [InlineData("RETURN (SELECT i.place.STNumPoints() FROM dbo.item AS i WHERE i.id = @a);")]
    [InlineData("RETURN (SELECT MAX(n.a.value('.', 'int')) FROM dbo.item AS i CROSS APPLY i.doc.nodes('/a') AS n (a) WHERE i.id = @a);")]
    [InlineData("DECLARE @x xml = N'<a>1</a>'; RETURN (SELECT MAX(n.a.value('.', 'int')) FROM @x.nodes('/a') AS n (a));")]
    [InlineData("DECLARE @r int; SELECT @r = i.doc.value('(/a)[1]', 'int') FROM dbo.item AS i WHERE i.id = @a; RETURN @r;")]
    [InlineData("DECLARE @r int; WITH c AS (SELECT i.doc, i.doc.value('(/b)[1]', 'int') AS b FROM dbo.item AS i WHERE i.id = @a) SELECT @r = c.doc.value('(/a)[1]', 'int') FROM c; RETURN @r;")]
    [InlineData("DECLARE @t TABLE (doc xml NOT NULL); INSERT @t SELECT i.doc FROM dbo.item AS i; RETURN (SELECT MAX(t.doc.value('(/a)[1]', 'int')) FROM @t AS t);")]
    [InlineData("DECLARE @t TABLE (doc xml NOT NULL); INSERT @t SELECT i.doc FROM dbo.item AS i; RETURN (SELECT MAX(n.a.value('.', 'int')) FROM @t AS t CROSS APPLY t.doc.nodes('/a') AS n (a));")]
    [InlineData("IF EXISTS (SELECT 1 FROM dbo.item AS i WHERE i.doc.exist('/a') = 1) RETURN 1; RETURN 2;")]
    public void A_filter_still_proves_a_value_of_a_function_that_calls_none_of_those(string body) => Assert.False(Value(body).Nullable);

    [Theory]
    [InlineData("LEN(sys.fn_varbintohexstr(CAST(i.id AS varbinary(4))))")]
    [InlineData("geometry::Point(i.id, 2, 0).STNumPoints()")]
    [InlineData("dbo.twice_named(i.id)")]
    public void A_filter_still_proves_a_value_the_servers_own_function_computes(string call) =>
        Assert.False(Value("RETURN @a;", $"SELECT x.v FROM (SELECT CASE WHEN {call} = 1 THEN 1 END AS v FROM dbo.item AS i) AS x WHERE x.v IS NOT NULL;").Nullable);

    /// <summary>A function the source does hold as a CLR one is still named as that.</summary>
    [Theory]
    [InlineData("dbo.wrap(i.id)", "dbo.wrap(i.id) reaches the CLR function dbo.clr, ")]
    [InlineData("dbo.clr_named(i.id)", "dbo.clr_named(i.id) reaches the CLR function dbo.clr, ")]
    [InlineData("dbo.gone(i.id)", "dbo.gone(i.id) calls a function the source doesn't hold, ")]
    [InlineData("dbo.wrap_named(i.id)", "dbo.wrap_named(i.id) reaches the CLR function dbo.clr, ")]
    [InlineData("dbo.nested_named(i.id)", "dbo.nested_named(i.id) reaches the function far.dbo.g, which the source doesn't hold ")]
    [InlineData("(SELECT v.g FROM dbo.v AS v WHERE v.id = i.id)", "v reaches the function far.dbo.g, which the source doesn't hold ")]
    public void The_reason_names_what_is_reached(string call, string starts) =>
        Assert.StartsWith(starts, Why(Value("RETURN dbo.clr(@a);", Filtered.Replace("dbo.wrap(i.id)", $"CASE WHEN {call} = 1 THEN 1 END", StringComparison.Ordinal))), StringComparison.Ordinal);

    /// <summary>With a reference, a table's own definition says whether it computes a column; a view's or function's body isn't read.</summary>
    [Theory]
    [InlineData("SELECT t.id FROM far.dbo.plain AS t WHERE t.id = @a", false)]
    [InlineData("SELECT t.id FROM dbo.plain_named AS t WHERE t.id = @a", false)]
    [InlineData("SELECT t.g FROM far.dbo.counted AS t WHERE t.id = @a", true)]
    [InlineData("SELECT t.g FROM dbo.counted_named AS t WHERE t.id = @a", true)]
    [InlineData("SELECT v.id FROM far.dbo.v AS v WHERE v.id = @a", true)]
    [InlineData("SELECT far.dbo.twice(@a)", true)]
    public void A_referenced_databases_table_keeps_the_claim_and_its_views_and_functions_lose_it(string read, bool again)
    {
        using var dir = new TempDirectory();
        static string Sdk(string items) =>
            $"""<Project Sdk="Microsoft.Build.Sql/2.3.0"><PropertyGroup><DSP>Microsoft.Data.Tools.Schema.Sql.Sql170DatabaseSchemaProvider</DSP></PropertyGroup>{items}</Project>""";
        dir.File("far/far.sqlproj", Sdk(""));
        dir.File("far/all.sql", """
            CREATE TABLE dbo.plain (id int NOT NULL PRIMARY KEY);
            GO
            CREATE FUNCTION dbo.twice (@a int) RETURNS int AS BEGIN RETURN @a * 2; END
            GO
            CREATE TABLE dbo.counted (id int NOT NULL PRIMARY KEY, g AS dbo.twice(id));
            GO
            CREATE VIEW dbo.v AS SELECT p.id FROM dbo.plain AS p;
            """);
        dir.File("here/all.sql", $"""
            CREATE TABLE dbo.item (id int NOT NULL PRIMARY KEY);
            GO
            CREATE SYNONYM dbo.plain_named FOR far.dbo.plain;
            GO
            CREATE SYNONYM dbo.counted_named FOR far.dbo.counted;
            GO
            CREATE FUNCTION dbo.wrap (@a int) RETURNS int AS BEGIN RETURN ({read}); END
            GO
            CREATE PROCEDURE dbo.p AS {Filtered}
            """);
        var project = SqlProject.LoadProject(
            dir.File("here/here.sqlproj", Sdk("""<ItemGroup><ProjectReference Include="../far/far.sqlproj" DatabaseVariableLiteralValue="far" /></ItemGroup>""")), []);

        Assert.Equal(again, Field(project.Infer([new ObjectName("dbo", "p")]).Expected(), "v").Nullable);
    }
}
