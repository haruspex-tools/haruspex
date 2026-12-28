using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources;
using Haruspex.SqlServer.Sources.Projects;

namespace Haruspex.Tests.Sources;

/// <summary>
/// A <c>GO;</c>, which a project's build reads as a separator, and at which sqlcmd and SqlPackage join the batches
/// (<c>docs/decisions/0259-go-with-a-count-runs-its-batch-that-often.md</c>). What the server makes of the joined batch is observed in
/// <c>JoinedBatchObservationTests</c>.
/// </summary>
public class JoinedBatchTests
{
    private const string Table = "CREATE TABLE dbo.gadget (gadget_id int NOT NULL PRIMARY KEY, name varchar(20) NULL)\nGO\n";
    private const string P = "CREATE PROCEDURE dbo.p AS ";
    private const string Reads = P + "SELECT gadget_id FROM dbo.gadget";

    private static SchemaReadResult Folder(string script)
    {
        using var folder = new TempDirectory();
        folder.File("m.sql", Table + script);
        return SqlScriptFolder.Read(folder.Path);
    }

    private static SqlProjectReadResult Project(string script, string? after = null)
    {
        using var folder = new TempDirectory();
        folder.File("m.sql", Table + script);
        folder.File("after.sql", after ?? "");
        folder.File("db.sqlproj", """<Project Sdk="Microsoft.Build.Sql/1.0.0"><ItemGroup><Build Remove="after.sql" /><PostDeploy Include="after.sql" /></ItemGroup></Project>""");
        return SqlProjectReader.Read(Path.Combine(folder.Path, "db.sqlproj"));
    }

    private static string[] Bodies(DatabaseModel model) => [.. model.Procedures.Select(p => p.Name.Name).Order(StringComparer.Ordinal)];

    // What a real script ends a definition with, where the server refuses the joined batch or makes the same of it.
    public static TheoryData<string> Read => new(
    [
        $"{Reads}\nGO;\n",
        $"{Reads}\nGO;",
        $"{Reads} WHERE gadget_id = 1\nGO;\nSELECT 2 AS two\nGO\n",
        $"{Reads};\nGO;\nSELECT 2 AS two\nGO;\n",
        $"{P}BEGIN SELECT gadget_id FROM dbo.gadget END\nGO;\nSELECT 2 AS two\nGO;\nGRANT EXECUTE ON dbo.p TO PUBLIC\nGO;\n",
        $"{P}BEGIN SELECT gadget_id FROM dbo.gadget; RETURN\nEND\nGO;\n",
        $"{P}SELECT gadget_id FROM dbo.gadget; RETURN\nGO;\nSELECT 2 AS two\nGO\n",
        $"{P}SELECT gadget_id FROM dbo.gadget; RETURN 0\nGO;\n",
        $"{P}BEGIN TRAN; SELECT gadget_id FROM dbo.gadget; COMMIT TRAN\nGO;\n",
        $"{P}INSERT dbo.gadget (gadget_id) SELECT 1\nGO;\n",
        $"{Reads}\nGO;\n-- c\nGO;\n",
        $"{Reads}\nGO;\n/* c */\n",
        $"{Reads}\nGO;;\n",
        $"{Reads}\nGO; -- c\n",
        $"{Reads}\nGO; /* c */\n",
        $"{Reads}\nGO ;\n",
        $"{Reads}\nGO /* c */;\n",
        $"{Reads}\nGO\nGRANT EXECUTE ON dbo.p TO PUBLIC;\nGO ;\nCREATE TABLE dbo.other (id int)\nGO\n",
        $"GO;\nGO\n{Reads}\nGO\n",
        $"GO;\nCREATE TABLE dbo.other (id int)\nGO;\n{Reads}\nGO;\n",
        $"INSERT dbo.gadget (gadget_id) SELECT 1\nGO;\n{Reads}\nGO;\n",
        $"SELECT gadget_id FROM dbo.gadget\nGO;\nALTER TABLE dbo.gadget ADD note int\nGO\n{Reads}\nGO;\n",
        $"CREATE TABLE dbo.other (id int)\nGO;\n{Reads}\nGO\nSELECT 2 AS two\nGO;\n",
        $"CREATE TABLE dbo.other (id int)\nGO ;\nCREATE TABLE dbo.third (id int)\nGO ;\n{Reads}\nGO ;\n",
        $"SET QUOTED_IDENTIFIER OFF\nGO;\n{Reads}\nGO;\nSET QUOTED_IDENTIFIER ON\nGO;\n",
    ]);

