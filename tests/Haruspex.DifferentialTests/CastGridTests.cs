using System.Globalization;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Which conversions a module is refused for (529), of every built-in type and the NULL literal to every other, under <c>CAST</c>,
/// <c>CONVERT</c> with and without a style, <c>TRY_CAST</c> and <c>TRY_CONVERT</c>, is what haruspex warns of (docs/decisions/0235).
/// </summary>
public class CastGridTests(SqlServerFixture server)
{
    /// <summary>The types haruspex gives no expression, so that it says nothing of them.</summary>
    private static readonly string[] Clr = ["geography", "geometry", "hierarchyid"];

    private static readonly string[] Types =
    [
        "bit", "tinyint", "smallint", "int", "bigint", "decimal(9,2)", "numeric(9,2)", "money", "smallmoney", "float", "real", "char(5)", "varchar(20)", "varchar(max)", "nchar(5)", "nvarchar(20)", "nvarchar(max)",
        "binary(8)", "varbinary(8)", "varbinary(max)", "date", "time(3)", "datetime", "smalldatetime", "datetime2(3)", "datetimeoffset(3)", "uniqueidentifier", "text", "ntext", "image", "xml", "json",
        "sql_variant", "timestamp", "vector(3)", .. Clr,
    ];

    private static readonly string[] Forms = ["CAST({0} AS {1})", "CONVERT({1}, {0})", "CONVERT({1}, {0}, 1)", "TRY_CAST({0} AS {1})", "TRY_CONVERT({1}, {0})"];

    [Theory]
    [InlineData(100)]
    [InlineData(110)]
    [InlineData(120)]
    [InlineData(130)]
    [InlineData(140)]
    [InlineData(150)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task Each_pair_of_types_is_cast_or_refused_as_haruspex_says(int level)
    {
        var token = TestContext.Current.CancellationToken;
        var table = $"CREATE TABLE dbo.g ({string.Join(", ", Types.Select((t, i) => $"c{i} {t}{(t == "timestamp" ? "" : " NULL")}"))});";
        (string Written, string Type)[] values = [.. Types.Select((t, i) => ($"c{i}", t)), ("NULL", "NULL")];

        // TRY_CONVERT is no function at 100 (195), whatever it is given.
        var casts = (from form in Forms
                     where level > 100 || !form.StartsWith("TRY_CONVERT", StringComparison.Ordinal)
                     from value in values
                     from to in Types
                     select (Text: string.Format(CultureInfo.InvariantCulture, form, value.Written, to), From: value.Type, To: to)).ToList();
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        await scratch.ExecuteAsync(table, token);
        await using var session = await scratch.SessionAsync(token);
        var warned = RefusedModules.Warned(table, [.. casts.Select((c, i) => $"CREATE PROCEDURE dbo.p{i} AS SELECT {c.Text} AS z FROM dbo.g;")], level);

        // 529 ends the server's checking of a body, so each cast is created in a procedure of its own.
        var errors = await RefusedModules.OnlyErrors(session, [.. casts.Select(c => $"CREATE OR ALTER PROCEDURE dbo.one AS SELECT {c.Text} AS z FROM dbo.g;")], token);

        var differences = new List<string>();
        for (var i = 0; i < casts.Count; i++)
        {
            var error = errors[i];
            var said = warned.GetValueOrDefault($"dbo.p{i}");
            if (said != error && !(said is null && (Clr.Contains(casts[i].From) || Clr.Contains(casts[i].To))))
                differences.Add($"{casts[i].From} to {casts[i].To}, {casts[i].Text}: haruspex {said ?? "says nothing"}, SQL Server {error ?? "takes it"}");
        }

        Assert.True(differences.Count == 0, $"{differences.Count} of {casts.Count} differ at {level}:\n" + string.Join("\n", differences));
        Assert.InRange(errors.Count(e => e is null), 1, casts.Count - 1);
    }
}
