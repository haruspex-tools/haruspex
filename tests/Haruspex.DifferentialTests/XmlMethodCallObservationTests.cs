using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// A call of an <c>xml</c> value's method that SQL Server surely takes counts as no name that may be missing, so what else refuses its module is warned of. Written as a column's, the call may
/// also be a function's of another database, and then the server refuses it (327) in its place (docs/decisions/0232).
/// </summary>
public class XmlMethodCallObservationTests(SqlServerFixture server)
{
    private const string Schema =
        """
        CREATE TABLE dbo.g (id int NOT NULL PRIMARY KEY, x xml NULL, n nvarchar(50) NULL, d date NULL);
        GO
        CREATE TABLE dbo.h (id int NOT NULL PRIMARY KEY, d date NULL);
        """;

    /// <summary>What a method is called on, each surely <c>xml</c> without a schema collection.</summary>
    private static readonly string[] Instances = ["g.x", "(g.x)", "@x", "(@x)", "CAST(g.n AS xml)", "CONVERT(xml, g.n)", "g.x.query('/a')", "t.c"];

    private static readonly string[] Paths =
    [
        "/a", "/a/b", "//a", "/a//b", "/a[1]/b", "/a/b[1]", "/a[1]/b[1]", "/a[1]/b[1]/c[2]", "(/a/b)[1]", "(//b)[1]", "(/a)[1]/b", "(/a)[1]/b[1]", "(/a/b)[1]/@k", "/a[1]/@k", "/a[0]", "/a[2]", "(/a/@k)[1]", "(//@k)[1]", "(/a/@*)[1]",
        "/a/text()", "/a[1]/text()[1]", "(/a/text())[1]", "(/a)[1]/text()", "text()[1]", "/", ".", "a", "a[1]", "*", "*[1]", "/*[1]/b[1]", "(/*/*)[1]", " /a ", "/a [1]", "/A-b.c_1[1]", "(a)[1]",
    ];

