using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What SQL Server refuses each of many statements with when it creates a procedure of them: it checks every statement of a body and
/// reports each error with its line, so one CREATE answers for hundreds. Some errors end its checking (13636, of two json values
/// compared), so a statement counts as taken only where a CREATE without errors holds it, or an error after it was reported.
/// </summary>
internal static class RefusedStatements
{
    private const int EachTime = 200;

    /// <summary>The first error of each statement, in the statements' order; null for one the server takes.</summary>
    /// <param name="session">A session of a scratch database.</param>
    /// <param name="statements">The statements, each on one line, none of which declares a name.</param>
    public static async Task<IReadOnlyList<int?>> OfAsync(DatabaseSession session, IReadOnlyList<string> statements)
    {
        var token = TestContext.Current.CancellationToken;
        var errors = new int?[statements.Count];
        for (var from = 0; from < statements.Count;)
        {
            var some = statements.Skip(from).Take(EachTime).ToList();
            var last = -1;
            await using var command = session.Command("CREATE OR ALTER PROCEDURE dbo.many AS\n" + string.Join('\n', some.Select(s => s + ";")));
            try
            {
                await command.ExecuteNonQueryAsync(token);
            }
            catch (SqlException e)
            {
                foreach (SqlError error in e.Errors)
                {
                    var statement = error.LineNumber - 2;
                    Assert.True(statement >= 0 && statement < some.Count, string.Create(CultureInfo.InvariantCulture, $"line {error.LineNumber}: {error.Number} {error.Message}"));
                    errors[from + statement] ??= error.Number;
                    last = Math.Max(last, statement);
                }
            }

            from += last < 0 ? some.Count : last + 1;
        }

        return errors;
    }
}
