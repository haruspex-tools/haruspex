using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources;
using Haruspex.SqlServer.Sources.Dacpacs;
using Haruspex.SqlServer.Syntax;

namespace Haruspex.Tests.Sources;

/// <summary>
/// The triggers on the database and the server, read from a folder's scripts and from a package: which events each fires for, what
/// it runs, and what its body weakens. That the four sources of one database read alike is
/// <c>DacpacEquivalenceTests</c>' to prove.
/// </summary>
public class DdlTriggerReadTests
{
    private const DdlEvents Tables = DdlEvents.CreateTable | DdlEvents.AlterTable | DdlEvents.DropTable;

    private const DdlEvents Indexes = DdlEvents.CreateIndex | DdlEvents.AlterIndex | DdlEvents.DropIndex | DdlEvents.AlterFullTextIndex;

    private static IReadOnlyList<DdlTrigger> Read(string sql)
    {
        using var dir = new TempDirectory();
        dir.File("triggers.sql", sql);
        var read = SqlScriptFolder.Read(dir.Path);
        Assert.Empty(read.Diagnostics);
        return read.Model.DdlTriggers;
    }

    /// <summary>A package of a table with a check, and the elements given.</summary>
    private static DacpacReadResult Package(TempDirectory folder, string elements)
    {
        var path = Path.Combine(folder.Path, "wharf.dacpac");
        TestPackage.Write(path, TestPackage.Table("dbo", "crate", "id int", "weight int")[..^"</Element>".Length] + "<AttachedAnnotation Disambiguator=\"1\" /></Element>" + TestPackage.Check("dbo", "crate", "weight > 0") + elements);
        return DacpacReader.Read(path);
    }

    /// <summary>A trigger's element as DacFx writes one: its header, its body, and the number of each event.</summary>
    private static string Element(string header, string body, int[] events, string properties = "", string type = "SqlDatabaseDdlTrigger", bool text = true) =>
        $"""<Element Type="{type}" Name="[guard]"><Property Name="SqlTriggerType" Value="1" /><Property Name="BodyScript"><Value><![CDATA[{body}]]></Value></Property>{properties}<Relationship Name="EventType">{string.Concat(events.Select(e => $"""<Entry><Element Type="SqlTriggerEventTypeSpecifier"><Property Name="EventType" Value="{e}" /></Element></Entry>"""))}</Relationship>{(text ? $"""<Annotation Type="SysCommentsObjectAnnotation"><Property Name="HeaderContents" Value="{header}" /></Annotation>""" : "")}</Element>""";

    [Theory]
    [InlineData("ON DATABASE FOR ALTER_TABLE", false, DdlEvents.AlterTable)]
    [InlineData("ON DATABASE AFTER CREATE_TABLE, DROP_INDEX, ALTER_FULLTEXT_INDEX", false, DdlEvents.CreateTable | DdlEvents.DropIndex | DdlEvents.AlterFullTextIndex)]
    [InlineData("ON DATABASE FOR DDL_TABLE_EVENTS", false, Tables)]
    [InlineData("ON DATABASE FOR DDL_INDEX_EVENTS", false, Indexes)]
    [InlineData("ON DATABASE FOR DDL_TABLE_VIEW_EVENTS", false, Tables | Indexes)]
    [InlineData("ON DATABASE FOR DDL_DATABASE_LEVEL_EVENTS", false, Tables | Indexes)]
    [InlineData("ON DATABASE FOR DDL_VIEW_EVENTS, UPDATE_STATISTICS", false, DdlEvents.None)]
    [InlineData("ON ALL SERVER FOR DROP_LOGIN", true, DdlEvents.DropLogin)]
    [InlineData("ON ALL SERVER FOR DDL_LOGIN_EVENTS", true, DdlEvents.DropLogin)]
    [InlineData("ON ALL SERVER FOR DDL_SERVER_LEVEL_EVENTS", true, DdlEvents.DropLogin)]
    [InlineData("ON ALL SERVER FOR DDL_EVENTS", true, DdlEvents.Any)]
    [InlineData("ON ALL SERVER FOR LOGON", true, DdlEvents.None)]
    public void A_ddl_trigger_covers_the_events_it_names_and_those_of_each_group(string on, bool onServer, DdlEvents events)
    {
        var trigger = Assert.Single(Read($"CREATE TRIGGER guard {on} AS PRINT 'fired';"));

        Assert.Equal(("guard", onServer, events), (trigger.Name, trigger.OnServer, trigger.Events));
        Assert.Single(Assert.IsType<SqlBody>(trigger.Body).Statements.Statements);
    }

