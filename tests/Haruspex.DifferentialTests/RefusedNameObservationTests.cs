using System.Globalization;
using System.Text.RegularExpressions;
using Haruspex.Cli;
using Haruspex.DifferentialTests.Server;
using Haruspex.SqlServer.Inference;
using Haruspex.SqlServer.Model;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Refusals that rest on two names being one, or being two (docs/decisions/0248-a-name-is-claimed-only-where-each-catalog-collation-agrees.md):
/// where haruspex says that SQL Server refuses a module, each database it may be of refuses it, with the error it names. Observed on SQL Server 2025.
/// </summary>
public partial class RefusedNameObservationTests(SqlServerFixture server)
{
    private const string Catalog = "SQL_Latin1_General_CP1_CI_AS";
    private const string CaseSensitive = "Latin1_General_100_CS_AS";
    private const string CaseInsensitive = "Latin1_General_100_CI_AS";
    private const string AccentInsensitive = "Latin1_General_100_CI_AI";

    /// <summary>The second spelling of <c>cafe</c>, and a name that is another under every collation.</summary>
    private static readonly string[] Seconds = ["cafe", "CAFE", "cafe ", "café", "other"];

    private static readonly (string Collation, string? Catalog)[] Databases =
        [(CaseSensitive, null), (CaseSensitive, Catalog), (CaseInsensitive, null), (AccentInsensitive, null), (AccentInsensitive, Catalog)];

    /// <summary>What the config file may say of the database's collation and its catalog's: each database, and those that several may be.</summary>
    private static readonly (string? Collation, string? Catalog)[] Declared =
    [
        (null, null), (CaseSensitive, null), (CaseInsensitive, null), (AccentInsensitive, null),
        .. Databases.Select(d => (d.Collation, d.Catalog ?? CatalogCollations.DatabaseDefault)),
    ];