    /// <summary>Where a call may stand beside another fault, in the order of either.</summary>
    private static readonly string[] Places =
    [
        "SELECT {0} AS z, ABS(g.d) AS y FROM dbo.g AS g;", "SELECT ABS(g.d) AS y, {0} AS z FROM dbo.g AS g;", "SELECT {0} AS z FROM dbo.g AS g WHERE g.d = 1;", "SELECT 5 AS z FROM dbo.g AS g WHERE {0} = 1 AND g.d = 1;",
        "SELECT 5 AS z FROM dbo.g AS g WHERE g.d = 1 AND {0} = 1;", "SELECT ABS(g.d) AS z FROM dbo.g AS g WHERE {0} = 1;", "SELECT {0} AS z FROM dbo.g AS g ORDER BY 1 + 1;", "SELECT ABS(g.d) AS z FROM dbo.g AS g ORDER BY {0};",
        "SELECT DISTINCT g.x, {0} AS z FROM dbo.g AS g;",
        "SELECT CASE WHEN {0} = 1 THEN ABS(g.d) END AS z FROM dbo.g AS g;", "SELECT 5 AS z FROM dbo.g AS g INNER JOIN dbo.h AS h ON {0} = 1 WHERE g.d = 1;", "SELECT 5 AS z FROM dbo.g AS g INNER JOIN dbo.h AS h ON h.d = 1 WHERE {0} = 1;",
        "SELECT {0} AS z FROM dbo.g AS g INNER JOIN dbo.h AS h ON h.d = 1;", "SELECT {0} AS z FROM dbo.g AS g UNION SELECT 1, 2;", "SELECT {0} AS z FROM dbo.g AS g GROUP BY g.x;", "SELECT MAX({0}) AS z FROM dbo.g AS g HAVING MAX(g.d) = 1;",
        "SELECT TOP (1.5e0) {0} AS z FROM dbo.g AS g;", "SELECT q.z FROM (SELECT {0} AS z FROM dbo.g AS g) AS q WHERE CAST('2020-01-01' AS date) = 1;", "SELECT q.z FROM (SELECT ABS(o.d) AS z FROM dbo.h AS o) AS q CROSS JOIN dbo.g AS g WHERE {0} = 1;",
        "SELECT {0} AS z FROM dbo.g AS g CROSS JOIN (SELECT ABS(o.d) AS y FROM dbo.h AS o) AS q;", "SELECT {0} AS z FROM dbo.g AS g CROSS JOIN (SELECT o.id, o.id FROM dbo.h AS o) AS q;", "WITH k AS (SELECT {0} AS z FROM dbo.g AS g) SELECT ABS(o.d) AS y FROM dbo.h AS o;",
        "WITH k AS (SELECT ABS(o.d) AS y FROM dbo.h AS o) SELECT {0} AS z FROM dbo.g AS g;", "SELECT (SELECT MAX({0}) FROM dbo.h AS o) AS z, ABS(g.d) AS y FROM dbo.g AS g;", "SELECT (SELECT ABS(g.d)) AS y, {0} AS z FROM dbo.g AS g;",
        "SELECT ABS(g.d) AS z FROM dbo.g AS g WHERE EXISTS (SELECT 1 FROM dbo.h AS o WHERE o.id = {0});", "SELECT r.y, ABS(g.d) AS z FROM dbo.g AS g CROSS APPLY (SELECT {0} AS y) AS r;", "SELECT {0} AS z FROM dbo.g AS g; SELECT ABS(o.d) AS y FROM dbo.h AS o;",
        "SELECT ABS(o.d) AS y FROM dbo.h AS o; SELECT {0} AS z FROM dbo.g AS g;", "IF EXISTS (SELECT 1 FROM dbo.g AS g WHERE {0} = 1) SELECT ABS(o.d) AS z FROM dbo.h AS o;", "UPDATE g SET id = {0}, d = 1 FROM dbo.g AS g;", "UPDATE g SET d = 1, id = {0} FROM dbo.g AS g;",
        "UPDATE g SET d = 1 FROM dbo.g AS g WHERE {0} = 1;", "DELETE g FROM dbo.g AS g WHERE {0} = 1 AND g.d = 1;", "INSERT INTO dbo.h (id, d) SELECT {0}, 1 FROM dbo.g AS g;", "MERGE dbo.h AS o USING dbo.g AS g ON o.id = {0} WHEN MATCHED THEN UPDATE SET d = 1;",
        "MERGE dbo.h AS o USING dbo.g AS g ON o.d = 1 WHEN MATCHED THEN UPDATE SET id = {0};", "SELECT {0} AS z, COALESCE(NULL, NULL) AS y FROM dbo.g AS g;", "SELECT ROW_NUMBER() OVER (ORDER BY {0}) AS z, ABS(g.d) AS y FROM dbo.g AS g;",
    ];

