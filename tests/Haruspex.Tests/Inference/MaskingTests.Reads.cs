using System.Globalization;
using Haruspex.Cli;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.Tests.Sources;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

// What a view, a function or a computed column reads that isn't proven to be here, which may be a masked column (DefinitionReads). Observed in
// What_a_definition_reads_in_any_way_masks_what_it_returns and What_a_body_reads_in_another_database_masks_what_it_returns.
public partial class MaskingTests
{
    [Theory]

    // A CTE's name hides a table only where it is in scope.
    [InlineData("DECLARE @a int; WITH gone AS (SELECT 1 AS v) SELECT @a = v FROM gone; RETURN (SELECT MAX(secret) FROM gone);", true)]
    [InlineData("DECLARE @a int; WITH q AS (SELECT MAX(secret) AS v FROM gone), gone AS (SELECT 1 AS w) SELECT @a = q.v FROM q CROSS JOIN gone; RETURN @a;", true)]
    [InlineData("DECLARE @a int; WITH gone AS (SELECT 1 AS v) SELECT @a = v FROM gone; RETURN @a;", false)]
    [InlineData("DECLARE @a int; WITH gone AS (SELECT 1 AS v), q AS (SELECT v FROM gone) SELECT @a = v FROM q WHERE v IN (SELECT v FROM gone); RETURN @a;", false)]

    // A call is a method's only where a column in scope has a type with methods.
    [InlineData("RETURN mis.value(1);", true)]
    [InlineData("RETURN (SELECT mis.query(1));", true)]
    [InlineData("RETURN (SELECT MAX(mis.value('(/a)[1]', 'int')) FROM clinic.sheet);", true)]
    [InlineData("RETURN (SELECT MAX(doc.value('(/a)[1]', 'int')) FROM clinic.sheet CROSS JOIN (SELECT mis.value('a', 'b') AS v) AS d);", true)]
    [InlineData("RETURN (SELECT MAX(d.v) FROM clinic.sheet CROSS JOIN (SELECT doc.value('(/a)[1]', 'int') AS v) AS d);", true)]
    [InlineData("RETURN (SELECT MAX(doc.value('(/a)[1]', 'int')) FROM clinic.sheet);", false)]
    [InlineData("RETURN (SELECT MAX(s.doc.value('(/a)[1]', 'int')) FROM clinic.sheet AS s);", false)]
    [InlineData("RETURN (SELECT MAX(clinic.sheet.doc.value('(/a)[1]', 'int')) FROM clinic.sheet);", false)]
    [InlineData("RETURN (SELECT MAX(d.v) FROM clinic.sheet AS s CROSS APPLY (SELECT s.doc.value('(/a)[1]', 'int') AS v) AS d);", false)]
    [InlineData("RETURN (SELECT MAX(n.c.value('.', 'int')) FROM clinic.sheet AS s CROSS APPLY s.doc.nodes('/a') AS n(c));", false)]
    [InlineData("RETURN (SELECT MAX(c.value('.', 'int')) FROM clinic.sheet AS s CROSS APPLY doc.nodes('/a') AS n(c));", false)]
    [InlineData("RETURN (SELECT MAX(s.place.STDistance(place)) FROM clinic.sheet AS s);", false)]
    [InlineData("DECLARE @x xml = N'<a>1</a>'; RETURN (SELECT MAX(n.c.value('.', 'int')) FROM @x.nodes('/a') AS n(c));", false)]
    [InlineData("DECLARE @t TABLE (x xml, n int); RETURN (SELECT MAX(t.x.value('(/a)[1]', 'int') + t.n) FROM @t AS t);", false)]

    // Every other kind of source.
    [InlineData("RETURN (SELECT COUNT(*) FROM OPENROWSET(BULK 'a.txt', SINGLE_CLOB) AS o);", true)]
    [InlineData("RETURN (SELECT COUNT(*) FROM OPENQUERY(away, 'SELECT 1') AS o);", true)]
    [InlineData("RETURN (SELECT COUNT(*) FROM away.app.clinic.sheet AS o);", true)]
    [InlineData("RETURN (SELECT COUNT(*) FROM sys.objects AS o);", false)]
    [InlineData("RETURN (SELECT COUNT(*) FROM OPENJSON('[1]') AS j CROSS JOIN STRING_SPLIT('a,b', ',') AS p CROSS JOIN (VALUES (1)) AS v(a));", false)]
    [InlineData("RETURN (SELECT MAX(n) FROM sheet);", false)]

