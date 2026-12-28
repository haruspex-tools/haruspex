using System.Globalization;

namespace Haruspex.DifferentialTests;

// g.STSrid where g names a source that has no such column and a column of any source in scope too: SQL Server reads the column's property, so HAR2110 says nothing.
public partial class BindingObservationTests
{
    [Theory]
    [InlineData("Latin1_General_100_CI_AS")]
    [InlineData("Latin1_General_100_CS_AS")]
    public async Task A_name_that_is_a_source_and_a_column_is_read_as_the_columns_property(string collation)
    {
        var byCase = collation.Contains("_CS_", StringComparison.Ordinal);
        await using var database = await server.ClrAsync(collation);
        foreach (var definition in ColumnsNamedLikeSources.Before.Append(ColumnsNamedLikeSources.Spot).Append(ColumnsNamedLikeSources.Spotted))
            await database.ExecuteAsync(definition);

        var wrong = new List<string>();
        foreach (var named in ColumnsNamedLikeSources.All)
        {
            var error = await database.ErrorAsync($"CREATE OR ALTER PROCEDURE dbo.p AS {named.Sql}") ?? await database.ErrorAsync("EXEC dbo.p");
            if (error != (byCase && named.ErrorByCase is { } other ? other : named.Error))
                wrong.Add($"{named.Sql}: {error?.ToString(CultureInfo.InvariantCulture) ?? "created and run"}");
        }

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Theory]
    [InlineData("geometry", "geometry::Point(1, 1, 0)", "STX", "STY", "STSrid", "HasZ", "HasM", "IsNull", "Z", "M")]
    [InlineData("geography", "geography::Point(1, 1, 4326)", "Lat", "Long", "STSrid", "HasZ", "HasM", "IsNull", "Z", "M")]
    [InlineData("hierarchyid", "hierarchyid::GetRoot()", "IsNull")]
    public async Task The_properties_of_a_system_clr_type(string type, string value, params string[] has)
    {
        // Every name that is a property of one of the three, asked of each.
        string[] all = ["STX", "STY", "Lat", "Long", "STSrid", "HasZ", "HasM", "IsNull", "Z", "M"];
        var read = new List<string>();
        foreach (var property in all)
        {
            if ((await Run([], $"DECLARE @v {type} = {value}; SELECT @v.{property} AS v;")).Error is null)
                read.Add(property);
        }

        Assert.Equal(has.Order(StringComparer.Ordinal), read.Order(StringComparer.Ordinal));
    }
}