    /// <summary>A call or a source that a function of another database is read as, or that the server refuses, so that nothing is sure beside it.</summary>
    private static readonly string[] NotSure =
    [
        "SELECT {A}.n.value('(/a)[1]', 'int') AS z, ABS({A}.d) AS y FROM dbo.g AS {A};", "SELECT {A}.x.VALUE('(/a)[1]', 'int') AS z, ABS({A}.d) AS y FROM dbo.g AS {A};",
        "SELECT (SELECT MAX({A}.x.value('(/a)[1]', 'int')) FROM dbo.h AS {A}) AS z, ABS({A}.d) AS y FROM dbo.g AS {A};",
        "SELECT ABS({A}.d) AS y FROM dbo.g AS {A} CROSS APPLY (SELECT {A}.x.value('(/a)[1]', 'int') AS z FROM dbo.h AS {A}) AS r;", "SELECT x.value('(/a)[1]', 'int') AS z, ABS(d) AS y FROM dbo.g;",
        "SELECT {A}.x.value('/a', 'int') AS z, ABS({A}.d) AS y FROM dbo.g AS {A};", "SELECT {A}.x.value('(/a)[1]', 'varchar(9000)') AS z, ABS({A}.d) AS y FROM dbo.g AS {A};", "SELECT {A}.x.exist('/a[') AS z, ABS({A}.d) AS y FROM dbo.g AS {A};",
        "SELECT {A}.x.query('(/a/@k)[1]') AS z, ABS({A}.d) AS y FROM dbo.g AS {A};", "CREATE TABLE #t (x xml NULL, d date NULL); SELECT {A}.x.value('(/a)[1]', 'int') AS z, ABS({A}.d) AS y FROM #t AS {A};",
        "SELECT {A}.x.value('/a/@k', 'int') AS z, ABS({A}.d) AS y FROM dbo.g AS {A};", "CREATE TABLE #t (id int NULL); SELECT {A}.x.value('(/a)[1]', 'int') AS z, ABS({A}.d) AS y FROM dbo.g AS {A};",
        "ALTER TABLE dbo.g ADD e int NULL; SELECT {A}.x.value('(/a)[1]', 'int') AS z, ABS({A}.d) AS y FROM dbo.g AS {A};",
    ];

    [Theory]
    [InlineData(100)]
    [InlineData(130)]
    [InlineData(170)]
    public async Task What_refuses_a_statement_beside_an_xml_method_is_said_for_each_path_and_instance(int level)
    {
        // A fault first and one after, so that a call the server refuses for its path would come before the second.
        var calls = Instances.SelectMany(i => Paths.SelectMany(p => new[] { $"{i}.exist('{p}')", $"CAST({i}.query('{p}') AS nvarchar(50))", $"{i}.value('{p}', 'int')" }));
        var nodes = Paths.Select(p => $"SELECT s.k.value('.', 'int') AS z, ABS(g.d) AS y FROM dbo.g AS g CROSS APPLY g.x.nodes('{p}') AS s(k);");
        var statements = calls.Select(c => $"DECLARE @x xml; SELECT {c} AS z, ABS(g.d) AS y FROM dbo.g AS g CROSS APPLY g.x.nodes('/a') AS t(c);").Concat(nodes).ToList();
        await using var scratch = await server.ScratchAsync();
        await using var session = await Created(scratch, level);
        var errors = await First(session, statements);
        var said = Said(statements, level);
        var untrue = statements.Where((s, i) => said[i] is { } claim && !Holds(claim, errors[i])).ToList();
        Assert.True(untrue.Count == 0, string.Join('\n', untrue));

        // Everything the server gives 206 for has only the second fault, so its call is taken: those are the ones to be read.
        var taken = statements.Where((s, i) => errors[i] == "206").ToList();
        var unread = taken.Where(s => said[statements.IndexOf(s)] is null).ToList();
        Assert.True(unread.Count == 0, string.Join('\n', unread));
        Assert.True(taken.Count > statements.Count / 2);
    }

