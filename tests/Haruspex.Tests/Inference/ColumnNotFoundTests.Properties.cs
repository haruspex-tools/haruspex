using Haruspex.Cli;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;

namespace Haruspex.Tests.Inference;

// A column missing from a source that shares its name with a column: SQL Server reads g.STSrid as the property of a column g of any source in scope, so nothing is
// said of it unless no such column may have one (observed: BindingObservationTests.A_name_that_is_a_source_and_a_column_is_read_as_the_columns_property).
public partial class ColumnNotFoundTests
{
    private static Outcome<IrDocument> Named(string body, string collation, params string[] more) =>
        Beside([ColumnsNamedLikeSources.Spot, ColumnsNamedLikeSources.Spotted, .. more], body, collation);

    private static Outcome<IrDocument> Beside(IEnumerable<string> more, string body, string collation = "Latin1_General_100_CI_AS")
    {
        using var dir = new TempDirectory();
        dir.File("defined.sql", string.Join("\nGO\n", [.. ColumnsNamedLikeSources.Before, .. more]));
        dir.File("p.sql", $"CREATE PROCEDURE dbo.p AS {body}");
        var project = SqlProject.Load(dir.Path, collation, catalogCollation: CatalogCollations.DatabaseDefault);
        Assert.True(project.Diagnostics.Count == 0, string.Join("\n", project.Diagnostics));
        return project.Infer(project.Procedures, HaruspexConfig.None("."));
    }

    [Theory]
    [InlineData("Latin1_General_100_CI_AS")]
    [InlineData("Latin1_General_100_CS_AS")]
    public void One_that_may_be_a_property_of_a_column_named_like_its_source_is_not_warned_of(string collation)
    {
        var byCase = collation.Contains("_CS_", StringComparison.Ordinal);
        var wrong = ColumnsNamedLikeSources.All.Where(c => Warnings(Named(c.Sql, collation)).Count != (c.IsWarnedOf || (byCase && c.ErrorByCase is not null) ? 1 : 0)).Select(c => c.Sql).ToList();

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Fact]
    public void One_in_the_output_that_may_be_such_a_property_is_unknown_for_that()
    {
        var run = Named("SELECT g.STSrid AS y FROM dbo.o AS g CROSS JOIN dbo.m AS m", "Latin1_General_100_CI_AS");

        Assert.Contains(run.Expected().Unknowns, u => u.Detail.Contains("The table dbo.o has no column STSrid, but it may be a property of a column named g.", StringComparison.Ordinal));
    }

    [Theory]
    // A source whose columns aren't known may have a column of the name, of a system type with such a property.
    [InlineData("SELECT g.id FROM dbo.o AS g CROSS JOIN dbo.nowhere AS w WHERE g.STSrid = 1", 0)]
    [InlineData("SELECT g.id FROM dbo.o AS g CROSS JOIN dbo.nowhere AS w WHERE g.Lat = 1", 0)]
    [InlineData("SELECT g.id FROM dbo.o AS g CROSS JOIN dbo.nowhere AS w WHERE g.IsNull = 1", 0)]
    [InlineData("SELECT g.id FROM dbo.o AS g CROSS JOIN dbo.nowhere AS w WHERE g.lat = 1", 1)]
    [InlineData("SELECT g.id FROM dbo.o AS g CROSS JOIN dbo.nowhere AS w WHERE g.missing = 1", 1)]
    public void One_beside_a_source_whose_columns_are_not_known_is_warned_of_unless_a_system_type_has_such_a_property(string body, int warnings) =>
        Assert.Equal(warnings, Warnings(Beside([], body)).Count);

    [Fact]
    public void One_beside_a_source_whose_columns_are_not_known_is_not_warned_of_where_the_project_has_a_clr_type() =>
        Assert.Empty(Warnings(Named("SELECT g.id FROM dbo.o AS g CROSS JOIN dbo.nowhere AS w WHERE g.missing = 1", "Latin1_General_100_CI_AS")));

    [Fact]
    public void One_that_may_be_a_property_of_a_column_of_inserted_is_not_warned_of()
    {
        const string trigger = "CREATE TRIGGER dbo.tr ON dbo.m AFTER INSERT AS IF EXISTS (SELECT 1 FROM dbo.o AS {0} CROSS JOIN inserted AS i WHERE {0}.STSrid = 1) PRINT 'x'";
        const string write = "INSERT dbo.m (id) VALUES (1)";

        Assert.Empty(Warnings(Named(write, "Latin1_General_100_CI_AS", trigger.Replace("{0}", "g", StringComparison.Ordinal))));
        Assert.Single(Warnings(Named(write, "Latin1_General_100_CI_AS", trigger.Replace("{0}", "n", StringComparison.Ordinal))));
    }
}