    /// <summary>
    /// The modules, <c>{a}</c> and <c>{b}</c> being the two spellings, bracketed, and <c>{=b}</c> the second as it is. Those given no error are
    /// here for what may be claimed of them.
    /// </summary>
    public static TheoryData<string, string> Modules { get; } = new()
    {
        { "8120", "CREATE PROCEDURE dbo.p AS SELECT x.{b}, COUNT(*) AS n FROM (SELECT 1 AS {a}, 2 AS other) AS x GROUP BY x.{a};" },
        { "8120", "CREATE PROCEDURE dbo.p AS SELECT {b}, MAX(j) AS n FROM (SELECT 1 AS {a}, 2 AS j, 3 AS other) AS x;" },
        { "8120", "CREATE PROCEDURE dbo.p AS DECLARE @t TABLE ({a} int, j int, other int); SELECT {b}, COUNT(*) AS n FROM @t GROUP BY {a};" },
        { "8120", "CREATE PROCEDURE dbo.p AS SELECT {b} + 1 AS v, COUNT(*) AS n FROM (SELECT j.i AS {a}, j.i AS other FROM (SELECT 1 AS i) AS j) AS x GROUP BY {a} + 1 ORDER BY {b} + 1;" },
        { "8121", "CREATE PROCEDURE dbo.p AS SELECT COUNT(*) AS n FROM (SELECT 1 AS {a}, 2 AS other) AS x GROUP BY x.{a} HAVING x.{b} > 0;" },
        { "8127", "CREATE PROCEDURE dbo.p AS SELECT MAX(x.j) AS {a} FROM (SELECT 1 AS j, 2 AS {b}) AS x GROUP BY x.j ORDER BY {b};" },
        { "8127", "CREATE PROCEDURE dbo.p AS SELECT COUNT(*) AS n FROM (SELECT 1 AS {a}, 2 AS other) AS x GROUP BY x.{a} ORDER BY x.{b};" },
        { "145", "CREATE PROCEDURE dbo.p AS SELECT DISTINCT x.j AS {a} FROM (SELECT 1 AS j, 2 AS {b}) AS x ORDER BY {b};" },
        { "145", "CREATE PROCEDURE dbo.p AS SELECT DISTINCT x.{a} FROM (SELECT 1 AS {a}, 2 AS other) AS x ORDER BY x.{b};" },
        { "", "CREATE PROCEDURE dbo.p AS SELECT x.j AS {a} FROM (SELECT 1 AS j, 2 AS {b}) AS x UNION SELECT 3 ORDER BY {b};" },
        { "104", "CREATE PROCEDURE dbo.p AS SELECT x.j AS {a} FROM (SELECT 1 AS j, 2 AS {b}) AS x UNION SELECT 3 ORDER BY {b} + 1;" },
        { "305", "CREATE PROCEDURE dbo.p AS SELECT x.j AS {a} FROM (SELECT 1 AS j, CAST(N'<a/>' AS xml) AS {b}) AS x ORDER BY {b};" },
        { "408", "CREATE PROCEDURE dbo.p AS SELECT 1 AS {a} FROM (SELECT 1 AS i) AS x ORDER BY '{=b}';" },
        { "", "CREATE PROCEDURE dbo.p AS SELECT GROUPING(x.{b}) AS n FROM (SELECT 1 AS {a}, 2 AS other) AS x GROUP BY x.{a};" },
        { "4115", "CREATE PROCEDURE dbo.p AS SELECT TOP (x.{b}) x.{a} FROM (SELECT 1 AS {a}, 2 AS other) AS x;" },
        { "2705", "CREATE PROCEDURE dbo.p AS DECLARE @t TABLE ({a} int, {b} int);" },
        { "2705", "CREATE FUNCTION dbo.f() RETURNS @r TABLE ({a} int, {b} int) AS BEGIN RETURN END;" },
        { "8156", "CREATE PROCEDURE dbo.p AS SELECT 1 AS v FROM (SELECT 1 AS {a}, 2 AS {b}) AS x;" },
        { "8156", "CREATE PROCEDURE dbo.p AS SELECT 1 AS v FROM (SELECT 1, 2) AS x ({a}, {b});" },
        { "8156", "CREATE PROCEDURE dbo.p AS WITH c AS (SELECT 1 AS {a}, 2 AS {b}) SELECT 1 AS v FROM c;" },
        { "4506", "CREATE VIEW dbo.v AS SELECT 1 AS {a}, 2 AS {b};" },
        { "264", "CREATE PROCEDURE dbo.p AS DECLARE @t TABLE ({a} int, other int); UPDATE @t SET {a} = 1, {b} = 2;" },
        { "264", "CREATE PROCEDURE dbo.p AS DECLARE @t TABLE ({a} int, other int); INSERT @t ({a}, {b}) VALUES (1, 2);" },
        { "", "CREATE PROCEDURE dbo.p AS SELECT 1 AS {a}, 2 AS {b} FOR JSON PATH;" },
        { "264", "CREATE PROCEDURE dbo.p AS DECLARE @t TABLE ({a} int, other int); DELETE @t OUTPUT 1, 2 INTO @t ({a}, {b});" },
        { "", "CREATE PROCEDURE dbo.p AS DECLARE @t TABLE (cafe int, [café] int, other int); UPDATE @t SET {a} = 1, {b} = 2;" },
        { "", "CREATE PROCEDURE dbo.p AS DECLARE @t TABLE (cafe int, [café] int, other int); INSERT @t ({a}, {b}) VALUES (1, 2);" },
        { "", "CREATE PROCEDURE dbo.p AS DECLARE @t TABLE (cafe int, [café] int, other int); DELETE @t OUTPUT 1, 2 INTO @t ({a}, {b});" },
        { "", "CREATE PROCEDURE dbo.p AS DECLARE @t TABLE (cafe int, [café] int, other int); MERGE @t AS t USING (SELECT 1 AS i) AS s ON t.cafe = s.i WHEN MATCHED THEN UPDATE SET {a} = 1, {b} = 2 WHEN NOT MATCHED THEN INSERT ({a}, {b}) VALUES (1, 2);" },
        { "", "CREATE PROCEDURE dbo.p AS SELECT {b} FROM (SELECT 1 AS {a}) AS x CROSS JOIN (SELECT 2 AS {b}) AS y;" },
        { "", "CREATE PROCEDURE dbo.p AS SELECT {b}.i FROM (SELECT 1 AS i) AS {a};" },
        { "", "CREATE PROCEDURE dbo.p AS SELECT 1 AS v FROM (SELECT 1 AS i) AS {a} CROSS JOIN (SELECT 2 AS i) AS {b};" },
        { "", "CREATE PROCEDURE dbo.p AS SELECT {b} FROM (SELECT 1 AS {a}) AS x;" },
        { "", "CREATE PROCEDURE dbo.p AS SELECT j AS {a} FROM (SELECT 1 AS j) AS x ORDER BY {b};" },
    };