    [Theory]
    [InlineData(100)]
    [InlineData(110)]
    [InlineData(120)]
    [InlineData(130)]
    [InlineData(140)]
    [InlineData(150)]
    [InlineData(160)]
    [InlineData(170)]
    public async Task An_error_beside_a_column_s_xml_method_is_plain_only_where_it_comes_before_a_function_of_that_name_could(int level)
    {
        await using var scratch = await server.ScratchAsync();
        await using var session = await Created(scratch, level);
        await using var name = session.Command("SELECT DB_NAME();");
        var alias = "[" + (string)(await name.ExecuteScalarAsync(TestContext.Current.CancellationToken))! + "]";
        var statements = Places.Select(p => p.Replace("{0}", "g.x.value('(/a)[1]', 'int')", StringComparison.Ordinal))
            .Select(s => s.Replace("AS g", $"AS {alias}", StringComparison.Ordinal).Replace("g.x", $"{alias}.x", StringComparison.Ordinal).Replace("g.d", $"{alias}.d", StringComparison.Ordinal)
                .Replace("UPDATE g ", $"UPDATE {alias} ", StringComparison.Ordinal).Replace("DELETE g ", $"DELETE {alias} ", StringComparison.Ordinal)).ToList();
        var unsure = NotSure.Select(s => s.Replace("{A}", alias, StringComparison.Ordinal)).ToList();
        var said = Said(statements, level);

        // Each in a project of its own, since a table one of them alters is in doubt for them all.
        Assert.All(unsure, s => Assert.Null(Assert.Single(Said([s], level))));

        // Without such a function, each error said is the first.
        var alone = await First(session, statements);
        Assert.Empty(statements.Where((s, i) => said[i] is { } claim && claim.Error != alone[i]));
        Assert.Empty(statements.Where((s, i) => said[i] is null));

        // With one, a plain error is still the first, and the module is refused either way.
        foreach (var batch in new[] { "CREATE SCHEMA x;", "CREATE FUNCTION x.value (@p nvarchar(50), @t nvarchar(50)) RETURNS int AS BEGIN RETURN 42; END;" })
        {
            await using var create = session.Command(batch);
            await create.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        var beside = await First(session, statements);
        Assert.Empty(statements.Where((s, i) => beside[i] is null || !Holds(said[i]!, beside[i])));
        Assert.Contains("327", beside);
        Assert.Contains(said, c => c is { Hedged: false });
    }

    [Fact]
    public async Task What_refuses_a_module_of_any_kind_beside_an_xml_method_is_said()
    {
        var token = TestContext.Current.CancellationToken;
        const string Call = "g.x.value('(/a)[1]', 'int')";
        string[] definitions =
        [
            $"CREATE VIEW dbo.m0 AS SELECT {Call} AS z, ABS(g.d) AS y FROM dbo.g AS g;", $"CREATE FUNCTION dbo.m1 (@x xml) RETURNS TABLE AS RETURN SELECT @x.value('/a[1]', 'int') AS z, ABS(g.d) AS y FROM dbo.g AS g;",
            $"CREATE FUNCTION dbo.m2 () RETURNS @r TABLE (z int) AS BEGIN INSERT INTO @r (z) SELECT {Call} FROM dbo.g AS g WHERE g.d = 1; RETURN; END;",
            "CREATE FUNCTION dbo.m3 (@x xml) RETURNS int AS BEGIN RETURN (SELECT MAX(t.c.value('.', 'int')) FROM @x.nodes('/a') AS t(c) CROSS JOIN dbo.h AS h WHERE h.d = 1); END;",
            $"CREATE TRIGGER dbo.m4 ON dbo.g AFTER UPDATE AS SELECT {Call} AS z, ABS(g.d) AS y FROM inserted AS g;", "CREATE VIEW dbo.m5 AS SELECT t.c.query('b') AS z FROM dbo.g AS g CROSS APPLY g.x.nodes('/a') AS t(c) WHERE ABS(g.d) = 1;",
            $"CREATE VIEW dbo.m6 AS SELECT {Call} AS z, 1 AS z FROM dbo.g AS g;", $"CREATE VIEW dbo.m7 AS SELECT {Call} FROM dbo.g AS g;", $"CREATE VIEW dbo.m8 (a) AS SELECT {Call} AS z, 1 AS y FROM dbo.g AS g;",
            $"CREATE FUNCTION dbo.m9 () RETURNS TABLE AS RETURN SELECT {Call} AS z, 1 AS z FROM dbo.g AS g;",
            $"CREATE VIEW dbo.m10 AS SELECT ROW_NUMBER() OVER (ORDER BY {Call}, ABS(g.d)) AS z FROM dbo.g AS g;",
        ];
        await using var scratch = await server.ScratchAsync();
        await using var session = await Created(scratch, 170);
        await using var name = session.Command("SELECT DB_NAME();");
        var alias = "[" + (string)await name.ExecuteScalarAsync(token) + "]";
        definitions = [.. definitions.Select(d => d.Replace("AS g", $"AS {alias}", StringComparison.Ordinal).Replace("g.x", $"{alias}.x", StringComparison.Ordinal).Replace("g.d", $"{alias}.d", StringComparison.Ordinal))];
        var said = RefusedModules.Warned(Schema, definitions, 170);
        var hedged = RefusedModules.Messages(Schema, definitions, 170).Where(m => m.Contains("unless it finds another error first", StringComparison.Ordinal)).Select(m => m[..m.IndexOf(':', StringComparison.Ordinal)]).ToHashSet();
        Assert.Equal(definitions.Length - 1, said.Count);
        Assert.Subset(hedged, new HashSet<string> { "dbo.m6", "dbo.m7", "dbo.m8", "dbo.m9", "dbo.m10" });
        await Compare(_ => false);

        // With a function the calls may be of, a plain error is still the first.
        foreach (var batch in new[] { "CREATE SCHEMA x;", "CREATE FUNCTION x.value (@p nvarchar(50), @t nvarchar(50)) RETURNS int AS BEGIN RETURN 42; END;" })
        {
            await using var create = session.Command(batch);
            await create.ExecuteNonQueryAsync(token);
        }

        await Compare(hedged.Contains);

        async Task Compare(Func<string, bool> another)
        {
            foreach (var (i, definition) in definitions.Index())
            {
                var error = await RefusedModules.FirstError(session, definition, token);
                Assert.NotNull(error);
                var module = string.Create(CultureInfo.InvariantCulture, $"dbo.m{i}");
                if (!another(module))
                    Assert.Equal(i == 4 ? null : error, said.GetValueOrDefault(module));
            }
        }
    }

    [Fact]
    public async Task A_function_of_a_database_named_like_the_source_is_called_where_its_column_is_not_xml()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await using var session = await Created(scratch, 170);
        await using var setup = session.Command("INSERT INTO dbo.g (id, x, n) VALUES (1, N'<a>1</a>', N'<a>1</a>'); INSERT INTO dbo.h (id) VALUES (1); EXEC (N'CREATE SCHEMA x;'); EXEC (N'CREATE SCHEMA n;');"
            + " EXEC (N'CREATE FUNCTION x.value (@p nvarchar(50), @t nvarchar(50)) RETURNS int AS BEGIN RETURN 42; END;'); EXEC (N'CREATE FUNCTION n.value (@p nvarchar(50), @t nvarchar(50)) RETURNS int AS BEGIN RETURN 43; END;'); SELECT DB_NAME();");
        var alias = "[" + (string)await setup.ExecuteScalarAsync(token) + "]";

        async Task<int> Read(string statement)
        {
            await using var command = session.Command(statement);
            return (int)await command.ExecuteScalarAsync(token);
        }

        Assert.Equal(43, await Read($"SELECT {alias}.n.value('(/a)[1]', 'int') FROM dbo.g AS {alias};"));
        Assert.Equal(42, await Read($"SELECT {alias}.x.VALUE('(/a)[1]', 'int') FROM dbo.g AS {alias};"));
        Assert.Equal(42, await Read($"SELECT (SELECT MAX({alias}.x.value('(/a)[1]', 'int')) FROM dbo.h AS {alias}) FROM dbo.g AS {alias};"));
        Assert.Equal(327, (await Assert.ThrowsAsync<SqlException>(() => Read($"SELECT {alias}.x.value('(/a)[1]', 'int') FROM dbo.g AS {alias};"))).Number);
        Assert.Equal(1, await Read($"SELECT t.c.value('.', 'int') FROM dbo.g AS {alias} CROSS APPLY {alias}.x.nodes('/a') AS t(c);"));
    }

