using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources;
using Haruspex.SqlServer.Sources.Projects;

namespace Haruspex.Tests.Sources;

/// <summary>
/// What stands after <c>GO</c> on its line, and what a batch that runs more than once, or not at all, leaves
/// (<c>docs/decisions/0259-go-with-a-count-runs-its-batch-that-often.md</c>). What the server does with such a batch is observed in
/// <c>RepeatedBatchObservationTests</c>, by running the batch as often.
/// </summary>
public class BatchCountTests
{
    private const string Bin = "CREATE TABLE dbo.bin (qty int NOT NULL CONSTRAINT ck_bin CHECK (qty > 0));\n";
    private const string N = "ALTER TABLE dbo.bin NOCHECK CONSTRAINT ALL;";
    private const string V = "ALTER TABLE dbo.bin WITH CHECK CHECK CONSTRAINT ALL;";
    private const string Load = "BEGIN TRAN; INSERT dbo.bin VALUES (1); COMMIT;";
    private const string Off = "SET QUOTED_IDENTIFIER OFF\n";

    private static SchemaReadResult Read(string script)
    {
        using var folder = new TempDirectory();
        folder.File("bin.sql", Bin);
        folder.File("m.sql", script);
        return SqlScriptFolder.Read(folder.Path);
    }

    /// <summary>A project whose post-deployment script is <paramref name="script"/>.</summary>
    private static SqlProjectReadResult Deployed(string script)
    {
        using var folder = new TempDirectory();
        folder.File("bin.sql", Bin);
        folder.File("after.sql", script);
        folder.File("db.sqlproj", """<Project Sdk="Microsoft.Build.Sql/1.0.0"><ItemGroup><Build Remove="after.sql" /><PostDeploy Include="after.sql" /></ItemGroup></Project>""");
        return SqlProjectReader.Read(Path.Combine(folder.Path, "db.sqlproj"));
    }

    private static bool Checked(DatabaseModel model) => model.FindTable(new ObjectName("dbo", "bin"))!.Checks[0].DisabledAt is null;

    public static TheoryData<string> Accepted => ["GO", "GO 1", "GO 2", "GO 02", "go\t2", "  GO 2", "GO 2 -- c", "GO -- 0", "GO --2", "GO /* c */", "GO 99999999999", "GO\u00a02", "/* c */ GO 2", "/* c */ GO"];

    public static TheoryData<string, int> Refused => new()
    {
        { "GO x", 4 }, { "GO [x]", 4 }, { "GO -1", 4 }, { "GO +2", 4 }, { "GO 1.5", 4 }, { "GO 0x2", 4 }, { "GO 1e2", 4 }, { "GO $2", 4 }, { "GO '2'", 4 }, { "GO 2;", 4 }, { "GO; 2", 3 }, { "GO; x", 3 }, { "/* c */ GO ;", 12 },
        { "GO 2 3", 4 }, { "GO 2x", 4 }, { "GO 2 /* c */", 4 }, { "GO /* c */ 2", 12 }, { "GO (2)", 4 }, { "GO $(n)", 4 }, { "GO SELECT 3 AS c", 4 },
    };

