using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// The compatibility levels the server supports, which are the ones the config file's <c>compatibilityLevel</c> takes
/// (docs/decisions/0200-a-folder-s-compatibility-level-is-declared-in-the-config-file.md).
/// </summary>
public class CompatibilityLevelObservationTests(SqlServerFixture server)
{
    [Fact]
    public async Task Each_compatibility_level_the_config_file_takes_is_one_the_server_sets_and_no_other_is()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        var taken = new List<int>();

        // Every multiple of ten a level has been or might be, and the numbers beside one that is.
        foreach (var level in Enumerable.Range(6, 20).Select(tens => tens * 10).Concat([99, 101, 165]))
        {
            try
            {
                await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
                taken.Add(level);
            }
            catch (SqlException e)
            {
                Assert.Equal(15048, e.Number);
            }
        }

        Assert.Equal(HaruspexConfig.CompatibilityLevels, taken);
    }
}
