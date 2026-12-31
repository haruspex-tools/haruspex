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

    // Where case tells names apart, MIS is a schema's name beside the column mis.
    [InlineData("Latin1_General_100_CS_AS", "RETURN (SELECT MAX(MIS.value('(/a)[1]', 'int')) FROM dbo.sheet);", true)]
    [InlineData("Latin1_General_100_CS_AS", "RETURN (SELECT MAX(mis.value('(/a)[1]', 'int')) FROM dbo.sheet);", false)]
    [InlineData("Latin1_General_100_CI_AS", "RETURN (SELECT MAX(MIS.value('(/a)[1]', 'int')) FROM dbo.sheet);", false)]
    [InlineData(null, "RETURN (SELECT MAX(MIS.value('(/a)[1]', 'int')) FROM dbo.sheet);", true)]
    [InlineData("Latin1_General_100_CS_AS", "RETURN (SELECT MAX(C.value('.', 'int')) FROM dbo.sheet AS s CROSS APPLY s.mis.nodes('/a') AS n(c));", true)]
    [InlineData("Latin1_General_100_CI_AI", "RETURN (SELECT MAX(ete.value('(/a)[1]', 'int')) FROM dbo.sheet);", false)]
    [InlineData("Latin1_General_100_CS_AS", "DECLARE @t TABLE (mis xml); RETURN (SELECT MAX(MIS.value('(/a)[1]', 'int')) FROM @t);", true)]

    // S isn't the alias s, so the call is of another database's function.
    [InlineData("Latin1_General_100_CS_AS", "RETURN (SELECT MAX(s.mis.value('(/a)[1]', 'int')) FROM dbo.sheet AS s);", false)]
    [InlineData("Latin1_General_100_CS_AS", "RETURN (SELECT MAX(S.mis.value('(/a)[1]', 'int')) FROM dbo.sheet AS s);", true)]
    [InlineData(null, "RETURN (SELECT MAX(S.mis.value('(/a)[1]', 'int')) FROM dbo.sheet AS s);", true)]

    // A table without an alias is known by its name, or by its schema and name.
    [InlineData("Latin1_General_100_CS_AS", "RETURN (SELECT MAX(Sheet.mis.value('(/a)[1]', 'int')) FROM dbo.sheet);", true)]
    [InlineData(null, "RETURN (SELECT MAX(Sheet.mis.value('(/a)[1]', 'int')) FROM dbo.sheet);", true)]
    [InlineData("Latin1_General_100_CI_AS", "RETURN (SELECT MAX(Sheet.mis.value('(/a)[1]', 'int')) FROM dbo.sheet);", false)]
    [InlineData(null, "RETURN (SELECT MAX(DBO.sheet.mis.value('(/a)[1]', 'int')) FROM dbo.sheet);", true)]

    // The server's collation, which isn't known, compares a table variable's columns.
    [InlineData("Latin1_General_100_CI_AS", "DECLARE @t TABLE (mis xml); RETURN (SELECT MAX(MIS.value('(/a)[1]', 'int')) FROM @t);", true)]

    // The column of a variable's nodes() is xml, which has value() and not Value().
    [InlineData("Latin1_General_100_CI_AS", "DECLARE @x xml; RETURN (SELECT MAX(c.value('.', 'int')) FROM @x.nodes('/a') AS n(c));", false)]
    [InlineData("Latin1_General_100_CI_AS", "DECLARE @x xml; RETURN (SELECT MAX(c.Value('.', 'int')) FROM @x.nodes('/a') AS n(c));", true)]

    // A table variable's column has the method only where it is xml.
    [InlineData("Latin1_General_100_CI_AS", "DECLARE @t TABLE (mis xml); RETURN (SELECT MAX(mis.value('(/a)[1]', 'int')) FROM @t);", false)]
    [InlineData("Latin1_General_100_CI_AS", "DECLARE @t TABLE (mis int); RETURN (SELECT MAX(mis.value('(/a)[1]', 'int')) FROM @t);", true)]

    // SYS and Information_Schema may be the project's own schemas, and the function one the source lacks.
    [InlineData("Latin1_General_100_CS_AS", "RETURN SYS.f();", true)]
    [InlineData("Latin1_General_100_CS_AS", "RETURN Information_Schema.f();", true)]
    [InlineData(null, "RETURN SYS.f();", true)]
    [InlineData("Latin1_General_100_CS_AS", "RETURN sys.f();", false)]
    [InlineData("Latin1_General_100_CI_AS", "RETURN SYS.f();", false)]

    // Two objects whose names differ only in case, in two schemas.
    [InlineData("Latin1_General_100_CS_AS", "RETURN (SELECT MAX(m) FROM two.rack);", true)]
    [InlineData("Latin1_General_100_CS_AS", "RETURN (SELECT MAX(id) FROM two.shelf);", false)]
    [InlineData("Latin1_General_100_CS_AS", "RETURN (SELECT two.reads(1));", true)]
    public void What_a_body_reads_is_told_by_its_collation(string? collation, string body, bool masked)
    {
        const string Mask = "m int MASKED WITH (FUNCTION = 'default()') NOT NULL";
        var doc = InferProcedure.InferUnder(collation, "dbo.p",
            ("one.sql", $"CREATE SCHEMA one;\nGO\nCREATE TABLE one.Rack (id int NOT NULL PRIMARY KEY, {Mask});\nGO\nCREATE TABLE one.Shelf (id int NOT NULL PRIMARY KEY);\nGO\nCREATE FUNCTION one.Reads (@x int) RETURNS int AS BEGIN RETURN (SELECT MAX(m) FROM one.Rack); END"),
            ("two.sql", $"CREATE SCHEMA two;\nGO\nCREATE TABLE two.rack (id int NOT NULL PRIMARY KEY, {Mask});\nGO\nCREATE TABLE two.shelf (id int NOT NULL PRIMARY KEY);\nGO\nCREATE FUNCTION two.reads (@x int) RETURNS int AS BEGIN RETURN (SELECT MAX(m) FROM two.rack); END"),
            ("sheet.sql", "CREATE TABLE dbo.sheet (id int NOT NULL PRIMARY KEY, mis xml NOT NULL, [été] xml NOT NULL);"),
            ("f.sql", $"CREATE FUNCTION dbo.read_all () RETURNS int AS BEGIN {body} END"),
            ("p.sql", "CREATE PROCEDURE dbo.p AS SELECT JSON_OBJECT('x': LEN(CONCAT('a', dbo.read_all()))) AS v;"));

        Assert.Equal(masked, Field(doc, "v").Type is not IrJsonText { Content: not null });
    }

    [Theory]
    [InlineData("Latin1_General_100_CS_AS", "MIS", "dbo.sheet", true)]
    [InlineData("Latin1_General_100_CS_AS", "mis", "dbo.sheet", false)]
    [InlineData("Latin1_General_100_CI_AS", "MIS", "dbo.sheet", false)]
    [InlineData(null, "MIS", "dbo.sheet", true)]
    [InlineData("Latin1_General_100_CS_AS", "C", "dbo.sheet AS s CROSS APPLY s.mis.nodes('/a') AS n(c)", true)]
    [InlineData("Latin1_General_100_CS_AS", "c", "dbo.sheet AS s CROSS APPLY s.mis.nodes('/a') AS n(c)", false)]
    [InlineData(null, "C", "dbo.sheet AS s CROSS APPLY s.mis.nodes('/a') AS n(c)", true)]
    public void A_call_named_as_a_columns_method_in_another_case_may_be_a_functions(string? collation, string column, string source, bool masked)
    {
        var doc = InferProcedure.InferUnder(collation, "dbo.p",
            ("rack.sql", "CREATE TABLE dbo.rack (id int NOT NULL PRIMARY KEY, m int MASKED WITH (FUNCTION = 'default()') NOT NULL);"),
            ("sheet.sql", "CREATE TABLE dbo.sheet (id int NOT NULL PRIMARY KEY, mis xml NOT NULL);"),
            ("p.sql", $"CREATE PROCEDURE dbo.p AS SELECT JSON_OBJECT('x': LEN(CONCAT('a', {column}.value('(/a)[1]', 'int')))) AS v FROM {source};"));

        Assert.Equal(masked, Field(doc, "v").Type is not IrJsonText { Content: not null });
    }

    /// <summary>
    /// A call in three parts is a method's only where the name before the column is surely a source's, as well as the column's: <c>S.mis.value()</c> beside the source <c>s</c> may call a
    /// function of the database <c>S</c>. <c>nodes()</c> without a column list is a function's.
    /// </summary>
    [Theory]
    [InlineData("S.mis.value('(/a)[1]', 'int')", "dbo.sheet AS s", true)]
    [InlineData("SHEET.mis.value('(/a)[1]', 'int')", "dbo.sheet", true)]
    [InlineData("S.mis.value('(/a)[1]', 'int')", "(SELECT mis FROM dbo.sheet) AS s", true)]
    [InlineData("S.mis.value('(/a)[1]', 'int')", "(SELECT * FROM dbo.gone) AS s", true)]
    [InlineData("S.c.value('.', 'int')", "dbo.sheet CROSS APPLY mis.nodes('/a') AS s(c)", true)]
    [InlineData("S.mis.value('(/a)[1]', 'int')", "dbo.sheet AS s CROSS JOIN dbo.sheet AS [ś]", true)]
    [InlineData("(SELECT TOP (1) S.mis.value('(/a)[1]', 'int') FROM dbo.sheet AS t)", "dbo.sheet AS s", true)]
    [InlineData("n.m", "dbo.sheet AS s CROSS APPLY S.mis.nodes('/a') AS n", true)]
    [InlineData("n.m", "dbo.sheet AS s CROSS APPLY s.mis.nodes('/a') AS n", true)]
    [InlineData("s.mis.value('(/a)[1]', 'int')", "dbo.sheet AS s", false)]
    [InlineData("sheet.mis.value('(/a)[1]', 'int')", "dbo.sheet", false)]
    [InlineData("s.c.value('.', 'int')", "dbo.sheet CROSS APPLY mis.nodes('/a') AS s(c)", false)]
    [InlineData("n.c.value('.', 'int')", "dbo.sheet AS s CROSS APPLY s.mis.nodes('/a') AS n(c)", false)]
    [InlineData("n.c.value('.', 'int')", "dbo.sheet AS s CROSS APPLY mis.nodes('/a') AS n(c)", false)]
    public void A_call_named_as_a_method_of_a_source_in_another_case_may_be_a_functions(string call, string source, bool masked)
    {
        // With no collation, and with one that tells case apart and nothing said of the catalog's, whether S is s isn't settled.
        Assert.All(((string?, string?)[])[(null, null), (null, CatalogCollations.DatabaseDefault), ("Latin1_General_100_CS_AS", null), ("Latin1_General_100_CS_AS", CatalogCollations.DatabaseDefault)], settings =>
        {
            var doc = InferProcedure.InferUnder(settings.Item1, settings.Item2, "dbo.p",
                ("rack.sql", "CREATE TABLE dbo.rack (id int NOT NULL PRIMARY KEY, m int MASKED WITH (FUNCTION = 'default()') NOT NULL);"),
                ("sheet.sql", "CREATE TABLE dbo.sheet (id int NOT NULL PRIMARY KEY, mis xml NOT NULL);"),
                ("p.sql", $"CREATE PROCEDURE dbo.p AS SELECT JSON_OBJECT('x': LEN(CONCAT('a', {call}))) AS v FROM {source};"));

            Assert.Equal(masked, Field(doc, "v").Type is not IrJsonText { Content: not null });
        });
    }

    // Both collations a catalog may have ignore case here, so S is s.
    [Theory]
    [InlineData(null)]
    [InlineData(CatalogCollations.DatabaseDefault)]
    public void A_call_named_as_a_method_of_a_source_in_another_case_is_a_methods_where_case_is_ignored(string? catalog)
    {
        var doc = InferProcedure.InferUnder("Latin1_General_100_CI_AS", catalog, "dbo.p",
            ("rack.sql", "CREATE TABLE dbo.rack (id int NOT NULL PRIMARY KEY, m int MASKED WITH (FUNCTION = 'default()') NOT NULL);"),
            ("sheet.sql", "CREATE TABLE dbo.sheet (id int NOT NULL PRIMARY KEY, mis xml NOT NULL);"),
            ("p.sql", "CREATE PROCEDURE dbo.p AS SELECT JSON_OBJECT('x': LEN(CONCAT('a', S.mis.value('(/a)[1]', 'int')))) AS v FROM dbo.sheet AS s;"));

        Assert.True(Field(doc, "v").Type is IrJsonText { Content: not null });
    }

    /// <summary>
    /// A call in three parts is a function's of the database that has the source's name where the column's type has no methods, whatever the source: only a column known to be of
    /// a type that has them makes it a method's. Observed: <c>A_column_whose_type_has_no_methods_does_not_hide_a_function_of_another_database</c>.
    /// </summary>
    [Theory]
    [InlineData("FROM (SELECT {0} AS mis FROM dbo.sheet) AS s", "n", "doc")]
    [InlineData("FROM (SELECT {0} AS mis FROM dbo.sheet) AS s", "n", "place")]
    [InlineData("FROM (SELECT {0} AS mis FROM dbo.sheet) AS s", "n", "node")]
    [InlineData("FROM (SELECT {0} AS mis FROM dbo.sheet) AS s", "own", null)]
    [InlineData("FROM (SELECT mis FROM (SELECT {0} AS mis FROM dbo.sheet) AS i) AS s", "n", "place")]
    [InlineData("FROM (SELECT {0} AS mis) AS s", "1", "CAST('<a>1</a>' AS xml)")]
    [InlineData("FROM (SELECT {0} AS mis FROM dbo.sheet) AS s", "CAST(node AS nvarchar(50))", "node")]
    [InlineData("FROM (SELECT {0} AS mis FROM dbo.sheet) AS s", "CAST(place AS varbinary(max))", "place")]
    [InlineData("FROM (SELECT {0} AS mis FROM dbo.sheet) AS s", "TRY_CONVERT(varchar(50), node)", "node")]
    [InlineData("FROM (SELECT {0} AS mis FROM dbo.sheet) AS s", "DATALENGTH(place)", "place")]
    [InlineData("FROM (SELECT {0} AS mis FROM dbo.sheet UNION ALL SELECT {0} FROM dbo.sheet) AS s", "n", "doc")]
    [InlineData("FROM dbo.sheet AS o CROSS APPLY (SELECT o.{0} AS mis) AS s", "n", "doc")]
    [InlineData("FROM (VALUES ({0})) AS s(mis)", "1", "CAST('<a>1</a>' AS xml)")]
    [InlineData("FROM dbo.shows_{0} AS s", "n", "doc")]
    [InlineData("FROM dbo.shows_{0} AS s", "n", "place")]
    [InlineData("FROM dbo.gives_{0}() AS s", "n", "doc")]
    [InlineData("FROM dbo.fills_{0}() AS s", "n", "doc")]
    [InlineData("FROM @{0} AS s", "n", "doc")]
    [InlineData("FROM #{0} AS s", "n", "doc")]

    // Its type isn't kept there, which only claims less.
    [InlineData("FROM #{0} AS s", "place", null)]
    [InlineData("FROM (SELECT {0} AS mis) AS s", "CAST('POINT(1 2)' AS geography)", null)]
    [InlineData("FROM OPENJSON(N'{{}}') WITH (mis {0} '$.mis') AS s", "int", null)]
    [InlineData("FROM c AS s", "n", "doc")]
    [InlineData("FROM dbo.sheet AS s CROSS APPLY (SELECT 1 AS one) AS o", "n", null)]
    public void A_call_named_as_a_method_is_one_only_where_the_column_s_type_has_methods(string from, string without, string? with)
    {
        Assert.False(IsJson(without));
        if (with is not null)
            Assert.True(IsJson(with));

        bool IsJson(string column)
        {
            string In(string sql) => string.Format(CultureInfo.InvariantCulture, sql, column);
            var doc = InferProcedure.InferUnder("Latin1_General_100_CI_AS", "dbo.p",
                ("rack.sql", "CREATE TABLE dbo.rack (id int NOT NULL PRIMARY KEY, m int MASKED WITH (FUNCTION = 'default()') NOT NULL);"),
                ("own.sql", "CREATE TYPE dbo.own EXTERNAL NAME parts.Own;"),
                ("sheet.sql", "CREATE TABLE dbo.sheet (id int NOT NULL PRIMARY KEY, n int NOT NULL, mis int NOT NULL, doc xml NOT NULL, place geography NOT NULL, node hierarchyid NOT NULL, own dbo.own NOT NULL);"),
                ("views.sql", string.Join("\nGO\n", ((string[])["n", "doc", "place"]).Select(c => $"CREATE VIEW dbo.shows_{c} AS SELECT {c} AS mis FROM dbo.sheet;"))),
                ("rows.sql", string.Join("\nGO\n", ((string[])["n int", "doc xml"]).Select(c => (Name: c.Split(' ')[0], Type: c.Split(' ')[1])).Select(c =>
                    $"CREATE FUNCTION dbo.gives_{c.Name} () RETURNS TABLE AS RETURN (SELECT {c.Name} AS mis FROM dbo.sheet);\nGO\n"
                    + $"CREATE FUNCTION dbo.fills_{c.Name} () RETURNS @r TABLE (mis {c.Type} NOT NULL) AS BEGIN INSERT @r SELECT {c.Name} FROM dbo.sheet; RETURN; END"))),
                ("p.sql", $"""
                    CREATE PROCEDURE dbo.p AS
                    BEGIN
                        DECLARE @n TABLE (mis int NOT NULL);
                        DECLARE @doc TABLE (mis xml NOT NULL);
                        CREATE TABLE #n (mis int NOT NULL);
                        CREATE TABLE #doc (mis xml NOT NULL);
                        CREATE TABLE #place (mis geography NOT NULL);
                        {(from.Contains("FROM c ", StringComparison.Ordinal) ? In("WITH c AS (SELECT {0} AS mis FROM dbo.sheet)") : "")}
                        SELECT JSON_OBJECT('x': LEN(CONCAT('a', s.mis.{(column.Contains("place", StringComparison.Ordinal) ? "STAsText()" : column.Contains("node", StringComparison.Ordinal) ? "ToString()" : "value('(/a)[1]', 'int')")}))) AS v {In(from)};
                    END
                    """));
            return Field(doc, "v").Type is IrJsonText { Content: not null };
        }
    }

    /// <summary>
    /// The type must have that very method, or the call is a function's: of its exact name, and for a system CLR type of as many arguments. What methods a project's own type has isn't
    /// known. Observed: <c>A_method_hides_a_function_only_by_its_exact_name_and_arguments</c>.
    /// </summary>
    [Theory]
    [InlineData("doc.value('(/a)[1]', 'int')", false)]
    [InlineData("doc.exist('/a')", false)]
    [InlineData("doc.query('/a')", false)]
    [InlineData("doc.Value('(/a)[1]', 'int')", true)]
    [InlineData("doc.nodes('/a')", true)]
    [InlineData("doc.modify('delete /a')", true)]
    [InlineData("doc.ToString()", true)]
    [InlineData("place.STAsText()", false)]
    [InlineData("place.STDistance(place)", false)]
    [InlineData("place.STAsText(1)", true)]
    [InlineData("place.StAsText()", true)]
    [InlineData("place.Lat()", true)]
    [InlineData("place.GetLevel()", true)]
    [InlineData("place.value('(/a)[1]', 'int')", true)]
    [InlineData("shape.STCentroid()", false)]
    [InlineData("place.STCentroid()", true)]
    [InlineData("node.GetLevel()", false)]
    [InlineData("node.STAsText()", true)]
    [InlineData("own.ToString()", true)]

    // Types that aren't modelled in full, or at all, and have no methods.
    [InlineData("[any].ToString()", true)]
    [InlineData("[any].STAsText()", true)]
    [InlineData("kept.ToString()", true)]
    [InlineData("kept.value('(/a)[1]', 'int')", true)]
    [InlineData("near.ToString()", true)]
    [InlineData("n.ToString()", true)]
    public void A_call_named_as_a_method_is_one_only_where_the_type_has_that_very_method(string call, bool masked)
    {
        var body = $"CREATE FUNCTION dbo.reads () RETURNS int AS BEGIN RETURN (SELECT MAX(LEN(CONCAT('a', {Text(call)}))) FROM dbo.sheet); END";
        Assert.All(
            (string[])[$"{call}|dbo.sheet", $"sheet.{call}|dbo.sheet", $"{call}|(SELECT * FROM dbo.sheet) AS s", $"s.{call}|(SELECT * FROM dbo.sheet) AS s", "dbo.reads()|dbo.sheet"],
            read => Assert.Equal(masked, IsUnknown(read.Split('|')[0], read.Split('|')[1])));

        bool IsUnknown(string value, string from) => Field(InferProcedure.InferUnder("Latin1_General_100_CI_AS", "dbo.p",
            ("rack.sql", "CREATE TABLE dbo.rack (id int NOT NULL PRIMARY KEY, m int MASKED WITH (FUNCTION = 'default()') NOT NULL);"),
            ("own.sql", "CREATE TYPE dbo.own EXTERNAL NAME parts.Own;"),
            ("sheet.sql", "CREATE TABLE dbo.sheet (id int NOT NULL PRIMARY KEY, n int NOT NULL, doc xml NOT NULL, place geography NOT NULL, shape geometry NOT NULL, node hierarchyid NOT NULL, own dbo.own NOT NULL, [any] sql_variant NOT NULL, kept json NOT NULL, near vector(3) NOT NULL);"),
            ("reads.sql", body),
            ("p.sql", $"CREATE PROCEDURE dbo.p AS SELECT JSON_OBJECT('x': LEN(CONCAT('a', {Text(value)}))) AS v FROM {from};")), "v").Type is not IrJsonText { Content: not null };

        // CONCAT takes no xml, which is what query() gives (257).
        static string Text(string value) => value.Contains(".query(", StringComparison.Ordinal) ? $"CAST({value} AS nvarchar(40))" : value;
    }

    [Theory]
    [InlineData("n.c.value('.', 'int')", false)]
    [InlineData("n.c.Value('.', 'int')", true)]
    [InlineData("c.ToString()", true)]
    public void A_call_named_as_a_method_of_nodes_column_is_one_only_where_xml_has_it(string call, bool masked)
    {
        const string From = "FROM dbo.sheet AS s CROSS APPLY s.doc.nodes('/a') AS n(c)";
        Assert.All((string[])[$"SELECT JSON_OBJECT('x': LEN(CONCAT('a', {call}))) AS v {From}", "SELECT JSON_OBJECT('x': LEN(CONCAT('a', dbo.reads()))) AS v"], query =>
        {
            var doc = InferProcedure.InferUnder("Latin1_General_100_CI_AS", "dbo.p",
                ("rack.sql", "CREATE TABLE dbo.rack (id int NOT NULL PRIMARY KEY, m int MASKED WITH (FUNCTION = 'default()') NOT NULL);"),
                ("sheet.sql", "CREATE TABLE dbo.sheet (id int NOT NULL PRIMARY KEY, doc xml NOT NULL);"),
                ("reads.sql", $"CREATE FUNCTION dbo.reads () RETURNS int AS BEGIN RETURN (SELECT MAX(LEN(CONCAT('a', {call}))) {From}); END"),
                ("p.sql", $"CREATE PROCEDURE dbo.p AS {query};"));
            Assert.Equal(masked, Field(doc, "v").Type is not IrJsonText { Content: not null });
        });
    }

    // Each gives a column that is never of a type with methods.
    [Theory]
    [InlineData("OPENJSON(N'{}')")]
    [InlineData("STRING_SPLIT('a,b', ',')")]
    [InlineData("GENERATE_SERIES(1, 2)")]
    public void A_call_named_as_a_method_of_a_rowset_s_value_may_be_a_functions(string rowset)
    {
        var doc = InferProcedure.InferUnder("Latin1_General_100_CI_AS", "dbo.p",
            ("rack.sql", "CREATE TABLE dbo.rack (id int NOT NULL PRIMARY KEY, m int MASKED WITH (FUNCTION = 'default()') NOT NULL);"),
            ("p.sql", $"CREATE PROCEDURE dbo.p AS SELECT JSON_OBJECT('x': LEN(CONCAT('a', s.value.value('(/a)[1]', 'int')))) AS v FROM {rowset} AS s;"));

        Assert.True(Field(doc, "v").Type is not IrJsonText { Content: not null });
    }

    // The columns of a temporary table and a table variable are named by the server's collation, which nothing in the source tells.
    [Theory]
    [InlineData("t.MIS", "@t", true)]
    [InlineData("t.MIS", "#t", true)]
    [InlineData("t.mis", "@t", false)]
    [InlineData("t.mis", "#t", false)]
    public void A_call_named_as_a_method_of_a_temporary_column_in_another_case_may_be_a_functions(string column, string source, bool masked)
    {
        var doc = InferProcedure.InferUnder("Latin1_General_100_CI_AS", "dbo.p",
            ("rack.sql", "CREATE TABLE dbo.rack (id int NOT NULL PRIMARY KEY, m int MASKED WITH (FUNCTION = 'default()') NOT NULL);"),
            ("p.sql", $"CREATE PROCEDURE dbo.p AS BEGIN DECLARE @t TABLE (mis xml NOT NULL); CREATE TABLE #t (mis xml NOT NULL); SELECT JSON_OBJECT('x': LEN(CONCAT('a', {column}.value('(/a)[1]', 'int')))) AS v FROM {source} AS t; END"));

        Assert.Equal(masked, Field(doc, "v").Type is not IrJsonText { Content: not null });
    }

    [Theory]

    // Where case tells names apart, these are schemas a project may make, and the views may be ones the source lacks.
    [InlineData("Latin1_General_100_CS_AS", "Information_Schema.TABLES", "TABLE_NAME", true)]
    [InlineData("Latin1_General_100_CS_AS", "SYS.objects", "name", true)]
    [InlineData("Latin1_General_100_CS_AS", "SYS.fn_my_permissions(NULL, 'DATABASE')", "permission_name", true)]
    [InlineData(null, "SYS.objects", "name", true)]
    [InlineData(null, "SYS.fn_my_permissions(NULL, 'DATABASE')", "permission_name", true)]
    [InlineData(null, "sys.fn_my_permissions(NULL, 'DATABASE')", "permission_name", false)]
    [InlineData(null, "sys.objects", "name", false)]
    [InlineData("Latin1_General_100_CS_AS", "INFORMATION_SCHEMA.TABLES", "TABLE_NAME", false)]
    [InlineData("Latin1_General_100_CS_AS", "sys.fn_my_permissions(NULL, 'DATABASE')", "permission_name", false)]
    [InlineData("Latin1_General_100_CI_AS", "information_schema.tables", "table_name", false)]

    // Another server's database isn't read, so its schema isn't known to be the system's.
    [InlineData("Latin1_General_100_CI_AS", "linked.held.sys.objects", "name", true)]
    public void A_schema_named_as_the_systems_in_another_case_may_be_the_projects_own(string? collation, string source, string column, bool masked)
    {
        Assert.All(["dbo.p1", "dbo.p2"], p => Assert.Equal(masked, Field(Read(p), "v").Type is not IrJsonText { Content: not null }));

        IrDocument Read(string procedure) => InferProcedure.InferUnder(collation, procedure,
            ("rack.sql", "CREATE TABLE dbo.rack (id int NOT NULL PRIMARY KEY, m int MASKED WITH (FUNCTION = 'default()') NOT NULL);"),
            ("f.sql", $"CREATE FUNCTION dbo.read_all () RETURNS int AS BEGIN RETURN (SELECT COUNT(*) FROM {source} AS s); END"),
            ("p1.sql", "CREATE PROCEDURE dbo.p1 AS SELECT JSON_OBJECT('x': LEN(CONCAT('a', dbo.read_all()))) AS v;"),
            ("p2.sql", $"CREATE PROCEDURE dbo.p2 AS SELECT JSON_OBJECT('x': LEN(CONCAT('a', s.{column}))) AS v FROM {source} AS s;"));
    }

    [Theory]
    [InlineData("SYS", "own")]
    [InlineData("sys", "permission_name")]
    public void A_projects_function_named_as_the_systems_in_another_case_is_read(string schema, string column)
    {
        var doc = InferProcedure.InferUnder("Latin1_General_100_CS_AS", "dbo.p",
            ("f.sql", "CREATE SCHEMA SYS;\nGO\nCREATE FUNCTION SYS.fn_my_permissions (@a int, @b int) RETURNS TABLE AS RETURN (SELECT 1 AS own);"),
            ("p.sql", $"CREATE PROCEDURE dbo.p AS SELECT f.{column} AS v FROM {schema}.fn_my_permissions(NULL, NULL) AS f;"));

        Assert.IsNotType<IrUnknownType>(Field(doc, "v").Type);
    }

    // This database ignores case. The database it refers to doesn't, so it may have a schema SYS of its own; away isn't in the source.
    [Theory]
    [InlineData("Latin1_General_100_CS_AS", "held.SYS.objects", "name", true)]
    [InlineData("Latin1_General_100_CS_AS", "held.Information_Schema.TABLES", "TABLE_NAME", true)]
    [InlineData("Latin1_General_100_CS_AS", "held.sys.objects", "name", false)]
    [InlineData("Latin1_General_100_CI_AS", "held.SYS.objects", "name", false)]
    [InlineData("Latin1_General_100_CS_AS", "away.SYS.objects", "name", true)]
    [InlineData("Latin1_General_100_CS_AS", "away.sys.objects", "name", false)]
    public void Another_databases_schema_is_told_from_the_systems_by_its_own_collation(string collation, string source, string column, bool masked)
    {
        using var dir = new TempDirectory();
        static string Sdk(string of, string items) =>
            $"""<Project Sdk="Microsoft.Build.Sql/2.3.0"><PropertyGroup><DefaultCollation>{of}</DefaultCollation><DSP>Microsoft.Data.Tools.Schema.Sql.Sql170DatabaseSchemaProvider</DSP></PropertyGroup>{items}</Project>""";
        dir.File("held/held.sqlproj", Sdk(collation, ""));
        dir.File("held/t.sql", "CREATE TABLE dbo.plain (id int NOT NULL PRIMARY KEY);");
        dir.File("here/all.sql", $"""
            CREATE TABLE dbo.rack (id int NOT NULL PRIMARY KEY, m int MASKED WITH (FUNCTION = 'default()') NOT NULL);
            GO
            CREATE SYNONYM dbo.named FOR {source};
            GO
            CREATE VIEW dbo.shown AS SELECT s.{column} AS v FROM {source} AS s;
            GO
            CREATE FUNCTION dbo.reads () RETURNS int AS BEGIN RETURN (SELECT COUNT(*) FROM {source} AS s); END
            GO
            CREATE FUNCTION dbo.reads_named () RETURNS int AS BEGIN RETURN (SELECT COUNT(*) FROM dbo.named AS s); END
            GO
            CREATE PROCEDURE dbo.p_direct AS SELECT JSON_OBJECT('x': LEN(CONCAT('a', s.{column}))) AS v FROM {source} AS s;
            GO
            CREATE PROCEDURE dbo.p_view AS SELECT JSON_OBJECT('x': LEN(CONCAT('a', s.v))) AS v FROM dbo.shown AS s;
            GO
            CREATE PROCEDURE dbo.p_body AS SELECT JSON_OBJECT('x': LEN(CONCAT('a', dbo.reads()))) AS v;
            GO
            CREATE PROCEDURE dbo.p_named AS SELECT JSON_OBJECT('x': LEN(CONCAT('a', dbo.reads_named()))) AS v;
            """);
        var project = SqlProject.LoadProject(
            dir.File("here/here.sqlproj", Sdk("Latin1_General_100_CI_AS", """<ItemGroup><ProjectReference Include="../held/held.sqlproj" DatabaseVariableLiteralValue="held" /></ItemGroup>""")), []);

        Assert.All(["p_direct", "p_view", "p_body", "p_named"], p =>
            Assert.Equal(masked, Field(project.Infer([new ObjectName("dbo", p)]).Expected(), "v").Type is not IrJsonText { Content: not null }));
    }

    // The other way round: this database tells case apart and the one it reads doesn't, so held.dbo.RACK is its rack.
    [Theory]
    [InlineData("Latin1_General_100_CI_AS", "Latin1_General_100_CS_AS")]
    [InlineData("Latin1_General_100_CI_AS", "Latin1_General_100_CI_AS")]
    public void Another_databases_masked_table_is_found_by_its_own_collation(string other, string own)
    {
        using var dir = new TempDirectory();
        static string Sdk(string of, string items) =>
            $"""<Project Sdk="Microsoft.Build.Sql/2.3.0"><PropertyGroup><DefaultCollation>{of}</DefaultCollation><DSP>Microsoft.Data.Tools.Schema.Sql.Sql170DatabaseSchemaProvider</DSP></PropertyGroup>{items}</Project>""";
        dir.File("held/held.sqlproj", Sdk(other, ""));
        dir.File("held/t.sql", "CREATE TABLE dbo.rack (id int NOT NULL PRIMARY KEY, m int MASKED WITH (FUNCTION = 'default()') NOT NULL);");
        dir.File("here/all.sql", """
            CREATE SYNONYM dbo.named FOR held.dbo.RACK;
            GO
            CREATE VIEW dbo.shown AS SELECT s.m AS v FROM held.dbo.RACK AS s;
            GO
            CREATE FUNCTION dbo.reads () RETURNS int AS BEGIN RETURN (SELECT MAX(s.m) FROM held.dbo.RACK AS s); END
            GO
            CREATE FUNCTION dbo.reads_named () RETURNS int AS BEGIN RETURN (SELECT MAX(s.m) FROM dbo.named AS s); END
            GO
            CREATE PROCEDURE dbo.p_direct AS SELECT JSON_OBJECT('x': LEN(CONCAT('a', s.m))) AS v FROM held.dbo.RACK AS s;
            GO
            CREATE PROCEDURE dbo.p_view AS SELECT JSON_OBJECT('x': LEN(CONCAT('a', s.v))) AS v FROM dbo.shown AS s;
            GO
            CREATE PROCEDURE dbo.p_body AS SELECT JSON_OBJECT('x': LEN(CONCAT('a', dbo.reads()))) AS v;
            GO
            CREATE PROCEDURE dbo.p_named AS SELECT JSON_OBJECT('x': LEN(CONCAT('a', dbo.reads_named()))) AS v;
            """);
        var project = SqlProject.LoadProject(
            dir.File("here/here.sqlproj", Sdk(own, """<ItemGroup><ProjectReference Include="../held/held.sqlproj" DatabaseVariableLiteralValue="held" /></ItemGroup>""")), []);

        Assert.All(["p_direct", "p_view", "p_body", "p_named"], p =>
            Assert.True(Field(project.Infer([new ObjectName("dbo", p)]).Expected(), "v").Type is not IrJsonText { Content: not null }));
    }

    // This database ignores case. A name before a call is held's column only where held's collation takes it for one, or else a function's schema here; a name
    // held's collation doesn't take for a column of its table is the outer query's. Whether Turkish takes MIS for mis isn't modelled, which leaves the one
    // column of a table.
    [Theory]
    [InlineData("Latin1_General_100_CS_AS", "MIS.value('(/a)[1]', 'int')", "FROM {0}", true)]
    [InlineData("Latin1_General_100_CS_AS", "MIS.value('(/a)[1]', 'int')", "FROM {0} AS s", true)]
    [InlineData("Latin1_General_100_CS_AS", "MIS.value('(/a)[1]', 'int')", "FROM dbo.rack AS r INNER JOIN {0} AS s ON s.id = r.id", true)]
    [InlineData("Latin1_General_100_CS_AS", "(SELECT TOP (1) MIS.value('(/a)[1]', 'int') FROM {0})", "FROM dbo.rack", true)]
    [InlineData("Latin1_General_100_CS_AS", "(SELECT TOP (1) N FROM {0})", "FROM dbo.rack AS r", true)]
    [InlineData("Turkish_100_CI_AS", "MIS.value('(/a)[1]', 'int')", "FROM {0}", true)]
    [InlineData("Latin1_General_100_CS_AS", "mis.value('(/a)[1]', 'int')", "FROM {0}", false)]
    [InlineData("Latin1_General_100_CS_AS", "(SELECT TOP (1) n FROM {0})", "FROM dbo.rack AS r", false)]
    [InlineData("Latin1_General_100_CI_AS", "MIS.value('(/a)[1]', 'int')", "FROM {0}", false)]
    [InlineData("Latin1_General_100_CI_AS", "(SELECT TOP (1) N FROM {0})", "FROM dbo.rack AS r", false)]
    public void Another_databases_column_is_named_by_its_own_collation(string collation, string expression, string from, bool masked)
    {
        using var dir = new TempDirectory();
        static string Sdk(string of, string items) =>
            $"""<Project Sdk="Microsoft.Build.Sql/2.3.0"><PropertyGroup><DefaultCollation>{of}</DefaultCollation><DSP>Microsoft.Data.Tools.Schema.Sql.Sql170DatabaseSchemaProvider</DSP></PropertyGroup>{items}</Project>""";
        string From(string source) => from.Replace("{0}", source, StringComparison.Ordinal);
        string Within(string source) => expression.Replace("{0}", source, StringComparison.Ordinal);
        dir.File("held/held.sqlproj", Sdk(collation, ""));
        dir.File("held/t.sql", collation.StartsWith("Turkish", StringComparison.Ordinal)
            ? "CREATE TABLE dbo.sheet (mis xml NOT NULL);"
            : "CREATE TABLE dbo.sheet (id int NOT NULL PRIMARY KEY, mis xml NOT NULL, n int NOT NULL);");
        dir.File("here/all.sql", $"""
            CREATE TABLE dbo.rack (id int NOT NULL PRIMARY KEY, N int MASKED WITH (FUNCTION = 'default()') NOT NULL);
            GO
            CREATE SYNONYM dbo.named FOR held.dbo.sheet;
            GO
            CREATE VIEW dbo.shown AS SELECT {Within("held.dbo.sheet")} AS v {From("held.dbo.sheet")};
            GO
            CREATE PROCEDURE dbo.p_direct AS SELECT JSON_OBJECT('x': LEN(CONCAT('a', {Within("held.dbo.sheet")}))) AS v {From("held.dbo.sheet")};
            GO
            CREATE PROCEDURE dbo.p_named AS SELECT JSON_OBJECT('x': LEN(CONCAT('a', {Within("dbo.named")}))) AS v {From("dbo.named")};
            GO
            CREATE PROCEDURE dbo.p_view AS SELECT JSON_OBJECT('x': LEN(CONCAT('a', s.v))) AS v FROM dbo.shown AS s;
            """);
        var project = SqlProject.LoadProject(
            dir.File("here/here.sqlproj", Sdk("Latin1_General_100_CI_AS", """<ItemGroup><ProjectReference Include="../held/held.sqlproj" DatabaseVariableLiteralValue="held" /></ItemGroup>""")), []);

        Assert.All(["p_direct", "p_named", "p_view"], p =>
            Assert.Equal(masked, Field(project.Infer([new ObjectName("dbo", p)]).Expected(), "v").Type is not IrJsonText { Content: not null }));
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