    [Theory]
    [MemberData(nameof(Modules))]
    public async Task What_is_refused_for_its_names_is_refused_by_each_database_it_may_be_of(string error, string module)
    {
        var answers = new Dictionary<(string Second, int Database), int?>();
        foreach (var (at, (collation, catalog)) in Databases.Index())
        {
            await using var scratch = await server.ScratchAsync(collation, catalog);
            foreach (var second in Seconds)
                answers[(second, at)] = await CreatedAsync(scratch, Filled(module, second));
        }

        var wrong = new List<string>();
        var claimed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var second in Seconds)
        {
            foreach (var (collation, catalog) in Declared)
            {
                foreach (var (said, numbered) in Claims(collation, catalog, Filled(module, second)))
                {
                    var numbers = Numbers().Match(said).Groups[1].Value.Split(" or ");
                    claimed.UnionWith(numbers);
                    wrong.AddRange(Databases.Index()
                        .Where(d => (collation is null || collation == d.Item.Collation) && (catalog is null || catalog == (d.Item.Catalog ?? CatalogCollations.DatabaseDefault)))
                        .Where(d => answers[(second, d.Index)] is not { } given || (numbered && !numbers.Contains(given.ToString(CultureInfo.InvariantCulture))))
                        .Select(d => $"[{second}] under {collation ?? "none"}/{catalog ?? "none"}: {said}\n    but {d.Item} gives {answers[(second, d.Index)]?.ToString(CultureInfo.InvariantCulture) ?? "no error"}"));
                }
            }
        }

        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
        if (error.Length > 0)
            Assert.Contains(error, claimed);
    }

    /// <summary>
    /// What haruspex says SQL Server refuses in a module, or can't find in it, and whether it names the error the server gives first: a column
    /// that isn't found may come after another error.
    /// </summary>
    private static List<(string Said, bool Numbered)> Claims(string? collation, string? catalog, string module)
    {
        using var dir = new TempDirectory();
        dir.File("m.sql", module);
        dir.File("q.sql", "CREATE PROCEDURE dbo.q AS SELECT 1 AS v;");
        var project = SqlProject.Load(dir.Path, collation, catalogCollation: catalog);

        // What the reader refuses isn't inferred (HAR1022).
        if (project.Diagnostics.Count > 0)
            return [];
        var outcome = project.Infer(project.Select([ObjectPattern.Parse("dbo.*")]).Procedures, HaruspexConfig.None("."));
        return [.. outcome.Diagnostics.Where(d => d.Code == InferenceCodes.RefusedObject || d.Code == InferenceCodes.ColumnNotFound).Select(d => (d.Message, d.Code == InferenceCodes.RefusedObject))];
    }

    private static string Filled(string module, string second) => module
        .Replace("{a}", "[cafe]", StringComparison.Ordinal)
        .Replace("{b}", $"[{second}]", StringComparison.Ordinal)
        .Replace("{=b}", second, StringComparison.Ordinal);

    /// <summary>The first error of creating a module, or null where it is created; it is gone after.</summary>
    private static async Task<int?> CreatedAsync(ScratchDatabase scratch, string module)
    {
        await using var connection = await scratch.OpenAsync(TestContext.Current.CancellationToken);
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(TestContext.Current.CancellationToken);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
#pragma warning disable CA2100 // An observation test's own module.
        command.CommandText = module;
#pragma warning restore CA2100
        try
        {
            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            return null;
        }
        catch (SqlException error)
        {
            return error.Errors[0].Number;
        }
    }

    [GeneratedRegex(@"\(error ([0-9]+(?: or [0-9]+)*)\)")]
    private static partial Regex Numbers();
}
