using System.Globalization;
using System.Text.RegularExpressions;
using Haruspex.Cli;
using Haruspex.DifferentialTests.Server;
using Haruspex.SqlServer.Inference;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Where an operator that doesn't take its operands' types stands in a module, SQL Server refuses to create it, and haruspex warns of
/// it with the server's first error: in each kind of module, each clause of each statement, whichever of several refusals comes
/// first, and only where the statement isn't deferred for a name that isn't there (docs/decisions/0233).
/// </summary>
public partial class RefusedOperatorObservationTests(SqlServerFixture server)
{
    private const string Schema = """
        CREATE TABLE dbo.g (id int NOT NULL PRIMARY KEY, i int NULL, f float NULL, d date NULL, x xml NULL, v varchar(20) NULL, dc decimal(9,2) NULL);
        GO
        CREATE TABLE dbo.h (id int NOT NULL PRIMARY KEY, i int NULL, f date NULL, d float NULL);
        GO
        CREATE VIEW dbo.fine AS SELECT id, f, d FROM dbo.g;
        GO
        """;

    /// <summary>Queries, refused or not, each put in every kind of module.</summary>
    private static readonly string[] Queries =
    [
        "SELECT g.f % 2 AS z FROM dbo.g AS g", "SELECT 5 AS z FROM dbo.g AS g WHERE g.d = 1", "SELECT 5 AS z FROM dbo.g AS g WHERE 1 = 0 AND g.d = 1", "SELECT 5 AS z FROM dbo.g AS g JOIN dbo.h AS h ON g.d = h.id",
        "SELECT 5 AS z FROM dbo.g AS g LEFT JOIN (dbo.h AS h JOIN dbo.g AS k ON k.d = h.id) ON g.id = h.id", "SELECT COUNT(*) AS z FROM dbo.g AS g GROUP BY g.f % 2", "SELECT COUNT(*) AS z FROM dbo.g AS g HAVING MAX(g.d) = 1",
        "SELECT TOP (CAST(1 AS float) % 2) 5 AS z FROM dbo.g AS g", "SELECT ROW_NUMBER() OVER (ORDER BY g.f % 2) AS z FROM dbo.g AS g", "SELECT SUM(g.f & 1) AS z FROM dbo.g AS g", "SELECT ISNULL(g.f & 1, 0) AS z FROM dbo.g AS g",
        "SELECT CASE WHEN g.d = 1 THEN 1 END AS z FROM dbo.g AS g", "SELECT CASE g.d WHEN 1 THEN 1 END AS z FROM dbo.g AS g", "SELECT NULLIF(g.d, 1) AS z FROM dbo.g AS g", "SELECT IIF(g.d = 1, 1, 0) AS z FROM dbo.g AS g",
        "SELECT 5 AS z FROM dbo.g AS g WHERE g.d IN (1)", "SELECT 5 AS z FROM dbo.g AS g WHERE g.d IN (SELECT h.i FROM dbo.h AS h)", "SELECT 5 AS z FROM dbo.g AS g WHERE g.d = ANY (SELECT h.i FROM dbo.h AS h)", "SELECT 5 AS z FROM dbo.g AS g WHERE g.d > ALL (SELECT h.i FROM dbo.h AS h)",
        "SELECT 5 AS z FROM dbo.g AS g WHERE g.d BETWEEN 1 AND '2020-01-01'", "SELECT 5 AS z FROM dbo.g AS g WHERE g.d BETWEEN '2020-01-01' AND 1", "SELECT 5 AS z FROM dbo.g AS g WHERE NOT (g.d = 1)", "SELECT 5 AS z FROM dbo.g AS g WHERE g.x LIKE 'a'",
        "SELECT 5 AS z FROM dbo.g AS g WHERE EXISTS (SELECT 1 FROM dbo.h AS h WHERE h.i = g.d)", "SELECT (SELECT TOP 1 h.i & g.f FROM dbo.h AS h) AS z FROM dbo.g AS g", "SELECT e.z FROM (SELECT g.f % 2 AS z FROM dbo.g AS g) AS e", "SELECT 5 AS z FROM dbo.g AS g CROSS APPLY (SELECT g.f % 2 AS a) AS e",
        "SELECT 5 AS z FROM (VALUES (1), (CAST(1 AS float) % 2)) AS e (a)", "SELECT 1 AS z UNION ALL SELECT g.f % 2 FROM dbo.g AS g", "SELECT ~g.f AS z FROM dbo.g AS g", "SELECT -g.d AS z FROM dbo.g AS g", "SELECT +g.d AS z FROM dbo.g AS g", "SELECT g.x + g.x AS z FROM dbo.g AS g",

        // Of a view that is there.
        "SELECT w.f % 2 AS z FROM dbo.fine AS w", "SELECT 5 AS z FROM dbo.fine AS w WHERE w.d = w.id",

        // Of several, the first in the server's order.
        "SELECT g.f % 2 AS z FROM dbo.g AS g WHERE g.d = 1", "SELECT g.d + 1 AS z, g.f % 2 AS y FROM dbo.g AS g", "SELECT g.f % 2 AS z, g.d + 1 AS y FROM dbo.g AS g", "SELECT (g.d + 1) & (g.f % 2) AS z FROM dbo.g AS g", "SELECT (g.f % 2) & (g.d + 1) AS z FROM dbo.g AS g",
        "SELECT 5 AS z FROM dbo.g AS g WHERE g.d IN (1, g.x)", "SELECT 5 AS z FROM dbo.g AS g WHERE g.d IN (g.x, 1)", "SELECT 5 AS z FROM dbo.g AS g WHERE g.d BETWEEN g.x AND 1", "SELECT 5 AS z FROM dbo.g AS g WHERE g.d BETWEEN 1 AND g.x", "SELECT CASE g.d WHEN g.x THEN 1 WHEN 1 THEN 2 END AS z FROM dbo.g AS g",
        "SELECT g.d + 1 AS z FROM dbo.g AS g JOIN dbo.h AS h ON g.f % 2 = 1", "SELECT COUNT(*) AS z FROM dbo.g AS g WHERE g.d = 1 GROUP BY g.f % 2", "SELECT 5 AS z FROM (SELECT g.f % 2 AS a FROM dbo.g AS g) AS e WHERE EXISTS (SELECT 1 FROM dbo.h AS h WHERE h.f = 1)",

        // A name that isn't there, before or after the operator.
        "SELECT g.f % 2 AS z FROM dbo.g AS g JOIN dbo.nowhere AS n ON n.id = g.id", "SELECT 5 AS z FROM dbo.nowhere AS n WHERE CAST(1 AS float) % 2 = 1", "SELECT g.f % 2 AS z FROM dbo.g AS g WHERE EXISTS (SELECT 1 FROM dbo.nowhere)", "SELECT 5 AS z FROM dbo.g AS g WHERE g.d = 1 AND EXISTS (SELECT 1 FROM dbo.nowhere)",

        // A minus before a string or binary literal, found as the text is parsed: before what is refused earlier in it, over a table that isn't there too.
        "SELECT -'a' AS z", "SELECT -N'a' AS z", "SELECT -0x01 AS z", "SELECT -(('a')) AS z", "SELECT -(+'a') AS z", "SELECT - -'a' AS z", "SELECT ~-'a' AS z", "SELECT 5 AS z FROM dbo.nowhere AS n WHERE n.id = -'a'",
        "SELECT g.f % 2 AS y, -'a' AS z FROM dbo.g AS g", "SELECT -'a' AS y, g.f % 2 AS z FROM dbo.g AS g", "SELECT LEN((SELECT 5 AS a FOR XML AUTO)) AS y, -'a' AS z", "SELECT -'a' AS y, LEN((SELECT 5 AS a FOR XML AUTO)) AS z",
        "SELECT LEN((SELECT 5 AS a, 6 AS a FOR JSON PATH)) AS y, -'a' AS z", "SELECT -'a' AS y, LEN((SELECT 5 AS a, 6 AS a FOR JSON PATH)) AS z", "SELECT b.a AS y, -'a' AS z FROM (SELECT 1 AS a FOR BROWSE) AS b",
        "SELECT b.a AS z FROM (SELECT 1 AS a FOR BROWSE) AS b WHERE -'a' = 1", "SELECT b.a AS z FROM (SELECT -'a' AS a FOR BROWSE) AS b", "SELECT ISNULL(1, GETDATE()) AS y, -'a' AS z",
        "SELECT -{d '2020-01-01'} AS z", "SELECT -{ts '2020-01-01 10:00:00'} AS z", "SELECT -{guid '6F9619FF-8B86-D011-B42D-00C04FC964FF'} AS z", "SELECT -(+{d N'2020-01-01'}) AS z",
        "SELECT 5 AS z FROM dbo.nowhere AS n WHERE n.id = -{d '2020-01-01'}", "SELECT LEN((SELECT 5 AS a FOR XML AUTO)) AS y, -{d '2020-01-01'} AS z",

        // Before a product the sign is the product's; before anything else of the type, and before a literal with a COLLATE, it is an operator like any other.
        "SELECT -'2' * 3 AS z", "SELECT -('2') / 3 AS z", "SELECT 2 * -'2' % 3 AS z", "SELECT -'2' /* of both */ * 3 AS z", "SELECT 2 * -'2' AS z", "SELECT (-'2') * 3 AS z", "SELECT -'2' + 3 AS z",
        "SELECT -CAST('a' AS varchar(3)) AS z", "SELECT -('a' COLLATE Latin1_General_BIN) AS z", "SELECT ~'a' AS z", "SELECT +'a' AS z", "SELECT -CAST('a' AS varchar(3)) AS y, -'a' AS z",

        // Taken.
        "SELECT g.f / 2 AS z FROM dbo.g AS g", "SELECT 5 AS z FROM dbo.g AS g WHERE g.d = '2020-01-01'", "SELECT g.i & 1 AS z FROM dbo.g AS g", "SELECT 5 AS z FROM dbo.g AS g WHERE g.x IS NOT DISTINCT FROM g.x",
    ];

