using System.Data.Common;
using System.Globalization;
using Haruspex.DifferentialTests.Server;
using Haruspex.GraphDocument;
using Haruspex.SqlServer.Graph;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources.Projects;
using Microsoft.Data.SqlClient;

namespace Haruspex.DifferentialTests;

/// <summary>
/// The graph of a project's objects against the server that they are deployed to: what the server's own views say each depends on, which triggers a statement fires, and what stops
/// working once an object is gone. Whatever the server shows, the graph has as an edge or admits as a doubt.
/// </summary>
/// <remarks>
/// The server's views don't say that a statement defines an object, grants on it or fires its trigger, and don't read a string (observed), so the triggers are watched as they run.
/// </remarks>
public class GraphObservationTests(SqlServerFixture server)
{
    private static readonly Lazy<IReadOnlyList<GraphReach>> Deployed = new(() => [.. Fixture.All.Where(f => f.IsDeployed).Select(f => GraphReach.Of(f.Database))]);

    /// <summary>
    /// What each object names. A constraint and a default are their table's, and the columns of a table type its type's. A partition function (class 21) is no object of the graph, and
    /// <c>gate_probe_write</c> is the test database's own.
    /// </summary>
    private const string Dependencies = """
        SELECT CASE WHEN tt.user_type_id IS NULL THEN 'object' ELSE 'type' END, COALESCE(SCHEMA_NAME(tt.schema_id), SCHEMA_NAME(COALESCE(p.schema_id, o.schema_id))), COALESCE(tt.name, p.name, o.name),
               CASE d.referenced_class WHEN 6 THEN 'type' WHEN 10 THEN 'xml' ELSE 'object' END,
               COALESCE(CASE d.referenced_class WHEN 1 THEN OBJECT_SCHEMA_NAME(d.referenced_id) END, d.referenced_schema_name), d.referenced_entity_name, d.referenced_id
        FROM sys.sql_expression_dependencies AS d
        JOIN sys.objects AS o ON o.object_id = d.referencing_id
        LEFT JOIN sys.objects AS p ON p.object_id = o.parent_object_id AND o.type IN ('C', 'D')
        LEFT JOIN sys.table_types AS tt ON tt.type_table_object_id = COALESCE(p.object_id, o.object_id)
        WHERE d.referencing_class IN (1, 7) AND d.referenced_class IN (1, 6, 10) AND d.referenced_database_name IS NULL AND d.referenced_server_name IS NULL
            AND NOT (d.referenced_class = 1 AND COALESCE(d.referenced_id, 0) = COALESCE(p.object_id, o.object_id)) AND o.name <> 'gate_probe_write';
        """;

    /// <summary>
    /// Whether what the server gives as an object's name is none: it lists the alias that an <c>UPDATE</c> or a <c>DELETE</c> aims at, and a trigger's <c>inserted</c> and
    /// <c>deleted</c> (observed). In the fixtures such an alias is one letter, and no object's name is.
    /// </summary>
    private static bool IsNoObject(string? schema, string name) => schema is null && (name.Length == 1 || name is "inserted" or "deleted");

