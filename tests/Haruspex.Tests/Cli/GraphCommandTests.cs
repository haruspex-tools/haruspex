using System.Text.Json.Nodes;
using Haruspex.Cli;
using Haruspex.Cli.Output;
using Haruspex.GraphDocument;
using Haruspex.Schemas;
using Haruspex.SqlServer.Graph;

namespace Haruspex.Tests.Cli;

/// <summary><c>haruspex graph</c>: what it prints, what it writes for tools, and what it does where the source or the config file is wrong.</summary>
public sealed class GraphCommandTests
{
    private const string Hive = "CREATE TABLE apiary.hive (id int NOT NULL PRIMARY KEY, yard nvarchar(40) NULL);";

    [Fact]
    public void The_text_counts_what_there_is_and_what_cannot_be_told()
    {
        using var folder = Apiary();

        Assert.Equal((0, """
            haruspex: 4 objects, 1 script, 1 query file and 9 edges.
            3 uses can't be told (--json lists each):
              2 may reach any object
                1  SQL in a string that can't be read in full
                1  a procedure or a function that nothing in the project surely has
              1 may reach only an object of a name it gives
                1  a name that nothing in the project surely has, which may be of a kind the graph doesn't have
              0 lead outside the database
            0 parts of the source weren't read.

            """, ""), Run(folder, "graph"));
    }

    [Fact]
    public void Where_everything_can_be_told_the_zeros_are_said()
    {
        using var folder = new TempDirectory();
        folder.File("db/hive.sql", Hive);

        Assert.Equal((0, "haruspex: 1 object, 0 scripts, 0 query files and 0 edges.\n0 uses can't be told.\n0 parts of the source weren't read.\n", ""), Run(folder, "graph", "db"));
    }

    // A place in the source is relative to it, and one in a query file to the config file's folder.
    [Fact]
    public void The_document_has_each_place_from_the_folder_that_its_file_is_read_from()
    {
        using var folder = Apiary();

        var (exitCode, output, error) = Run(folder, "graph", "--json");

        Assert.Equal((0, ""), (exitCode, error));
        Assert.IsType<Conformant>(HaruspexSchema.Graph.Check(output));
        var graph = JsonNode.Parse(output)!;
        Assert.Equal("https://haruspex.tools/schemas/main/haruspex.graph.schema.json", (string?)graph["$schema"]);
        Assert.Equal(
            ["procedures/move_hive.sql:2:12", "queries/hives_in_yard.sql:1:22"],
            graph["edges"]!.AsArray().Where(e => (string?)e!["to"] == "object:apiary.hive" && (string?)e["from"] is "object:apiary.move_hive" or "query:queries/hives_in_yard.sql")
                .Select(e => (string?)e!["sites"]![0]!["at"]));
        Assert.Equal("queries/hives_in_yard.sql:1:1", (string?)graph["nodes"]!.AsArray().Single(n => (string?)n!["kind"] == "query-file")!["definitions"]![0]!["at"]);
        Assert.Equal("scripts/add_key.sql:1:14", (string?)graph["unresolved"]!.AsArray().Single(u => (string?)u!["in"] == "script:scripts/add_key.sql")!["at"]);
    }

    [Fact]
    public void A_doubt_in_a_query_file_has_its_place_from_the_config_files_folder()
    {
        using var folder = Apiary();
        folder.File("queries/hives_in_yard.sql", "SELECT h.id FROM apiary.none AS h;");

        var entry = JsonNode.Parse(Run(folder, "graph", "--json").Output)!["unresolved"]!.AsArray().Single(u => (string?)u!["in"] == "query:queries/hives_in_yard.sql")!;

        Assert.Equal("queries/hives_in_yard.sql:1:18", (string?)entry["at"]);
    }

