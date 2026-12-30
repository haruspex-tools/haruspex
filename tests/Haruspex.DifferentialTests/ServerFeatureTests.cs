using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What SQL Server 2022 lacks (<see cref="ServerFeature"/>), by which a test says why it leaves something out on 2022, is what the servers say it is.
/// </summary>
public class ServerFeatureTests(SqlServerFixture server)
{
    [Fact]
    public async Task Each_feature_runs_on_2025_and_is_refused_on_2022_with_its_error()
    {
        await server.RequireAsync();
        var token = TestContext.Current.CancellationToken;
        var wrong = new List<string>();
        foreach (var feature in ServerFeature.All)
        {
            var expected = server.Has(feature) ? 0 : feature.Error;
            var error = await Error(feature, token);
            if (error != expected)
                wrong.Add($"{feature} on SQL Server {server.Version}: expected {expected}, observed {error}");
        }

        Assert.NotEmpty(ServerFeature.All);
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    /// <summary>The error a feature's sample gives, or 0, in a database of its own, since some set an option of it.</summary>
    private async Task<int> Error(ServerFeature feature, CancellationToken token)
    {
        await using var scratch = await server.ScratchAsync();
        try
        {
            await using var session = await scratch.SessionAsync(token);
            foreach (var batch in server.Has(feature) && feature.Setting is { } setting ? [setting, feature.Sample] : new[] { feature.Sample })
            {
                await using var command = session.Command(batch);
                await command.ExecuteNonQueryAsync(token);
            }

            return 0;
        }
        catch (SqlException e)
        {
            return e.Number;
        }
    }

    [Fact]
    public void A_version_is_named_by_its_year_and_2025_where_none_is()
    {
        Assert.Equal(ServerVersion.V2025, ServerVersion.Named(null));
        Assert.Equal(ServerVersion.V2025, ServerVersion.Named(""));
        Assert.Equal(ServerVersion.V2022, ServerVersion.Named("2022"));
        Assert.Contains("2025 and 2022", Assert.Throws<InvalidOperationException>(() => ServerVersion.Named("2019")).Message, StringComparison.Ordinal);
        Assert.Equal(ServerVersion.V2022, ServerVersion.OfMajor(16));
        Assert.Throws<InvalidOperationException>(() => ServerVersion.OfMajor(15));
    }
}