    [Fact]
    public async Task Each_object_the_server_says_another_names_is_an_edge()
    {
        await using var session = await server.WriteAsync(TestContext.Current.CancellationToken);
        var rows = await Rows(session, Dependencies);
        var missing = new List<string>();
        foreach (var row in rows)
        {
            var from = GraphReach.Id((string)row[1]!, (string)row[2]!, (string)row[0]!);
            var (schema, name) = ((string?)row[4], (string)row[5]!);
            // A function that 2022 lacks is a name like any other there.
            if (IsNoObject(schema, name) || (schema is null && ServerFeature.Functions.TryGetValue(name, out var newer) && !server.Has(newer)))
                continue;
            if (Of(from) is not { } graph)
            {
                missing.Add($"no graph has {from}");
                continue;
            }

            var isThere = graph.From(from).Any(e => schema is null
                ? GraphReach.Folded(e.To).EndsWith(new ObjectName("", name).ToString()[2..].ToUpperInvariant(), StringComparison.Ordinal)
                : GraphReach.Folded(e.To) == GraphReach.Id(schema, name, (string)row[3]!));
            var isItself = schema is not null && GraphReach.Id(schema, name, (string)row[3]!) == from;
            var isSaid = row[6] is null && graph.Doubts(from).Any(u => u.Names.Any(n => name.Equals(n.Name, StringComparison.OrdinalIgnoreCase)));
            if (!isThere && !isItself && !isSaid)
                missing.Add($"{from} -> {row[3]}:{schema}.{name}");
        }

        Assert.DoesNotContain(Deployed.Value.SelectMany(g => g.Graph.Nodes), n => n.Name.Split('.')[^1].Length == 1);
        Assert.True(missing.Count == 0, string.Join('\n', missing.Distinct()));
        Assert.True(rows.Count > 600, $"{rows.Count} dependencies");
    }

    /// <summary>
    /// How each module uses what it names. A row for the object itself is compared, not those for its columns, which can be selected where the object is only updated (observed). The
    /// server gives neither use to a <c>TRUNCATE</c>. It doesn't say that a table is selected where the statement also has a temporary table or is a <c>SELECT *</c> (observed), so
    /// a read that it doesn't have is no difference. It gives a trigger's <c>inserted</c> and <c>deleted</c> as the table the trigger is on, which the graph says that it references.
    /// </summary>
    [Fact]
    public async Task What_the_server_says_a_module_selects_and_updates_it_reads_and_writes()
    {
        await using var session = await server.WriteAsync(TestContext.Current.CancellationToken);
        var modules = await Rows(session, "SELECT SCHEMA_NAME(o.schema_id), o.name, RTRIM(o.type) FROM sys.objects AS o JOIN sys.sql_modules AS m ON m.object_id = o.object_id WHERE o.type IN ('P', 'V', 'FN', 'IF', 'TF', 'TR') ORDER BY 1, 2;");
        var (different, compared, refused) = (new List<string>(), 0, 0);
        foreach (var module in modules)
        {
            var from = GraphReach.Id((string)module[0]!, (string)module[1]!);
            if (Of(from) is not { } graph)
                continue;
            List<object?[]> uses;
            try
            {
                uses = await Rows(session, "SELECT OBJECT_SCHEMA_NAME(r.referenced_id), OBJECT_NAME(r.referenced_id), CAST(MAX(CAST(r.is_selected AS int)) AS int), CAST(MAX(CAST(r.is_updated AS int)) AS int) FROM sys.dm_sql_referenced_entities(QUOTENAME(@schema) + N'.' + QUOTENAME(@name), N'OBJECT') AS r WHERE r.referenced_minor_id = 0 AND r.referenced_class = 1 AND r.referenced_id IS NOT NULL AND r.referenced_database_name IS NULL GROUP BY r.referenced_id;", ("@schema", module[0]!), ("@name", module[1]!));
            }
            catch (DbException)
            {
                // The view gives up on a module with a name it can't bind, such as a temporary table's column.
                refused++;
                continue;
            }

            foreach (var use in uses.Where(u => u[0] is not null))
            {
                compared++;
                var to = GraphReach.Id((string)use[0]!, (string)use[1]!);
                var edges = graph.From(from).Where(e => GraphReach.Folded(e.To) == to).ToList();
                if ((int)use[2]! == 1 && !edges.Any(e => e.Kind is GraphEdgeKind.Reads or GraphEdgeKind.Executes || (e.Kind == GraphEdgeKind.References && (string)module[2]! == "TR")))
                    different.Add($"{from} selects {to}: {Said(edges)}");
                if ((int)use[3]! == 1 && !edges.Any(e => e.Kind == GraphEdgeKind.Writes))
                    different.Add($"{from} updates {to}: {Said(edges)}");
                if ((int)use[3]! == 0 && edges.Any(e => e.Kind == GraphEdgeKind.Writes && e.Sites.Any(s => s.Through is null && s.IsSure && s.Operations.Any(o => o is GraphOperation.Insert or GraphOperation.Update or GraphOperation.Delete))))
                    different.Add($"{from} doesn't update {to}: {Said(edges)}");
            }
        }

        Assert.True(compared > 600, $"{compared} uses compared, {refused} modules refused");
        Assert.True(different.Count == 0, $"{compared} compared, {refused} refused\n" + string.Join('\n', different));
    }

