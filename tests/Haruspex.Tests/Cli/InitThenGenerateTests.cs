using Haruspex.Cli;

namespace Haruspex.Tests.Cli;

/// <summary>
/// The first two commands a developer runs, <c>init</c> then <c>generate</c>: <c>generate</c> takes the file <c>init</c> wrote, on each
/// kind of source, or <c>init</c> said what to do first, and doing that is enough.
/// </summary>
public class InitThenGenerateTests
{
    private const string GetItem = "CREATE PROCEDURE {0}.get_item AS SELECT 1 AS n;";

    private static (int ExitCode, string Output, string Error) Run(TempDirectory folder, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = HaruspexCli.Run(args, output, error, folder.Path);
        return (exitCode, output.ToString().ReplaceLineEndings("\n"), error.ToString().ReplaceLineEndings("\n"));
    }

    private static string ConfigPath(TempDirectory folder) => Path.Combine(folder.Path, "haruspex.json");

    private static string Named(string schema) => GetItem.Replace("{0}", schema, StringComparison.Ordinal);

    /// <summary>Runs <c>init</c>, which must succeed, reads the file back, and runs <c>generate</c>, which must succeed too.</summary>
    private static (string Said, HaruspexConfig Config) Both(TempDirectory folder, params string[] source)
    {
        var (exitCode, said, error) = Run(folder, ["init", .. source]);
        Assert.True(exitCode == 0, error);
        var config = ConfigReader.Read(ConfigPath(folder)).Expected();
        var (generated, _, refused) = Run(folder, "generate");
        Assert.True(generated == 0, refused);
        return (said, config);
    }

    [Fact]
    public void Generate_takes_the_file_init_wrote_for_a_folder()
    {
        using var folder = new TempDirectory();
        folder.File("db/a.sql", Named("shop"));

        Assert.Equal("shop", Assert.Single(Both(folder).Config.Schemas).Name);
    }

    [Fact]
    public void A_list_of_folders()
    {
        using var folder = new TempDirectory();
        folder.File("procedures/a.sql", Named("shop"));
        folder.File("tables/a.sql", "CREATE TABLE shop.t (id int NOT NULL);");
        folder.File("queries/q.sql", "SELECT t.id FROM shop.t AS t;");

        Assert.Equal(2, Both(folder).Config.SourceFolders.Count);
    }

