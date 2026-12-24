using System.Text;
using Haruspex.Cli;

namespace Haruspex.Tests.Cli;

/// <summary>
/// A file of SQL in another encoding stops the run with an error that names it and the place, whichever way it comes in
/// (docs/decisions/0244-a-file-of-sql-is-decoded-strictly.md): nothing is generated from text that was guessed at.
/// </summary>
public class EncodingTests
{
    private const string Good = "CREATE PROCEDURE dbo.sips AS SELECT 1 AS sips;\n";

    /// <summary>A procedure in Windows-1252, whose é is the byte E9.</summary>
    private static readonly byte[] Bad = Encoding.Latin1.GetBytes("CREATE PROCEDURE dbo.cafe AS\nSELECT 1 AS [café];\n");

    /// <summary>What every error of <see cref="Bad"/> says after its file.</summary>
    private const string Says = "can't be read, so nothing in it is: the byte E9 here isn't UTF-8, and the file doesn't start with a byte order mark. Save it again as UTF-8.\n";

    private static (int ExitCode, string Error) Run(TempDirectory folder, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = HaruspexCli.Run(args, output, error, folder.Path, FixedBuild.Terminal);
        return (exitCode, CliOutput.Shown(error.ToString(), folder.Path));
    }

    private static TempDirectory Folder(string source, string more = "")
    {
        var folder = new TempDirectory();
        folder.File("haruspex.json", $$"""{ "source": "{{source}}", "out": "out", "schemas": { "dbo": { "include": ["*"] } }{{more}} }""");
        return folder;
    }

    private static TempDirectory Project(string items)
    {
        var folder = Folder("db/bar.sqlproj");
        folder.File("db/bar.sqlproj", $"""<Project Sdk="Microsoft.Build.Sql/2.3.0"><PropertyGroup><Name>bar</Name><DSP>Microsoft.Data.Tools.Schema.Sql.Sql160DatabaseSchemaProvider</DSP></PropertyGroup><ItemGroup>{items}</ItemGroup></Project>""");
        folder.File("db/sips.sql", Good);
        return folder;
    }

    private static void Refused(TempDirectory folder, string expected)
    {
        var (exitCode, error) = Run(folder, "generate");
        // The run's own last line, which counts the errors, isn't what is held here.
        Assert.Equal(expected, string.Concat(error.Split('\n').Where(l => l.Length > 0 && !l.StartsWith("haruspex:", StringComparison.Ordinal)).Select(l => l + "\n")));
        Assert.Equal(1, exitCode);
        Assert.False(Directory.Exists(Path.Combine(folder.Path, "out")));
    }

    [Fact]
    public void One_run_names_every_script_and_query_file_in_another_encoding()
    {
        using var folder = Folder("db", """, "queries": "sql" """);
        folder.File("db/a.sql", Bad);
        folder.File("db/b.sql", Bad);
        folder.File("db/sips.sql", Good);
        folder.File("sql/c.sql", Encoding.Latin1.GetBytes("SELECT 'café' AS label"));
        folder.File("sql/d.sql", Encoding.Latin1.GetBytes("-- café\nSELECT 1 AS one"));

        Refused(folder, $"db/a.sql:2:17: error HAR1020: a.sql {Says}db/b.sql:2:17: error HAR1020: b.sql {Says}sql/c.sql:1:12: error HAR1020: sql/c.sql {Says}sql/d.sql:1:7: error HAR1020: sql/d.sql {Says}");
    }

    [Fact]
    public void A_query_file_alone_in_another_encoding_is_named()
    {
        using var folder = Folder("db", """, "queries": "sql" """);
        folder.File("db/sips.sql", Good);
        folder.File("sql/c.sql", Encoding.Latin1.GetBytes("SELECT 'café' AS label"));

        Refused(folder, $"sql/c.sql:1:12: error HAR1020: sql/c.sql {Says}");
    }

    [Fact]
    public void Utf_16_without_its_mark_is_named_for_what_it_is()
    {
        using var folder = Folder("db");
        folder.File("db/sips.sql", Encoding.Unicode.GetBytes(Good));

        Refused(folder, "db/sips.sql:1:2: error HAR1020: sips.sql can't be read, so nothing in it is: it holds a NUL character here, as a UTF-16 file without its byte order mark does. Save it again as UTF-8.\n");
    }