    /// <summary>Every trigger says its name when it runs, by a message that a rollback doesn't take back.</summary>
    private const string Triggers = """
        CREATE TABLE dbo.hive (id int NOT NULL PRIMARY KEY, span int NOT NULL);
        GO
        CREATE TABLE dbo.frame (id int NOT NULL PRIMARY KEY, hive_id int NULL CONSTRAINT fk_hive FOREIGN KEY REFERENCES dbo.hive (id) ON DELETE CASCADE ON UPDATE CASCADE);
        GO
        CREATE TABLE dbo.comb (id int NOT NULL PRIMARY KEY, frame_id int NULL CONSTRAINT fk_frame FOREIGN KEY REFERENCES dbo.frame (id) ON DELETE SET NULL);
        GO
        CREATE TABLE dbo.log (id int NOT NULL);
        GO
        CREATE VIEW dbo.hives AS SELECT h.id, h.span FROM dbo.hive AS h;
        GO
        CREATE VIEW dbo.guarded AS SELECT h.id, h.span FROM dbo.hive AS h;
        GO
        CREATE SYNONYM dbo.other_hives FOR dbo.hives;
        GO
        CREATE TRIGGER dbo.hive_added ON dbo.hive AFTER INSERT AS BEGIN RAISERROR (N'ran hive_added', 0, 1) WITH NOWAIT; INSERT dbo.log (id) VALUES (1); END;
        GO
        CREATE TRIGGER dbo.hive_gone ON dbo.hive AFTER DELETE AS RAISERROR (N'ran hive_gone', 0, 1) WITH NOWAIT;
        GO
        CREATE TRIGGER dbo.hive_changed ON dbo.hive AFTER UPDATE AS RAISERROR (N'ran hive_changed', 0, 1) WITH NOWAIT;
        GO
        CREATE TRIGGER dbo.frame_changed ON dbo.frame AFTER UPDATE AS RAISERROR (N'ran frame_changed', 0, 1) WITH NOWAIT;
        GO
        CREATE TRIGGER dbo.frame_gone ON dbo.frame AFTER DELETE AS RAISERROR (N'ran frame_gone', 0, 1) WITH NOWAIT;
        GO
        CREATE TRIGGER dbo.comb_changed ON dbo.comb AFTER UPDATE AS RAISERROR (N'ran comb_changed', 0, 1) WITH NOWAIT;
        GO
        CREATE TRIGGER dbo.log_added ON dbo.log AFTER INSERT AS RAISERROR (N'ran log_added', 0, 1) WITH NOWAIT;
        GO
        CREATE TRIGGER dbo.guarded_instead ON dbo.guarded INSTEAD OF DELETE AS RAISERROR (N'ran guarded_instead', 0, 1) WITH NOWAIT;
        GO
        CREATE TRIGGER watch ON DATABASE FOR CREATE_TABLE AS RAISERROR (N'ran watch', 0, 1) WITH NOWAIT;
        """;

