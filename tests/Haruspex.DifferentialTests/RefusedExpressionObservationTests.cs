using System.Globalization;
using System.Text.RegularExpressions;
using Haruspex.DifferentialTests.Server;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Where a module holds an expression SQL Server refuses for its type, the server refuses to create it whatever kind it is, and haruspex
/// warns of it with the server's first error (docs/decisions/0235). <see cref="CastGridTests"/> holds each pair of types.
/// </summary>
public partial class RefusedExpressionObservationTests(SqlServerFixture server)
{
    private const string Schema = """
        CREATE TABLE dbo.g (id int NOT NULL PRIMARY KEY, i int NULL, d date NULL, dt datetime NULL, bt bit NULL, f float NULL, x xml NULL, v varchar(10) NULL, vm varchar(max) NULL, tx text NULL, sv sql_variant NULL);
        GO
        CREATE TABLE dbo.w (a int NULL, b date NULL, c xml NULL);
        GO
        """;

    /// <summary>Queries of one column, z, that every kind of module can hold.</summary>
    private static readonly string[] Queries =
    [
        // A conversion the server doesn't make, and beside each a neighbour it makes.
        "SELECT CAST(1 AS date) AS z FROM dbo.g", "SELECT CAST(g.i AS date) AS z FROM dbo.g AS g", "SELECT TRY_CAST(g.i AS date) AS z FROM dbo.g AS g", "SELECT CONVERT(xml, g.d) AS z FROM dbo.g AS g",
        "SELECT CONVERT(int, g.d, 112) AS z FROM dbo.g AS g", "SELECT CAST(g.vm AS sql_variant) AS z FROM dbo.g AS g", "SELECT CAST(g.i AS datetime) AS z FROM dbo.g AS g", "SELECT TRY_CAST('zz' AS date) AS z FROM dbo.g",
        "SELECT CAST(NULL AS date) AS z FROM dbo.g", "SELECT CAST(g.d AS datetime) AS z FROM dbo.g AS g", "SELECT CAST(CAST(g.vm AS varchar(8000)) AS sql_variant) AS z FROM dbo.g AS g", "SELECT CAST(REPLICATE(g.vm, 2) AS date) AS z FROM dbo.g AS g",

        // Where nothing reaches it or reads it.
        "SELECT 5 AS z FROM dbo.g AS g WHERE 1 = 0 AND CAST(g.i AS date) IS NULL", "SELECT CASE WHEN 1 = 0 THEN CAST(CAST(1 AS date) AS varchar(10)) ELSE 'a' END AS z FROM dbo.g", "SELECT 5 AS z WHERE EXISTS (SELECT CAST(1 AS date) FROM dbo.g)",
        "SELECT 5 AS z FROM (SELECT CAST(g.i AS date) AS e FROM dbo.g AS g) AS q", "WITH c AS (SELECT CAST(g.i AS date) AS e FROM dbo.g AS g) SELECT 5 AS z FROM c",

        // An inner expression before the one around it, the left before the right, and the clauses in their order.
        "SELECT CAST(CAST(g.i AS date) AS int) AS z FROM dbo.g AS g", "SELECT CAST(g.f % 2 AS date) AS z FROM dbo.g AS g", "SELECT CAST(g.i AS date) + 1 AS z FROM dbo.g AS g", "SELECT g.f % 2 + DATEPART(year, CAST(g.i AS date)) AS z FROM dbo.g AS g",
        "SELECT DATEPART(year, CAST(g.i AS date)) + g.f % 2 AS z FROM dbo.g AS g", "SELECT CAST(g.i AS date) AS z FROM dbo.g AS g WHERE g.f % 2 = 1", "SELECT g.f % 2 AS z FROM dbo.g AS g WHERE CAST(1 AS date) IS NULL",
        "SELECT g.f % 2 AS z FROM dbo.g AS g JOIN dbo.g AS h ON CAST(h.i AS date) = g.d", "SELECT CAST(g.i AS date) AS z FROM dbo.g AS g UNION ALL SELECT g.f % 2 FROM dbo.g AS g", "SELECT g.f % 2 AS z FROM dbo.g AS g UNION ALL SELECT CAST(g.i AS date) FROM dbo.g AS g",
        "SELECT ISNULL(1, CAST(1 AS date)) AS z FROM dbo.g", "SELECT ISNULL(g.i, g.d) AS z FROM dbo.g AS g WHERE CAST(1 AS date) IS NULL",

        // Over a name that isn't there.
        "SELECT CAST(1 AS date) AS z FROM dbo.nowhere", "SELECT CAST(n.i AS date) AS z FROM dbo.nowhere AS n",
    ];

