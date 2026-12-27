using Haruspex.Cli;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources.Dacpacs;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.Tests.Sources;

public partial class DacpacReaderTests
{
    [Fact]
    public void A_parameters_null_default_is_read_from_a_built_package_and_from_an_extract_alike()
    {
        // Each package holds the procedure's header as written, which ScriptDom parses as it parses a folder's script. An extract's
        // header is the server's definition of the procedure, since sys.parameters records no default of a T-SQL procedure
        // (observed: A_procedures_defaults_are_in_its_definition_and_not_in_sys_parameters).
        foreach (var read in new[] { Atelier.Value, AtelierExtract.Value })
        {
            var pots = read.Model.FindProcedure(Studio("list_pots"))!;
            Assert.IsType<NullLiteral>(pots.Parameters.Single(p => p.Name == "@kiln_id").Default);
            Assert.Null(pots.Parameters.Single(p => p.Name == "@count").Default);
        }
    }

    [Theory]
    [InlineData("db")]
    [InlineData("db/kites.sqlproj")]
    [InlineData("kites.dacpac")]
    public void A_default_written_as_the_keyword_is_null_from_every_source(string source)
    {
        // The package's element as Microsoft.Build.Sql 2.3.0 writes one: the header as written, and the default's script beside it.
        const string Guard = "IF @colour IS NULL THROW 50001, N'A colour is needed.', 1; SELECT @colour AS colour;";
        using var folder = new TempDirectory();
        folder.File("db/find_kites.sql", $"CREATE PROCEDURE dbo.find_kites @colour nvarchar(20) = DEFAULT AS {Guard}");
        folder.File("db/kites.sqlproj", """<Project Sdk="Microsoft.Build.Sql/2.3.0"><PropertyGroup><DSP>Microsoft.Data.Tools.Schema.Sql.Sql170DatabaseSchemaProvider</DSP></PropertyGroup></Project>""");
        TestPackage.Write(Path.Combine(folder.Path, "kites.dacpac"), $"""
            <Element Type="SqlProcedure" Name="[dbo].[find_kites]">
              <Property Name="BodyScript"><Value><![CDATA[ {Guard}]]></Value></Property><Property Name="IsAnsiNullsOn" Value="True" />
              <Relationship Name="Parameters"><Entry><Element Type="SqlSubroutineParameter" Name="[dbo].[find_kites].[@colour]">
                <Property Name="DefaultExpressionScript"><Value><![CDATA[DEFAULT]]></Value></Property>
                <Relationship Name="Type"><Entry><Element Type="SqlTypeSpecifier"><Property Name="Length" Value="20" /><Relationship Name="Type"><Entry><References ExternalSource="BuiltIns" Name="[nvarchar]" /></Entry></Relationship></Element></Entry></Relationship>
              </Element></Entry></Relationship>
              <Annotation Type="SysCommentsObjectAnnotation"><Property Name="HeaderContents" Value="CREATE PROCEDURE dbo.find_kites @colour nvarchar(20) = DEFAULT AS" /></Annotation>
            </Element>
            """);

        var path = Path.Combine(folder.Path, source);
        var project = source.EndsWith(".dacpac", StringComparison.Ordinal) ? SqlProject.LoadPackage(path, []) : source.EndsWith(".sqlproj", StringComparison.Ordinal) ? SqlProject.LoadProject(path, []) : SqlProject.Load(path);
        var parameter = Assert.Single(Assert.Single(project.Infer([new ObjectName("dbo", "find_kites")]).Expected().Objects).Parameters);

        Assert.True(parameter.HasDefault);
        Assert.True(parameter.DefaultRefused);
        Assert.False(parameter.MayBeLeftOut);
    }