    /// <summary>What the server refuses for how a method, its path or a node's column is written, beside another fault, with the error it gives first.</summary>
    private static readonly (string Statement, string Error)[] Refused =
    [
        // A node's column, which only a method reads.
        ("SELECT COUNT(t.c) AS z, ABS(g.d) AS y FROM dbo.g AS g CROSS APPLY g.x.nodes('/a') AS t(c);", "493"), ("SELECT t.c AS z FROM dbo.g AS g CROSS APPLY g.x.nodes('/a') AS t(c);", "493"),
        ("SELECT CAST(t.c AS nvarchar(9)) AS z, ABS(g.d) AS y FROM dbo.g AS g CROSS APPLY g.x.nodes('/a') AS t(c);", "525"),
        ("SELECT CAST(t.c AS xml).value('(/a)[1]', 'int') AS z, ABS(g.d) AS y FROM dbo.g AS g CROSS APPLY g.x.nodes('/a') AS t(c);", "525"),

        // By a star too, of the query or of one inside it.
        ("SELECT t.* FROM dbo.g AS g CROSS APPLY g.x.nodes('/a') AS t(c);", "493"), ("SELECT ABS(g.d) AS y FROM dbo.g AS g CROSS APPLY g.x.nodes('/a') AS t(c) WHERE EXISTS (SELECT t.*);", "493"), ("SELECT ABS(g.d) AS y FROM dbo.g AS g CROSS APPLY g.x.nodes('/a') AS t(c) WHERE EXISTS (SELECT T.* FROM dbo.h AS k);", "493"),
        ("SELECT ABS(g.d) AS y FROM dbo.g AS g CROSS APPLY g.x.nodes('/a') AS t(c) WHERE EXISTS (SELECT 1 FROM dbo.h AS k WHERE EXISTS (SELECT t.*));", "493"), ("SELECT ABS(g.d) AS y FROM dbo.g AS g CROSS APPLY g.x.nodes('/a') AS t(c) CROSS APPLY (SELECT t.*) AS q;", "493"),
        ("SELECT ABS(g.d) AS y FROM dbo.g AS g CROSS APPLY g.x.nodes('/a') AS t(c) WHERE 1 IN (SELECT t.*);", "493"),

        // Where the server takes no method.
        ("SELECT 1 AS z FROM dbo.g AS g GROUP BY (g.x).value('(/a)[1]', 'int') ORDER BY 1 + 1;", "4148"), ("SELECT ABS(MAX(g.d)) AS z FROM dbo.g AS g GROUP BY GROUPING SETS (((g.x).exist('/a')), ());", "4148"),
        ("SELECT ABS(MAX(g.d)) AS z FROM dbo.g AS g GROUP BY ISNULL((g.x).value('(/a)[1]', 'int'), 1);", "4148"), ("DECLARE @x xml, @d date; PRINT @x.value('(/a)[1]', 'int'); PRINT ABS(@d);", "2722"),

        // A path of another space, or too long a number, and a type value() doesn't take.
        ("SELECT (g.x).exist(N'/a\u00A0') AS z, ABS(g.d) AS y FROM dbo.g AS g;", "2333"), ("SELECT (g.x).exist(N'/a\u3000') AS z, ABS(g.d) AS y FROM dbo.g AS g;", "2222"),
        ("SELECT (g.x).exist('/a[10000000000000000000000000000]') AS z, ABS(g.d) AS y FROM dbo.g AS g;", "2342"), ("SELECT (g.x).value('(/a)[1]', 'image') AS z, ABS(g.d) AS y FROM dbo.g AS g;", "9500"),
    ];