    /// <summary>Statements of a procedure or trigger.</summary>
    private static readonly string[] Statements =
    [
        "DECLARE @v float = 1; SELECT 5 AS z WHERE @v % 2 = 1", "DECLARE @v float = CAST(1 AS float) % 2", "DECLARE @v float; SET @v = CAST(1 AS float) % 2", "DECLARE @v float; SELECT @v = g.f % 2 FROM dbo.g AS g", "DECLARE @d date; IF @d = 1 SELECT 5 AS z", "DECLARE @d date; WHILE @d = 1 BREAK",
        "DECLARE @f float; PRINT @f % 2", "RETURN; SELECT CAST(1 AS float) % 2 AS z", "BEGIN TRY SELECT CAST(1 AS float) % 2 AS z; END TRY BEGIN CATCH SELECT 1 AS z; END CATCH", "BEGIN TRY SELECT 1 AS z; END TRY BEGIN CATCH SELECT CAST(1 AS float) % 2 AS z; END CATCH", "IF 1 = 1 SELECT 1 AS z ELSE SELECT CAST(1 AS float) % 2 AS z",
        "SELECT 5 AS z FROM dbo.g AS g ORDER BY g.f % 2", "SELECT 5 AS z FROM dbo.g AS g ORDER BY g.id OFFSET (CAST(1 AS float) % 2) ROWS", "DECLARE c CURSOR FOR SELECT g.f % 2 AS z FROM dbo.g AS g", "WITH c AS (SELECT g.f % 2 AS z FROM dbo.g AS g) SELECT 5 AS z", "WITH c AS (SELECT g.f AS z FROM dbo.g AS g) SELECT c.z % 2 AS z FROM c",
        "INSERT INTO dbo.h (id, i) SELECT g.id, g.f % 2 FROM dbo.g AS g", "INSERT INTO dbo.h (id, i) VALUES (1, CAST(1 AS float) % 2)", "INSERT INTO dbo.h (id, i) OUTPUT inserted.f % 2 AS z VALUES (1, 1)", "INSERT INTO dbo.h (id, i) OUTPUT inserted.f + 1 AS z VALUES (1, 1)",
        "UPDATE dbo.g SET f = f % 2", "UPDATE dbo.g SET f = 1 WHERE d = 1", "UPDATE g SET f = 1 FROM dbo.g AS g JOIN dbo.h AS h ON h.f = 1", "UPDATE dbo.g SET f = 1 OUTPUT deleted.f % 2 AS z", "UPDATE dbo.g SET f = f % 2 WHERE d = 1",
        "DELETE FROM dbo.g WHERE d = 1", "DELETE g FROM dbo.g AS g JOIN dbo.h AS h ON h.f = 1", "DELETE FROM dbo.g OUTPUT deleted.d + 1 AS z",
        "MERGE dbo.g AS t USING dbo.h AS s ON t.d = 1 WHEN MATCHED THEN DELETE;", "MERGE dbo.g AS t USING (SELECT h.d % 2 AS a FROM dbo.h AS h) AS s ON t.id = 1 WHEN MATCHED THEN DELETE;", "MERGE dbo.g AS t USING dbo.h AS s ON t.id = s.id WHEN MATCHED AND t.d = 1 THEN DELETE;",
        "MERGE dbo.g AS t USING dbo.h AS s ON t.id = s.id WHEN MATCHED THEN UPDATE SET f = t.f % 2;", "MERGE dbo.g AS t USING dbo.h AS s ON t.id = s.id WHEN NOT MATCHED THEN INSERT (id, f) VALUES (1, s.d % 2);", "MERGE dbo.g AS t USING dbo.h AS s ON t.id = s.id WHEN MATCHED THEN DELETE OUTPUT deleted.f % 2 AS z;",
        "MERGE dbo.g AS t USING dbo.h AS s ON t.id = s.id WHEN MATCHED THEN UPDATE SET f = t.f % 2 WHEN NOT MATCHED THEN INSERT (id, i) VALUES (1, s.f + 1);", "MERGE dbo.g AS t USING dbo.h AS s ON t.id = s.id WHEN NOT MATCHED THEN INSERT (id, i) VALUES (1, s.f + 1) WHEN MATCHED THEN UPDATE SET f = t.f % 2;",

        // A minus before a literal, in the text's order with what else is found as it is parsed, and before what is bound.
        "WITH c AS (SELECT 1 AS x) SELECT -'a' AS z", "WITH c AS (SELECT 1 AS x) SELECT (-'a') AS z", "WITH c AS (SELECT -'a' AS x) SELECT 5 AS z", "WITH c AS (SELECT 1 AS x) SELECT 5 AS z; SELECT -'a' AS y",
        "SELECT -'a' AS y; WITH c AS (SELECT 1 AS x) SELECT 5 AS z", "SELECT b.a FROM (SELECT 1 AS a FOR BROWSE) AS b; SELECT -'a' AS y", "SELECT -'a' AS y; SELECT b.a FROM (SELECT 1 AS a FOR BROWSE) AS b",
        "SELECT LEN((SELECT 5 AS a FOR XML AUTO)) AS z; SELECT -'a' AS y", "SELECT LEN((SELECT 5 AS a, 6 AS a FOR JSON PATH)) AS z; SELECT -'a' AS y", "DECLARE @v int = GETDATE(); SELECT -'a' AS y",
        "SELECT CAST(1 AS float) % 2 AS z; IF 1 = 0 SELECT -'a' AS y", "DECLARE @t TABLE (x int DEFAULT -'a'); SELECT 5 AS z", "CREATE TABLE #t (x int CHECK (x = -'a')); SELECT 5 AS z", "UPDATE dbo.nowhere SET f = -'a'",
        "DECLARE @v int; SET @v -= 'a'",

        // Compound assignments: of a variable, and of the written table's column, whatever another source has of that name.
        "DECLARE @v float = 1; SET @v %= 2", "DECLARE @v float = 1; SET @v += 2", "DECLARE @v float; SELECT @v &= g.i FROM dbo.g AS g", "DECLARE @v date; SET @v += 1", "UPDATE dbo.g SET f %= 2", "UPDATE dbo.g SET f += 2", "UPDATE dbo.g SET d += 1", "UPDATE dbo.g SET i &= 1",
        "UPDATE t SET f %= 2 FROM dbo.g AS t JOIN dbo.h AS h ON h.id = t.id", "UPDATE t SET f += 1 FROM dbo.g AS t JOIN dbo.h AS h ON h.id = t.id", "UPDATE dbo.g SET f += 1 FROM dbo.h AS h", "UPDATE dbo.g SET f %= 1 FROM dbo.h AS h", "DECLARE @v float; UPDATE dbo.g SET @v = f %= 2",
        "MERGE dbo.g AS t USING dbo.h AS s ON t.id = s.id WHEN MATCHED THEN UPDATE SET f %= 2;", "MERGE dbo.g AS t USING dbo.h AS s ON t.id = s.id WHEN MATCHED THEN UPDATE SET d += 1;", "DECLARE @t TABLE (f float); UPDATE @t SET f %= 2", "DECLARE @t TABLE (d date); SELECT 5 AS z FROM @t AS t WHERE t.d = 1",

        // A table variable's definition; a temporary table's is left until it runs.
        "DECLARE @t TABLE (d float, x AS (d & 1)); SELECT 5 AS z", "DECLARE @t TABLE (x int CHECK (x & 1.5 = 1)); SELECT 5 AS z",
        "DECLARE @t TABLE (x int DEFAULT ('a' & 'b')); SELECT 5 AS z", "DECLARE @t TABLE (d date, CHECK (d = 1)); SELECT 5 AS z",
        "DECLARE @t TABLE (x int CHECK (x & 1 = 1), y AS (x << 1 * 2)); SELECT 5 AS z", "CREATE TABLE #t (d float, x AS (d & 1)); SELECT 5 AS z",
        "SELECT -CAST('2020-01-01' AS date) AS z; DECLARE @t TABLE (d float, x AS (d & 1))", "DECLARE @t TABLE (d float, x AS (d & 1)); SELECT -CAST('2020-01-01' AS date) AS z",
        "DECLARE @t TABLE (d float, x AS (-CAST('2020-01-01' AS date)), y int CHECK (y & 1.5 = 1)); SELECT 5 AS z", "DECLARE @t TABLE (x int DEFAULT (-CAST('2020-01-01' AS date)), y int CHECK (y & 1.5 = 1)); SELECT 5 AS z",
        "DECLARE @t TABLE (x int CHECK (x & 1.5 = 1), y int DEFAULT (-CAST('2020-01-01' AS date))); SELECT 5 AS z", "DECLARE @t TABLE (y int CHECK (y & 1.5 = 1), x AS (-CAST('2020-01-01' AS date))); SELECT 5 AS z",

        // A MERGE that takes one action twice (10714), or sets one column twice (264).
        "MERGE dbo.g AS t USING dbo.h AS s ON t.id = s.id WHEN MATCHED AND s.i = 1 THEN UPDATE SET i = 1 WHEN MATCHED THEN UPDATE SET i = 2;", "MERGE dbo.g AS t USING dbo.h AS s ON t.id = s.id WHEN MATCHED AND s.i = 1 THEN DELETE WHEN MATCHED THEN UPDATE SET i = 2;",
        "MERGE dbo.g AS t USING dbo.h AS s ON t.id = s.id WHEN MATCHED THEN UPDATE SET i = 1 WHEN NOT MATCHED BY SOURCE THEN UPDATE SET i = 2;", "MERGE dbo.g AS t USING dbo.h AS s ON t.id = s.id WHEN NOT MATCHED AND s.i = 1 THEN INSERT (id) VALUES (1) WHEN NOT MATCHED BY TARGET THEN INSERT (id) VALUES (2);",
        "SELECT CAST(1 AS float) % 2 AS z; MERGE dbo.g AS t USING dbo.h AS s ON t.id = s.id WHEN MATCHED AND s.i = 1 THEN DELETE WHEN MATCHED THEN DELETE;", "MERGE dbo.g AS t USING dbo.h AS s ON t.f % 2 = 1 WHEN MATCHED AND s.i = 1 THEN DELETE WHEN MATCHED THEN DELETE;",
        "DECLARE @x int; MERGE dbo.g AS t USING dbo.h AS s ON t.id = s.id WHEN MATCHED AND s.i = 1 THEN UPDATE SET i = 1 WHEN MATCHED THEN UPDATE SET @x = i = 2;", "MERGE dbo.g AS t USING dbo.h AS s ON t.id = s.id WHEN MATCHED THEN UPDATE SET i = 1, i = 2;",
        "MERGE dbo.g AS t USING dbo.h AS s ON t.id = s.id WHEN MATCHED AND s.d % 2 = 1 THEN UPDATE SET i = 1, i = 2;", "MERGE dbo.g AS t USING dbo.h AS s ON t.id = s.id WHEN MATCHED THEN UPDATE SET i = s.d % 2, i = 2;",
        "MERGE dbo.g AS t USING dbo.h AS s ON t.id = s.id WHEN MATCHED THEN UPDATE SET i = 1, i = 2 WHEN NOT MATCHED THEN INSERT (id) VALUES (s.d % 2);", "MERGE dbo.g AS t USING dbo.h AS s ON t.id = s.id WHEN MATCHED THEN UPDATE SET i = 1, i = 2 WHEN NOT MATCHED BY SOURCE AND t.f % 2 = 1 THEN DELETE;",
        "MERGE TOP (CAST(1 AS float) % 2) dbo.g AS t USING dbo.h AS s ON t.id = s.id WHEN MATCHED THEN UPDATE SET i = 1, i = 2;", "MERGE dbo.g AS t USING dbo.h AS s ON t.id = s.id WHEN MATCHED THEN UPDATE SET i = 1, i = 2 OUTPUT inserted.f % 2 AS z;",
        "MERGE dbo.g AS t USING dbo.h AS s ON t.id = s.id WHEN MATCHED THEN DELETE WHEN NOT MATCHED BY SOURCE THEN UPDATE SET i = 1, i = 2 WHEN NOT MATCHED THEN INSERT (id) VALUES (s.d % 2);",

        // Of several statements, the first; and left until it runs.
        "SELECT CAST(1 AS float) % 2 AS z; SELECT -CAST('2020-01-01' AS date) AS z", "SELECT -CAST('2020-01-01' AS date) AS z; SELECT CAST(1 AS float) % 2 AS z", "SELECT 5 AS z FROM dbo.nowhere; SELECT CAST(1 AS float) % 2 AS z", "CREATE TABLE #t (f float); SELECT t.f % 2 AS z FROM #t AS t", "EXEC (N'SELECT CAST(1 AS float) % 2 AS z')",
    ];

