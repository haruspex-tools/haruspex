using Haruspex.Diagnostics;
using Haruspex.GraphDocument;
using Haruspex.SqlServer.Graph;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources;
using Haruspex.SqlServer.Sources.Projects;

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