    [Theory]
    [MemberData(nameof(Read))]
    public void A_separator_with_a_semicolon_is_a_plain_one(string script)
    {
        var plain = System.Text.RegularExpressions.Regex.Replace(script, "GO( |;|/\\* c \\*/)*(-- c)?(?=\n|$)", "GO");

        Assert.Empty(Folder(script).Diagnostics);
        Assert.Equal(["p"], Bodies(Folder(script).Model));
        Assert.DoesNotContain(Project(script).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(["p"], Bodies(Project(script).Model));
        Assert.Equal(Folder(plain).Model.Tables, Folder(script).Model.Tables);
        Assert.Equal(Folder(plain).Model.Procedures[0].Span, Folder(script).Model.Procedures[0].Span);
    }

    // Each runs without an error, and leaves something else than the parts do.
    public static TheoryData<string, int, string> Otherwise => new()
    {
        { $"{Reads}\nGO;\nSELECT 2 AS two\nGO\n", 2, "reads GO as the alias of the table before it, and takes what follows for more of what stands before" },
        { $"{Reads}\nGO;\nALTER TABLE dbo.gadget ALTER COLUMN name varchar(9) NOT NULL\nGO\n", 2, "reads GO as the alias of the table before it, and takes what follows for more of what stands before" },
        { $"{P}EXEC dbo.other\nGO;\n", 2, "reads GO as an argument of the procedure called before it" },
        { $"{P}SELECT 1\nGO;\n", 2, "reads GO as the name of the column before it" },
        { $"{P}\nSELECT 1\nGO; -- c\n", 3, "reads GO as the name of the column before it" },
        { $"SELECT 1 AS a INTO dbo.other UNION ALL SELECT 1\nGO;\n", 2, "reads GO as the name of the column before it" },
        { $"{P}BEGIN TRAN; ROLLBACK TRAN\nGO;\n", 2, "reads GO as the name of a transaction" },
        { "UPDATE STATISTICS dbo.gadget\nGO;\n", 2, "reads GO as a name" },
        { $"{Reads}\nGO ;\nSELECT 2 AS two\nGO\n", 2, "takes what follows for more of what stands before" },
        { $"{Reads};\nGO /* c */ ;\nSELECT 2 AS two\nGO\n", 2, "takes what follows for more of what stands before" },
        { "EXEC dbo.other\nGO ;\nother\nGO\n", 2, "takes what follows for more of what stands before" },
        { "IF 1 = 1 RETURN;\nGO ;\nCREATE TABLE dbo.other (id int)\nGO\n", 2, "takes what follows for more of what stands before" },
        { "IF 1 = 1 GOTO done; SELECT gadget_id FROM dbo.gadget\nGO;\nALTER TABLE dbo.gadget ADD note int;\ndone:\nGO\n", 2, "reads GO as the alias of the table before it, and takes what follows for more of what stands before" },
        { "IF 1 = 1 THROW 50000, 'x', 1; SELECT gadget_id FROM dbo.gadget\nGO;\nALTER TABLE dbo.gadget ADD note int\nGO\n", 2, "reads GO as the alias of the table before it, and takes what follows for more of what stands before" },
        { "SELECT gadget_id FROM dbo.gadget\nGO;\nALTER TABLE dbo.gadget ADD note int\nGO 2\n", 2, "reads GO as the alias of the table before it, and runs the batches on both sides as often as the count after them says" },
        { $"SELECT 1 AS a\nGO\n{Reads}\nGO;\nSELECT 2 AS two\nGO\n", 4, "reads GO as the alias of the table before it, and takes what follows for more of what stands before" },
    };

    [Theory]
    [MemberData(nameof(Otherwise))]
    public void A_folder_s_script_whose_joined_batch_the_server_reads_otherwise_is_refused(string script, int line, string how)
    {
        var error = Assert.Single(Folder(script).Diagnostics);
        var column = script.Split('\n')[line - 1].IndexOf(';', StringComparison.Ordinal) + 1;

        Assert.Equal(("HAR1001", (DiagnosticLocation?)new SourceLocation("m.sql", line + 2, column)), (error.Code.ToString(), error.At));
        Assert.Contains($"which then {how}. So the script isn't read. Delete the ;.", error.Message, StringComparison.Ordinal);
        Assert.Contains(script.Contains("GO;", StringComparison.Ordinal) ? "sqlcmd sends a GO; on to the server" : "one version of sqlcmd drops the line for its ;", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(Project(script).Diagnostics, d => d.Code == error.Code && !script.EndsWith("GO 2\n", StringComparison.Ordinal));
    }

    /// <summary>The build reads the script with the parser alone, which takes a <c>GO</c> at the start of a line for a separator whatever stands after it.</summary>
    [Theory]
    [InlineData("GO CREATE PROCEDURE dbo.p AS SELECT gadget_id FROM dbo.gadget\nGO\n")]
    [InlineData("GO; CREATE PROCEDURE dbo.p AS SELECT gadget_id FROM dbo.gadget\nGO;\n")]
    [InlineData("GO /* c */ CREATE PROCEDURE dbo.p AS SELECT gadget_id FROM dbo.gadget\nGO\n")]
    [InlineData("SET QUOTED_IDENTIFIER OFF\nGO CREATE PROCEDURE dbo.p AS SELECT gadget_id FROM dbo.gadget\nGO SET QUOTED_IDENTIFIER ON\n")]
    public void A_statement_on_a_separator_s_line_starts_the_next_batch_of_a_project_s_script_alone(string script)
    {
        Assert.DoesNotContain(Project(script).Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(["p"], Bodies(Project(script).Model));
        Assert.Contains(Folder(script).Diagnostics, d => d.Code.ToString() == "HAR1001");
    }

    [Theory]
    [InlineData("GO x")]
    [InlineData("GO; x")]
    [InlineData("GO 2;")]
    [InlineData("GO [x]")]
    public void A_name_or_a_count_with_more_is_refused_in_a_project_s_script_too(string separator) =>
        Assert.Contains(Project($"SELECT 1 AS a\n{separator}\nSELECT 2 AS b\n").Diagnostics, d => d.Code.ToString() == "HAR1001" && d.Message.Contains("neither a count nor a statement", StringComparison.Ordinal));

    [Theory]
    [InlineData("SELECT 1 AS a FROM dbo.gadget WHERE 1 = 1\nGO;\nSELECT 2 AS two\nGO\n", null)]
    [InlineData("SELECT gadget_id FROM dbo.gadget\nGO;\nSELECT 2 AS two\nGO;\n", null)]
    [InlineData(Reads + "\nGO;\nSELECT 2 AS two\nGO\n", "SqlPackage sends a GO; on to the server, which then reads GO as the alias of the table before it")]
    [InlineData("EXEC dbo.p\nGO;\n", "SqlPackage sends a GO; on to the server, which then reads GO as an argument of the procedure called before it")]
    [InlineData("SELECT 1 AS a\nGO ;\nSELECT 2 AS two\nGO\n", "What follows GO on its line")]
    [InlineData("SELECT 1 AS a\nGO SELECT 2 AS two\nGO\n", "What follows GO on its line")]
    public void A_deployment_script_is_read_unless_the_server_reads_the_joined_batch_otherwise(string after, string? why)
    {
        var unread = Project(Reads + "\nGO\n", after).Diagnostics.Where(d => d.Code.ToString() == "HAR1021").ToList();

        if (why is null)
            Assert.Empty(unread);
        else
            Assert.Contains(why, Assert.Single(unread).Message, StringComparison.Ordinal);
    }
}
