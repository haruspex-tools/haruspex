using System.Globalization;
using Haruspex.Cli;
using Haruspex.DifferentialTests.Server;
using Haruspex.Ir;

namespace Haruspex.DifferentialTests;

/// <summary>
/// Which column each clause of a <c>SET</c> sets, as the server says by refusing a list that sets one twice (264): a name of two parts is a column of the source its first
/// part names, or else a property of the column of that name, and <c>.WRITE</c> and <c>.modify</c> set their column (decision 0227). Each list is written to each
/// kind of table, and what haruspex says of it is held to what the server does.
/// </summary>
public class SetColumnObservationTests(SqlServerFixture server)
{
    private const string Columns = "(id int, g geometry, h geometry, w geography, x xml, n nvarchar(max), m nvarchar(max), STSrid int, a int)";

    private const string Row = "VALUES (1, geometry::Point(1, 1, 0), geometry::Point(1, 1, 0), geography::Point(1, 1, 4326), N'<a/>', N'abc', N'abc', 5, 1)";

    private const string Schema = $"""
        CREATE TABLE dbo.crate (id int NOT NULL PRIMARY KEY);
        GO
        CREATE TABLE dbo.plot {Columns};
        GO
        CREATE TYPE dbo.long_text FROM nvarchar(max);
        GO
        CREATE TABLE dbo.doc (j json, t dbo.long_text, b varbinary(max));
        GO
        CREATE TABLE dbo.k (id int, p geometry, k geometry, STSrid int);
        GO
        CREATE TABLE dbo.named (id int, a int, d date, f geometry, STSrid int);
        GO
        CREATE VIEW dbo.via AS SELECT id, a, d, f, STSrid FROM dbo.named;
        GO
        CREATE VIEW dbo.seen AS SELECT id, g, h, w, x, n, m, STSrid, a FROM dbo.plot;
        """;

    private static readonly (string Set, string? Error)[] Lists =
    [
        ("g.STSrid = 1, h.STSrid = 2", null),
        ("[g].[STSrid] = 1, [h].[STSrid] = 2", null),
        ("g.STSrid = 1, STSrid = 2", null),
        ("STSrid = 2, g.STSrid = 1", null),
        ("w.STSrid = 4326, g.STSrid = 2", null),
        ("g.STSrid = 1, h = NULL", null),
        ("n.WRITE('b', 0, 1), m.WRITE('c', 0, 1)", null),
        ("g.STSrid = 1, g.STSrid = 2", "264"),
        ("g = NULL, g.STSrid = 2", "264"),
        ("g.STSrid = 2, g = NULL", "264"),
        ("w.STSrid = 4326, w = NULL", "264"),
        ("n.WRITE('b', 0, 1), n.WRITE('c', 0, 1)", "264"),
        ("n.WRITE('b', 0, 1), n = 'c'", "264"),
        ("n = 'c', n.WRITE('b', 0, 1)", "264"),
        ("x.modify('insert <b/> into (/a)[1]'), x.modify('insert <c/> into (/a)[1]')", "264"),
        ("x.modify('insert <b/> into (/a)[1]'), x = NULL", "264"),
    ];

    /// <summary>Each target, <c>{0}</c> its <c>SET</c>, and whether the server resolves it only as the statement runs.</summary>
    private static readonly (string Update, bool Waits)[] Targets =
    [
        ("UPDATE dbo.plot SET {0};", false),
        ("UPDATE t SET {0} FROM dbo.plot AS t JOIN dbo.crate AS c ON c.id = t.id;", false),
        ("UPDATE dbo.seen SET {0};", false),
        ("WITH q AS (SELECT * FROM dbo.plot) UPDATE q SET {0};", false),
        ("MERGE dbo.plot AS t USING dbo.crate AS c ON c.id = t.id WHEN MATCHED THEN UPDATE SET {0};", false),
        ($"DECLARE @t TABLE {Columns}; INSERT INTO @t {Row}; UPDATE @t SET {{0}};", false),
        ($"CREATE TABLE #t {Columns}; INSERT INTO #t {Row}; UPDATE #t SET {{0}};", true),
        ($"CREATE TABLE #t {Columns}; INSERT INTO #t {Row}; UPDATE t SET {{0}} FROM #t AS t;", true),
    ];

