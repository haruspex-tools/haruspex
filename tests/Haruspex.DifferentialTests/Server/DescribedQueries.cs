using System.Data;
using System.Globalization;
using System.Text;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests.Server;

/// <summary>
/// What SQL Server says the first column of each of many queries is (<c>sys.dm_exec_describe_first_result_set</c>), for the tests
/// that compare a grid of types with haruspex's. Each query is described on its own, since one the server refuses fails the whole
/// of a query it is part of.
/// </summary>
/// <remarks>
/// A hundred to a command, so that no command nears its timeout. A grid has up to 2,926 queries, and one command for all of them
/// took 4 to 7 seconds on a quiet server, 22 on one with a load average of 22, and failed at 30 on a busier one (12 Dec 2026).
/// </remarks>
internal static class DescribedQueries
{
    /// <summary>How many queries a command describes.</summary>
    internal const int PerCommand = 100;

    /// <summary>The type of each query's first column, or <c>!</c> and the number of the error the server refuses the query with.</summary>
    /// <param name="session">The session the queries are described in, which holds the tables they read.</param>
    /// <param name="queries">The queries.</param>
    public static Task<string[]> DescribeAsync(DatabaseSession session, IReadOnlyList<string> queries) =>
        AnswerAsync(
            session,
            queries,
            q => $"SELECT TOP (1) system_type_name AS type, error_number AS error FROM sys.dm_exec_describe_first_result_set(N'{q.Replace("'", "''", StringComparison.Ordinal)}', NULL, 0) ORDER BY column_ordinal");

    /// <summary>
    /// Each query's answer, by what <paramref name="select"/> selects of it. A query whose statement raises an error, rather than
    /// being answered with one, or that has no answer, fails the test, named with that error, once every other query has been
    /// asked: an error costs no other query its answer.
    /// </summary>
    /// <param name="session">The session.</param>
    /// <param name="queries">The queries.</param>
    /// <param name="select">A query of one row, <c>type</c> and <c>error</c>, for one of <paramref name="queries"/>.</param>
    internal static async Task<string[]> AnswerAsync(DatabaseSession session, IReadOnlyList<string> queries, Func<string, string> select)
    {
        var answers = new string?[queries.Count];
        var raised = new string?[queries.Count];
        foreach (var some in Enumerable.Range(0, queries.Count).Chunk(PerCommand))
            await AskAsync(some);

        var problems = Enumerable.Range(0, queries.Count).Where(i => answers[i] is null || raised[i] is not null).Select(i => $"{queries[i]}: {raised[i] ?? "no answer"}").ToList();
        Assert.True(problems.Count == 0, $"{problems.Count} of {queries.Count} queries were not described:\n" + string.Join("\n", problems));
        return answers!;

        async Task AskAsync(int[] some)
        {
            var batch = new StringBuilder("SET NOCOUNT ON;\n");
            foreach (var i in some)
            {
                batch.Append(CultureInfo.InvariantCulture, $"""
                    BEGIN TRY SELECT {i}, d.type, d.error, CAST(NULL AS nvarchar(2048)) FROM ({select(queries[i])}) AS d; END TRY
                    BEGIN CATCH SELECT {i}, CAST(NULL AS nvarchar(128)), ERROR_NUMBER(), ERROR_MESSAGE(); END CATCH;

                    """);
            }

            await using var command = session.Command(batch.ToString());
            try
            {
                await ReadAsync(command, answers, raised);
            }
            catch (SqlException e) when (command.Connection.State == ConnectionState.Open)
            {
                // TRY doesn't catch every error, and one it doesn't catch ends the command. Each query without an answer is then asked
                // alone, which finds the one at fault; when none is, the command's own error is still reported.
                int[] unanswered = [.. some.Where(i => answers[i] is null && raised[i] is null)];
                if (some.Length > 1)
                {
                    foreach (var i in unanswered)
                        await AskAsync([i]);
                }

                var at = unanswered.Length > 0 ? unanswered : some;
                if (at.All(i => raised[i] is null))
                    raised[at[0]] = $"error {e.Number.ToString(CultureInfo.InvariantCulture)} ended the command it was in: {e.Message}";
            }
        }
    }

    private static async Task ReadAsync(SqlCommand command, string?[] answers, string?[] raised)
    {
        var token = TestContext.Current.CancellationToken;
        await using var reader = await command.ExecuteReaderAsync(token);
        do
        {
            while (await reader.ReadAsync(token))
            {
                var i = reader.GetInt32(0);
                var type = await reader.IsDBNullAsync(1, token) ? null : reader.GetString(1);
                var error = await reader.IsDBNullAsync(2, token) ? "" : reader.GetInt32(2).ToString(CultureInfo.InvariantCulture);
                if (await reader.IsDBNullAsync(3, token))
                    answers[i] = type ?? ("!" + error);
                else
                    raised[i] = $"error {error}: {reader.GetString(3)}";
            }
        }
        while (await reader.NextResultAsync(token));
    }
}
