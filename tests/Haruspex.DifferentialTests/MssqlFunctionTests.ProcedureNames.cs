using System.Text.Json;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// A procedure whose schema and name hold characters T-SQL quotes is called through its function: executed by its name with every
/// part bracketed, which the pinned driver accepts and the server reads as the procedure's own parts, and its table types sent by
/// their schema and name apart, as they are
/// (docs/decisions/0222-a-procedure-is-executed-by-its-name-with-every-part-bracketed.md).
/// </summary>
public partial class MssqlFunctionTests
{
    // A space, a quote, a semicolon, a hyphen, a dot, a bracket and a double quote, in the schema and in each name.
    private const string AwkwardSchema = """[my l'ab;x-y.z]]"]""";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_procedure_whose_names_hold_awkward_characters_is_called_through_its_function(bool valibot)
    {
        string[] types =
        [
            $"CREATE SCHEMA {AwkwardSchema};",
            $"""CREATE TYPE {AwkwardSchema}.[row list; a-b.c]]'"[] AS TABLE ([a b.c]]'"[] int NOT NULL);""",
        ];
        string[] procedures =
        [
            $"CREATE PROCEDURE {AwkwardSchema}.[two words] AS SELECT N'two words' AS who;",
            $"""CREATE PROCEDURE {AwkwardSchema}.[it's;get-order.v2]]"x[y] AS SELECT N'it''s' AS who;""",
            $"""CREATE PROCEDURE {AwkwardSchema}.[sum rows] @rows {AwkwardSchema}.[row list; a-b.c]]'"[] READONLY AS SELECT SUM([a b.c]]'"[]) AS total FROM @rows;""",
        ];
        var rows = new[] { new Dictionary<string, object?> { ["a b.c]'\"["] = 5 }, new Dictionary<string, object?> { ["a b.c]'\"["] = 6 } };

        // As RunWithTypes, outside the schema outlet: the types are created first and committed.
        var token = TestContext.Current.CancellationToken;
        await using var database = await server.ScratchAsync();
        foreach (var type in types)
            await database.ExecuteAsync(type, token);
        var module = InferProcedure.Infer("*.*", [.. types.Concat(procedures).Select((sql, i) => ($"p{i}.sql", sql))]);
        var responses = await GeneratedFunctions.RunAsync(
            server,
            module,
            procedures,
            [
                new("two words", "twoWords"),
                new("it's", "itSGetOrderV2XY"),
                new("sum rows", "sumRows", Params(("rows", rows))),
            ],
            token,
            committed: database,
            valibot: valibot);

        Assert.All(responses, r => Assert.True(r.Error is null, $"{r.Name}: {r.Error}"));
        Assert.Equal(
            ["""[{"who":"two words"}]""", """[{"who":"it's"}]""", """[{"total":11}]"""],
            responses.Select(r => JsonSerializer.Serialize(r.Value, Relaxed)));
    }
}
