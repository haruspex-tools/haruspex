using System.Globalization;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>What SQL Server says of a module that declares a variable of <c>text</c>, <c>ntext</c> or <c>image</c>, or something else of one (docs/decisions/0296).</summary>
public class RefusedVariableTypeObservationTests(SqlServerFixture server)
{
    [Theory]
    [InlineData(100)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_variable_of_a_type_no_variable_has_is_refused_by_its_place_among_the_variables(int level)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        await using var session = await scratch.SessionAsync(token);
        foreach (var batch in LongVariables.Schema.Split("GO\n", StringSplitOptions.RemoveEmptyEntries))
            Assert.Null(await RefusedModules.FirstError(session, batch, token));
        var wrong = new List<string>();
        foreach (var (module, error) in LongVariables.Modules.Concat(LongVariables.Bodies.Select(b => ($"CREATE PROCEDURE dbo.p AS {b.Body}", b.Error))))
        {
            var given = await RefusedModules.FirstError(session, module, token);
            if (given != error?.ToString(CultureInfo.InvariantCulture))
                wrong.Add($"{module}: {given ?? "created"}");

            // haruspex names the variable's error beside a type that isn't there, and the server gives it where that type is.
            if (given == "2715" && await RefusedModules.FirstError(session, module.Replace("dbo.broken", "dbo.whole", StringComparison.Ordinal), token) is var alone and not "2739")
                wrong.Add($"{module}: {alone} where its other type is there");
            foreach (var kind in given is null ? new[] { "PROCEDURE", "FUNCTION", "TRIGGER" } : [])
                await RefusedModules.FirstError(session, $"DROP {kind} IF EXISTS dbo.p", token);
        }

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }
}