    [Theory]
    [InlineData]
    [InlineData("--json")]
    public void A_source_with_an_error_gives_no_graph(params string[] options)
    {
        using var folder = Apiary();
        folder.File("db/broken.sql", "CREATE TABLE apiary.broken (");

        var (exitCode, output, error) = Run(folder, ["graph", .. options]);

        Assert.Equal((1, ""), (exitCode, output));
        Assert.Contains("broken.sql", error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_query_file_with_an_error_gives_no_graph()
    {
        using var folder = Apiary();
        folder.File("queries/broken.sql", "SELECT FROM");

        var (exitCode, output, error) = Run(folder, "graph");

        Assert.Equal((1, ""), (exitCode, output));
        Assert.Contains("broken.sql", error, StringComparison.Ordinal);
    }

    [Fact]
    public void No_source_and_no_config_file_is_a_usage_error()
    {
        using var folder = new TempDirectory();

        var (exitCode, output, error) = Run(folder, "graph");

        Assert.Equal((2, ""), (exitCode, output));
        Assert.Contains("give the folder of .sql files", error, StringComparison.Ordinal);
    }

    // It writes nothing and types nothing, so a config file with neither "out" nor a selection is enough.
    [Fact]
    public void It_needs_no_output_folder_and_no_selection()
    {
        using var folder = new TempDirectory();
        folder.File("db/hive.sql", Hive);
        folder.File("haruspex.json", """{ "source": "db" }""");

        Assert.Equal(0, Run(folder, "graph").ExitCode);
    }

    [Fact]
    public void Quiet_prints_nothing_but_the_document_that_is_asked_for()
    {
        using var folder = Apiary();

        Assert.Equal((0, "", ""), Run(folder, "graph", "--quiet"));
        Assert.Equal(Run(folder, "graph", "--json"), Run(folder, "graph", "--json", "--quiet"));
    }

    [Fact]
    public void Several_folders_are_one_database_and_their_places_are_from_the_working_directory()
    {
        using var folder = new TempDirectory();
        folder.File("tables/hive.sql", Hive);
        folder.File("procedures/count.sql", "CREATE PROCEDURE apiary.count_hives AS SELECT h.id FROM apiary.hive AS h;");

        var graph = JsonNode.Parse(Run(folder, "graph", "tables", "procedures", "--json").Output)!;

        Assert.Equal("procedures/count.sql:1:57", (string?)graph["edges"]![0]!["sites"]![0]!["at"]);
    }

    /// <summary>Every reason has words of its own, so a new one isn't printed as its code.</summary>
    [Fact]
    public void Every_reason_has_plain_words()
    {
        var reasons = typeof(UnresolvedReasons).GetFields().Select(f => (string)f.GetValue(null)!).ToList();

        var words = reasons.ToDictionary(r => r, r => GraphSummary.Plain(new GraphUnresolved("object:a", new GraphPlace("a.sql", 1, 1), r, GraphScope.Any, [])), StringComparer.Ordinal);

        Assert.All(words, w => Assert.NotEqual(w.Key, w.Value));
        Assert.Equal(words.Count, words.Values.Distinct(StringComparer.Ordinal).Count());
    }

    private static (int ExitCode, string Output, string Error) Run(TempDirectory folder, params string[] arguments)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        return (HaruspexCli.Run(arguments, output, error, folder.Path, FixedBuild.Terminal), output.ToString(), error.ToString());
    }

    private static TempDirectory Apiary()
    {
        var folder = new TempDirectory();
        folder.File("haruspex.json", """{ "source": "db", "queries": ["queries/*.sql"] }""");
        folder.File("db/tables/hive.sql", Hive);
        folder.File("db/tables/frame.sql", "CREATE TABLE apiary.frame (id int NOT NULL PRIMARY KEY, hive_id int NOT NULL);");
        folder.File("db/procedures/move_hive.sql", """
            CREATE PROCEDURE apiary.move_hive @id int, @yard nvarchar(40) AS
                UPDATE apiary.hive SET yard = @yard WHERE id = @id;
                EXEC sys.sp_executesql N'DELETE apiary.frame WHERE hive_id = @id', N'@id int', @id = @id;
                EXEC apiary.tidy;
            """);
        folder.File("db/procedures/count_rows.sql", """
            CREATE PROCEDURE apiary.count_rows @table sysname AS
                DECLARE @sql nvarchar(max) = N'SELECT COUNT(*) FROM apiary.' + QUOTENAME(@table);
                EXEC (@sql);
            """);
        folder.File("db/scripts/add_key.sql", """
            IF OBJECT_ID(N'apiary.frame_hive') IS NULL
                EXEC (N'ALTER TABLE apiary.frame ADD CONSTRAINT frame_hive FOREIGN KEY (hive_id) REFERENCES apiary.hive (id) ON DELETE CASCADE');
            """);
        folder.File("queries/hives_in_yard.sql", "SELECT id, yard FROM apiary.hive WHERE yard = @yard;");
        return folder;
    }
}