    /// <summary>What the server refuses for the type a method gives, beside another fault, and what it takes of a path.</summary>
    private static readonly (string Statement, string Error)[] Typed =
    [
        ("SELECT MAX((g.x).exist('/a')) AS z, MAX(ABS(g.d)) AS y FROM dbo.g AS g;", "8117"), ("SELECT PATINDEX('a', (g.x).value('(/a)[1]', 'int')) AS z, ABS(g.d) AS y FROM dbo.g AS g;", "8116"),
        ("DECLARE @x xml; SELECT g.id AS z FROM dbo.g AS g ORDER BY g.id OFFSET @x.exist('/a') ROWS;", "10743"),
        ("DECLARE @x xml; SELECT TOP (@x.value('(/a)[1]', 'decimal(9,2)')) g.id AS z FROM dbo.g AS g;", "1060"), ("DECLARE @x xml; SELECT g.id AS z FROM dbo.g AS g ORDER BY g.id OFFSET @x.value('(/a)[1]', 'decimal(9,2)') ROWS;", "10743"),
        ("SELECT (g.x).value('(/a)[1]', 'int') + g.d AS z, ABS(g.d) AS y FROM dbo.g AS g;", "206"),

        // A star that doesn't read the node's column.
        ("SELECT g.*, ABS(g.d) AS y FROM dbo.g AS g CROSS APPLY g.x.nodes('/a') AS t(c);", "206"), ("SELECT ABS(g.d) AS y FROM dbo.g AS g CROSS APPLY g.x.nodes('/a') AS t(c) WHERE EXISTS (SELECT g.*);", "206"), ("SELECT ABS(g.d) AS y FROM dbo.g AS g CROSS APPLY g.x.nodes('/a') AS t(c) WHERE EXISTS (SELECT * FROM dbo.h AS k);", "206"),
        ("SELECT (g.x).exist('/a[1000000000000000000000000000]') AS z, ABS(g.d) AS y FROM dbo.g AS g;", "206"), ("SELECT (g.x).exist('\t/a\r\n') AS z, ABS(g.d) AS y FROM dbo.g AS g;", "206"),
    ];

