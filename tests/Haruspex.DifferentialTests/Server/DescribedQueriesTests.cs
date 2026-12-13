using Xunit.Sdk;

namespace Haruspex.DifferentialTests.Server;

/// <summary>What <see cref="DescribedQueries"/> says of the queries it is given, each by itself.</summary>
public class DescribedQueriesTests(SqlServerFixture server)
{
    [Fact]
    public async Task Each_query_past_a_command_s_worth_has_its_own_type_or_refusal()
    {
        await using var session = await server.WriteAsync(TestContext.Current.CancellationToken);
        var queries = Enumerable.Range(1, (2 * DescribedQueries.PerCommand) + 5)
            .Select(n => n % 7 == 0 ? "SELECT x FROM dbo.obs_never" : $"SELECT CAST(NULL AS varchar({n})) AS x").ToList();

        var described = await DescribedQueries.DescribeAsync(session, queries);

        Assert.Equal(Enumerable.Range(1, queries.Count).Select(n => n % 7 == 0 ? "!208" : $"varchar({n})"), described);
    }

    /// <summary>
    /// An error raised by a query's own statement, caught or ending the command, is reported against that query with its number,
    /// and every other query is still asked, those after it in its command too.
    /// </summary>
    [Fact]
    public async Task An_error_raised_for_one_query_is_reported_against_it_and_hides_none_after_it()
    {
        await using var session = await server.WriteAsync(TestContext.Current.CancellationToken);
        var queries = Enumerable.Range(0, (3 * DescribedQueries.PerCommand) + 5).Select(n => $"q{n};").ToList();
        static string Select(string query) => query switch
        {
            "q3;" or "q250;" => "SELECT CAST('int' AS nvarchar(128)) AS type, 1 / 0 AS error",
            "q120;" => "SELECT type, error FROM",
            "q304;" => "SELECT CAST('int' AS nvarchar(128)) AS type, NULL AS error WHERE 1 = 0",
            _ => "SELECT CAST('int' AS nvarchar(128)) AS type, CAST(NULL AS int) AS error",
        };

        var e = await Assert.ThrowsAnyAsync<XunitException>(() => DescribedQueries.AnswerAsync(session, queries, Select));

        // q120's statement doesn't parse, so its whole command, a hundred queries, doesn't run; the rest of them are asked all the same.
        Assert.Contains("4 of 305 queries were not described", e.Message, StringComparison.Ordinal);
        Assert.Contains("q3;: error 8134: ", e.Message, StringComparison.Ordinal);
        Assert.Contains("q120;: error 102 ended the command it was in: ", e.Message, StringComparison.Ordinal);
        Assert.Contains("q250;: error 8134: ", e.Message, StringComparison.Ordinal);
        Assert.Contains("q304;: no answer", e.Message, StringComparison.Ordinal);
    }
}