    /// <summary>
    /// 9999 and 19999 are numbers no server has given an event or a group. A later server's trigger may fire for one that covers a
    /// statement followed here, so each covers every event.
    /// </summary>
    [Theory]
    [InlineData(9999)]
    [InlineData(19999)]
    [InlineData(348)]
    [InlineData(10085)]
    [InlineData(0)]
    public void An_event_number_not_known_covers_every_event(int type)
    {
        using var folder = new TempDirectory();
        var read = Package(folder, Element("CREATE TRIGGER guard ON DATABASE FOR CREATE_VIEW AS", " PRINT 'fired';", [41, type]));

        Assert.Equal(DdlEvents.Any, DdlEventTypes.Covered(type));
        Assert.Equal(DdlEvents.Any, Assert.Single(read.Model.DdlTriggers).Events);
    }

    [Fact]
    public void A_package_s_trigger_that_lists_no_event_covers_every_event_unless_it_is_a_logon_trigger()
    {
        using var folder = new TempDirectory();
        using var other = new TempDirectory();

        Assert.Equal(DdlEvents.Any, Assert.Single(Package(folder, Element("CREATE TRIGGER guard ON DATABASE FOR CREATE_VIEW AS", " PRINT 'fired';", [])).Model.DdlTriggers).Events);
        var logon = Assert.Single(Package(other, Element("CREATE TRIGGER guard ON ALL SERVER FOR LOGON AS", " PRINT 'fired';", [], """<Property Name="IsLogon" Value="True" />""", "SqlServerDdlTrigger")).Model.DdlTriggers);
        Assert.Equal((true, DdlEvents.None), (logon.OnServer, logon.Events));
    }

    [Fact]
    public void Every_definition_of_a_ddl_trigger_is_kept_and_a_disabled_one_too()
    {
        var read = Read("""
            CREATE TRIGGER guard ON DATABASE FOR ALTER_TABLE AS PRINT 'one';
            GO
            ALTER TRIGGER guard ON DATABASE FOR CREATE_TABLE AS PRINT 'two';
            GO
            CREATE OR ALTER TRIGGER guard ON DATABASE FOR DROP_TABLE AS PRINT 'three';
            GO
            DISABLE TRIGGER guard ON DATABASE;
            """);

        Assert.Equal([DdlEvents.AlterTable, DdlEvents.CreateTable, DdlEvents.DropTable], read.Select(t => t.Events));
    }

    [Fact]
    public void A_deployment_script_s_ddl_trigger_is_one_more_of_the_database_s()
    {
        using var folder = new TempDirectory();
        var path = Path.Combine(folder.Path, "wharf.dacpac");
        TestPackage.Write(path, TestPackage.Table("dbo", "crate", "id int"));
        TestPackage.Part(path, "postdeploy.sql", "CREATE OR ALTER TRIGGER $(guard) ON DATABASE FOR ALTER_TABLE AS PRINT 'altered';");
        var read = DacpacReader.Read(path);

        // Its name is the deployment's to give, and changes nothing: it fires for the same events whatever it is called.
        Assert.Empty(read.Diagnostics);
        Assert.Equal(DdlEvents.AlterTable, Assert.Single(read.Model.DdlTriggers).Events);
    }

    /// <summary>
    /// A package said a check held that one of its DDL triggers turns off, which its folder said does not: the trigger was not
    /// read at all, so its body wasn't either.
    /// </summary>
    [Theory]
    [InlineData("SqlDatabaseDdlTrigger", "CREATE TRIGGER guard ON DATABASE FOR CREATE_ROLE AS", 61)]
    [InlineData("SqlServerDdlTrigger", "CREATE TRIGGER guard ON ALL SERVER FOR CREATE_LOGIN AS", 144)]
    public void A_package_s_ddl_trigger_that_turns_a_check_off_leaves_it_disabled(string type, string header, int number)
    {
        using var folder = new TempDirectory();
        var read = Package(folder, Element(header, "\nALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL;", [number], type: type));

        Assert.Empty(read.Diagnostics);
        Assert.Equal(DdlEvents.None, Assert.Single(read.Model.DdlTriggers).Events);
        Assert.Equal(new SourceLocation("wharf.dacpac/[guard]", 2, 1), Assert.Single(read.Model.FindTable(new ObjectName("dbo", "crate"))!.Checks).DisabledAt);
    }