    /// <summary>Statements of a procedure and a trigger.</summary>
    private static readonly string[] Statements =
    [
        "DECLARE @n int = CAST(1 AS date)", "DECLARE @n int; SET @n = CAST(1 AS date)", "IF CAST(1 AS date) IS NULL PRINT 1", "WHILE CAST(1 AS date) IS NULL BREAK", "PRINT CAST(1 AS date)", "RETURN; SELECT CAST(1 AS date) AS z",
        "BEGIN TRY SELECT CAST(1 AS date) AS z; END TRY BEGIN CATCH SELECT 1 AS z; END CATCH", "INSERT dbo.w (a) SELECT CAST(g.i AS date) FROM dbo.g AS g", "INSERT dbo.w (a, b) VALUES (CAST(1 AS date), 1)", "UPDATE dbo.w SET a = b, b = CAST(1 AS date)", "DELETE dbo.w WHERE CAST(a AS date) = b",
        "DECLARE @t TABLE (i int, y AS (CAST(i AS date))); SELECT 5 AS z", "DECLARE @t TABLE (i int CHECK (CAST(i AS date) IS NULL)); SELECT 5 AS z", "DECLARE @t TABLE (i date DEFAULT CAST(1 AS date)); SELECT 5 AS z", "DECLARE c CURSOR FOR SELECT CAST(1 AS date) AS z",
        "SELECT CAST(1 AS date) AS y; SELECT CAST(1 AS float) % 2 AS z", "SELECT CAST(1 AS float) % 2 AS z; SELECT CAST(1 AS date) AS y", "SELECT 5 AS z FROM dbo.nowhere; SELECT CAST(1 AS date) AS y",

        // The server leaves these until they run.
        "EXEC (N'SELECT CAST(1 AS date) AS z')", "CREATE TABLE #t (i int, y AS (CAST(i AS date))); SELECT 5 AS z", "CREATE TABLE #t (i int); SELECT CAST(t.i AS date) AS z FROM #t AS t",
    ];

    [Theory]
    [InlineData(100)]
    [InlineData(110)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_module_with_a_refused_expression_is_warned_of_with_the_server_s_first_error(int level)
    {
        var token = TestContext.Current.CancellationToken;
        var modules = Modules();
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        foreach (var batch in Batches().Split(Schema).Where(b => !string.IsNullOrWhiteSpace(b)))
            await scratch.ExecuteAsync(batch, token);
        await using var session = await scratch.SessionAsync(token);

        var warned = RefusedModules.Warned(Schema, modules.Select(m => m.Definition), level);
        var differences = new List<string>();
        var refused = 0;
        foreach (var (name, definition) in modules)
        {
            var error = await RefusedModules.FirstError(session, definition, token);
            refused += error is null ? 0 : 1;
            var said = warned.GetValueOrDefault(name);

            // Beside a name that isn't there a refusal isn't sure, and nothing is warned of (decision 0225).
            if (definition.Contains("nowhere", StringComparison.Ordinal))
                error = null;
            if (said != error && !(said == "257 or 260" && error is "257" or "260"))
                differences.Add($"{definition.ReplaceLineEndings(" ")}: haruspex {said ?? "says nothing"}, SQL Server {error ?? "creates it"}");
        }

        Assert.True(differences.Count == 0, $"{differences.Count} of {modules.Count} differ:\n" + string.Join("\n", differences));
        Assert.InRange(refused, 1, modules.Count - 1);
    }

    /// <summary>Each query in a view, two functions, a procedure and a trigger, and each statement in a procedure and a trigger.</summary>
    private static List<(string Name, string Definition)> Modules()
    {
        var modules = new List<(string, string)>();
        void Add(string kind, Func<string, string> definition)
        {
            var name = string.Create(CultureInfo.InvariantCulture, $"dbo.{kind}{modules.Count}");
            modules.Add((name, definition(name)));
        }

        foreach (var query in Queries)
        {
            Add("v", n => $"CREATE VIEW {n} AS {query}");
            Add("i", n => $"CREATE FUNCTION {n}() RETURNS TABLE AS RETURN {query}");
            Add("p", n => $"CREATE PROCEDURE {n} AS {query}");
            Add("t", n => $"CREATE TRIGGER {n} ON dbo.w AFTER UPDATE AS {query}");

            // A WITH can't stand in an EXISTS.
            if (!query.StartsWith("WITH", StringComparison.Ordinal))
            {
                Add("m", n => $"CREATE FUNCTION {n}() RETURNS @r TABLE (z int) AS BEGIN INSERT INTO @r (z) SELECT 1 WHERE EXISTS ({query}); RETURN; END");
                Add("s", n => $"CREATE FUNCTION {n}() RETURNS int AS BEGIN IF EXISTS ({query}) RETURN 1; RETURN 0; END");
            }
        }

        foreach (var statement in Statements)
        {
            Add("p", n => $"CREATE PROCEDURE {n} AS {statement}");
            Add("t", n => $"CREATE TRIGGER {n} ON dbo.w AFTER UPDATE AS {statement}");
        }

        return modules;
    }

    [GeneratedRegex(@"^GO\r?$", RegexOptions.Multiline)]
    private static partial Regex Batches();
}