    [Theory]
    [MemberData(nameof(Accepted))]
    public void A_count_or_a_comment_after_a_separator_is_read(string separator)
    {
        // The setting changes in the second script, which is then parsed run by run.
        foreach (var set in new[] { "", Off })
        {
            var read = Read($"{set}SELECT 1 AS a\n{separator}\nCREATE TABLE dbo.after_it (id int NOT NULL)\n");
            Assert.Empty(read.Diagnostics);
            Assert.Equal(new SourceLocation("m.sql", set.Length == 0 ? 3 : 4, 1), read.Model.FindTable(new ObjectName("dbo", "after_it"))!.Span.Start);
        }

        Assert.DoesNotContain(Deployed($"SELECT 1 AS a\n{separator}\n{N}").Diagnostics, d => d.Code.ToString() == "HAR1021");
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public void Anything_else_after_a_separator_is_refused(string separator, int column)
    {
        foreach (var set in new[] { "", Off })
        {
            var error = Assert.Single(Read($"{set}SELECT 1 AS a\n{separator}\nSELECT 2 AS b\n").Diagnostics);
            Assert.Equal(("HAR1001", (DiagnosticLocation?)new SourceLocation("m.sql", set.Length == 0 ? 2 : 3, column)), (error.Code.ToString(), error.At));
        }
    }

    [Theory]
    [InlineData("GO x")]
    [InlineData("GO 2;")]
    [InlineData("GO 2 3")]
    public void A_deployment_script_with_anything_else_after_a_separator_is_not_read(string separator) =>
        Assert.Contains(Deployed($"SELECT 1 AS a\n{separator}\n").Diagnostics, d => d.Code.ToString() == "HAR1021" && d.Message.Contains("isn't a count", StringComparison.Ordinal));

    // The deployment gives each its value.
    [Theory]
    [InlineData("GO $(times)")]
    [InlineData("GO $(DatabaseName)")]
    public void A_deployment_script_s_count_may_be_any_variable(string separator) => Assert.DoesNotContain(Deployed($"SELECT 1 AS a\n{separator}\n").Diagnostics, d => d.Code.ToString() == "HAR1021");

    [Theory]
    [InlineData("GO 0", "Delete the batch, or the 0.")]
    [InlineData("GO 00 -- none", "Delete the batch, or the 00.")]
    [InlineData("GO $(times)", "$(times) after GO is a SQLCMD variable that nothing in the script sets")]
    [InlineData("GO x", "from x on, isn't a count")]
    public void The_message_says_why(string separator, string why) =>
        Assert.Contains(why, Assert.Single(Read($"SELECT 1 AS a\n{separator}\n").Diagnostics).Message, StringComparison.Ordinal);

    /// <summary>Were the line a separator, what is after it would be a batch, and the text around it wouldn't parse; were it a count, the validation wouldn't hold.</summary>
    [Theory]
    [InlineData("SELECT '\nGO 2\n' AS a;")]
    [InlineData("SELECT 1 AS [\nGO 2\n];")]
    [InlineData("/*\nGO 2\n*/ SELECT 1 AS a;")]
    [InlineData("SET QUOTED_IDENTIFIER OFF;\nGO\nSELECT \"\nGO 2\n\" AS a;")]
    [InlineData("SET QUOTED_IDENTIFIER OFF;\nGO\n/*\nGO 2\n*/ SELECT 1 AS a;")]
    [InlineData("SET QUOTED_IDENTIFIER OFF;\nGO\nSELECT 1 AS [\nGO 2\n];")]
    public void A_line_inside_a_string_a_name_or_a_comment_is_no_separator(string batch)
    {
        var read = Read($"{N}\nGO\n{batch}\n{V}\nGO\n");

        Assert.Empty(read.Diagnostics);
        Assert.True(Checked(read.Model));
    }

    [Fact]
    public void A_separator_after_a_comment_that_starts_on_a_line_before_it_is_a_syntax_error() =>
        Assert.Equal("HAR1001", Assert.Single(Read("SELECT 1 AS a /*\n*/ GO 2\nSELECT 2 AS b\n").Diagnostics).Code.ToString());

    [Fact]
    public void Each_separator_that_is_refused_is_reported() => Assert.Equal(2, Read("SELECT 1 AS a\nGO x\nSELECT 2 AS b\nGO 0\n").Diagnostics.Count);

    [Theory]
    [InlineData(2)]
    [InlineData(1)]
    public void A_variable_that_the_script_sets_is_a_count(int times) =>
        Assert.Equal(times == 1, Checked(Read($":setvar times {times}\n{N}\nGO\n{V}\nGO $(times)\n").Model));

    // Each as the server left the check when the batch ran twice.
    [Theory]
    [InlineData($"{N}\nGO\n{V}\nGO 1\n", true)]
    [InlineData($"{N}\nGO 2\n{V}\nGO\n", true)]
    [InlineData($"{N}\nGO\n{Load}\nGO 2\n{V}\nGO\n", true)]
    [InlineData($"{N}\nGO\n{V}\n{N}\nGO 2\n", false)]
    [InlineData($"{N}\nGO\nBEGIN TRAN\nGO 2\n{V}\nGO\nCOMMIT\nGO\n", false)]
    [InlineData($"{N}\nGO\nBEGIN TRAN\nGO\n{V}\nGO\nBEGIN TRAN\nGO 2\nCOMMIT\nGO\nCOMMIT\nGO\n", false)]
    [InlineData($"{N}\nGO\nBEGIN TRAN; {V}\nGO 2\nCOMMIT\nGO\n", false)]
    [InlineData($"{N}\nGO\nBEGIN TRAN; RETURN; COMMIT;\nGO 2\n{V}\nGO\nCOMMIT\nGO\n", false)]
    [InlineData($"{N}\nGO\nBEGIN TRAN\nGO\nCOMMIT; BEGIN TRAN;\nGO 2\n{V}\nGO\nCOMMIT\nGO\n", true)]
    [InlineData($"{N}\nGO\nCREATE TABLE dbo.other (id int); {V}\nGO 2\n", false)]
    [InlineData($"{N}\nGO\n{V}\nGO 2\n", false)]
    [InlineData($"{N}\nGO\nEXEC ('{V}')\nGO 2\n", false)]
    [InlineData($"{N}\nGO\n{V}\nGO 2\n{V}\nGO\n", true)]
    [InlineData($"{N}\nGO\nSELECT id FROM dbo.bin; SET IMPLICIT_TRANSACTIONS ON;\nGO 2\nSET IMPLICIT_TRANSACTIONS OFF\nGO\n{V}\nGO\n", false)]
    [InlineData($"{N}\nGO\n{V} SET IMPLICIT_TRANSACTIONS ON;\nGO 2\n", false)]
    [InlineData($"{N}\nGO\n{V} USE stock;\nGO 2\n", false)]
    [InlineData($"{N}\nGO\nSELECT 1 AS a; USE stock;\nGO 2\n{V}\nGO\n", false)]
    [InlineData($"{N}\nGO\n/* c */ GO 2\n{V}\nGO\n", true)]
    public void A_validation_counts_only_where_a_batch_run_again_cannot_undo_it(string script, bool trusted) => Assert.Equal(trusted, Checked(Read(script).Model));

    // SqlPackage runs a batch before GO 0 no times.
    [Theory]
    [InlineData($"{N}\nGO\n{V}\nGO\n", true)]
    [InlineData($"{N}\nGO\n{V}\nGO 0\n", false)]
    [InlineData($"{N}\nGO\n{V}\nGO $(times)\n", false)]
    [InlineData($"{N}\nGO\n{V}\nGO $(DatabaseName)\n", false)]
    [InlineData($"{N}\nGO\n{V}\nGO 2\n", false)]
    [InlineData($"{N}\nGO\nEXEC ('{V}')\nGO 0\n", false)]
    [InlineData($"{N}\nGO\nBEGIN TRAN\nGO\n{V}\nGO\nCOMMIT\nGO\n", true)]
    [InlineData($"{N}\nGO\nBEGIN TRAN\nGO\n{V}\nGO\nCOMMIT\nGO 0\n", false)]
    [InlineData($"{N}\nGO\nSELECT 1 AS a\nGO 0\n{V}\nGO\n", true)]
    [InlineData($"{N}\nGO 0\n", false)]
    public void A_deployment_script_s_batch_that_may_not_run_restores_nothing(string script, bool trusted) => Assert.Equal(trusted, Checked(Deployed(script).Model));

    [Theory]
    [InlineData("SELECT \"a\" AS b; SET QUOTED_IDENTIFIER OFF;\nGO 2\n", 1, 8, "as a name the first time")]
    [InlineData("SET QUOTED_IDENTIFIER OFF\nGO\nSELECT \"a\" AS b; SET QUOTED_IDENTIFIER ON;\nGO 2\n", 3, 8, "as a string the first time")]
    [InlineData("SELECT \"a\" AS b; IF 1 = 0 SET ANSI_DEFAULTS OFF;\nGO 3\n", 1, 8, "as a name the first time")]
    [InlineData("CREATE TABLE dbo.crate (id int); SET ANSI_NULLS OFF;\nGO 2\n", 1, 1, "ANSI_NULLS ON the first time")]
    [InlineData("SET ANSI_NULLS OFF\nGO\nCREATE TABLE dbo.crate (id int); SET ANSI_NULLS ON;\nGO 2\n", 3, 1, "ANSI_NULLS OFF the first time")]
    public void A_batch_whose_second_pass_is_read_otherwise_is_refused(string script, int line, int column, string why)
    {
        var error = Assert.Single(Read(script).Diagnostics);
        Assert.Equal(("HAR1001", (DiagnosticLocation?)new SourceLocation("m.sql", line, column)), (error.Code.ToString(), error.At));
        Assert.Contains(why, error.Message, StringComparison.Ordinal);
        Assert.Empty(Read(script.Replace("GO 2", "GO", StringComparison.Ordinal).Replace("GO 3", "GO", StringComparison.Ordinal)).Diagnostics);
    }

    [Theory]
    [InlineData("SET QUOTED_IDENTIFIER OFF; SELECT \"a\" AS b;\nGO 2\n")]
    [InlineData("SELECT \"a\" AS b; SET QUOTED_IDENTIFIER ON;\nGO 2\n")]
    [InlineData("SELECT \"a\" AS b; SET QUOTED_IDENTIFIER OFF; SET QUOTED_IDENTIFIER ON;\nGO 2\n")]
    [InlineData("SELECT 'a' AS b; SET QUOTED_IDENTIFIER OFF;\nGO 2\n")]
    [InlineData("SET ANSI_NULLS OFF; CREATE TABLE dbo.crate (id int);\nGO 2\n")]
    [InlineData("CREATE TABLE #crate (id int); SET ANSI_NULLS OFF;\nGO 2\n")]
    [InlineData("CREATE TABLE dbo.crate (id int); SET ANSI_NULLS OFF; SET ANSI_NULLS ON;\nGO 2\n")]
    public void A_batch_that_every_pass_reads_alike_is_read(string script) => Assert.Empty(Read(script).Diagnostics);
}
