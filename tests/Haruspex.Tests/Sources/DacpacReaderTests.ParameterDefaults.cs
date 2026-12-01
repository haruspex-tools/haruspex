using Haruspex.Cli;
using Haruspex.SqlServer.Model;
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