    // A computed column gives what its expression reads.
    [InlineData("RETURN (SELECT MAX(l.counted) FROM clinic.ledger AS l);", true)]
    [InlineData("RETURN (SELECT MAX(l.twice) FROM clinic.plain_ledger AS l);", false)]
    public void A_function_is_masked_unless_all_it_reads_is_known_to_hold_no_mask(string body, bool masked)
    {
        var doc = Procedure("SELECT JSON_OBJECT('x': LEN(CONCAT('a', clinic.read_all()))) AS v;", more:
        [
            ("rack.sql", Rack),
            ("sheet.sql", "CREATE TABLE clinic.sheet (id int NOT NULL PRIMARY KEY, n int NOT NULL, mis int NOT NULL, doc xml NOT NULL, place geography NOT NULL);"),
            ("reads.sql", "CREATE FUNCTION clinic.reads_rack (@i int) RETURNS int AS BEGIN RETURN (SELECT MAX(r.m) FROM clinic.rack AS r WHERE r.id = @i); END"),
            ("ledger.sql", "CREATE TABLE clinic.ledger (id int NOT NULL PRIMARY KEY, counted AS (clinic.reads_rack(id)));"),
            ("plain.sql", "CREATE TABLE clinic.plain_ledger (id int NOT NULL PRIMARY KEY, twice AS (id * 2));"),
            ("read_all.sql", $"CREATE FUNCTION clinic.read_all () RETURNS int AS BEGIN {body} END"),
        ]);

        Assert.Equal(masked, Field(doc, "v").Type is not IrJsonText { Content: not null });
    }

    [Theory]
    [InlineData("SELECT clinic.gone_function(1) AS a FROM clinic.lent", true)]
    [InlineData("SELECT clinic.value('a', 'b') AS a FROM clinic.lent", true)]
    [InlineData("SELECT clinic.gone_function(1) AS a FROM (SELECT l.clinic FROM clinic.lent AS l) AS d", true)]
    [InlineData("SELECT spec.value('a', 'b') AS a FROM clinic.lent", false)]
    [InlineData("SELECT c.value('.', 'int') AS a FROM clinic.lent CROSS APPLY spec.nodes('/a') AS n(c)", false)]
    public void A_column_whose_type_has_no_methods_does_not_hide_a_function(string query, bool masked)
    {
        var (select, from) = (query["SELECT ".Length..query.IndexOf(" AS a", StringComparison.Ordinal)], query[query.IndexOf("FROM", StringComparison.Ordinal)..]);
        var doc = Procedure($"SELECT JSON_OBJECT('x': clinic.seven({select})) AS v {from};", more:
            [("rack.sql", Rack), ("lent.sql", "CREATE TABLE clinic.lent (id int NOT NULL PRIMARY KEY, clinic int NOT NULL, spec xml NOT NULL);")]);

        Assert.Equal(masked, Field(doc, "v").Type is not IrJsonText { Content: not null });
    }

    [Theory]
    [InlineData("SELECT MAX(v) FROM held.dbo.shown", true)]
    [InlineData("SELECT held.dbo.counts(1)", true)]
    [InlineData("SELECT MAX(v) FROM held.dbo.rowset(1)", true)]

    // This database's function of the same name reads no mask.
    [InlineData("SELECT held.dbo.both(1)", true)]
    [InlineData("SELECT dbo.both(1)", false)]