    /// <summary>Statements of two parts, {0} and {1}, each refused, whose errors differ: which the server reports is its order.</summary>
    private static readonly string[] Pairs =
    [
        "UPDATE TOP ({0}) dbo.g SET i = {1}", "UPDATE TOP ({0}) dbo.g SET i = 1 WHERE i = {1}", "UPDATE dbo.g SET i = {0} OUTPUT {1} AS z", "UPDATE TOP ({0}) dbo.g SET i = 1 OUTPUT {1} AS z", "UPDATE t SET i = 1 OUTPUT {0} AS z FROM dbo.g AS t JOIN dbo.h AS s ON s.i = {1}",
        "UPDATE TOP ({0}) t SET i = 1 FROM dbo.g AS t JOIN dbo.h AS s ON s.i = {1}", "DELETE TOP ({0}) dbo.g WHERE i = {1}", "DELETE TOP ({0}) dbo.g OUTPUT {1} AS z", "DELETE dbo.g OUTPUT {0} AS z WHERE i = {1}", "DECLARE @r TABLE (z int); DELETE dbo.g OUTPUT {0} INTO @r (z) OUTPUT {1} AS y",
        "INSERT dbo.g (id, i) OUTPUT {0} AS z VALUES (1, {1})", "INSERT dbo.g (id, i) OUTPUT {0} AS z SELECT 1, {1}", "INSERT TOP ({0}) dbo.g (id, i) SELECT 1, {1}", "INSERT TOP ({0}) dbo.g (id) OUTPUT {1} AS z SELECT 1",
        "SELECT TOP ({0}) 1 AS z FROM dbo.g WHERE i = {1}", "SELECT TOP ({0}) {1} AS z FROM dbo.g", "SELECT TOP ({0}) 1 AS z FROM dbo.g ORDER BY {1}", "SELECT 1 AS z FROM dbo.g ORDER BY {0} OFFSET ({1}) ROWS", "SELECT {0} AS z FROM dbo.g ORDER BY id OFFSET ({1}) ROWS",
        "MERGE dbo.g AS t USING (SELECT id FROM dbo.h WHERE i = {0}) AS s ON t.i = {1} WHEN MATCHED THEN DELETE;", "MERGE dbo.g AS t USING dbo.h AS s ON t.i = {0} WHEN MATCHED AND t.i = {1} THEN DELETE;", "MERGE TOP ({0}) dbo.g AS t USING dbo.h AS s ON t.i = {1} WHEN MATCHED THEN DELETE;",
        "MERGE TOP ({0}) dbo.g AS t USING dbo.h AS s ON t.id = s.id WHEN NOT MATCHED BY SOURCE AND t.i = {1} THEN DELETE;", "MERGE TOP ({0}) dbo.g AS t USING dbo.h AS s ON t.id = s.id WHEN NOT MATCHED THEN INSERT (id, i) VALUES (1, {1});", "MERGE TOP ({0}) dbo.g AS t USING dbo.h AS s ON t.id = s.id WHEN MATCHED THEN DELETE OUTPUT {1} AS z;",
        "MERGE dbo.g AS t USING dbo.h AS s ON t.id = s.id WHEN NOT MATCHED BY SOURCE AND t.i = {0} THEN DELETE WHEN NOT MATCHED AND s.i = {1} THEN INSERT (id) VALUES (1);", "MERGE dbo.g AS t USING dbo.h AS s ON t.id = s.id WHEN NOT MATCHED AND s.i = {0} THEN INSERT (id) VALUES (1) WHEN MATCHED AND t.i = {1} THEN DELETE;",
        "MERGE dbo.g AS t USING dbo.h AS s ON t.id = s.id WHEN MATCHED AND t.i = {0} THEN UPDATE SET i = {1} WHEN MATCHED THEN DELETE;", "MERGE dbo.g AS t USING dbo.h AS s ON t.id = s.id WHEN MATCHED AND t.i = 1 THEN UPDATE SET i = {0} WHEN MATCHED AND t.i = {1} THEN DELETE;",
        "MERGE dbo.g AS t USING dbo.h AS s ON t.id = s.id WHEN NOT MATCHED BY SOURCE THEN UPDATE SET i = {0} WHEN NOT MATCHED THEN INSERT (id, i) VALUES (1, {1});", "MERGE dbo.g AS t USING dbo.h AS s ON t.id = s.id WHEN NOT MATCHED BY SOURCE THEN UPDATE SET i = {0} WHEN MATCHED THEN UPDATE SET i = {1};",
        "MERGE dbo.g AS t USING dbo.h AS s ON t.id = s.id WHEN MATCHED THEN UPDATE SET i = {0} WHEN NOT MATCHED THEN INSERT (id, i) VALUES (1, {1});", "MERGE dbo.g AS t USING dbo.h AS s ON t.id = s.id WHEN MATCHED THEN UPDATE SET i = {0} OUTPUT {1} AS z;",
    ];