    [Theory]
    [InlineData("INSERT dbo.hive (id, span) VALUES (9, 1)", "hive_added log_added")]
    [InlineData("DELETE dbo.hive", "comb_changed frame_gone hive_gone")]
    [InlineData("UPDATE dbo.hive SET id = id + 10", "frame_changed hive_changed")]
    [InlineData("DELETE dbo.hives", "comb_changed frame_gone hive_gone")]
    [InlineData("DELETE dbo.other_hives", "comb_changed frame_gone hive_gone")]
    [InlineData("DELETE dbo.guarded", "guarded_instead")]
    [InlineData("INSERT dbo.guarded (id, span) VALUES (9, 1)", "hive_added log_added")]
    [InlineData("DELETE dbo.frame", "comb_changed frame_gone")]
    [InlineData("TRUNCATE TABLE dbo.log", "")]
    [InlineData("MERGE dbo.hive AS h USING (VALUES (1, 5)) AS v (id, span) ON h.id = v.id WHEN MATCHED THEN UPDATE SET span = v.span WHEN NOT MATCHED THEN INSERT (id, span) VALUES (v.id, v.span);", "hive_added hive_changed log_added")]
    [InlineData("CREATE TABLE dbo.fresh (id int NULL)", "watch")]
    [InlineData("SELECT h.id INTO dbo.copied FROM dbo.hive AS h", "watch")]
    public async Task Each_trigger_that_runs_is_reached(string statement, string ran)
    {
        var token = TestContext.Current.CancellationToken;
        using var dir = new TempDirectory();
        dir.File("a.sql", $"{Triggers}\nGO\nCREATE PROCEDURE dbo.act AS {statement};");
        await using var database = await server.ScratchAsync();
        await database.DeployAsync(dir.Path);
        await database.ExecuteAsync("INSERT dbo.hive (id, span) VALUES (1, 1), (2, 1); INSERT dbo.frame (id, hive_id) VALUES (1, 1), (2, 2); INSERT dbo.comb (id, frame_id) VALUES (1, 1);", token);
        var said = await Said(database, token);

        Assert.Equal(ran, string.Join(' ', said));
        var graph = GraphReach.Of(dir.Path);
        var reached = graph.All(GraphReach.Id("dbo", "act"));
        Assert.All(said, s => Assert.Contains(s == "watch" ? "DDL-TRIGGER:WATCH" : GraphReach.Id("dbo", s), reached));
    }

    /// <summary>
    /// The code of another database, whose project this one refers to, names this one: what it fires here is reached from the statement that sets it off. A trigger on a database runs
    /// for a statement about an object of that database, whichever one the statement is in (observed).
    /// </summary>
    [Theory]
    [InlineData("EXEC {0}.dbo.post", "INSERT dbo.entry (id) VALUES (1)", "frame_gone hive_gone")]
    [InlineData("EXEC {0}.dbo.post", "CREATE TABLE {1}.dbo.fresh (id int NULL)", "watch")]
    [InlineData("EXEC {0}.dbo.post", "SELECT 1 AS id INTO {1}.dbo.fresh", "watch")]
    [InlineData("EXEC {0}.dbo.post", "CREATE TABLE dbo.fresh (id int NULL)", "log_added")]
    [InlineData("CREATE TABLE {0}.dbo.fresh (id int NULL)", "RETURN", "log_added")]
    [InlineData("SELECT 1 AS id INTO {0}.dbo.fresh", "RETURN", "log_added")]
    public async Task What_another_database_s_code_fires_here_is_reached(string act, string post, string ran)
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await server.ScratchAsync();
        await using var ledger = await server.ScratchAsync();
        using var dir = new TempDirectory();
        dir.File("own/a.sql", $"{Triggers}\nGO\nCREATE PROCEDURE dbo.act AS {string.Format(CultureInfo.InvariantCulture, act, ledger.Name)};");
        dir.File("own/own.sqlproj", $"""<Project Sdk="Microsoft.Build.Sql/2.3.0"><ItemGroup><ProjectReference Include="../ledger/ledger.sqlproj" DatabaseVariableLiteralValue="{ledger.Name}" /></ItemGroup></Project>""");
        dir.File("ledger/a.sql", $"CREATE TABLE dbo.entry (id int NOT NULL);\nGO\nCREATE TRIGGER dbo.entry_added ON dbo.entry AFTER INSERT AS DELETE {database.Name}.dbo.hives;\nGO\nCREATE TRIGGER noted ON DATABASE FOR CREATE_TABLE AS INSERT {database.Name}.dbo.log (id) VALUES (1);\nGO\nCREATE PROCEDURE dbo.post AS {string.Format(CultureInfo.InvariantCulture, post, ledger.Name, database.Name)};");
        dir.File("ledger/ledger.sqlproj", """<Project Sdk="Microsoft.Build.Sql/2.3.0" />""");
        await ledger.DeployAsync(Path.Combine(dir.Path, "ledger"));
        await database.DeployAsync(Path.Combine(dir.Path, "own"));
        await database.ExecuteAsync("INSERT dbo.hive (id, span) VALUES (1, 1); INSERT dbo.frame (id, hive_id) VALUES (1, 1);", token);
        var said = await Said(database, token);