    // A computed column there may call a function that reads a mask.
    [InlineData("SELECT MAX(counted) FROM held.dbo.ledger", true)]
    [InlineData("SELECT MAX(n) FROM held.dbo.other_name", true)]
    [InlineData("SELECT MAX(n) FROM held.dbo.lost", true)]
    [InlineData("SELECT MAX(m) FROM held.dbo.secret", true)]
    [InlineData("SELECT MAX(m) FROM held.dbo.[secret ]", true)]
    [InlineData("SELECT MAX(n) FROM held..plain", true)]
    [InlineData("SELECT MAX(v) FROM dbo.shown_here", true)]
    [InlineData("SELECT MAX(n) FROM dbo.lost_here", true)]
    [InlineData("SELECT MAX(m) FROM dbo.secret_here", true)]
    [InlineData("SELECT MAX(n) FROM dbo.plain_here", false)]
    [InlineData("SELECT MAX(n) FROM held.dbo.plain", false)]
    [InlineData("SELECT COUNT(*) FROM held.sys.objects", false)]
    public void Only_a_table_of_another_database_without_a_mask_is_known_to_hold_none(string query, bool masked)
    {
        using var dir = new TempDirectory();
        const string Sdk = """<Project Sdk="Microsoft.Build.Sql/2.3.0"><PropertyGroup><DSP>Microsoft.Data.Tools.Schema.Sql.Sql170DatabaseSchemaProvider</DSP></PropertyGroup>{0}</Project>""";
        dir.File("held/held.sqlproj", string.Format(CultureInfo.InvariantCulture, Sdk, ""));
        dir.File("held/all.sql", """
            CREATE TABLE dbo.plain (id int NOT NULL PRIMARY KEY, n int NOT NULL);
            GO
            CREATE TABLE dbo.secret (id int NOT NULL PRIMARY KEY, m int MASKED WITH (FUNCTION = 'default()') NOT NULL);
            GO
            CREATE VIEW dbo.shown AS SELECT m AS v FROM dbo.secret;
            GO
            CREATE FUNCTION dbo.counts (@x int) RETURNS int AS BEGIN RETURN (SELECT MAX(m) FROM dbo.secret); END
            GO
            CREATE FUNCTION dbo.rowset (@x int) RETURNS TABLE AS RETURN (SELECT m AS v FROM dbo.secret);
            GO
            CREATE SYNONYM dbo.other_name FOR dbo.secret;
            GO
            CREATE FUNCTION dbo.both (@x int) RETURNS int AS BEGIN RETURN (SELECT MAX(m) FROM dbo.secret); END
            GO
            CREATE TABLE dbo.ledger (id int NOT NULL PRIMARY KEY, counted AS (dbo.counts(id)));
            """);
        dir.File("here/all.sql", $"""
            CREATE SYNONYM dbo.shown_here FOR held.dbo.shown;
            GO
            CREATE SYNONYM dbo.lost_here FOR held.dbo.lost;
            GO
            CREATE SYNONYM dbo.secret_here FOR held.dbo.secret;
            GO
            CREATE SYNONYM dbo.plain_here FOR held.dbo.plain;
            GO
            CREATE FUNCTION dbo.both (@x int) RETURNS int AS BEGIN RETURN 7; END
            GO
            CREATE FUNCTION dbo.read_all () RETURNS int AS BEGIN RETURN ({query}); END
            GO
            CREATE PROCEDURE dbo.p AS SELECT JSON_OBJECT('x': LEN(CONCAT('a', dbo.read_all()))) AS v;
            """);
        var project = SqlProject.LoadProject(
            dir.File("here/here.sqlproj", string.Format(CultureInfo.InvariantCulture, Sdk, """<ItemGroup><ProjectReference Include="../held/held.sqlproj" DatabaseVariableLiteralValue="held" /></ItemGroup>""")), []);
        Assert.Empty(project.Diagnostics);
        var doc = project.Infer([new ObjectName("dbo", "p")]).Expected();

        Assert.Equal(masked, Field(doc, "v").Type is not IrJsonText { Content: not null });
    }