    [Theory]
    [InlineData(110)]
    [InlineData(170)]
    public async Task A_module_with_a_refused_operator_is_warned_of_with_the_server_s_first_error(int level)
    {
        var token = TestContext.Current.CancellationToken;
        var modules = Modules();
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        foreach (var batch in Batches().Split(Schema).Where(b => !string.IsNullOrWhiteSpace(b)))
            await scratch.ExecuteAsync(batch, token);
        await using var session = await scratch.SessionAsync(token);

        var warned = Warned(modules, level);
        var differences = new List<string>();
        var refused = 0;
        foreach (var (name, definition) in modules)
        {
            var error = await Created(session, definition, token);
            refused += error is null ? 0 : 1;
            var said = warned.GetValueOrDefault(name);

            // Beside a name that isn't there a refusal isn't sure, and nothing is warned of (decision 0225), but for one the server
            // finds as it parses the text.
            if (definition.Contains("nowhere", StringComparison.Ordinal) && error != "403")
                error = null;
            if (said != error && !(said == "257 or 260" && error is "257" or "260"))
                differences.Add($"{definition.ReplaceLineEndings(" ")}: haruspex {said ?? "says nothing"}, SQL Server {error ?? "creates it"}");
        }

        Assert.True(differences.Count == 0, $"{differences.Count} of {modules.Count} differ:\n" + string.Join("\n", differences));
        Assert.InRange(refused, 1, modules.Count - 1);
    }