    [Theory]
    [InlineData(100)]
    [InlineData(170)]
    public async Task A_method_refused_where_or_as_it_is_written_leaves_its_module_unsaid_and_any_other_has_its_type(int level)
    {
        await using var scratch = await server.ScratchAsync();
        await using var session = await Created(scratch, level);
        List<string> refused = [.. Refused.Select(r => r.Statement)], typed = [.. Typed.Select(t => t.Statement)];

        Assert.Equal(Refused.Select(r => r.Error), await First(session, refused));
        Assert.All(Said(refused, level), Assert.Null);
        Assert.Equal(Typed.Select(t => t.Error), await First(session, typed));
        Assert.Equal(Typed.Select(t => new Claim(t.Error, false)), Said(typed, level));
    }

    [Fact]
    public async Task Nodes_without_one_column_in_its_list_leaves_its_statement_unsaid()
    {
        await using var scratch = await server.ScratchAsync();
        await using var session = await Created(scratch, 170);

        // Two columns are refused before what comes first in the text, and without a list the statement is taken.
        string[] lists = ["t(c, e)", "t", "t(c)"];
        var statements = lists.Select(a => $"SELECT ABS(g.d) AS y FROM dbo.g AS g CROSS APPLY g.x.nodes('/a') AS {a};").ToList();

        var errors = await First(session, statements);
        Assert.True(errors is ["8159", null, "206"], string.Join(' ', errors));
        Assert.True(Said(statements, 170) is [null, null, { Error: "206", Hedged: false }]);
    }