    /// <summary>
    /// ScriptDom refuses the names of the newest events, such as <c>CREATE_JSON_INDEX</c>, which an extract's header may hold. The
    /// events are the numbers' to say, and each location in the body is where the trigger's own text has it.
    /// </summary>
    [Theory]
    [InlineData("CREATE TRIGGER guard ON DATABASE&#xD;&#xA;FOR CREATE_JSON_INDEX, ALTER_TABLE AS", " ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL;", 2, 39)]
    [InlineData("CREATE TRIGGER guard ON DATABASE&#xA;FOR CREATE_JSON_INDEX, ALTER_TABLE&#xA;AS", "\n\nALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL;", 5, 1)]
    [InlineData("CREATE TRIGGER guard ON DATABASE FOR UNDO_DROP, ALTER_TABLE AS", " ALTER TABLE dbo.crate NOCHECK CONSTRAINT ALL;", 1, 64)]
    public void A_package_s_trigger_for_an_event_the_parser_refuses_is_read_all_the_same(string header, string body, int line, int column)
    {
        using var folder = new TempDirectory();
        var read = Package(folder, Element(header, body, [347, 22]));

        Assert.Empty(read.Diagnostics);
        var trigger = Assert.Single(read.Model.DdlTriggers);
        Assert.Equal(("guard", false, DdlEvents.AlterTable), (trigger.Name, trigger.OnServer, trigger.Events));
        Assert.Equal(new SourceLocation("wharf.dacpac/[guard]", line, column), Assert.Single(read.Model.FindTable(new ObjectName("dbo", "crate"))!.Checks).DisabledAt);
        Assert.Equal("wharf.dacpac/[guard]", trigger.Span.File);
    }

    [Theory]
    [InlineData("False", true)]
    [InlineData("True", false)]
    public void A_package_s_trigger_whose_header_the_parser_refuses_keeps_who_it_runs_as(string caller, bool another)
    {
        // The clause is in the header, which isn't read then, so the element's IsCaller says it.
        using var folder = new TempDirectory();
        var read = Package(folder, Element("CREATE TRIGGER guard ON DATABASE WITH EXECUTE AS 'warden' FOR CREATE_JSON_INDEX AS", " SET NOCOUNT ON;", [347], $"""<Property Name="IsCaller" Value="{caller}" />"""));

        Assert.Equal(another, Assert.Single(read.Model.DdlTriggers).RunsAsAnother);
    }

    [Fact]
    public void A_package_s_trigger_whose_body_does_not_parse_is_an_error_where_it_is()
    {
        using var folder = new TempDirectory();
        var read = Package(folder, Element("CREATE TRIGGER guard ON DATABASE FOR ALTER_TABLE AS", "\nSELECT FROM WHERE;", [22]));

        var error = Assert.Single(read.Diagnostics);
        Assert.Equal(SourceCodes.ParseError, error.Code);
        Assert.StartsWith("wharf.dacpac/[guard]:2:", error.At?.ToString(), StringComparison.Ordinal);
        Assert.Empty(read.Model.DdlTriggers);
    }

    /// <summary>An extract holds a placeholder body and no header for an encrypted trigger, with its events all the same.</summary>
    [Fact]
    public void An_extract_s_encrypted_ddl_trigger_keeps_its_events_and_has_an_encrypted_body()
    {
        using var folder = new TempDirectory();
        var read = Package(folder, Element("", "\nSET NOCOUNT ON;", [21, 22, 23], """<Property Name="IsEncrypted" Value="True" /><Property Name="IsCaller" Value="False" />""", text: false));

        Assert.Empty(read.Diagnostics);
        var trigger = Assert.Single(read.Model.DdlTriggers);
        Assert.Equal((Tables, true), (trigger.Events, trigger.RunsAsAnother));
        Assert.IsType<EncryptedBody>(trigger.Body);
    }

    [Fact]
    public void A_clr_ddl_trigger_is_read_with_its_method()
    {
        var trigger = Assert.Single(Read("CREATE TRIGGER guard ON DATABASE FOR ALTER_TABLE AS EXTERNAL NAME Wharf.Guards.Altered;"));

        Assert.Equal(new ClrBody("Wharf", "Guards", "Altered"), trigger.Body);
    }
}
