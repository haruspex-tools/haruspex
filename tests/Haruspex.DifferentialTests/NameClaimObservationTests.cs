using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Haruspex.Ir;
using Microsoft.Data.SqlClient;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Claims that rest on which name another one is: what a procedure returns in a database of each collation, beside what haruspex says
/// of it. Each was claimed wrongly while names were compared by a rule of their own. Observed on SQL Server 2025.
/// </summary>
public class NameClaimObservationTests(SqlServerFixture server)
{
    private const string Catalog = "SQL_Latin1_General_CP1_CI_AS";

    /// <summary>The batches that make the database, its rows' too, and then the procedure <c>dbo.p</c>.</summary>
    private sealed record Case(string Collation, string? Catalog, string Returned, params string[] Batches);

    private static readonly Dictionary<string, Case> Cases = new(StringComparer.Ordinal)
    {
        ["an outer column, where the catalog ignores case"] = new(
            "Latin1_General_100_CS_AS", Catalog, "NULL",
            "CREATE TABLE dbo.a (V int NOT NULL);", "CREATE TABLE dbo.b (v int NULL);", "INSERT dbo.a VALUES (1); INSERT dbo.b VALUES (NULL);",
            "CREATE PROCEDURE dbo.p AS SELECT x.r FROM dbo.a CROSS APPLY (SELECT V AS r FROM dbo.b) AS x;"),
        ["an outer column, where the catalog heeds accents"] = new(
            "Latin1_General_100_CI_AI", Catalog, "NULL",
            "CREATE TABLE dbo.a (café int NULL);", "CREATE TABLE dbo.b (cafe int NOT NULL);", "INSERT dbo.a VALUES (NULL); INSERT dbo.b VALUES (1);",
            "CREATE PROCEDURE dbo.p AS SELECT x.r FROM dbo.a CROSS APPLY (SELECT café AS r FROM dbo.b) AS x;"),
    };

    public static TheoryData<string> Names => [.. Cases.Keys];

    [Theory]
    [MemberData(nameof(Names))]
    public async Task What_is_said_of_a_procedure_holds_of_what_it_returns(string name)
    {
        var token = TestContext.Current.CancellationToken;
        var (collation, catalog, returned, batches) = Cases[name];
        await using var scratch = await server.ScratchAsync(collation, catalog);
        foreach (var batch in batches)
            await scratch.ExecuteAsync(batch, token);
        await using var connection = await scratch.OpenAsync(token);
        await using var command = new SqlCommand("EXEC dbo.p;", connection);
        await using var reader = await command.ExecuteReaderAsync(token);
        var rows = new List<string>();
        while (await reader.ReadAsync(token))
            rows.Add(await reader.IsDBNullAsync(0, token) ? "NULL" : Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)!);
        Assert.Equal(returned, string.Join(", ", rows));

        // Both with the catalog's collation declared and without, which is all a folder of scripts says.
        foreach (var said in new[] { catalog, null })
        {
            var scripts = batches.Where(b => !b.StartsWith("INSERT", StringComparison.Ordinal)).Select((b, i) => ($"{i.ToString("00", CultureInfo.InvariantCulture)}.sql", b));
            var document = InferProcedure.InferUnder(collation, said, "dbo.p", [.. scripts]);
            Assert.Null(Broken(document, rows));
        }
    }

    /// <summary>The claim the rows break, or null when each holds: the count of rows, and the field's nullability, length and values.</summary>
    private static string? Broken(IrDocument document, List<string> rows)
    {
        if (document.Objects.Single(o => o.ToString().Contains("dbo.p", StringComparison.Ordinal)).Results is not [var result, ..])
            return null;
        var field = Fields(document)[0];
        if (result.Cardinality is IrCardinality.One or IrCardinality.AtMostOne && rows.Count > 1)
            return $"{result.Cardinality} row, of {rows.Count.ToString(CultureInfo.InvariantCulture)}";
        if (result.Cardinality is IrCardinality.One && rows.Count == 0)
            return "one row, of none";
        if (!field.Nullable && rows.Contains("NULL"))
            return "never NULL";
        if (field.Type is not IrScalar scalar)
            return null;
        var values = rows.Where(r => r != "NULL").ToList();
        if (scalar.Facets?.Values is { } set && values.Find(v => !set.Items.Any(i => i.Text == v)) is { } other)
            return $"a set of values without {other}";
        return scalar.Facets?.Length is { IsFixed: true, Value: var length } && values.Find(v => v.Length != length) is { } shorter ? $"{length} characters, of {shorter}" : null;
    }
}