        Assert.Equal(ran, string.Join(' ', said));
        var graph = new GraphReach(ObjectGraph.Of(SqlProjectReader.Read(Path.Combine(dir.Path, "own", "own.sqlproj"), statements: true).Model));
        var reached = graph.All(GraphReach.Id("dbo", "act"));
        Assert.All(said, s => Assert.Contains(s == "watch" ? "DDL-TRIGGER:WATCH" : GraphReach.Id("dbo", s), reached));
        Assert.DoesNotContain(graph.Doubts(GraphReach.Id("dbo", "act")), u => u.Scope == GraphScope.Any);
    }

    /// <summary>
    /// The question a graph is asked: what stops working without this object? Each is renamed, and every module of its fixture is refreshed, and each procedure's statements are
    /// compiled without being run (<c>FMTONLY</c>). A trigger's body isn't: the server compiles one only as it runs.
    /// </summary>
    [Fact]
    public async Task Whatever_breaks_without_an_object_reaches_it_or_says_that_it_may()
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await server.ScratchAsync();
        foreach (var fixture in Fixture.All.Where(f => f.IsDeployed))
            await database.DeployAsync(fixture.Database, server.Refused(fixture.Name));
        await using var session = await database.SessionAsync(token);
        var objects = await Rows(session, "SELECT SCHEMA_NAME(o.schema_id), o.name, RTRIM(o.type) FROM sys.objects AS o WHERE o.type IN ('U', 'V', 'P', 'FN', 'IF', 'TF', 'SN') AND o.is_ms_shipped = 0 ORDER BY 1, 2;");
        var arguments = (await Rows(session, "SELECT OBJECT_SCHEMA_NAME(p.object_id), OBJECT_NAME(p.object_id), p.name FROM sys.parameters AS p JOIN sys.procedures AS o ON o.object_id = p.object_id WHERE p.is_readonly = 0 AND p.name <> '';"))
            .ToLookup(p => ((string)p[0]!, (string)p[1]!), p => $"{p[2]} = NULL");
        var (silent, broken, kept) = (new List<string>(), 0, 0);
        foreach (var graph in Deployed.Value)
        {
            var its = objects.Where(o => graph.Graph.Nodes.Any(n => GraphReach.Folded(n.Id) == GraphReach.Id((string)o[0]!, (string)o[1]!) && n.Definitions.Count > 0)).Select(o => (Schema: (string)o[0]!, Name: (string)o[1]!, Type: (string)o[2]!)).ToList();
            List<(string Schema, string Name, string Sql)> modules =
            [
                .. its.Where(o => o.Type is "V" or "FN" or "IF" or "TF").Select(o => (o.Schema, o.Name, $"EXEC sys.sp_refreshsqlmodule N'{Quoted(o.Schema, o.Name).Replace("'", "''", StringComparison.Ordinal)}';")),
                .. its.Where(o => o.Type == "P").Select(o => (o.Schema, o.Name, $"SET FMTONLY ON; EXEC {Quoted(o.Schema, o.Name)} {string.Join(", ", arguments[(o.Schema, o.Name)])};")),
            ];
            var sound = new List<(string Schema, string Name, string Sql)>();
            foreach (var module in modules)
            {
                if (await Runs(session, module.Sql))
                    sound.Add(module);
            }

            var reached = sound.ToDictionary(m => m, m => graph.All(GraphReach.Id(m.Schema, m.Name)));
            foreach (var one in its)
            {
                var rename = $"BEGIN TRANSACTION; EXEC sys.sp_rename N'{Quoted(one.Schema, one.Name).Replace("'", "''", StringComparison.Ordinal)}', N'obs_gone';";
                if (!await Runs(session, rename))
                {
                    // A schema-bound module holds it.
                    kept++;
                    await Runs(session, "IF @@TRANCOUNT > 0 ROLLBACK;");
                    continue;
                }

                foreach (var module in sound.Where(m => (m.Schema, m.Name) != (one.Schema, one.Name)))
                {
                    if (await Runs(session, module.Sql))
                        continue;
                    broken++;
                    if (!reached[module].Contains(GraphReach.Id(one.Schema, one.Name)) && !graph.Admits(reached[module], one.Schema, one.Name))
                        silent.Add($"{module.Schema}.{module.Name} breaks without {one.Schema}.{one.Name}");

                    // An error that ended the transaction gave the object its name back.
                    if (await Rows(session, "SELECT @@TRANCOUNT;") is [[0]])
                        Assert.True(await Runs(session, rename));
                }

                await Runs(session, "IF @@TRANCOUNT > 0 ROLLBACK;");
            }
        }

        Assert.True(broken > 500, $"{broken} broke, {kept} objects couldn't be renamed");
        Assert.True(silent.Count == 0, $"{broken} broke, {kept} kept\n" + string.Join('\n', silent));
    }

    private static GraphReach? Of(string id) => Deployed.Value.FirstOrDefault(g => g.Graph.Nodes.Any(n => GraphReach.Folded(n.Id) == id && n.Definitions.Count > 0));

    private static string Quoted(string schema, string name) => $"[{schema.Replace("]", "]]", StringComparison.Ordinal)}].[{name.Replace("]", "]]", StringComparison.Ordinal)}]";

    private static string Said(IEnumerable<GraphEdge> edges) => string.Join("; ", edges.Select(e => $"{e.Kind} {string.Join(' ', e.Sites.Select(s => string.Create(CultureInfo.InvariantCulture, $"{s.At}{(s.IsSure ? "" : "?")}")))}"));

    /// <summary>The names in the messages <c>ran …</c> that calling <c>dbo.act</c> gives, each once, in order.</summary>
    private static async Task<IReadOnlyList<string>> Said(ScratchDatabase database, CancellationToken token)
    {
        await using var connection = await database.OpenAsync(token);
        var said = new List<string>();
        connection.InfoMessage += (_, e) => said.AddRange(e.Errors.Cast<SqlError>().Select(m => m.Message).Where(m => m.StartsWith("ran ", StringComparison.Ordinal)).Select(m => m["ran ".Length..]));
        await using var command = connection.CreateCommand();
        command.CommandText = "EXEC dbo.act;";
        await command.ExecuteNonQueryAsync(token);
        return [.. said.Distinct().Order(StringComparer.Ordinal)];
    }

    private static async Task<bool> Runs(DatabaseSession session, string sql)
    {
        try
        {
            await using var command = session.Command(sql + " SET FMTONLY OFF;");
            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            return true;
        }
        catch (DbException)
        {
            await using var off = session.Command("SET FMTONLY OFF;");
            await off.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            return false;
        }
    }

    private static async Task<List<object?[]>> Rows(DatabaseSession session, string sql, params (string Name, object Value)[] values)
    {
        await using var command = session.Command(sql);
        foreach (var (name, value) in values)
            command.Parameters.AddWithValue(name, value);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var rows = new List<object?[]>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            var row = new object[reader.FieldCount];
            reader.GetValues(row);
            rows.Add([.. row.Select(v => v is DBNull ? null : v)]);
        }

        return rows;
    }
}
