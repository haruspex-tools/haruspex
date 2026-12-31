using System.Globalization;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>What SQL Server says of a module that uses a variable it doesn't declare, wherever that stands (docs/decisions/0296).</summary>
public class UndeclaredVariableObservationTests(SqlServerFixture server)
{
    [Theory]
    [InlineData(100)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_variable_that_is_not_declared_is_refused_before_all_but_what_the_parser_finds_first(int level)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        await using var session = await scratch.SessionAsync(token);
        foreach (var batch in UndeclaredVariables.Schema.Split("GO\n", StringSplitOptions.RemoveEmptyEntries))
            Assert.Null(await RefusedModules.FirstError(session, batch, token));
        var wrong = new List<string>();
        foreach (var (module, error) in UndeclaredVariables.Modules.Concat(UndeclaredVariables.Bodies.Select(b => ($"CREATE PROCEDURE dbo.p AS {b.Body}", b.Error))))
        {
            var given = await RefusedModules.FirstError(session, module, token);
            if (given != error?.ToString(CultureInfo.InvariantCulture))
                wrong.Add($"{module}: {given ?? "created"}");
            foreach (var kind in given is null ? new[] { "PROCEDURE", "FUNCTION", "TRIGGER" } : [])
                await RefusedModules.FirstError(session, $"DROP {kind} IF EXISTS dbo.p", token);
        }

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }
}
