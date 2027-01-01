using Haruspex.Diagnostics;
using Haruspex.GraphDocument;
using Haruspex.SqlServer.Graph;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources;
using Haruspex.SqlServer.Sources.Projects;
using Haruspex.SqlServer.Syntax;

namespace Haruspex.Tests.Graph;

/// <summary>What a script, a deployment script and a query file do, and what stays the object's that a script declares.</summary>
public sealed class ScriptEdgeTests
{
    private const string Hives = "CREATE TABLE apiary.hive (id int NOT NULL PRIMARY KEY, yard nvarchar(40) NULL);\nGO\nCREATE TABLE apiary.frame (id int NOT NULL, hive_id int NULL);\n";

    private const string Key = "ALTER TABLE apiary.frame ADD CONSTRAINT fk FOREIGN KEY (hive_id) REFERENCES apiary.hive (id) ON DELETE CASCADE;";

    private const string Clear = "CREATE PROCEDURE apiary.clear AS DELETE apiary.hive;";

    [Fact]
    public void A_script_does_what_its_statements_do()
    {
        var graph = Of(("seed.sql", "INSERT apiary.hive (id) SELECT f.id FROM apiary.frame AS f;\nGO\nGRANT SELECT ON apiary.hive TO keeper;"));

        Assert.Equal(
            ["script:seed.sql reads apiary.frame", "script:seed.sql references apiary.hive", "script:seed.sql writes (insert) apiary.hive"],
            GraphText.From(graph, "script:seed.sql"));
        var node = Assert.Single(graph.Nodes, n => n.Kind == "script");
        Assert.Equal(("script:seed.sql", "seed.sql", "source", "seed.sql:1:1"), (node.Id, node.Name, node.Origin, string.Join(' ', node.Definitions)));
    }

    // What only declares an object is the object's, wherever it is, and the script that holds it has nothing of its own.
    [Theory]
    [InlineData("CREATE TABLE apiary.comb (id int NOT NULL REFERENCES apiary.hive (id));")]
    [InlineData(Key)]
    [InlineData("CREATE INDEX ix ON apiary.hive (yard);")]
    [InlineData("CREATE SYNONYM apiary.nest FOR apiary.hive;")]
    [InlineData("CREATE TYPE apiary.weight FROM int;")]
    [InlineData("CREATE SEQUENCE apiary.tag AS int;")]
    [InlineData("CREATE QUEUE apiary.post;")]
    [InlineData("CREATE SECURITY POLICY apiary.keep ADD FILTER PREDICATE apiary.pick(id) ON apiary.hive;")]
    [InlineData("CREATE SCHEMA yard;")]
    [InlineData("SET NOCOUNT ON; PRINT 'done';")]
    public void A_script_that_only_declares_objects_is_no_node(string sql) => Assert.DoesNotContain(Of(("more.sql", sql)).Nodes, n => n.Kind == "script");

    [Theory]
    [InlineData("ALTER TABLE apiary.hive ALTER COLUMN yard nvarchar(50);")]
    [InlineData("IF 1 = 1 ALTER TABLE apiary.hive ADD note int;")]
    [InlineData("DROP INDEX ix ON apiary.hive;")]
    [InlineData("EXEC (N'ALTER TABLE apiary.hive ADD note int;');")]
    public void A_script_that_changes_an_object_defines_it(string sql) =>
        Assert.Contains(GraphText.From(Of(("more.sql", sql)), "script:more.sql"), l => l.StartsWith("script:more.sql writes (define) apiary.hive", StringComparison.Ordinal));

    // A key under a condition is still the table's, which a reader goes on from, and the script's own statement is beside it.
    [Theory]
    [InlineData(Key, false, false)]
    [InlineData("IF 1 = 1 " + Key, true, false)]
    [InlineData(Key, true, true)]
    [InlineData("IF 1 = 1 " + Key, true, true)]
    public void A_key_is_the_tables_wherever_it_is_made(string sql, bool isPossible, bool isDeployed)
    {
        var graph = isDeployed ? Project(sql, Clear) : Of(("key.sql", sql), ("clear.sql", Clear));

        Assert.Contains($"apiary.hive writes (delete) apiary.frame{(isPossible ? "?" : "")} in foreign-key on delete", GraphText.From(graph, "apiary.hive"));
        Assert.Contains($"apiary.frame references apiary.hive{(isPossible ? "?" : "")}", GraphText.From(graph, "apiary.frame"));
        Assert.Contains(GraphReach.Id("apiary", "frame"), new GraphReach(graph).All(GraphReach.Id("apiary", "clear")));
        Assert.Equal(isPossible, GraphText.Lines(graph).Any(l => l.StartsWith("script:", StringComparison.Ordinal) && l.EndsWith("writes (define) apiary.frame", StringComparison.Ordinal)));
    }

