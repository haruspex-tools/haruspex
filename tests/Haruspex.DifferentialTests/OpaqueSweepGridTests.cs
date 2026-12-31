using System.Globalization;
using System.Text.Json;
using Haruspex.DifferentialTests.Server;
using Haruspex.Ir;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// What haruspex claims of a value it has no scalar type for (<see cref="OpaqueSweep"/>), against the values SQL Server gives:
/// one claimed never null is never NULL, JSON text parses, and a typed one is of its type and within its length.
/// </summary>
public class OpaqueSweepGridTests(SqlServerFixture server)
{
    [Fact]
    public async Task Each_claim_over_a_value_of_no_scalar_type_holds_of_every_row()
    {
        await server.RequireAsync();
        var cancel = TestContext.Current.CancellationToken;
        var claims = OpaqueSweep.Infer().Where(s => !s.IsNothing && server.CanRead(s.Use.Body, OpaqueSweep.JsonColumns)).ToList();
        var rows = OpaqueSweep.RowsOf(server.Has(ServerFeature.JsonType));

        // Two claims known to be false, which must be reported: 'zz' is no JSON, and NULL is no value.
        var jsonCanary = new OpaqueSweep.Said(new("canary", "json", "SELECT 'zz' AS e FROM dbo.g"), new IrField("e", new IrJsonText(), IrPresence.Always, []), 0);
        var nullCanary = new OpaqueSweep.Said(new("canary", "null", "SELECT NULLIF(id, 3) AS e FROM dbo.g"), new IrField("e", new IrUnknownType(IrUnknownReason.UnsupportedExpression), IrPresence.Always, []), 1);
        claims.AddRange([jsonCanary, nullCanary]);

        await using var session = await server.ReadAsync(cancel);
        await using (var setup = session.Command(Temporary(server.WithTypesItHas(OpaqueSweep.Table)) + "\n" + string.Join("\n", rows.Select(Temporary))
            + string.Concat(rows.Select((_, k) => $"\nSELECT * INTO #g{Number(k)} FROM #g WHERE id = {Number(k)};"))))
        {
            await setup.ExecuteNonQueryAsync(cancel);
        }

        var json = new HashSet<string>();
        var broken = new HashSet<(OpaqueSweep.Said Claim, string Problem)>();
        var ran = 0;
        foreach (var claim in claims)
        {
            // An error ends the statement for every row, so what fails over the whole table is read again a row at a time.
            var (problems, gaveRows, failed) = await Run(session, claim, Temporary(claim.Use.Body), cancel);
            broken.UnionWith(problems.Select(p => (claim, p)));
            for (var k = 0; failed && k < rows.Count; k++)
            {
                var (alone, gaveRow, _) = await Run(session, claim, claim.Use.Body.Replace("dbo.g", $"#g{Number(k)}", StringComparison.Ordinal), cancel);
                broken.UnionWith(alone.Select(p => (claim, p)));
                gaveRows |= gaveRow;
            }

            ran += gaveRows ? 1 : 0;
            if (gaveRows && claim.Field?.Type is IrJsonText)
                json.Add(claim.Use.Taker);
        }

        Assert.Contains((jsonCanary, "not JSON: zz"), broken);
        Assert.Contains((nullCanary, "NULL"), broken);
        broken.RemoveWhere(b => b.Claim == jsonCanary || b.Claim == nullCanary);
        Assert.True(broken.Count == 0, $"{Number(broken.Count)} problems in {Number(claims.Count)} claims, {Number(ran)} of which gave a row:\n"
            + string.Join("\n", broken.Select(b => $"{b.Claim.Use.Taker} over {b.Claim.Use.Operand}, claimed {b.Claim.Claim}: {b.Problem}")));

        // Some are claimed to keep JSON only of a value of the type json, which 2022 has none of.
        var unclaimed = server.Has(ServerFeature.JsonType) ? [] : OpaqueSweep.KeepJson.Except(claims.Where(c => c.Field?.Type is IrJsonText).Select(c => c.Use.Taker));
        Assert.Equal(OpaqueSweep.AlwaysAnError.Union(unclaimed).Order(StringComparer.Ordinal), OpaqueSweep.KeepJson.Except(json).Order(StringComparer.Ordinal));
        Assert.True(ran > claims.Count / 2, $"Only {Number(ran)} of {Number(claims.Count)} claims gave a row.");
    }

    /// <summary>Reads one claim's rows, and gives where they break it, whether there was one, and whether an error ended it.</summary>
    private static async Task<(List<string> Problems, bool GaveRows, bool Failed)> Run(ReadSession session, OpaqueSweep.Said claim, string body, CancellationToken cancel)
    {
        var (problems, gaveRows) = (new List<string>(), false);
        try
        {
            await using var command = session.Command("DROP TABLE IF EXISTS #o;\n" + body + ";");
            await using var reader = await command.ExecuteReaderAsync(cancel);
            while (await reader.ReadAsync(cancel))
            {
                gaveRows = true;
                if (await reader.IsDBNullAsync(0, cancel))
                {
                    if (claim.Field is { Nullable: false })
                        problems.Add("NULL");
                }
                else if (Problem(claim.Field?.Type, reader) is { } problem)
                {
                    problems.Add(problem);
                }
            }

            return (problems, gaveRows, false);
        }
        catch (SqlException)
        {
            return (problems, gaveRows, true);
        }
    }

    private static string? Problem(IrType? claimed, SqlDataReader reader)
    {
        switch (claimed)
        {
            case IrJsonText:
                if (reader.GetFieldType(0) != typeof(string))
                    return $"not text but {reader.GetDataTypeName(0)}";
                return IsJson(reader.GetString(0)) ? null : $"not JSON: {reader.GetString(0)}";
            case IrScalar scalar:
                var given = reader.GetDataTypeName(0);
                if (scalar.Sql?.Split('(')[0] is { } type && type != given && (type, given) is not ("numeric", "decimal"))
                    return $"of type {given}";
                return scalar.Facets?.Length is { } length && reader.GetValue(0) is string text && text.Length > length.Value ? $"{Number(text.Length)} characters long" : null;
            default:
                return null;
        }
    }

    private static bool IsJson(string text)
    {
        try
        {
            using var parsed = JsonDocument.Parse(text);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string Temporary(string sql) => sql.Replace("dbo.g", "#g", StringComparison.Ordinal);

    private static string Number(int n) => n.ToString(CultureInfo.InvariantCulture);
}
