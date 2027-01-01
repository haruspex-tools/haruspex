namespace Haruspex.Tests.Inference;

// A call of XML's methods that the server surely takes, beside what refuses its module (observed: XmlMethodCallObservationTests; docs/decisions/0232).
public partial class RefusedObjectTests
{
    [Theory]
    [InlineData("SELECT w.x.value('(/a)[1]', 'int') AS z, ABS(w.x) AS y FROM dbo.w AS w", "206, unless it finds another error first")]
    [InlineData("SELECT ABS(w.x) AS y, w.x.value('(/a)[1]', 'int') AS z FROM dbo.w AS w", "206")]
    [InlineData("SELECT CAST(w.vm AS xml).value('/a[1]', 'int') AS z, ABS(w.x) AS y FROM dbo.w AS w", "206")]
    [InlineData("SELECT ABS(w.x) AS y FROM dbo.w AS w CROSS APPLY w.x.nodes('/a/b') AS t(c)", "206")]
    [InlineData("SELECT ABS(w.x) AS y FROM dbo.w AS w CROSS APPLY w.x.nodes('/a/b') AS t(c, e)", "8159")]
    [InlineData("SELECT ABS(w.x) AS y FROM dbo.w AS w CROSS APPLY w.x.nodes('/a/b') AS t", null)]
    [InlineData("SELECT COUNT(t.c) AS z, MAX(ABS(w.x)) AS y FROM dbo.w AS w CROSS APPLY w.x.nodes('/a/b') AS t(c)", null)]
    [InlineData("SELECT *, ABS(w.x) AS y FROM dbo.w AS w CROSS APPLY w.x.nodes('/a/b') AS t(c)", null)]
    [InlineData("SELECT ABS(w.x) AS y FROM dbo.w AS w CROSS APPLY w.x.nodes('/a/b') AS t(c) WHERE EXISTS (SELECT t.*)", null)]
    [InlineData("SELECT ABS(w.x) AS y FROM dbo.w AS w CROSS APPLY w.x.nodes('/a/b') AS t(c) WHERE EXISTS (SELECT 1 FROM dbo.w AS k WHERE EXISTS (SELECT t.*))", null)]
    [InlineData("SELECT w.*, ABS(w.x) AS y FROM dbo.w AS w CROSS APPLY w.x.nodes('/a/b') AS t(c)", "206")]
    [InlineData("SELECT ABS(w.x) AS y FROM dbo.w AS w CROSS APPLY w.x.nodes('/a/b') AS t(c) WHERE EXISTS (SELECT * FROM dbo.w AS k)", "206")]
    [InlineData("SELECT CONVERT(xml, t.c).exist('b') AS z, ABS(w.x) AS y FROM dbo.w AS w CROSS APPLY w.x.nodes('/a/b') AS t(c)", null)]
    [InlineData("SELECT (t.c).exist('b') AS z, ABS(w.x) AS y FROM dbo.w AS w CROSS APPLY w.x.nodes('/a/b') AS t(c)", "206")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w GROUP BY (w.x).exist('/a'), ABS(w.x)", "4148")]
    [InlineData("SELECT MAX((w.x).exist('/a')) AS z FROM dbo.w AS w", "8117")]
    [InlineData("SELECT (w.x).value('(/a)[1]', 'image') AS z, ABS(w.x) AS y FROM dbo.w AS w", "9500")]
    [InlineData("SELECT t.c.exist('@k') AS z FROM dbo.w AS w CROSS APPLY w.x.nodes('/a/b') AS t(c) WHERE ABS(w.x) = 1", null)]
    [InlineData("SELECT t.c.exist('b') AS z, ABS(w.x) AS y FROM dbo.w AS w CROSS APPLY w.x.nodes('/a/b') AS t(c)", "206, unless it finds another error first")]
    [InlineData("SELECT w.x.query('/a').value('(/a)[1]', 'int') AS z, ABS(w.x) AS y FROM dbo.w AS w", "206, unless it finds another error first")]
    [InlineData("SELECT w.x.value('/a', 'int') AS z, ABS(w.x) AS y FROM dbo.w AS w", "2389, unless it finds another error first")]
    [InlineData("SELECT ABS(w.x) AS y, w.x.value('/a/@k', 'int') AS z FROM dbo.w AS w", null)]
    [InlineData("SELECT ABS(w.x) AS y, w.x.value('/a[1]/@k', 'int') AS z FROM dbo.w AS w", "206")]
    [InlineData("CREATE TABLE #t (id int NULL); SELECT ABS(w.x) AS y, w.x.value('(/a)[1]', 'int') AS z FROM dbo.w AS w", null)]
    [InlineData("CREATE TABLE #t (id int NULL); SELECT ABS(w.x) AS y FROM dbo.w AS w", "206")]
    [InlineData("SELECT w.x.value('(/a)[1]', 'xml') AS z, ABS(w.x) AS y FROM dbo.w AS w", "9500, unless it finds another error first")]
    [InlineData("SELECT w.x.value('(/a)[1]', 'varchar(9000)') AS z, ABS(w.x) AS y FROM dbo.w AS w", "9500, unless it finds another error first")]
    [InlineData("SELECT w.x.query('(/a/@k)[1]') AS z, ABS(w.x) AS y FROM dbo.w AS w", "2396, unless it finds another error first")]
    [InlineData("SELECT w.x.VALUE('(/a)[1]', 'int') AS z, ABS(w.x) AS y FROM dbo.w AS w", null)]
    [InlineData("SELECT w.vm.value('(/a)[1]', 'int') AS z, ABS(w.x) AS y FROM dbo.w AS w", null)]
    [InlineData("SELECT x.value('(/a)[1]', 'int') AS z, ABS(x) AS y FROM dbo.w", null)]
    [InlineData("SELECT (x).value('(/a)[1]', 'int') AS z, ABS(x) AS y FROM dbo.w", "206")]
    [InlineData("SELECT (w.x).value('(/a)[1]', 'int') AS z, ABS(w.x) AS y FROM dbo.w AS w", "206")]
    [InlineData("SELECT k.x.value('(/a)[1]', 'int') AS z, ABS(k.x) AS y FROM (SELECT w.x FROM dbo.w AS w) AS k", null)]
    [InlineData("SELECT ABS(w.x) AS y FROM dbo.w AS w CROSS APPLY (SELECT w.x.value('(/a)[1]', 'int') AS z FROM dbo.item AS w) AS r", null)]
    [InlineData("WITH XMLNAMESPACES ('u' AS q) SELECT ABS(w.x) AS y, w.x.value('(/a)[1]', 'int') AS z FROM dbo.w AS w", null)]
    [InlineData("SELECT w.x.modify('delete /a') AS z FROM dbo.w AS w", null)]
    [InlineData("SELECT w.x.other() AS z FROM dbo.w AS w", null)]
    [InlineData("SELECT w.id.exist('/a') AS z FROM dbo.w AS w", null)]
    [InlineData("SELECT (w.id).exist('/a') AS z FROM dbo.w AS w", "258")]
    [InlineData("SELECT (w.x).modify('delete /a') AS z FROM dbo.w AS w", "8137")]
    [InlineData("SELECT (w.x).nodes('/a') AS z FROM dbo.w AS w", "227")]
    [InlineData("SELECT (w.x).other() AS z FROM dbo.w AS w", "227")]
    [InlineData("DECLARE @g geography; SELECT @g.STAsText() AS z", null)]
    [InlineData("DECLARE @h hierarchyid; SELECT (@h).GetLevel() AS z", null)]
    [InlineData("SELECT (w.x).value('/a') AS z FROM dbo.w AS w", "174")]
    [InlineData("SELECT (w.x).exist(DEFAULT) AS z FROM dbo.w AS w", null)]
    [InlineData("DECLARE @p nvarchar(9); SELECT (w.x).exist((@p)) AS z FROM dbo.w AS w", "8172")]
    [InlineData("SELECT (w.x).exist(DEFAULT, '/a') AS z FROM dbo.w AS w", null)]
    [InlineData("SELECT (w.x).exist('/a' COLLATE Latin1_General_BIN) AS z FROM dbo.w AS w", "8172")]
    [InlineData("SELECT (w.x).value('/a', 'int') AS z FROM dbo.w AS w GROUP BY w.id", "8120")]
    [InlineData("SELECT (w.x).value('/a', 'int') AS z, MAX(w.id) AS y FROM dbo.w AS w", "2389")]
    [InlineData("SELECT MAX(w.id) AS y, (w.x).value('/a', 'int') AS z FROM dbo.w AS w", "8120")]
    [InlineData("SELECT (w.x).exist(MAX(w.id), 1) AS z FROM dbo.w AS w", "8120")]
    [InlineData("SELECT CASE WHEN 1 = 0 THEN (w.x).value('/a', 'int') END AS z FROM dbo.w AS w GROUP BY w.id", null)]
    [InlineData("SELECT COALESCE('1', (w.x).query('/a[1]/@k')) AS z FROM dbo.w AS w HAVING 1 = 1", null)]
    [InlineData("SELECT MAX(w.id) AS y, IIF(1 = 0, w.x.value('/a', 'int'), 1) AS z FROM dbo.w AS w", null)]
    [InlineData("SELECT CASE WHEN 1 = 0 THEN w.x.query('/a').value('/b', 'int') END AS z FROM dbo.w AS w GROUP BY w.id", null)]
    [InlineData("SELECT CASE WHEN 1 = 0 THEN (SELECT MAX(k.x.value('/a', 'int')) FROM dbo.w AS k) END AS z FROM dbo.w AS w GROUP BY w.id", "2389, unless it finds another error first")]
    [InlineData("SELECT CASE WHEN 1 = 0 THEN (SELECT (w.x).value('/a', 'int')) END AS z FROM dbo.w AS w GROUP BY w.id", null)]
    [InlineData("SELECT CAST(q.n AS xml).value('/a', 'int') AS z FROM (SELECT w.id, NULL AS n FROM dbo.w AS w) AS q GROUP BY q.id", null)]
    [InlineData("SELECT IIF(1 = 0, (w.x).value('/a', 'int'), 1) AS z, MAX(w.id) AS y FROM dbo.w AS w", "2389")]
    [InlineData("SELECT CASE WHEN 1 = 0 THEN (w.x).value('/a', 'int') END AS z FROM dbo.w AS w", "2389")]
    [InlineData("SELECT CASE WHEN 1 = 0 THEN CAST(CAST(w.id AS varchar(9)) AS xml).value('/a', 'int') END AS z FROM dbo.w AS w GROUP BY w.id", "2389")]
    [InlineData("DECLARE @x xml; SELECT CASE WHEN 1 = 0 THEN @x.value('/a', 'int') END AS z FROM dbo.w AS w GROUP BY w.id", "2389")]
    [InlineData("DECLARE @x xml; SELECT 1 AS z FROM @x.nodes(@x + @x) AS q(c)", "8117")]
    [InlineData("DECLARE @x int; SELECT 1 AS z FROM @x.nodes('/a', 'b') AS q(c)", "174")]
    [InlineData("SELECT (w.x).exist(@undeclared) AS z FROM dbo.w AS w", "137")]
    [InlineData("SELECT (w.x).exist(CASE WHEN 1 = 1 THEN '/a' END) AS z FROM dbo.w AS w", null)]
    [InlineData("SELECT (w.x).value('/a', 'nonesuch') AS z FROM dbo.w AS w", null)]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w GROUP BY (SELECT (w.x).exist('/a'))", null)]
    [InlineData("DECLARE @x xml; PRINT @x.exist('/a'); PRINT 1 + @x", "2722")]
    [InlineData("DECLARE @x xml; PRINT @x.query('/a')", "2722, unless it finds another error first")]
    [InlineData("DECLARE @x xml; PRINT @x.value('/a', 'int')", "2389")]
    [InlineData("SELECT q.c.value('/a', 'int') AS z FROM dbo.w AS w CROSS APPLY w.x.nodes() AS q(c)", "174")]
    [InlineData("SELECT 1 AS z FROM dbo.w AS w CROSS APPLY w.id.nodes('/a') AS q(c)", "9506")]
    [InlineData("SELECT q.c AS z FROM dbo.w AS w CROSS APPLY w.id.nodes('/a') AS q(c)", "9506")]
    public void What_refuses_a_module_beside_an_xml_method_is_warned_of_where_the_call_is_surely_taken(string query, string? error)
    {
        var refusals = Refusals(InKind("procedure", "", query, "Latin1_General_100_CI_AS", 170, Typed).Outcome).Select(d => d.Message).ToList();

        if (error is null)
            Assert.Empty(refusals);
        else
            Assert.Contains($"(error {error}), so the procedure cannot be created", Assert.Single(refusals), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("SELECT w.x.value('(/a)[1]', 'int') AS z, 1 AS z FROM dbo.w AS w", true)]
    [InlineData("SELECT CAST(w.vm AS xml).value('(/a)[1]', 'int') AS z, 1 AS z FROM dbo.w AS w", false)]
    public void A_view_s_own_column_error_is_hedged_beside_a_method_that_may_be_a_function(string query, bool hedged)
    {
        var refusal = Assert.Single(Refusals(InKind("view", "", query, "Latin1_General_100_CI_AS", 170, Typed).Outcome)).Message;

        Assert.Contains("4506", refusal, StringComparison.Ordinal);
        Assert.Equal(hedged, refusal.Contains("unless it finds another error first", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("xml(dbo.sc)", false)]
    [InlineData("xml", true)]
    public void An_xml_method_of_a_variable_with_a_schema_collection_leaves_its_module_unsaid(string type, bool said)
    {
        const string Collection = "CREATE XML SCHEMA COLLECTION dbo.sc AS N'<xs:schema xmlns:xs=\"http://www.w3.org/2001/XMLSchema\"><xs:element name=\"a\" type=\"xs:int\"/></xs:schema>';";
        var outcome = InKind("procedure", "", $"DECLARE @v {type}; SELECT ABS(w.x) AS y, @v.value('/a[2]', 'int') AS z FROM dbo.w AS w", "Latin1_General_100_CI_AS", 170, Typed, [Collection]).Outcome;

        Assert.Equal(said ? 1 : 0, Refusals(outcome).Count);
    }

    [Theory]
    [InlineData("xml(dbo.sc)", false)]
    [InlineData("xml", true)]
    public void An_xml_method_of_a_column_with_a_schema_collection_leaves_its_module_unsaid(string type, bool said)
    {
        const string Collection = "CREATE XML SCHEMA COLLECTION dbo.sc AS N'<xs:schema xmlns:xs=\"http://www.w3.org/2001/XMLSchema\"><xs:element name=\"a\" type=\"xs:int\"/></xs:schema>';";
        var outcome = InKind("procedure", "", "SELECT ABS(y.d) AS z, y.x.value('/a[2]', 'int') AS v FROM dbo.y AS y", "Latin1_General_100_CI_AS", 170, $"CREATE TABLE dbo.y (d date NULL, x {type} NULL);", [Collection]).Outcome;

        Assert.Equal(said ? 1 : 0, Refusals(outcome).Count);
    }
}