    [Fact]
    public void Each_statement_that_declares_something_of_an_object_is_one_of_its_definitions()
    {
        var graph = Of(("add_note.sql", "ALTER TABLE apiary.hive ADD note int;"), ("a_index.sql", "CREATE INDEX ix ON apiary.hive (yard);"));

        Assert.Equal(["schema.sql:1:1", "a_index.sql:1:1", "add_note.sql:1:1"], Assert.Single(graph.Nodes, n => n.Name == "apiary.hive").Definitions.Select(d => d.ToString()));
        Assert.Empty(graph.Unresolved);
    }

    // The batches of a file run one after another in one session.
    [Fact]
    public void A_scripts_temporary_table_is_its_own_in_a_later_batch() => Assert.Equal(
        ["script:load.sql reads apiary.hive", "script:load.sql writes (insert) apiary.frame"],
        GraphText.From(Of(("load.sql", "SELECT h.id INTO #load FROM apiary.hive AS h;\nGO\nINSERT apiary.frame (id) SELECT l.id FROM #load AS l;")), "script:load.sql")
            .Where(l => !l.Contains("#load", StringComparison.Ordinal)));

    // A procedure that the script calls has the script's #work, as it has any caller's.
    [Fact]
    public void A_procedure_that_reads_its_callers_temporary_table_may_read_the_scripts()
    {
        var graph = Of(("load.sql", "CREATE TABLE #work (id int);\nGO\nEXEC apiary.fill;"), ("fill.sql", "CREATE PROCEDURE apiary.fill AS INSERT #work (id) SELECT h.id FROM apiary.hive AS h;"));

        Assert.Contains("script:load.sql executes apiary.fill", GraphText.From(graph, "script:load.sql"));
        Assert.Contains(graph.Edges, e => e.From == "object:apiary.fill" && e.To == "script:load.sql" && e.Sites.All(s => !s.IsSure && s.In == "temporary-table"));
    }

    [Fact]
    public void A_deployment_script_does_all_that_it_says()
    {
        var graph = Project("DELETE apiary.frame;\nGO\nCREATE INDEX ix ON apiary.hive (yard);\nGO\nEXEC sp_bindefault N'apiary.none', N'apiary.hive.yard';");

        var lines = GraphText.From(graph, "script:after.sql");
        Assert.Contains("script:after.sql writes (delete) apiary.frame", lines);
        Assert.Contains("script:after.sql writes (define) apiary.hive", lines);
        Assert.Single(graph.Nodes, n => n is { Kind: "script", Id: "script:after.sql" });
        Assert.Single(Assert.Single(graph.Nodes, n => n.Name == "apiary.hive").Definitions);
    }

    // After a USE of any other database, what the script names here is only perhaps this one's.
    [Theory]
    [InlineData("DELETE apiary.hive;", false)]
    [InlineData("USE [$(DatabaseName)];\nGO\nDELETE apiary.hive;", false)]
    [InlineData("USE $(databaseName);\nGO\nDELETE apiary.hive;", false)]
    [InlineData("DELETE [$(DatabaseName)].apiary.hive;", false)]
    [InlineData("EXEC (N'DELETE $(DatabaseName).apiary.hive;');", true)]
    [InlineData("EXEC (N'USE [$(DatabaseName)]; DELETE apiary.hive;');", true)]
    [InlineData("EXEC (N'USE $(DatabaseName); DELETE [$(DatabaseName)].apiary.hive;');", true)]
    [InlineData("EXEC sp_executesql N'USE [$(DatabaseName)]; DELETE apiary.hive;';", true)]
    [InlineData("USE [$(Other)];\nGO\nDELETE apiary.hive;", true)]
    [InlineData(":setvar DatabaseName other\nUSE [$(DatabaseName)];\nGO\nDELETE apiary.hive;", true)]
    [InlineData("USE master;\nGO\nDELETE apiary.hive;", true)]
    [InlineData("USE master;\nGO\nEXEC (N'DELETE apiary.hive;');", true)]
    [InlineData("USE master;\nGO\nUSE [$(DatabaseName)];\nGO\nDELETE apiary.hive;", false)]
    [InlineData("IF 1 = 1 USE master;\nDELETE apiary.hive;", true)]
    [InlineData("USE master;\nIF 1 = 1 USE [$(DatabaseName)];\nDELETE apiary.hive;", true)]
    public void A_deployment_script_that_leaves_the_database_may_write_this_ones_table(string sql, bool isPossible) =>
        Assert.Contains($"script:after.sql writes (delete) apiary.hive{(isPossible ? "?" : "")}", GraphText.From(Project(sql), "script:after.sql").Select(l => l.Replace(" dynamic", "", StringComparison.Ordinal)));