    [Fact]
    public void Generate_takes_the_file_init_wrote_for_a_project()
    {
        using var folder = new TempDirectory();
        folder.File("db/Shop.sqlproj", """<Project Sdk="Microsoft.Build.Sql/2.3.0"><PropertyGroup><DSP>Microsoft.Data.Tools.Schema.Sql.Sql170DatabaseSchemaProvider</DSP></PropertyGroup></Project>""");
        folder.File("db/a.sql", Named("shop"));

        Assert.EndsWith("Shop.sqlproj", Both(folder).Config.Source, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("payloads")]
    [InlineData("plots")]
    public void Generate_takes_the_file_init_wrote_for_a_package(string name)
    {
        using var folder = new TempDirectory();
        File.Copy(Path.Combine(RepositoryPaths.Root, "tests", "dacpacs", "fixtures", name + ".dacpac"), Path.Combine(folder.Path, name + ".dacpac"));

        Assert.NotEmpty(Both(folder).Config.Schemas);
    }

    [Theory]
    [InlineData("wide-world-importers")]
    [InlineData("adventure-works")]
    public void A_database_of_microsoft_s_samples(string sample)
    {
        var project = Directory.EnumerateFiles(Path.Combine(RepositoryPaths.Root, "tests", "corpus", "sql-server-samples", "samples", "databases", sample), "*.sqlproj", SearchOption.AllDirectories).FirstOrDefault();
        var source = project ?? Path.Combine(RepositoryPaths.Root, "tests", "corpus", "sql-server-samples", "samples", "databases", sample);
        using var folder = new TempDirectory();

        Assert.NotEmpty(Both(folder, source).Config.Schemas);
    }

    [Fact]
    public void A_schema_written_in_two_cases_is_one_block_in_the_commoner_spelling()
    {
        using var folder = new TempDirectory();
        folder.File("db/a.sql", "CREATE PROCEDURE DBO.a AS SELECT 1 AS n;\nGO\nCREATE PROCEDURE dbo.b AS SELECT 1 AS n;\nGO\nCREATE PROCEDURE dbo.c AS SELECT 1 AS n;");

        var (said, config) = Both(folder);

        Assert.Equal("dbo", Assert.Single(config.Schemas).Name);
        Assert.Contains("types every procedure in dbo, written", said, StringComparison.Ordinal);
    }

    [Fact]
    public void Two_schemas_that_share_a_name_are_parted_by_a_prefix_on_the_one_with_fewer_procedures()
    {
        using var folder = new TempDirectory();
        folder.File("db/a.sql", Named("api") + "\nGO\n" + Named("shop") + "\nGO\nCREATE PROCEDURE shop.list_items AS SELECT 1 AS n;");

        var (said, config) = Both(folder);

        Assert.Equal(["Api", ""], config.Schemas.Select(s => s.Prefix));
        Assert.Contains("api and shop both have a procedure that would be named GetItem, so the names of those in api begin with Api: change its \"prefix\" if another suits.\n", said, StringComparison.Ordinal);
        Assert.Contains("    // shop has a procedure that would be named GetItem too, so these begin with the schema's name.\n    \"api\": { \"include\": [\"*\"], \"prefix\": \"Api\" },\n", File.ReadAllText(ConfigPath(folder)), StringComparison.Ordinal);
    }

    [Fact]
    public void Of_schemas_with_as_many_procedures_the_first_keeps_its_names_and_each_other_is_parted()
    {
        using var folder = new TempDirectory();
        folder.File("db/a.sql", $"{Named("web")}\nGO\n{Named("shop")}\nGO\n{Named("api")}");

        Assert.Equal(["", "Shop", "Web"], Both(folder).Config.Schemas.Select(s => s.Prefix));
    }

    [Fact]
    public void Names_no_prefix_parts_are_said_with_what_to_write_and_writing_it_is_enough()
    {
        using var folder = new TempDirectory();
        folder.File("db/a.sql", "CREATE PROCEDURE shop.get_list AS SELECT 1 AS n;\nGO\nCREATE PROCEDURE shop.GetList AS SELECT 1 AS n;");

        var (exitCode, said, _) = Run(folder, "init");

        Assert.Equal(0, exitCode);
        const string Entry = "\"procedures\": { \"shop.get_list\": { \"name\": \"GetList2\" } }";
        Assert.Contains($"shop.GetList and shop.get_list would both be named GetList, which no prefix changes: before you run haruspex generate, give all but one a name of its own in haruspex.json, such as {Entry}.\n", said, StringComparison.Ordinal);
        Assert.NotEqual(0, Run(folder, "generate").ExitCode);

        var text = File.ReadAllText(ConfigPath(folder));
        File.WriteAllText(ConfigPath(folder), text.Insert(text.LastIndexOf('}'), $"  {Entry}\n"));
        var (generated, _, refused) = Run(folder, "generate");
        Assert.True(generated == 0, refused);
    }

    [Fact]
    public void A_source_with_errors_is_said_to_need_init_again_and_that_is_enough()
    {
        using var folder = new TempDirectory();
        folder.File("db/a.sql", Named("shop"));
        folder.File("db/b.sql", "CREATE PROCEDURE depot.get_bin AS SELECT 1 AS;");

        var (exitCode, said, _) = Run(folder, "init");

        Assert.Equal(1, exitCode);
        Assert.Contains("gave 1 error, so its \"schemas\", which names shop, may lack some. Correct it, then remove haruspex.json and run haruspex init again.\n", said, StringComparison.Ordinal);

        folder.File("db/b.sql", "CREATE PROCEDURE depot.get_bin AS SELECT 1 AS n;");
        File.Delete(ConfigPath(folder));
        Assert.Equal(["depot", "shop"], Both(folder).Config.Schemas.Select(s => s.Name));
    }

    [Fact]
    public void The_emit_line_it_writes_is_the_default()
    {
        using var folder = new TempDirectory();
        folder.File("db/a.sql", Named("shop"));

        Assert.Equal(HaruspexConfig.None(folder.Path).Emitters, Both(folder).Config.Emitters);
        Assert.Contains("  \"emit\": [\"zod\"],\n", File.ReadAllText(ConfigPath(folder)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("db", null, "no .sql file was found under db")]
    [InlineData(".", null, "no .sql file was found under \".\"")]
    [InlineData("db", "CREATE TABLE shop.t (id int NOT NULL);", "the source has no procedure")]
    public void A_source_with_no_procedure_is_what_generate_says_and_not_that_a_pattern_is_wrong(string source, string? script, string why)
    {
        using var folder = new TempDirectory();
        folder.File(script is null ? "db/readme.txt" : "db/a.sql", script ?? "");

        Assert.Equal($"haruspex: error HAR4005: --include '*.*' matches no procedure: {why}. Correct the source.\n", Run(folder, "generate", source, "--include", "*.*", "--out", "out").Error);

        folder.File("haruspex.json", $$"""{ "source": "{{source}}", "out": "out", "schemas": { "shop": { "include": ["*"] } } }""");
        Assert.Contains($"HAR4001: schemas.shop: nothing in the schema \"shop\" can be selected: {why}. Correct \"source\", or the source.", Run(folder, "generate").Error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_script_named_as_a_source_or_a_baseline_is_said_to_be_a_file()
    {
        using var folder = new TempDirectory();
        folder.File("db/a.sql", Named("shop"));
        const string Said = "HAR6004: db/a.sql is a file. A source is a folder of .sql files, a .sqlproj or a .dacpac: name its folder, db.";

        Assert.Contains(Said, Run(folder, "generate", "db/a.sql", "--include", "*.*", "--out", "out").Error, StringComparison.Ordinal);
        var (baseline, _, refused) = Run(folder, "generate", "db", "--include", "*.*", "--out", "out", "--baseline", "db/a.sql");
        Assert.Equal(2, baseline);
        Assert.Contains($"{Path.Combine("db", "a.sql")} is a file.", refused, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("db/b.sql", "db/b.sql:3:")]
    [InlineData("b.sql", "b.sql:3:")]
    public void An_error_init_reads_is_at_the_place_generate_gives(string file, string at)
    {
        using var folder = new TempDirectory();
        folder.File(file, "\n\nCREATE PROCEDURE shop.p AS SELECT FROM;");

        var said = Run(folder, "init").Error;

        Assert.StartsWith(at, said, StringComparison.Ordinal);
        Assert.StartsWith(said.Split('\n')[0], Run(folder, "generate", Path.GetDirectoryName(file) is { Length: > 0 } source ? source : ".", "--include", "*.*", "--out", "out").Error, StringComparison.Ordinal);
    }

    [Fact]
    public void The_working_directory_is_quoted_where_the_sentence_stops_after_it()
    {
        using var folder = new TempDirectory();
        folder.File("readme.txt", "");

        Assert.Contains("which reads \".\", where no .sql file was found", Run(folder, "init", ".").Output, StringComparison.Ordinal);
    }

    [Fact]
    public void Init_on_a_folder_with_no_script_says_so()
    {
        using var folder = new TempDirectory();
        folder.File("empty/readme.txt", "");

        Assert.Contains("where no .sql file was found, so it selects none yet.", Run(folder, "init", "empty").Output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_procedure_no_name_can_be_made_from_is_said_and_naming_it_is_enough()
    {
        using var folder = new TempDirectory();
        folder.File("db/a.sql", Named("shop") + "\nGO\nCREATE PROCEDURE shop.[***] AS SELECT 1 AS n;");

        var (exitCode, said, _) = Run(folder, "init");

        Assert.Equal(0, exitCode);
        Assert.Contains("No name can be made from shop.***: ", said, StringComparison.Ordinal);
        Assert.NotEqual(0, Run(folder, "generate").ExitCode);

        var line = said.Split('\n').First(l => l.StartsWith("No name can be made", StringComparison.Ordinal));
        var entry = line[line.IndexOf("\"procedures\"", StringComparison.Ordinal)..].TrimEnd('.').Replace("…", "Starred", StringComparison.Ordinal);
        var text = File.ReadAllText(ConfigPath(folder));
        File.WriteAllText(ConfigPath(folder), text.Insert(text.LastIndexOf('}'), $"  {entry}\n"));
        var (generated, _, refused) = Run(folder, "generate");
        Assert.True(generated == 0, line + refused);
    }
}
