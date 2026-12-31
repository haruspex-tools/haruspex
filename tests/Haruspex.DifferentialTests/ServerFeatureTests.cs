using Haruspex.DifferentialTests.Server;
using Haruspex.SqlServer.Semantics;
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

    /// <summary>
    /// Each function haruspex lists is called with no argument: only one the server doesn't have at all is refused as no function it has (195), or, for a rowset function,
    /// as not there (208). <c>CURRENT_DATE</c>, which is a keyword, is left to its sample.
    /// </summary>
    [Fact]
    public async Task The_functions_2022_lacks_are_those_listed()
    {
        await server.RequireAsync();
        var missing = new List<string>();
        foreach (var function in BuiltInFunctions.All)
        {
            var rowset = function.Form == FunctionForm.Rowset;
            var outcome = await ObservedCall.Run(server, [], rowset ? $"SELECT * FROM {function.Name}() AS x;" : $"SELECT {function.Name}() AS x;");
            if (outcome.Error is 195 || (rowset && outcome.Error is 208))
                missing.Add(function.Name.ToUpperInvariant());
        }

        var expected = ServerFeature.Functions.Where(f => !server.Has(f.Value) && f.Key != "CURRENT_DATE").Select(f => f.Key);
        Assert.Equal(expected.Order(StringComparer.Ordinal), missing.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Each_test_listed_as_skipped_on_2022_is_there_and_names_a_feature()
    {
        // A class inside another is named with it, Outer+Inner, as xunit names it.
        static string NameOf(Type type) => type.DeclaringType is { } outer ? $"{NameOf(outer)}+{type.Name}" : type.Name;
        var tests = typeof(ServerFeatureTests).Assembly.GetTypes().SelectMany(t => t.GetMethods().Select(m => $"{NameOf(t)}.{m.Name}")).ToHashSet(StringComparer.Ordinal);
        Assert.NotEmpty(SkippedTests.All);
        Assert.All(SkippedTests.All, s => Assert.Contains(s.Test, tests));
        Assert.All(SkippedTests.All, s => Assert.Contains(ServerFeature.All, f => f.Name == s.Feature));
    }

    /// <summary>
    /// A name 2025 has and 2022 doesn't may be a project's own on 2022, and is then the project's. An alias type can't have a length, so a vector's name is taken
    /// only without one. The system's procedure for a REST call is on both, and runs in place of a project's of its name.
    /// </summary>
    [Fact]
    public async Task A_name_2022_lacks_is_the_projects_own_there_and_can_t_be_on_2025()
    {
        await server.RequireAsync();
        var older = server.Version == ServerVersion.V2022;
        foreach (var type in new[] { "json", "vector" })
        {
            Assert.Equal(
                older ? "stored: nvarchar" : " ! 219",
                (await ObservedCall.Run(
                    server,
                    [],
                    $"""
                    EXECUTE (N'CREATE TYPE dbo.{type} FROM nvarchar(40);');
                    EXECUTE (N'CREATE TABLE dbo.obs_own (a {type} NULL);');
                    SELECT TYPE_NAME(c.system_type_id) AS stored FROM sys.columns AS c WHERE c.object_id = OBJECT_ID(N'dbo.obs_own');
                    """)).ToString());
        }

        if (older)
        {
            Assert.Equal(2716, (await ObservedCall.Run(server, ["CREATE TYPE dbo.vector FROM varbinary(40);"], "DECLARE @v vector(3);")).Error);
            Assert.Equal("j: plain", (await ObservedCall.Run(server, ["CREATE TYPE dbo.json FROM nvarchar(40);"], "DECLARE @j json = N'plain'; SELECT @j AS j;")).ToString());
            Assert.Equal(243, (await ObservedCall.Run(server, ["CREATE TYPE dbo.json FROM nvarchar(40);"], "SELECT CAST(N'x' AS json) AS j;")).Error);
        }

        Assert.NotEqual(0, (await ObservedCall.Run(
            server,
            ["CREATE PROCEDURE dbo.sp_invoke_external_rest_endpoint @url nvarchar(max) AS SELECT 'mine' AS who;"],
            "EXECUTE sp_invoke_external_rest_endpoint @url = N'https://example.invalid/shop';")).Error);
    }

    [Theory]
    [InlineData("SELECT Regexp_Count(a, 'b') AS n", "the REGEXP functions")]
    [InlineData("SELECT CAST(a AS json)", "the type json")]
    [InlineData("CREATE TABLE t (v vector(3) NULL)", "the type vector")]
    [InlineData("SELECT a || 'b'", "|| between strings")]
    [InlineData("SET @a ||= 'b'", "||=")]
    [InlineData("SELECT JSON_OBJECT('a': 1, c.s: 2)", "a key of JSON_OBJECT that is a column named with its table")]
    [InlineData("SELECT JSON_OBJECT(s: 2), GEOGRAPHY::Point(1, a.b, 4326)", null)]
    [InlineData("SELECT CURRENT_DATE", "CURRENT_DATE")]
    [InlineData("SELECT 'json || CURRENT_DATE' AS a, (SELECT 1 AS product FOR JSON PATH) AS b, t.json, @json, JSON_QUERY(a) FROM OPENJSON(@a) WITH (c nvarchar(max) AS JSON)", null)]
    public void What_a_statement_uses_that_2022_lacks_is_found_in_it(string sql, string? feature) => Assert.Equal(feature, ServerFeature.In(sql)?.Name);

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