    // A string that leaves the database, or goes to it by name from a module's body.
    [Theory]
    [InlineData("USE [$(DatabaseName)]; DELETE apiary.hive;", true)]
    [InlineData("USE master; USE [$(DatabaseName)]; DELETE apiary.hive;", true)]
    [InlineData("USE [$(DatabaseName)]; USE master; DELETE apiary.hive;", false)]
    public void A_string_in_a_body_that_names_this_database_may_write_its_table(string text, bool writes)
    {
        var graph = Project("PRINT 'done';", $"CREATE PROCEDURE apiary.tidy AS EXEC (N'{text}');");

        Assert.Equal(writes, GraphText.From(graph, "apiary.tidy").Any(l => l.StartsWith("apiary.tidy writes (delete) apiary.hive?", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("USE master;\nGO\nCREATE TABLE apiary.comb (id int);", true)]
    [InlineData("USE master;\nGO\nCREATE PROCEDURE apiary.tidy AS RETURN;", true)]
    [InlineData("CREATE TABLE apiary.comb (id int);", false)]
    public void A_deployment_script_that_leaves_the_database_may_fire_this_ones_trigger(string sql, bool isPossible)
    {
        var graph = Project(sql, "CREATE TRIGGER made ON DATABASE FOR CREATE_TABLE, CREATE_PROCEDURE AS PRINT 'made';");

        var edge = Assert.Single(graph.Edges, e => e.From == "script:after.sql" && e.To == "ddl-trigger:made");
        Assert.Equal(!isPossible, edge.Sites.Any(s => s.IsSure));
    }

    // The two run in one session, and one may include the other.
    [Fact]
    public void A_deployment_script_that_leaves_the_database_leaves_it_for_the_next()
    {
        using var dir = new TempDirectory();
        dir.File("schema.sql", Hives);
        dir.File("before.sql", "USE master;");
        dir.File("after.sql", "DELETE apiary.hive;\nGO\nUSE [$(DatabaseName)];\nGO\nDELETE apiary.frame;");
        dir.File("apiary.sqlproj", """<Project Sdk="Microsoft.Build.Sql/2.3.0"><ItemGroup><Build Remove="before.sql;after.sql" /><PreDeploy Include="before.sql" /><PostDeploy Include="after.sql" /></ItemGroup></Project>""");

        var lines = GraphText.From(ObjectGraph.Of(SqlProjectReader.Read(Path.Combine(dir.Path, "apiary.sqlproj"), statements: true).Model), "script:after.sql");

        Assert.Contains("script:after.sql writes (delete) apiary.hive?", lines);
        Assert.Contains("script:after.sql writes (delete) apiary.frame", lines);
    }

    [Fact]
    public void What_a_statement_in_a_string_sets_off_says_that_it_is_in_one()
    {
        var graph = Of(
            ("more.sql", "EXEC (N'CREATE TABLE apiary.comb (id int);');\nGO\nCREATE TABLE apiary.wax (id int);"),
            ("triggers.sql", "CREATE TRIGGER made ON DATABASE FOR CREATE_TABLE AS PRINT 'made';"),
            ("notes.sql", "CREATE QUEUE apiary.post;\nGO\nCREATE SERVICE post ON QUEUE apiary.post;\nGO\nCREATE EVENT NOTIFICATION told ON DATABASE FOR CREATE_TABLE TO SERVICE 'post', 'current database';"));

        foreach (var to in new[] { "ddl-trigger:made", "object:apiary.post" })
            Assert.Equal([(1, true), (3, false)], Assert.Single(graph.Edges, e => e.From == "script:more.sql" && e.To == to).Sites.Select(s => (s.At.Line, s.IsDynamic)).Order());
    }

    [Theory]
    [InlineData("EXEC (N'ALTER PROCEDURE apiary.tidy AS RETURN 1;');", "0.sql:1:9")]
    [InlineData("ALTER PROCEDURE apiary.tidy AS RETURN 1;", "0.sql:1:1")]
    [InlineData("CREATE PROCEDURE apiary.build AS EXEC (N'ALTER PROCEDURE apiary.tidy AS RETURN 1;');", "0.sql:1:42")]
    public void The_statement_that_creates_a_module_comes_first(string changes, string at) => Assert.Equal(
        ["tidy.sql:1:1", at],
        Assert.Single(Of(("0.sql", changes), ("tidy.sql", "CREATE PROCEDURE apiary.tidy AS RETURN 0;")).Nodes, n => n.Name == "apiary.tidy").Definitions.Select(d => d.ToString()));

    [Theory]
    [InlineData("CREATE TABLE apiary.comb (id int NOT NULL);", "made", true)]
    // Which event a module raises isn't held, so each trigger may be fired.
    [InlineData("CREATE PROCEDURE apiary.tidy AS RETURN;", "proc", true)]
    [InlineData("CREATE PROCEDURE apiary.tidy AS RETURN;", "made", true)]
    [InlineData("CREATE INDEX ix ON apiary.hive (yard);", "made", false)]
    public void A_script_fires_the_trigger_for_what_it_declares(string sql, string trigger, bool fires)
    {
        var graph = Of(
            ("more.sql", sql),
            ("triggers.sql", "CREATE TRIGGER made ON DATABASE FOR CREATE_TABLE AS PRINT 'made';\nGO\nCREATE TRIGGER [proc] ON DATABASE FOR CREATE_PROCEDURE AS PRINT 'proc';"));

        Assert.Equal(fires, GraphText.From(graph, "script:more.sql").Contains($"script:more.sql fires ddl-trigger:{trigger}? in ddl-trigger"));
    }

    [Fact]
    public void A_query_file_does_what_its_query_does()
    {
        using var dir = new TempDirectory();
        dir.File("db/schema.sql", Hives);
        dir.File("queries/hives.sql", "SELECT h.id FROM apiary.hive AS h WHERE h.yard = @yard;");
        dir.File("queries/count.sql", "DECLARE @sql nvarchar(99) = @text; EXEC (@sql);");
        var read = SqlScriptFolder.Read(Path.Combine(dir.Path, "db"), statements: true).Model;
        List<QueryFile> queries = [Query("queries/hives.sql"), Query("queries/count.sql")];

        var graph = ObjectGraph.Of(read, queries);

        Assert.Equal(["query:queries/hives.sql reads apiary.hive"], GraphText.From(graph, "query:queries/hives.sql"));
        Assert.Equal(["! query:queries/count.sql dynamic-sql any"], GraphText.From(graph, "query:queries/count.sql"));
        Assert.Equal(["queries/count.sql", "queries/hives.sql"], graph.Nodes.Where(n => n.Kind == "query-file").Select(n => n.Name).Order(StringComparer.Ordinal));

        QueryFile Query(string path) => Assert.IsType<Succeeded<QueryFile>>(QueryFileReader.Read(Path.Combine(dir.Path, path), path)).Value;
    }

    // An insert into the hive sets off nothing that has to do with the frame, unless the two variables hold one name.
    [Fact]
    public void Two_objects_that_a_deployment_script_names_through_two_variables_are_two_nodes()
    {
        var graph = Project("CREATE TRIGGER apiary.[$(First)] ON apiary.hive AFTER INSERT AS DELETE apiary.hive;\nGO\nCREATE SYNONYM apiary.[$(Second)] FOR apiary.frame;");

        var first = Named(graph, "First");
        var second = Named(graph, "Second");
        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(("trigger", "synonym"), (first.Kind, second.Kind));
        Assert.Contains($"apiary.hive fires {first.Name}? in trigger on insert", GraphText.Lines(graph));
        Assert.Contains($"{second.Name} references apiary.frame?", GraphText.Lines(graph));
    }

    // Each may have the other's name, or that of an object of the project's, and then another definition.
    [Theory]
    [InlineData("CREATE SYNONYM apiary.[$(First)] FOR apiary.hive;")]
    [InlineData("CREATE SYNONYM apiary.[$(First)] FOR apiary.hive;\nGO\nCREATE SYNONYM apiary.[$(Second)] FOR apiary.frame;")]
    [InlineData("CREATE SYNONYM [$(First)].nest FOR apiary.hive;\nGO\nCREATE SYNONYM [$(Second)].nest FOR apiary.frame;")]
    [InlineData("CREATE TRIGGER apiary.[$(First)] ON apiary.hive AFTER INSERT AS DELETE apiary.hive;\nGO\nCREATE TRIGGER apiary.[$(Second)] ON apiary.frame AFTER INSERT AS DELETE apiary.frame;")]
    [InlineData("CREATE TRIGGER [$(First)] ON DATABASE FOR CREATE_TABLE AS DELETE apiary.hive;\nGO\nCREATE TABLE apiary.comb (id int);")]
    public void No_edge_of_an_object_named_through_a_variable_is_sure(string sql)
    {
        var graph = Project(sql);

        var unset = graph.Edges.Where(e => (e.From + e.To).Contains(SqlcmdVariableReference.Unset, StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(unset);
        Assert.All(unset.SelectMany(e => e.Sites), s => Assert.False(s.IsSure));
    }

    // A name without a schema may be one of the script's own, and through another variable it surely isn't.
    [Theory]
    [InlineData("WITH [$(First)] AS (SELECT id FROM apiary.hive) DELETE [$(FIRST)];", true)]
    [InlineData("WITH [$(First)] AS (SELECT id FROM apiary.hive) DELETE [$(Second)];", false)]
    [InlineData("UPDATE [$(Second)] SET yard = N'x' FROM apiary.hive AS [$(First)];", false)]
    public void A_name_through_another_variable_is_not_surely_the_scripts_own(string sql, bool isOwn)
    {
        var lines = GraphText.From(Project(sql), "script:after.sql");

        Assert.Equal(isOwn, lines.Any(l => l.Contains(" writes ", StringComparison.Ordinal) && !l.EndsWith('?')));
        Assert.Equal(!isOwn, lines.Any(l => l.StartsWith("! ", StringComparison.Ordinal) && l.Contains(" any", StringComparison.Ordinal)));
    }

    // The variable may hold the name, which is then the script's own, or another.
    [Theory]
    [InlineData("WITH [$(First)] AS (SELECT id FROM apiary.frame) DELETE hive;", "writes (delete) apiary.frame?")]
    [InlineData("DELETE hive FROM apiary.frame AS [$(First)];", "writes (delete) apiary.frame?")]
    [InlineData("WITH nest AS (SELECT id FROM apiary.frame) DELETE [$(First)];", "writes (delete) apiary.frame?")]
    [InlineData("WITH [$(First)] AS (SELECT id FROM apiary.hive) DELETE [$(Second)];", "writes (delete) apiary.hive?")]
    [InlineData("WITH [$(First)] AS (SELECT id FROM apiary.frame) INSERT apiary.frame (id) SELECT id FROM dwelling;", "reads dbo.dwelling?")]
    public void A_name_beside_one_through_a_variable_may_be_it(string sql, string edge)
    {
        var graph = Project(sql, "CREATE TABLE dbo.dwelling (id int);\nGO\nCREATE TABLE dbo.hive (id int);");

        Assert.Contains("script:after.sql " + edge, GraphText.From(graph, "script:after.sql"));
        Assert.DoesNotContain("script:after.sql writes (delete) dbo.hive", GraphText.From(graph, "script:after.sql"));
    }

    // The variable may hold the trigger's name, and the script's definition then stands.
    [Theory]
    [InlineData("ALTER TRIGGER dbo.[$(First)] ON apiary.hive AFTER DELETE AS DELETE apiary.frame;")]
    [InlineData("DROP TRIGGER dbo.[$(First)];\nGO\nCREATE TRIGGER dbo.[$(First)] ON apiary.hive AFTER DELETE AS DELETE apiary.frame;")]
    [InlineData("EXEC (N'ALTER TRIGGER dbo.[$(First)] ON apiary.hive AFTER DELETE AS DELETE apiary.frame;');")]
    public void A_trigger_replaced_through_a_variable_surely_does_nothing(string sql) =>
        Possible(Project(sql, "CREATE TABLE dbo.diary (id int);\nGO\nCREATE TRIGGER dbo.smoke ON dbo.diary AFTER INSERT AS DELETE dbo.diary;"), "object:dbo.smoke", "writes (delete) dbo.diary?");

    [Theory]
    [InlineData("ALTER TRIGGER [$(First)] ON DATABASE FOR CREATE_TABLE AS DELETE apiary.frame;")]
    [InlineData("DROP TRIGGER [$(First)] ON DATABASE;\nGO\nCREATE TRIGGER [$(First)] ON DATABASE FOR CREATE_TABLE AS DELETE apiary.frame;")]
    [InlineData("EXEC (N'ALTER TRIGGER [$(First)] ON DATABASE FOR CREATE_TABLE AS DELETE apiary.frame;');")]
    public void A_trigger_on_the_database_replaced_through_a_variable_surely_does_nothing(string sql) =>
        Possible(Project(sql, "CREATE TABLE dbo.diary (id int);\nGO\nCREATE TRIGGER smoke ON DATABASE FOR DROP_TABLE AS DELETE dbo.diary;"), "ddl-trigger:smoke", "writes (delete) dbo.diary?");

    // What it names is the variable's CTE or the trigger's own rows, and no object.
    [Fact]
    public void A_trigger_s_own_rows_beside_a_cte_through_a_variable_are_no_object()
    {
        var graph = Project("PRINT 1;", "CREATE TRIGGER dbo.smoke ON apiary.frame AFTER INSERT AS WITH [$(First)] AS (SELECT id FROM apiary.frame) DELETE apiary.hive WHERE id IN (SELECT id FROM inserted);");

        Assert.DoesNotContain(graph.Unresolved, u => u.In == "object:dbo.smoke");
    }

    private static void Possible(DependencyGraph graph, string trigger, string edge)
    {
        var lines = GraphText.From(graph, GraphText.Id(trigger));
        Assert.Contains(lines, l => l.EndsWith($"smoke {edge}", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.EndsWith($"smoke {edge.TrimEnd('?')}", StringComparison.Ordinal));
        Assert.Contains(graph.Unresolved, u => u.In == trigger && u.Reason == "defined-twice");
    }

    private const string Kept = """
        CREATE TABLE dbo.diary (id int);
        GO
        CREATE TABLE dbo.nest (id int NOT NULL CONSTRAINT pk PRIMARY KEY);
        GO
        CREATE FUNCTION dbo.seen (@id int) RETURNS TABLE WITH SCHEMABINDING AS RETURN SELECT 1 AS ok;
        GO
        CREATE FUNCTION dbo.fit (@id int) RETURNS int AS BEGIN RETURN 1; END;
        GO
        CREATE TABLE dbo.egg (id int CONSTRAINT good CHECK (dbo.fit(id) > 0), nest_id int CONSTRAINT held FOREIGN KEY REFERENCES dbo.nest (id) ON DELETE CASCADE);
        GO
        CREATE TABLE dbo.past (id int NOT NULL, f datetime2 NOT NULL, t datetime2 NOT NULL);
        GO
        CREATE TABLE dbo.now (id int NOT NULL PRIMARY KEY, f datetime2 GENERATED ALWAYS AS ROW START NOT NULL, t datetime2 GENERATED ALWAYS AS ROW END NOT NULL, PERIOD FOR SYSTEM_TIME (f, t)) WITH (SYSTEM_VERSIONING = ON (HISTORY_TABLE = dbo.past));
        GO
        CREATE SECURITY POLICY dbo.guard ADD FILTER PREDICATE dbo.seen(id) ON dbo.diary WITH (STATE = ON);
        GO
        CREATE VIEW dbo.nests WITH SCHEMABINDING AS SELECT id FROM dbo.nest;
        GO
        CREATE UNIQUE CLUSTERED INDEX ix ON dbo.nests (id);
        GO
        CREATE SYNONYM dbo.home FOR dbo.nest;
        GO
        CREATE PROCEDURE dbo.act AS DELETE dbo.diary;
        GO
        CREATE QUEUE dbo.post WITH ACTIVATION (STATUS = ON, PROCEDURE_NAME = dbo.act, MAX_QUEUE_READERS = 1, EXECUTE AS SELF);
        GO
        CREATE TRIGGER dbo.smoke ON dbo.nest AFTER DELETE AS DELETE dbo.diary;
        GO
        CREATE TRIGGER watch ON DATABASE FOR DROP_TABLE AS DELETE dbo.diary;
        GO
        CREATE PROCEDURE dbo.clear AS DROP TABLE dbo.gone;
        """;

    // Nothing in the script says that what the project defines still stands.
    [Theory]
    [InlineData("DROP TRIGGER dbo.smoke;", "dbo.nest fires dbo.smoke", "dbo.smoke references dbo.nest", "dbo.smoke writes (delete) dbo.diary")]
    [InlineData("DROP TRIGGER dbo.smoke;\nGO\nCREATE TRIGGER dbo.smoke ON dbo.diary AFTER DELETE AS DELETE dbo.diary;", "dbo.nest fires dbo.smoke", "dbo.smoke references dbo.nest")]
    [InlineData("DROP TRIGGER dbo.[$(First)];", "dbo.nest fires dbo.smoke", "dbo.smoke writes (delete) dbo.diary")]
    [InlineData("DROP TRIGGER [$(First)];", "dbo.nest fires dbo.smoke", "dbo.smoke writes (delete) dbo.diary")]
    [InlineData("ALTER TRIGGER dbo.smoke ON dbo.nest AFTER INSERT AS DELETE dbo.diary;", "dbo.nest fires dbo.smoke")]
    [InlineData("DISABLE TRIGGER dbo.smoke ON dbo.nest;", "dbo.nest fires dbo.smoke")]
    [InlineData("DISABLE TRIGGER ALL ON dbo.nest;", "dbo.nest fires dbo.smoke")]
    [InlineData("ALTER TABLE dbo.nest DISABLE TRIGGER smoke;", "dbo.nest fires dbo.smoke")]
    [InlineData("EXEC (N'DISABLE TRIGGER dbo.smoke ON dbo.nest;');", "dbo.nest fires dbo.smoke")]
    [InlineData("CREATE PROCEDURE dbo.still AS ALTER TABLE dbo.nest DISABLE TRIGGER ALL;", "dbo.nest fires dbo.smoke")]
    [InlineData("EXEC sp_rename 'dbo.smoke', 'haze';", "dbo.nest fires dbo.smoke", "dbo.smoke references dbo.nest")]
    [InlineData("DROP TRIGGER watch ON DATABASE;", "dbo.clear fires ddl-trigger:watch", "ddl-trigger:watch writes (delete) dbo.diary")]
    [InlineData("DROP TRIGGER [$(First)] ON DATABASE;", "dbo.clear fires ddl-trigger:watch", "ddl-trigger:watch writes (delete) dbo.diary")]
    [InlineData("ALTER TRIGGER watch ON DATABASE FOR CREATE_TABLE AS DELETE dbo.diary;", "dbo.clear fires ddl-trigger:watch")]
    [InlineData("DISABLE TRIGGER watch ON DATABASE;", "dbo.clear fires ddl-trigger:watch")]
    [InlineData("DISABLE TRIGGER ALL ON DATABASE;", "dbo.clear fires ddl-trigger:watch")]
    [InlineData("DROP SYNONYM dbo.home;", "dbo.home references dbo.nest")]
    [InlineData("ALTER TABLE dbo.egg NOCHECK CONSTRAINT held;", "dbo.nest writes (delete) dbo.egg")]
    [InlineData("ALTER TABLE dbo.egg NOCHECK CONSTRAINT ALL;", "dbo.nest writes (delete) dbo.egg", "dbo.egg executes dbo.fit")]
    [InlineData("ALTER TABLE dbo.now SET (SYSTEM_VERSIONING = OFF);", "dbo.now writes (insert) dbo.past", "dbo.now references dbo.past")]
    [InlineData("ALTER SECURITY POLICY dbo.guard WITH (STATE = OFF);", "dbo.diary executes dbo.seen")]
    [InlineData("ALTER SECURITY POLICY dbo.guard DROP FILTER PREDICATE ON dbo.diary;", "dbo.diary executes dbo.seen", "dbo.guard executes dbo.seen")]
    [InlineData("ALTER INDEX ix ON dbo.nests DISABLE;", "dbo.nest writes (delete, insert, update) dbo.nests")]
    [InlineData("ALTER QUEUE dbo.post WITH ACTIVATION (STATUS = OFF);", "dbo.post executes dbo.act")]
    [InlineData("ALTER QUEUE dbo.post WITH ACTIVATION (DROP);", "dbo.post executes dbo.act")]
    [InlineData("DROP QUEUE dbo.post;", "dbo.post executes dbo.act")]
    [InlineData("ALTER INDEX ALL ON dbo.nest DISABLE;", "dbo.nest writes (delete) dbo.egg", "dbo.nest writes (delete, insert, update) dbo.nests")]
    [InlineData("ALTER INDEX pk ON dbo.nest DISABLE;\nGO\nALTER INDEX pk ON dbo.nest REBUILD;", "dbo.nest writes (delete) dbo.egg", "dbo.nest writes (delete, insert, update) dbo.nests")]
    [InlineData("CREATE UNIQUE INDEX uq ON dbo.nest (id);\nGO\nALTER INDEX uq ON dbo.nest DISABLE;", "dbo.nest writes (delete) dbo.egg")]
    [InlineData("DECLARE @t TABLE (n int); INSERT @t EXEC sp_rename 'dbo.smoke', 'haze';", "dbo.nest fires dbo.smoke", "dbo.smoke references dbo.nest")]
    [InlineData("DECLARE @t TABLE (n int); INSERT @t EXEC ('DISABLE TRIGGER dbo.smoke ON dbo.nest;');", "dbo.nest fires dbo.smoke")]
    public void What_a_script_may_take_away_or_turn_off_is_only_possible(string sql, params string[] edges)
    {
        var before = GraphText.Lines(Project("PRINT 1;", Kept));
        var after = GraphText.Lines(Project(sql, Kept));
        foreach (var edge in edges)
        {
            Assert.Contains(before, l => IsOf(l, edge));
            Assert.DoesNotContain(after, l => IsOf(l, edge));
            Assert.Contains(after, l => IsOf(l, edge + "?"));
        }
    }

    [Theory]
    [InlineData("ENABLE TRIGGER dbo.smoke ON dbo.nest;")]
    [InlineData("EXEC sp_settriggerorder 'dbo.smoke', 'First', 'DELETE';")]
    [InlineData("DECLARE @t TABLE (n int); INSERT @t EXEC sp_settriggerorder 'dbo.smoke', 'First', 'DELETE';")]
    [InlineData("CREATE INDEX plain ON dbo.nest (id);\nGO\nALTER INDEX plain ON dbo.nest DISABLE;")]
    [InlineData("DISABLE TRIGGER watch ON ALL SERVER;")]
    [InlineData("ALTER TABLE dbo.egg NOCHECK CONSTRAINT other;")]
    [InlineData("ALTER TABLE dbo.egg WITH CHECK CHECK CONSTRAINT ALL;")]
    [InlineData("ALTER QUEUE dbo.post WITH STATUS = ON;")]
    public void A_change_that_takes_nothing_away_leaves_every_edge_as_it_was(string sql) =>
        Assert.Empty(GraphText.Lines(Project("PRINT 1;", Kept)).Except(GraphText.Lines(Project(sql, Kept))));

    // The script makes it again each time, so the drop before it takes nothing away.
    [Fact]
    public void A_drop_before_a_definition_in_the_same_script_of_the_project_leaves_it_sure()
    {
        var graph = GraphText.Lines(GraphText.Of("""
            CREATE TABLE dbo.nest (id int);
            GO
            DROP SYNONYM IF EXISTS dbo.home;
            GO
            CREATE SYNONYM dbo.home FOR dbo.nest;
            GO
            IF OBJECT_ID('dbo.smoke') IS NOT NULL DROP TRIGGER dbo.smoke;
            GO
            CREATE TRIGGER dbo.smoke ON dbo.nest AFTER DELETE AS PRINT 'smoke';
            """));

        Assert.Contains("dbo.home references dbo.nest", graph);
        Assert.Contains("dbo.nest fires dbo.smoke in trigger on delete", graph);
    }

    [Theory]
    [InlineData("dbo.post executes dbo.act in activation", "IF OBJECT_ID('dbo.post') IS NOT NULL DROP QUEUE dbo.post;", "CREATE QUEUE dbo.post WITH ACTIVATION (STATUS = ON, PROCEDURE_NAME = dbo.act, MAX_QUEUE_READERS = 1, EXECUTE AS SELF);")]
    [InlineData("dbo.diary executes dbo.seen in security-policy", "DROP SECURITY POLICY IF EXISTS dbo.guard;", "CREATE SECURITY POLICY dbo.guard ADD FILTER PREDICATE dbo.seen(id) ON dbo.diary WITH (STATE = ON);")]
    [InlineData("dbo.diary writes (delete, insert, update) dbo.diaries in indexed-view", "DROP INDEX IF EXISTS ix ON dbo.diaries;", "CREATE UNIQUE CLUSTERED INDEX ix ON dbo.diaries (id);")]
    public void A_drop_takes_nothing_from_what_its_script_says_after_it_but_does_from_what_it_says_before(string edge, string drop, string made)
    {
        const string Objects = """
            CREATE TABLE dbo.diary (id int NOT NULL);
            GO
            CREATE FUNCTION dbo.seen (@id int) RETURNS TABLE WITH SCHEMABINDING AS RETURN SELECT 1 AS ok;
            GO
            CREATE VIEW dbo.diaries WITH SCHEMABINDING AS SELECT id FROM dbo.diary;
            GO
            CREATE PROCEDURE dbo.act AS DELETE dbo.diary;
            GO

            """;
        var start = edge[..edge.IndexOf(" in ", StringComparison.Ordinal)];

        Assert.Contains(GraphText.Lines(GraphText.Of($"{Objects}{drop}\nGO\n{made}")), l => IsOf(l, start));
        Assert.Contains(GraphText.Lines(GraphText.Of($"{Objects}{made}\nGO\n{drop}")), l => IsOf(l, start + "?"));
    }

    private static bool IsOf(string line, string edge) => line == edge || line.StartsWith(edge + " ", StringComparison.Ordinal);

    private static GraphNode Named(DependencyGraph graph, string variable) =>
        Assert.Single(graph.Nodes, n => n.Id.Contains(SqlcmdVariableReference.UnsetFor(variable), StringComparison.Ordinal));

    private static DependencyGraph Of(params (string Path, string Sql)[] files) => ObjectGraph.Of(GraphText.Model([("schema.sql", Hives), .. files]));

    private static DependencyGraph Project(string after, string also = "")
    {
        using var dir = new TempDirectory();
        dir.File("schema.sql", Hives + "GO\n" + also);
        dir.File("after.sql", after);
        dir.File("apiary.sqlproj", """<Project Sdk="Microsoft.Build.Sql/2.3.0"><ItemGroup><Build Remove="after.sql" /><PostDeploy Include="after.sql" /></ItemGroup></Project>""");
        return ObjectGraph.Of(SqlProjectReader.Read(Path.Combine(dir.Path, "apiary.sqlproj"), statements: true).Model);
    }
}
