using System.Data;
using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What a call made from a procedure's old parameters does once a script has changed the procedure: a type that no longer holds may change the
/// value with no error, while a name, a missing parameter and an <c>OUTPUT</c> that no longer hold fail the call. Observed on SQL Server 2025, as
/// a driver calls a procedure. Decision 0261 rests on it.
/// </summary>
public class ChangedParameterObservationTests(SqlServerFixture server)
{
    private const string Rename = "EXEC sp_rename 'dbo.get_plant', 'spare'; EXEC sp_rename 'dbo.find_plant', 'get_plant';";

    /// <summary>How a script makes <c>dbo.get_plant</c> take <paramref name="parameters"/>: by an <c>ALTER</c>, or by renaming another procedure to it.</summary>
    private static string[] Change(string parameters, bool renamed) => renamed
        ? [$"CREATE PROCEDURE dbo.find_plant {parameters} AS SELECT @p AS p;", Rename]
        : [$"ALTER PROCEDURE dbo.get_plant {parameters} AS SELECT @p AS p;"];

    [Theory]
    [InlineData("nvarchar(20)", "nvarchar(3)", "larch", "lar")]
    [InlineData("nvarchar(20)", "varchar(20)", "\u4E2D", "?")]
    [InlineData("decimal(9,2)", "decimal(5,0)", "12.75", "13")]
    [InlineData("datetime2(7)", "date", "2026-03-04 05:06:07", "2026-03-04")]
    [InlineData("int", "nvarchar(20)", "7", "7")]
    [InlineData("nvarchar(20)", "int", "larch", "error 8114")]
    public async Task A_value_of_the_old_type_may_be_changed_with_no_error(string was, string now, string sent, string got)
    {
        foreach (var renamed in new[] { false, true })
            Assert.Equal(got, await CallAsync($"@p {was}", Change($"@p {now}", renamed), Old(was, sent)));
    }

    [Theory]
    [InlineData("@p int", "@p int, @more int", "error 201")]
    [InlineData("@p int, @near int = 0", "@p int, @near int", "error 201")]
    [InlineData("@p int, @near int", "@p int, @far int = 0", "error 8145", "@near")]
    [InlineData("@p int, @near int", "@p int", "error 8144", "@near")]
    [InlineData("@p int, @seen int OUTPUT", "@p int, @seen int", "error 8162", "@seen", true)]
    public async Task A_name_a_default_or_an_output_that_no_longer_holds_fails_the_call(string was, string now, string got, string? other = null, bool output = false)
    {
        SqlParameter[] sent = other is null ? [] : [new SqlParameter(other, SqlDbType.Int) { Value = 1, Direction = output ? ParameterDirection.InputOutput : ParameterDirection.Input }];
        foreach (var renamed in new[] { false, true })
            Assert.Equal(got, await CallAsync(was, Change(now, renamed), [new SqlParameter("@p", SqlDbType.Int) { Value = 7 }, .. sent.Select(Copy)]));
    }

    [Fact]
    public async Task A_query_s_parameter_of_a_changed_function_s_old_type_is_cut_with_no_error()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync("CREATE FUNCTION dbo.tall(@h nvarchar(20)) RETURNS nvarchar(20) AS BEGIN RETURN @h; END;", token);
        await scratch.ExecuteAsync("ALTER FUNCTION dbo.tall(@h nvarchar(3)) RETURNS nvarchar(20) AS BEGIN RETURN @h; END;", token);
        await using var connection = await scratch.OpenAsync(token);
        await using var command = new SqlCommand("SELECT dbo.tall(@a);", connection);
        command.Parameters.Add("@a", SqlDbType.NVarChar, 20).Value = "larch";

        Assert.Equal("lar", await command.ExecuteScalarAsync(token));
    }

    /// <summary>A parameter belongs to one command, so each call has its own.</summary>
    private static SqlParameter Copy(SqlParameter one) => new(one.ParameterName, one.SqlDbType) { Value = one.Value, Direction = one.Direction };

    /// <summary>The parameter as a client binds it from the old declaration.</summary>
    private static SqlParameter Old(string type, string sent) => type switch
    {
        "nvarchar(20)" => new SqlParameter("@p", SqlDbType.NVarChar, 20) { Value = sent },
        "decimal(9,2)" => new SqlParameter("@p", SqlDbType.Decimal) { Precision = 9, Scale = 2, Value = decimal.Parse(sent, CultureInfo.InvariantCulture) },
        "datetime2(7)" => new SqlParameter("@p", SqlDbType.DateTime2) { Scale = 7, Value = DateTime.Parse(sent, CultureInfo.InvariantCulture) },
        "int" => new SqlParameter("@p", SqlDbType.Int) { Value = int.Parse(sent, CultureInfo.InvariantCulture) },
        _ => throw new ArgumentException($"No parameter of {type}.", nameof(type)),
    };

    /// <summary>What <c>dbo.get_plant</c>, made to take <paramref name="was"/> and then changed, gives a call with the parameters given: its value, or the error.</summary>
    private async Task<string?> CallAsync(string was, string[] change, params SqlParameter[] given)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await scratch.ExecuteAsync($"CREATE PROCEDURE dbo.get_plant {was} AS SELECT @p AS p;", token);
        foreach (var batch in change)
            await scratch.ExecuteAsync(batch, token);

        await using var connection = await scratch.OpenAsync(token);
        await using var command = new SqlCommand("dbo.get_plant", connection) { CommandType = CommandType.StoredProcedure };
        command.Parameters.AddRange(given);
        try
        {
            return await command.ExecuteScalarAsync(token) switch
            {
                DateTime date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                var value => Convert.ToString(value, CultureInfo.InvariantCulture),
            };
        }
        catch (SqlException e)
        {
            return $"error {e.Number}";
        }
    }
}