    [Theory]
    // The INSERT's value is refused with 402 and the UPDATE's with 206. Where both write one column the INSERT's comes first; where the UPDATE
    // writes another, its own does. haruspex names the INSERT's in both (docs/decisions/0233, "Left out").
    [InlineData("INSERT (id, i) VALUES (1, CAST(1 AS float) % 2)", "402")]
    [InlineData("INSERT (id) VALUES (CAST(1 AS float) % 2)", "206")]
    public async Task Which_of_two_refused_values_a_merge_writes_comes_first_depends_on_the_columns_written(string insert, string expected)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        foreach (var batch in Batches().Split(Schema).Where(b => !string.IsNullOrWhiteSpace(b)))
            await scratch.ExecuteAsync(batch, token);
        await using var session = await scratch.SessionAsync(token);

        Assert.Equal(expected, await Created(
            session,
            $"CREATE PROCEDURE dbo.p AS MERGE dbo.g AS t USING dbo.h AS s ON t.id = s.id WHEN NOT MATCHED THEN {insert} WHEN NOT MATCHED BY SOURCE THEN UPDATE SET i = CAST('2020-01-01' AS date) + 1;",
            token));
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
            Add("m", n => $"CREATE FUNCTION {n}() RETURNS @r TABLE (z int) AS BEGIN INSERT INTO @r (z) SELECT 1 WHERE EXISTS ({query}); RETURN; END");
            Add("p", n => $"CREATE PROCEDURE {n} AS {query}");
        }

        foreach (var columns in new[] { "z int, d float, x AS (d & 1)", "z int CHECK (z & 1.5 = 1)", "z int DEFAULT ('a' & 'b')", "z int CHECK (z & 1 = 1)", "z int DEFAULT -'a'", "z int, y AS (-'a')", "z int, x AS (z & 1.5), CHECK (z = -'a')" })
            Add("r", n => $"CREATE FUNCTION {n}() RETURNS @r TABLE ({columns}) AS BEGIN INSERT INTO @r (z) SELECT -CAST('2020-01-01' AS date) WHERE 1 = 0; RETURN; END");

        foreach (var statement in Statements)
        {
            Add("p", n => $"CREATE PROCEDURE {n} AS {statement}");
            Add("t", n => $"CREATE TRIGGER {n} ON dbo.h AFTER UPDATE AS {statement}");
        }

        foreach (var pair in Pairs)
        {
            foreach (var (one, two) in new[] { ("CAST(1 AS float) % 2", "CAST('2020-01-01' AS date) + 1"), ("CAST('2020-01-01' AS date) + 1", "CAST(1 AS float) % 2") })
                Add("p", n => $"CREATE PROCEDURE {n} AS {pair.Replace("{0}", one, StringComparison.Ordinal).Replace("{1}", two, StringComparison.Ordinal)}");
        }

        foreach (var condition in new[] { "i.f = 1", "d.d % 2 = 1", "i.d = 1" })
            Add("t", n => $"CREATE TRIGGER {n} ON dbo.h AFTER UPDATE AS IF EXISTS (SELECT 1 FROM inserted AS i JOIN deleted AS d ON d.id = i.id WHERE {condition}) RETURN");
        return modules;
    }

    /// <summary>What a product may start with, and what may follow it: the type of the whole decides whether a <c>~</c> before a sign is refused.</summary>
    private static readonly string[] Signs = ["~-", "~+", "~- -", "~", "-~", "-~-", "-", "~-~-", "1 + ~-", "1 - ~", "2 * ~", "2 * -"];

    private static readonly string[] First = ["g.i", "3", "1.5", "g.dc", "g.f", "g.d", "(g.i)", "(-g.i)", "(g.i / 1.5)", "CAST(g.i AS tinyint)", "CAST(g.i AS bit)", "NULL", "2147483647"];

    private static readonly string[] Follows = ["", "/ 1.5", "* 2", "% 7", "/ g.dc", "* g.f", "* CAST(3 AS tinyint)", "* 2 / 1.5", "/ 1.5 * 2", "+ 1.5", "& 1", "* 2 & g.f", "* NULL"];

    [Theory]
    [InlineData(100)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_bit_not_before_a_sign_is_refused_by_the_type_of_the_product(int level)
    {
        // The server reads ~-a / 1.5 as ~(-(a / 1.5)), which is a numeric, and refuses it (8117). ~a / 1.5 is (~a) / 1.5, and is created. Left out are a sign after an operand and
        // before another product, and a string beside a number, whose result has no known type: what is refused for either goes unsaid.
        var forms = Signs.SelectMany(s => First.SelectMany(a => Follows.Select(b => $"{s}{a} {b}".TrimEnd())))
            .Where(f => !(f.StartsWith("2 * ", StringComparison.Ordinal) && Follows.Skip(1).Any(b => b[0] is '/' or '*' or '%' && f.EndsWith(b, StringComparison.Ordinal))));
        await RefusedModules.Compared(server, Schema[..Schema.LastIndexOf("\nGO", StringComparison.Ordinal)], [.. forms.Select(f => $"SELECT {f} AS z FROM dbo.g AS g;")], level, 100);
    }

    private static async Task<string?> Created(DatabaseSession session, string definition, CancellationToken token)
    {
        await using var command = session.Command(definition);
        try
        {
            await command.ExecuteNonQueryAsync(token);
            return null;
        }
        catch (SqlException e)
        {
            return e.Errors[0].Number.ToString(CultureInfo.InvariantCulture);
        }
    }

    /// <summary>The error haruspex warns that each module is refused with, by its name.</summary>
    private static Dictionary<string, string> Warned(List<(string Name, string Definition)> modules, int level)
    {
        var dir = Directory.CreateTempSubdirectory("haruspex-operators-");
        try
        {
            File.WriteAllText(Path.Join(dir.FullName, "schema.sql"), Schema);
            File.WriteAllText(Path.Join(dir.FullName, "modules.sql"), string.Join("\nGO\n", modules.Select(m => m.Definition)));
            File.WriteAllText(Path.Join(dir.FullName, "one.sql"), "CREATE PROCEDURE dbo.one AS SELECT 1 AS one;");
            var project = SqlProject.Load(dir.FullName, "Latin1_General_100_CI_AS", compatibilityLevel: level);
            var outcome = project.Infer(project.Select([ObjectPattern.Parse("dbo.one")]).Procedures);
            return outcome.Diagnostics.Where(d => d.Code == InferenceCodes.RefusedObject).Select(d => Warning().Match(d.Message)).ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [GeneratedRegex(@"^GO\r?$", RegexOptions.Multiline)]
    private static partial Regex Batches();

    [GeneratedRegex(@"^(dbo\.\w+): .*\(error ([^)]*)\), so ")]
    private static partial Regex Warning();
}