    /// <summary>Other names and types: haruspex says 264 only where the server does.</summary>
    private static readonly (string Update, string? Error)[] Others =
    [
        ("UPDATE g SET g.STSrid = 1, h.STSrid = 2 FROM dbo.plot AS g;", "326"),
        ("UPDATE dbo.k SET k.STSrid = 1, STSrid = 2;", "326"),
        ("UPDATE dbo.k SET k.STSrid = 1, k = NULL;", "326"),
        ("UPDATE dbo.plot SET n.b = 1, n = 'c';", "4104"),
        ("UPDATE dbo.seen SET a.b = 1, a = 2;", "4104"),
        ("UPDATE dbo.plot SET x.b = 1, x = NULL;", "227"),
        ("UPDATE dbo.plot SET g.STX = 1, g = NULL;", "6595"),
        ("UPDATE dbo.plot SET g.StsRid = 1, g = NULL;", "6592"),
        ("UPDATE dbo.plot SET a.WRITE('b', 0, 1), a = 2;", "258"),
        ("UPDATE dbo.plot SET n.WRITE('b'), n = 'c';", "313"),
        ("UPDATE dbo.plot SET n.modify('b'), n = 'c';", "258"),
        ("UPDATE dbo.plot SET x.MODIFY('insert <b/> into (/a)[1]'), x = NULL;", "227"),
        ("UPDATE dbo.plot SET a.b = 1, a = 2;", "4104"),
        ("UPDATE dbo.doc SET j.a = 1, j = NULL;", "4104"),
        ("UPDATE dbo.doc SET j.modify('$.a', 1), j = NULL;", "264"),
        ("UPDATE dbo.doc SET j.modify('$.a', 1), t = N'c';", null),
        ("UPDATE dbo.doc SET t.WRITE(N'b', 0, 1), t = N'c';", "264"),
        ("UPDATE dbo.doc SET b.WRITE(0x02, 0, 1), b = NULL;", "264"),

        // The target's own name is one of its columns' too: a name is its column, but where that column has the property as well.
        ("UPDATE f SET f.a = 1, a = 2 FROM dbo.named AS f;", "264"),
        ("UPDATE f SET f.a = 1, f.a = 2 FROM dbo.via AS f;", "264"),
        ("WITH f AS (SELECT * FROM dbo.named) UPDATE f SET f.a = 1, a = 2;", "264"),
        ("MERGE dbo.named AS f USING dbo.crate AS c ON c.id = f.id WHEN MATCHED THEN UPDATE SET f.a = 1, a = 2;", "264"),
        ("UPDATE f SET f.a = 1, f.id = 2 FROM dbo.named AS f;", null),
        ("UPDATE f SET f.a = 1, f = NULL FROM dbo.named AS f;", null),
        ("UPDATE f SET f.STSrid = 1, STSrid = 2 FROM dbo.named AS f;", "326"),
        ("UPDATE f SET f.STSrid = 1, a = 2, a = 3 FROM dbo.named AS f;", "326"),

        // Another source of the column's name leaves the property a property.
        ("UPDATE p SET g.STSrid = 1, h.STSrid = 2 FROM dbo.plot AS p JOIN dbo.crate AS g ON g.id = p.id;", null),

        // The same over a temporary table made on one path alone, whose columns aren't known here.
        ("DECLARE @n int = 1; IF @n = 1 CREATE TABLE #t (id int, g geometry, STSrid int); UPDATE t SET g.STSrid = 1, STSrid = 2 FROM #t AS t JOIN dbo.crate AS g ON g.id = t.id;", null),
        ("DECLARE @i date; UPDATE dbo.plot SET @i = g.STSrid = 5;", "107"),
    ];

    /// <summary>What is set isn't a column of the target, whatever its types: the server refuses each with 4104 and haruspex says so.</summary>
    private static readonly string[] OfNoColumn =
    [
        "UPDATE dbo.plot SET plot.g.STSrid = 1, plot.h.STSrid = 2;",
        "UPDATE dbo.plot SET y.STSrid = 1, z.STSrid = 2;",
    ];

    [Theory]
    [InlineData(100)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task A_property_or_a_method_sets_its_column_and_a_column_set_twice_is_refused(int level)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        foreach (var batch in server.WithTypesItHas(Schema).Split("\nGO\n"))
            await scratch.ExecuteAsync(batch, token);
        await using var session = await scratch.SessionAsync(token);

        List<(string Body, string? Error, bool Waits)> cases =
        [
            .. from target in Targets from list in Lists select (string.Format(CultureInfo.InvariantCulture, target.Update, list.Set), list.Error, target.Waits),
            .. Others.Where(o => server.Has(ServerFeature.JsonType) || !o.Update.Contains("SET j.", StringComparison.Ordinal)).Select(o => (o.Update, o.Error, false)),
            .. OfNoColumn.Select(update => (update, (string?)"4104", false)),
        ];
        var said = Said([.. cases.Select(c => c.Body)], level);
        var differences = new List<string>();
        foreach (var (i, (body, error, waits)) in cases.Index())
        {
            var refused = await RefusedModules.FirstError(session, $"CREATE OR ALTER PROCEDURE dbo.many AS {body} SELECT 2 AS after;", token);
            var failed = refused is null ? await RefusedModules.FirstError(session, "EXEC dbo.many;", token) : null;
            var expected = (refused, failed) == (waits ? null : error, waits ? error : null)
                && said[i] == (OfNoColumn.Contains(body) ? "4104" : error != "264" ? "its result" : waits ? "no result" : "264");
            if (!expected)
                differences.Add($"{body} SQL Server {refused ?? "creates it"}, {failed ?? "runs it"}, haruspex {said[i]}");
        }

        Assert.True(differences.Count == 0, string.Create(CultureInfo.InvariantCulture, $"{differences.Count} of {cases.Count} differ at {level}:\n") + string.Join('\n', differences));
    }