    [Fact]
    public void A_default_continued_with_a_backslash_is_joined()
    {
        using var folder = new TempDirectory();
        var path = Path.Combine(folder.Path, "sealed.dacpac");
        TestPackage.Write(path, """
            <Element Type="SqlProcedure" Name="[dbo].[sealed]"><Property Name="IsAnsiNullsOn" Value="True" /><Property Name="IsEncrypted" Value="True" />
              <Relationship Name="Parameters"><Entry><Element Type="SqlSubroutineParameter" Name="[dbo].[sealed].[@x]">
                <Property Name="DefaultExpressionScript"><Value><![CDATA['up\
            side']]></Value></Property>
                <Relationship Name="Type"><Entry><Element Type="SqlTypeSpecifier"><Property Name="Length" Value="20" /><Relationship Name="Type"><Entry><References ExternalSource="BuiltIns" Name="[varchar]" /></Entry></Relationship></Element></Entry></Relationship>
              </Element></Entry></Relationship>
            </Element>
            """);

        var procedure = DacpacReader.Read(path).Model.FindProcedure(new ObjectName("dbo", "sealed"));

        Assert.Equal("upside", Assert.IsType<StringLiteral>(Assert.Single(procedure!.Parameters).Default).Value);
    }

    [Theory]
    [InlineData("""<Property Name="IsNullable" Value="False" />""", true)]
    [InlineData("""<Property Name="IsNullable" Value="True" />""", false)]
    [InlineData("", false)]
    public void A_parameter_of_a_module_without_text_is_not_null_only_where_its_element_says_so(string property, bool isNotNull)
    {
        using var folder = new TempDirectory();
        var path = Path.Combine(folder.Path, "sealed.dacpac");
        TestPackage.Write(path, $"""
            <Element Type="SqlProcedure" Name="[dbo].[sealed]"><Property Name="IsAnsiNullsOn" Value="True" /><Property Name="IsEncrypted" Value="True" />
              <Relationship Name="Parameters"><Entry><Element Type="SqlSubroutineParameter" Name="[dbo].[sealed].[@x]">{property}
                <Relationship Name="Type"><Entry><Element Type="SqlTypeSpecifier"><Relationship Name="Type"><Entry><References ExternalSource="BuiltIns" Name="[int]" /></Entry></Relationship></Element></Entry></Relationship>
              </Element></Entry></Relationship>
            </Element>
            """);

        var procedure = DacpacReader.Read(path).Model.FindProcedure(new ObjectName("dbo", "sealed"));

        Assert.Equal(isNotNull, Assert.Single(procedure!.Parameters).IsNotNull);
    }

    [Fact]
    public void A_procedure_whose_body_the_package_lacks_says_nothing_of_its_null_default()
    {
        // An extract keeps an encrypted procedure's parameters, a NULL default among them, but not its body, so no guard is walked:
        // the parameter is not refused, and may be left out as its default allows (decision 0161).
        using var folder = new TempDirectory();
        var path = Path.Combine(folder.Path, "sealed.dacpac");
        TestPackage.Write(path, """
            <Element Type="SqlProcedure" Name="[dbo].[sealed]"><Property Name="IsAnsiNullsOn" Value="True" /><Property Name="IsEncrypted" Value="True" />
              <Relationship Name="Parameters"><Entry><Element Type="SqlSubroutineParameter" Name="[dbo].[sealed].[@x]">
                <Property Name="DefaultExpressionScript"><Value><![CDATA[NULL]]></Value></Property>
                <Relationship Name="Type"><Entry><Element Type="SqlTypeSpecifier"><Relationship Name="Type"><Entry><References ExternalSource="BuiltIns" Name="[int]" /></Entry></Relationship></Element></Entry></Relationship>
              </Element></Entry></Relationship>
            </Element>
            """);

        var parameter = Assert.Single(Assert.Single(SqlProject.LoadPackage(path, []).Infer([new ObjectName("dbo", "sealed")]).Expected().Objects).Parameters);

        Assert.True(parameter.HasDefault);
        Assert.False(parameter.RefusesNull);
        Assert.False(parameter.DefaultRefused);
        Assert.True(parameter.MayBeLeftOut);
    }
}