    [Fact]
    public void A_project_s_scripts_deployment_scripts_and_includes_are_each_named_once()
    {
        using var folder = Project("""<PreDeploy Include="deploy/pre.sql" /><PostDeploy Include="deploy/post.sql" />""");
        folder.File("db/cafe.sql", Bad);
        folder.File("db/deploy/pre.sql", Encoding.Latin1.GetBytes("PRINT 'café';\n"));
        folder.File("db/deploy/post.sql", ":r seed.sql\n:r seed.sql\n");
        folder.File("db/deploy/seed.sql", Encoding.Latin1.GetBytes("PRINT 'thé';\n"));

        Refused(folder, $"db/cafe.sql:2:17: error HAR1020: cafe.sql {Says}db/deploy/pre.sql:1:11: error HAR1020: deploy/pre.sql {Says}db/deploy/seed.sql:1:10: error HAR1020: deploy/seed.sql {Says}");
    }

    [Fact]
    public void A_deployment_script_in_utf_16_without_its_mark_is_an_error_not_a_doubt()
    {
        using var folder = Project("""<PostDeploy Include="deploy/post.sql" />""");
        folder.File("db/deploy/post.sql", Encoding.Unicode.GetBytes("ALTER PROCEDURE dbo.sips AS SELECT NULL AS sips;\n"));

        Refused(folder, "db/deploy/post.sql:1:2: error HAR1020: deploy/post.sql can't be read, so nothing in it is: it holds a NUL character here, as a UTF-16 file without its byte order mark does. Save it again as UTF-8.\n");
    }

    [Fact]
    public void A_package_s_deployment_scripts_are_each_named()
    {
        using var folder = Folder("bar.dacpac");
        var package = Path.Combine(folder.Path, "bar.dacpac");
        Sources.TestPackage.Write(package, Sources.TestPackage.Procedure("dbo", "sips", "SELECT 1 AS sips;"));
        Sources.TestPackage.Part(package, "predeploy.sql", Encoding.Latin1.GetBytes("PRINT 'café';\n"));
        Sources.TestPackage.Part(package, "postdeploy.sql", Encoding.Unicode.GetBytes("PRINT 1;"));

        Refused(
            folder,
            """
            bar.dacpac: error HAR1005: bar.dacpac can't be read: in its predeploy.sql, line 1, column 11, the byte E9 here isn't UTF-8, and the file doesn't start with a byte order mark. Build the package again from scripts saved as UTF-8.
            bar.dacpac: error HAR1005: bar.dacpac can't be read: in its postdeploy.sql, line 1, column 2, it holds a NUL character here, as a UTF-16 file without its byte order mark does. Build the package again from scripts saved as UTF-8.

            """);
    }

    [Fact]
    public void A_baseline_s_script_in_another_encoding_is_named_in_the_baseline()
    {
        using var folder = Folder("db");
        folder.File("db/cafe.sql", "CREATE PROCEDURE dbo.cafe AS\nSELECT 1 AS [café];\n");
        folder.File("release/db/cafe.sql", Bad);
        Assert.Equal(0, Run(folder, "generate").ExitCode);

        Assert.Equal((1, $"release/db/cafe.sql:2:17: error HAR1020: cafe.sql {Says}"), Run(folder, "check", "--baseline", "release/db"));
    }

    [Fact]
    public void A_script_s_hash_is_of_its_text_whatever_its_mark_line_endings_and_encoding()
    {
        using var folder = new TempDirectory();
        const string text = "-- crème 😀\nSELECT 1 AS one;\n";
        // The SHA-256 of the text in UTF-8, which haruspex.ir.json records: another here would leave explain without its lines.
        const string hash = "dd8b8130a534817fdbd2159fd87f91605b25025460d7546bf5757c125e3c69f7";
        byte[][] files =
        [
            Encoding.UTF8.GetBytes(text),
            Encoding.UTF8.GetBytes(text.Replace("\n", "\r\n", StringComparison.Ordinal)),
            [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(text)],
            [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(text)],
            [.. Encoding.BigEndianUnicode.GetPreamble(), .. Encoding.BigEndianUnicode.GetBytes(text)],
        ];

        Assert.All(files, bytes => Assert.Equal(hash, ScriptFiles.Sha256(folder.File("a.sql", bytes))));
        Assert.Null(ScriptFiles.Sha256(folder.File("a.sql", Bad)));
    }
}