    [Fact]
    public async Task A_column_in_brackets_is_no_function_s_whatever_it_is_written_as()
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await using var session = await Created(scratch, 170);
        await using var setup = session.Command("EXEC (N'CREATE SCHEMA x;'); EXEC (N'CREATE FUNCTION x.value (@p nvarchar(50), @t nvarchar(50)) RETURNS int AS BEGIN RETURN 42; END;'); SELECT DB_NAME();");
        var alias = "[" + (string)await setup.ExecuteScalarAsync(token) + "]";
        string[] statements =
        [
            $"SELECT ({alias}.x).value('(/a)[1]', 'int') AS z, ABS({alias}.d) AS y FROM dbo.g AS {alias};", "SELECT (x).value('(/a)[1]', 'int') AS z, ABS(d) AS y FROM dbo.g;",
            "SELECT ((x)).value('(/a)[1]', 'int') AS z, ABS(d) AS y FROM dbo.g;", "SELECT (dbo.g.x).value('(/a)[1]', 'int') AS z, ABS(d) AS y FROM dbo.g;",
        ];

        Assert.Equal(["206", "206", "206", "206"], await First(session, statements));
        Assert.Equal([new Claim("206", false), new Claim("206", false), new Claim("206", false), new Claim("206", false)], Said(statements, 170));
    }

    [Theory]
    [InlineData("QUOTED_IDENTIFIER")]
    [InlineData("ANSI_NULLS")]
    public async Task An_xml_method_is_created_under_any_setting_and_fails_when_it_runs(string setting)
    {
        var token = TestContext.Current.CancellationToken;
        await using var scratch = await server.ScratchAsync();
        await using var session = await Created(scratch, 170);
        // Each on its own: the server reads QUOTED_IDENTIFIER for a whole batch as it parses it.
        foreach (var batch in new[] { $"SET {setting} OFF;", "CREATE PROCEDURE dbo.under_a_setting AS SELECT g.x.value('(/a)[1]', 'int') AS z FROM dbo.g AS g;", $"SET {setting} ON;" })
        {
            await using var command = session.Command(batch);
            await command.ExecuteNonQueryAsync(token);
        }

        await using var run = session.Command("EXEC dbo.under_a_setting;");
        Assert.Equal(1934, (await Assert.ThrowsAsync<SqlException>(() => run.ExecuteNonQueryAsync(token))).Number);
    }

    /// <summary>What haruspex says a module is refused with, and whether it allows for another error first.</summary>
    internal sealed record Claim(string Error, bool Hedged);

    private static bool Holds(Claim claim, string? error) => claim.Hedged ? error is not null : claim.Error == error;

    internal static List<Claim?> Said(IReadOnlyList<string> statements, int level)
    {
        var definitions = statements.Select((s, i) => string.Create(CultureInfo.InvariantCulture, $"CREATE PROCEDURE dbo.p{i} AS {s}")).ToList();
        var messages = RefusedModules.Messages(Schema, definitions, level).ToDictionary(m => m[..m.IndexOf(':', StringComparison.Ordinal)]);
        var errors = RefusedModules.Warned(Schema, definitions, level);
        return
        [
            .. statements.Select((s, i) => string.Create(CultureInfo.InvariantCulture, $"dbo.p{i}")).Select(name =>
                errors.TryGetValue(name, out var error) ? new Claim(error, messages[name].Contains("unless it finds another error first", StringComparison.Ordinal)) : null),
        ];
    }

    internal static async Task<DatabaseSession> Created(ScratchDatabase scratch, int level)
    {
        var token = TestContext.Current.CancellationToken;
        await scratch.ExecuteAsync(string.Create(CultureInfo.InvariantCulture, $"ALTER DATABASE CURRENT SET COMPATIBILITY_LEVEL = {level};"), token);
        foreach (var batch in Schema.Split("\nGO\n"))
            await scratch.ExecuteAsync(batch, token);
        return await scratch.SessionAsync(token);
    }

    internal static async Task<List<string?>> First(DatabaseSession session, IReadOnlyList<string> statements)
    {
        var errors = new List<string?>();
        foreach (var statement in statements)
            errors.Add(await RefusedModules.FirstError(session, $"CREATE OR ALTER PROCEDURE dbo.many AS {statement}", TestContext.Current.CancellationToken));
        return errors;
    }
}
