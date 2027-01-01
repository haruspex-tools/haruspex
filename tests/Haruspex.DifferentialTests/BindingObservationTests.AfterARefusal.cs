using System.Globalization;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

// Whether SQL Server gives the error of a column it can't find after another refusal of the same procedure: HAR2110's "unless it finds another error first".
public partial class BindingObservationTests
{
    private const string LaterColumn = " SELECT id FROM obs_shop.orders WHERE missing = 1;";

    [Theory]
    // These end the check.
    [InlineData("UPDATE obs_shop.orders SET @i = qty = 5;" + LaterColumn, "425")]
    [InlineData("UPDATE obs_shop.orders SET @i = qty = 5, qty = missing;", "425")]
    [InlineData("IF @i = 1 UPDATE obs_shop.orders SET @i = qty = 5; ELSE" + LaterColumn, "425")]
    [InlineData("SELECT CAST(@x AS int) AS y;" + LaterColumn, "529")]
    [InlineData("SELECT 1 AS a UNION SELECT 1, 2;" + LaterColumn, "205")]
    [InlineData("INSERT obs_shop.orders (id, qty) VALUES (1);" + LaterColumn, "109")]
    [InlineData("WITH e AS (SELECT 1 AS a, 2 AS a) SELECT 1 AS y FROM e;" + LaterColumn, "8156")]
    // After these it goes on.
    [InlineData("UPDATE obs_shop.orders SET qty = 1, qty = 2;" + LaterColumn, "264 207")]
    [InlineData("SELECT 1 AS y FROM (SELECT 1 AS a, 2 AS a) AS d;" + LaterColumn, "8156 207")]
    [InlineData("SELECT @x + 1 AS y;" + LaterColumn, "206 207")]
    // A statement that waits is passed over, so a refusal after it is the only error.
    [InlineData("SELECT o.missing FROM obs_shop.orders AS o, obs_shop.gone AS g; UPDATE obs_shop.orders SET @i = qty = 5;", "425")]
    [InlineData("SELECT o.missing FROM obs_shop.orders AS o, obs_shop.gone AS g; UPDATE obs_shop.orders SET qty = 1, qty = 2;", "264")]
    [InlineData("CREATE TABLE #t (a int); SELECT missing FROM #t; UPDATE obs_shop.orders SET @i = qty = 5;", "425")]
    // The column first.
    [InlineData(LaterColumn + " UPDATE obs_shop.orders SET @i = qty = 5;", "207 425")]
    [InlineData("WITH e AS (SELECT missing FROM obs_shop.orders) SELECT 1 AS y FROM e; UPDATE obs_shop.orders SET @i = qty = 5;", "207")]
    [InlineData("UPDATE obs_shop.orders SET @i = qty = 5 WHERE missing = 1;", "207")]
    public async Task Some_refusals_hide_the_error_of_a_later_column(string body, string errors) =>
        Assert.Equal(errors, await RefusedWith($"CREATE PROCEDURE obs_shop.p AS DECLARE @i tinyint, @x xml; {body}"));

    /// <summary>The number of each error the server gives as it refuses <paramref name="procedure"/>, in its order.</summary>
    private async Task<string> RefusedWith(string procedure)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        foreach (var batch in NotFoundTables)
            await scratch.ExecuteAsync(batch, token);
        return Errors(await Assert.ThrowsAsync<SqlException>(() => scratch.ExecuteAsync(procedure, token)));
    }

    /// <summary><c>ok</c>, or the number of each error the server gives, in its order.</summary>
    private static async Task<string> Created(Func<Task> create)
    {
        try
        {
            await create();
            return "ok";
        }
        catch (SqlException refused)
        {
            return Errors(refused);
        }
    }

    private static string Errors(SqlException refused) =>
        string.Join(' ', refused.Errors.Cast<SqlError>().Where(e => e.Class > 10).Select(e => e.Number.ToString(CultureInfo.InvariantCulture)));
}