    [Theory]
    [InlineData("int")]
    [InlineData("geometry")]
    [InlineData("xml")]
    [InlineData("nvarchar(max)")]
    [InlineData("hierarchyid")]
    public async Task A_name_that_is_the_target_s_and_a_column_s_names_the_target_s_column_and_the_row_read_back_has_what_was_written(string type)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync("Latin1_General_100_CI_AS");
        var schema = $"""
            CREATE TABLE dbo.kept (id int NOT NULL, a int NOT NULL, f {type} NULL);
            GO
            CREATE TRIGGER dbo.keeps ON dbo.kept INSTEAD OF UPDATE AS SET NOCOUNT ON;
            """;
        foreach (var batch in schema.Split("\nGO\n"))
            await scratch.ExecuteAsync(batch, token);
        await scratch.ExecuteAsync("INSERT INTO dbo.kept (id, a) VALUES (1, 1);", token);
        await using var session = await scratch.SessionAsync(token);
        var columns = $"(id int NULL, a int NULL, f {type} NULL)";
        string[] writes =
        [
            $"CREATE TABLE #t {columns}; INSERT INTO #t VALUES (1, 1, NULL); UPDATE f SET f.a = NULL FROM #t AS f; SELECT a FROM #t;",
            $"DECLARE @t TABLE {columns}; INSERT INTO @t VALUES (1, 1, NULL); UPDATE f SET f.a = NULL FROM @t AS f; SELECT a FROM @t;",
            $"SELECT 1 AS id, NULLIF(1, id) AS a, CAST(NULL AS {type}) AS f INTO #t FROM (SELECT 2 AS id) AS s; UPDATE f SET f.a = NULL FROM #t AS f; SELECT a FROM #t;",
            $"CREATE TABLE #t {columns}; INSERT INTO #t VALUES (1, 1, NULL); MERGE #t AS f USING (SELECT 1 AS id) AS s ON s.id = f.id WHEN MATCHED THEN UPDATE SET f.a = NULL; SELECT a FROM #t;",
            "DECLARE @r TABLE (a int NULL); UPDATE f SET f.a = NULL OUTPUT inserted.a INTO @r FROM dbo.kept AS f; SELECT a FROM @r;",
        ];
        foreach (var body in writes)
        {
            await scratch.ExecuteAsync($"CREATE OR ALTER PROCEDURE dbo.many AS SET NOCOUNT ON; {body}", token);
            await using var command = session.Command("EXEC dbo.many;");

            // The server's row holds the NULL written, so the column may not be claimed to hold a value.
            Assert.Equal((body, (object?)DBNull.Value), (body, await command.ExecuteScalarAsync(token)));
            Assert.Equal((body, true), (body, IrNavigation.Field(Inferred(schema, body), "a").Nullable));
        }
    }

    private static IrDocument Inferred(string schema, string body)
    {
        var dir = Directory.CreateTempSubdirectory("haruspex-named-");
        try
        {
            File.WriteAllText(Path.Join(dir.FullName, "schema.sql"), schema);
            File.WriteAllText(Path.Join(dir.FullName, "module.sql"), $"CREATE PROCEDURE dbo.many AS SET NOCOUNT ON; {body}");
            var project = SqlProject.Load(dir.FullName, "Latin1_General_100_CI_AS");
            return project.Infer(project.Procedures).Expected();
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    /// <summary>What haruspex says of each body: 264 where its results are unknown for it, no result where every call fails, or its result.</summary>
    private static List<string> Said(IReadOnlyList<string> bodies, int level)
    {
        var dir = Directory.CreateTempSubdirectory("haruspex-set-");
        try
        {
            File.WriteAllText(Path.Join(dir.FullName, "schema.sql"), Schema);
            File.WriteAllText(Path.Join(dir.FullName, "modules.sql"), string.Join("\nGO\n", bodies.Select((b, i) => string.Create(CultureInfo.InvariantCulture, $"CREATE PROCEDURE dbo.m{i} AS {b} SELECT 2 AS after;"))));
            var project = SqlProject.Load(dir.FullName, "Latin1_General_100_CI_AS", compatibilityLevel: level);
            var document = project.Infer(project.Procedures).Expected();
            return [.. bodies.Select((_, i) => document.Objects.Single(o => o.Id == string.Create(CultureInfo.InvariantCulture, $"dbo.m{i}")).Results switch
            {
                null => document.Unknowns.Single(u => u.Object == string.Create(CultureInfo.InvariantCulture, $"dbo.m{i}")).Detail is var detail && detail.Contains("error 264", StringComparison.Ordinal) ? "264"
                    : detail.Contains("error 4104", StringComparison.Ordinal) ? "4104" : detail,
                { Count: 0 } => "no result",
                _ => "its result",
            })];
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
