using System.Globalization;
using System.Text.RegularExpressions;
using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What <c>docs/sql-server-versions.md</c> says of the server: which one it is, the level its databases start at, and each
/// difference between levels (<see cref="LevelDifferences"/>), at all eight. <c>SqlServerVersionsPageTests</c> holds the page to the
/// same list.
/// </summary>
public partial class LevelDifferenceObservationTests(SqlServerFixture server)
{
    [Fact]
    public async Task Each_listed_difference_is_what_the_server_gives_at_every_compatibility_level()
    {
        // A level can't be changed inside the transaction a room's session runs in, so this has one database of its own, for all.
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync(LevelDifferences.Table, token);
        await scratch.ExecuteAsync(LevelDifferences.Row, token);

        // Every answer that isn't the listed one, so that one run says all there is to correct.
        var wrong = new List<string>();
        foreach (var level in server.Levels([.. HaruspexConfig.CompatibilityLevels]))
        {
            await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
            foreach (var difference in LevelDifferences.Lacking.Concat(LevelDifferences.Answering))
            {
                var answer = await Answer(scratch, difference, token);
                var listed = server.OrRefused(difference.Body, difference.At(level).Value, "");
                if (answer != listed)
                    wrong.Add($"{level} {difference.Construct}: listed {listed}, observed {answer}");
            }
        }

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Fact]
    public async Task Only_the_test_of_is_not_null_among_the_listed_differences_follows_a_level_hint()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync(LevelDifferences.Table, token);
        await scratch.ExecuteAsync(LevelDifferences.Row, token);
        var wrong = new List<string>();
        foreach (var level in server.Levels([.. HaruspexConfig.CompatibilityLevels]))
        {
            await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
            foreach (var hinted in server.Levels(100, 170))
            {
                foreach (var difference in LevelDifferences.Lacking.Concat(LevelDifferences.Answering))
                {
                    // cspell:disable-next-line (the hint's name)
                    var hint = string.Create(CultureInfo.InvariantCulture, $"USE HINT('QUERY_OPTIMIZER_COMPATIBILITY_LEVEL_{hinted}')");
                    const string Recompile = " OPTION (RECOMPILE);";
                    var folds = difference.Body.EndsWith(Recompile, StringComparison.Ordinal);
                    var body = folds ? $"{difference.Body[..^2]}, {hint});" : $"{difference.Body[..^1]} OPTION ({hint});";
                    var answer = await Answer(scratch, difference with { Body = body }, token);
                    var expected = server.OrRefused(difference.Body, difference.At(folds ? hinted : level).Value, "");
                    if (answer != expected)
                        wrong.Add($"{level} hinted {hinted} {difference.Construct}: expected {expected}, observed {answer}");
                }
            }
        }

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    [Fact]
    public async Task The_server_is_the_one_the_pinned_image_holds_and_its_databases_start_at_level_170()
    {
        var token = TestContext.Current.CancellationToken;
        await using var session = await server.WriteAsync(token);
        await using var command = session.Command("""
            SELECT CONCAT_WS(' ', CAST(SERVERPROPERTY('ProductVersion') AS varchar(20)), CAST(SERVERPROPERTY('ProductUpdateLevel') AS varchar(10)), h.host_platform,
                (SELECT d.compatibility_level FROM sys.databases AS d WHERE d.name = N'model'))
            FROM sys.dm_os_host_info AS h;
            """);
        var observed = (string)await command.ExecuteScalarAsync(token);

        // The full-text package is built for the pinned image's server, and its Dockerfile says which build that is.
        var dockerfile = await File.ReadAllTextAsync(Path.Combine(RepositoryPaths.Root, "tests", "Haruspex.DifferentialTests", "Server", "FullText", "Dockerfile"), token);
        var expected = server.Version == ServerVersion.V2022
            ? "16.0.4335.5 CU28 Linux"
            : $"{Build().Match(dockerfile).Groups["build"].Value} {Update().Match(SqlServerFixture.Image).Groups["update"].Value} Linux";
        Assert.SkipWhen(
            server.Given is not null && !observed.StartsWith(expected, StringComparison.Ordinal),
            $"The server given is another ({observed}) than the one the tests pin ({expected}), so it says nothing of the page.");
        Assert.Equal($"{expected} {server.Version.TopLevel}", observed);
    }

    private static async Task<string> Answer(ScratchDatabase scratch, LevelDifference difference, CancellationToken token)
    {
        await using var session = await scratch.SessionAsync(token);
        try
        {
            foreach (var batch in new[] { "DROP PROCEDURE IF EXISTS dbo.difference;", difference.Procedure })
            {
                await using var create = session.Command(batch);
                await create.ExecuteNonQueryAsync(token);
            }

            await using var call = session.Command($"{difference.Session} EXEC dbo.difference;");
            return Convert.ToString(await call.ExecuteScalarAsync(token), CultureInfo.InvariantCulture)!;
        }
        catch (SqlException error)
        {
            return error.Number.ToString(CultureInfo.InvariantCulture);
        }
    }

    [GeneratedRegex(@"^ARG FTS_VERSION=(?<build>[0-9.]+)-", RegexOptions.Multiline)]
    private static partial Regex Build();

    [GeneratedRegex(":2025-(?<update>CU[0-9]+)-")]
    private static partial Regex Update();
}