    [Fact]
    public void A_function_with_a_second_definition_may_read_a_mask()
    {
        // Which definition stands depends on the order the scripts run in, which the source doesn't give.
        Assert.False(IsKnown("clinic.rack"));
        Assert.True(IsKnown(null));

        static bool IsKnown(string? masked)
        {
            using var dir = new TempDirectory();
            dir.File("rack.sql", masked is null ? Rack.Replace("MASKED WITH (FUNCTION = 'default()')", "", StringComparison.Ordinal) : Rack);
            dir.File("a.sql", "CREATE FUNCTION clinic.twice () RETURNS int AS BEGIN RETURN 7; END");
            dir.File("b.sql", "ALTER FUNCTION clinic.twice () RETURNS int AS BEGIN RETURN (SELECT MAX(r.m) FROM clinic.rack AS r); END");
            dir.File("p.sql", "CREATE PROCEDURE clinic.p AS SELECT JSON_OBJECT('x': LEN(CONCAT('a', clinic.twice()))) AS v;");
            var doc = SqlProject.Load(dir.Path).Infer([new ObjectName("clinic", "p")]).Expected();
            return Field(doc, "v").Type is IrJsonText { Content: not null };
        }
    }

    [Theory]
    [InlineData("MASKED WITH (FUNCTION = 'default()')", true)]
    [InlineData("", false)]
    public void A_table_only_the_collation_finds_masks_what_reads_it(string mask, bool masked)
    {
        var doc = InferProcedure.InferUnder("Latin1_General_100_CI_AI", "dbo.p",
            ("t.sql", $"CREATE TABLE dbo.[été] (id int NOT NULL PRIMARY KEY, m int {mask} NOT NULL);"),
            ("other.sql", "CREATE TABLE dbo.other (id int NOT NULL PRIMARY KEY, m int MASKED WITH (FUNCTION = 'default()') NOT NULL);"),
            ("f.sql", "CREATE FUNCTION dbo.read_all () RETURNS int AS BEGIN RETURN (SELECT MAX(m) FROM ete); END"),
            ("p.sql", "CREATE PROCEDURE dbo.p AS SELECT JSON_OBJECT('x': LEN(CONCAT('a', dbo.read_all()))) AS v;"));

        Assert.Equal(masked, Field(doc, "v").Type is not IrJsonText { Content: not null });
    }

    [Theory]
    [InlineData("LEN(CONCAT('a', v.v))", "dbo.kept_secret AS v")]
    [InlineData("LEN(CONCAT('a', dbo.reads_it()))", "dbo.t AS t")]
    public void A_view_whose_text_is_not_known_may_read_a_mask(string expression, string from)
    {
        using var dir = new TempDirectory();
        const string Column = """<Element Type="SqlSimpleColumn" Name="[dbo].[t].[{0}]"><Property Name="IsNullable" Value="False" />{1}<Relationship Name="TypeSpecifier"><Entry><Element Type="SqlTypeSpecifier"><Relationship Name="Type"><Entry><References ExternalSource="BuiltIns" Name="[int]" /></Entry></Relationship></Element></Entry></Relationship></Element>""";
        string Table(string mask) =>
            $"""<Element Type="SqlTable" Name="[dbo].[t]"><Relationship Name="Columns"><Entry>{string.Format(CultureInfo.InvariantCulture, Column, "id", "")}</Entry><Entry>{string.Format(CultureInfo.InvariantCulture, Column, "m", mask)}</Entry></Relationship></Element>""";
        const string View = """<Element Type="SqlView" Name="[dbo].[kept_secret]"><Property Name="IsAnsiNullsOn" Value="True" /><Property Name="IsEncrypted" Value="True" /><Relationship Name="Columns"><Entry><Element Type="SqlComputedColumn" Name="[dbo].[kept_secret].[v]" /></Entry></Relationship></Element>""";

        Assert.False(IsKnown("""<Property Name="MaskingFunction" Value="default()" />"""));
        Assert.True(IsKnown(""));

        bool IsKnown(string mask)
        {
            var path = Path.Combine(dir.Path, mask.Length == 0 ? "plain.dacpac" : "masked.dacpac");
            TestPackage.Write(path, Table(mask) + View + TestPackage.ScalarFunction("dbo", "reads_it", "BEGIN RETURN (SELECT MAX(v.v) FROM dbo.kept_secret AS v); END")
                + TestPackage.Procedure("dbo", "p", $"SELECT JSON_OBJECT('x': {expression}) AS v FROM {from};"));
            var doc = SqlProject.LoadPackage(path, []).Infer([new ObjectName("dbo", "p")]).Expected();
            return Field(doc, "v").Type is IrJsonText { Content: not null };
        }
    }
}
