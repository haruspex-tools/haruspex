using Haruspex.Cli;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources;
using Haruspex.SqlServer.Sources.Projects;

namespace Haruspex.Tests.Sources;

/// <summary>
/// A deployment script haruspex can't read may create triggers, which may return result sets the caller receives (observed:
/// DmlObservationTests and DdlTriggerObservationTests). It counts as a trigger of each kind where it may say TRIGGER, or its text
/// isn't known (UnreadScript).
/// </summary>
public partial class SqlProjectReaderTests
{
    /// <summary>The project with <c>dbo.ingot</c>, <c>dbo.mould</c> and the post-deployment script <paramref name="post"/>, read.</summary>
    private static SqlProjectReadResult WithPost(TempDirectory folder, string post, params (string Path, string Text)[] more) => Read(
        folder,
        Sdk("<ItemGroup><PostDeploy Include=\"deploy\\post.sql\" /></ItemGroup>"),
        [("p/ingot.sql", Ingot), ("p/mould.sql", "CREATE TABLE dbo.mould (id int NOT NULL);"), ("p/deploy/post.sql", post), .. more]);

    [Theory]
    [InlineData(":on error exit\nCREATE TRIGGER dbo.tr ON dbo.ingot AFTER INSERT AS SELECT 1 AS said;\n")]
    // In a string, which dynamic SQL may run.
    [InlineData(":on error exit\nEXEC (N'create trigger dbo.tr on dbo.ingot after insert as select 1 as said');\n")]
    public void An_unread_deployment_script_that_may_say_trigger_may_create_one_on_a_table_it_names(string post)
    {
        using var folder = new TempDirectory();
        var read = WithPost(folder, post);

        var unread = Assert.Single(read.Model.UnreadScripts);
        Assert.True(unread.MayCreateTriggers);
        Assert.Equal("deploy/post.sql:1:1", unread.At.ToString());
        Assert.True(unread.MayName(new ObjectName("dbo", "ingot"), NameComparison.Of(null, null)));
        Assert.False(unread.MayName(new ObjectName("dbo", "mould"), NameComparison.Of(null, null)));
    }

    [Fact]
    public void An_unread_deployment_script_names_a_table_it_also_writes_in_another_case()
    {
        using var folder = new TempDirectory();
        var read = WithPost(folder, ":on error exit\nPRINT 'Ingot'; SELECT 1 AS INGOT;\nCREATE TRIGGER dbo.tr ON dbo.ingot AFTER INSERT AS SELECT 1 AS said;\n");

        var unread = Assert.Single(read.Model.UnreadScripts);
        Assert.True(unread.MayName(new ObjectName("dbo", "ingot"), NameComparison.Of("Latin1_General_100_CS_AS", CatalogCollations.DatabaseDefault)));
    }

    [Theory]
    // An include not found: its text isn't known.
    [InlineData(":r .\\missing.sql\n")]
    // A variable no one sets, whose value may be the word.
    [InlineData(":on error exit\nCREATE $(Kind) dbo.tr ON dbo.ingot AFTER INSERT AS SELECT 1 AS said;\n")]
    public void An_unread_deployment_script_whose_text_isn_t_known_may_create_a_trigger_on_any_table(string post)
    {
        using var folder = new TempDirectory();
        var read = WithPost(folder, post);

        var unread = Assert.Single(read.Model.UnreadScripts);
        Assert.True(unread.MayCreateTriggers);
        Assert.True(unread.MayName(new ObjectName("dbo", "mould"), NameComparison.Of(null, null)));
    }

    /// <summary>What such a script says is what it may do to a write: here of a table whose rows a key passes on, or of a name it gives to another object.</summary>
    [Theory]
    [InlineData("ALTER TABLE dbo.mould ADD FOREIGN KEY (id) REFERENCES dbo.ingot (id) ON DELETE CASCADE;", "DELETE dbo.ingot;", true)]
    [InlineData("ALTER TABLE dbo.mould ADD FOREIGN KEY (id) REFERENCES dbo.ingot (id) ON DELETE CASCADE;", "INSERT dbo.ingot (id, grade) VALUES (1, 2);", false)]
    [InlineData("EXEC (N'CREATE SYNONYM dbo.cast_1 FOR dbo.mould');", "INSERT dbo.cast_1 VALUES (1);", true)]
    [InlineData("UPDATE STATISTICS dbo.mould; UPDATE STATISTICS dbo.ingot;", "DELETE dbo.ingot;", false)]
    public void An_unread_deployment_script_may_bring_a_write_to_another_tables_trigger(string post, string write, bool isDoubted)
    {
        using var folder = new TempDirectory();
        var read = WithPost(
            folder, $":on error exit\n{post}\n", ("p/leak.sql", "CREATE TRIGGER dbo.leak ON dbo.mould AFTER INSERT, DELETE, UPDATE AS SELECT 7 AS leaked;"),
            ("p/p.sql", $"CREATE PROCEDURE dbo.p AS SET NOCOUNT ON; {write} SELECT 1 AS one;"));

        Assert.Equal(isDoubted, SqlProject.LoadProject(Path.Combine(folder.Path, "p", "p.sqlproj"), read).Infer([new ObjectName("dbo", "p")]).Expected().Unknowns.Count > 0);
    }

    [Fact]
    public void An_unread_deployment_script_that_never_says_trigger_creates_none()
    {
        using var folder = new TempDirectory();
        var read = WithPost(folder, ":on error exit\nALTER TABLE dbo.ingot ALTER COLUMN grade int NULL;\n");

        Assert.Single(read.Diagnostics, d => d.Code == SourceCodes.DeploymentScriptNotRead);
        Assert.False(Assert.Single(read.Model.UnreadScripts).MayCreateTriggers);
    }

    [Theory]
    [InlineData("INSERT INTO dbo.ingot (id, grade) VALUES (1, 2); SELECT 1 AS one;", "may fire a trigger on dbo.ingot that the deployment script at deploy/post.sql:1:1")]
    [InlineData("CREATE TABLE dbo.made (id int NULL); SELECT 1 AS one;", "may fire a DDL trigger that the deployment script at deploy/post.sql:1:1")]
    public void A_procedure_that_may_fire_a_trigger_an_unread_script_may_create_has_unknown_results(string body, string why)
    {
        using var folder = new TempDirectory();
        var read = WithPost(folder, ":on error exit\nCREATE TRIGGER dbo.tr ON dbo.ingot AFTER INSERT AS SELECT 1 AS said;\n", ("p/p.sql", Proc("p", body)));
        var document = SqlProject.LoadProject(Path.Combine(folder.Path, "p", "p.sqlproj"), read).Infer([new ObjectName("dbo", "p")]).Expected();

        var unknown = Assert.Single(document.Unknowns, u => u.Object == "dbo.p");
        Assert.Equal(IrUnknownReason.TriggerResults, unknown.Reason);
        Assert.Contains(why, unknown.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_procedure_that_writes_a_view_an_unread_script_may_give_an_instead_of_trigger_has_unknown_results()
    {
        // An INSTEAD OF trigger on a view returns its results in place of the write; the view is named only in a string here, so
        // it isn't redefined by the script.
        using var folder = new TempDirectory();
        var read = WithPost(
            folder,
            ":on error exit\nGO\nEXEC (N'CREATE TRIGGER dbo.v_ins ON dbo.ingot_view INSTEAD OF INSERT AS SELECT N''x'' AS what');\n",
            ("p/ingot_view.sql", "CREATE VIEW dbo.ingot_view AS SELECT id, grade FROM dbo.ingot;"),
            ("p/p.sql", Proc("p", "INSERT INTO dbo.ingot_view (id, grade) VALUES (1, 2); SELECT 1 AS one;")));
        var document = SqlProject.LoadProject(Path.Combine(folder.Path, "p", "p.sqlproj"), read).Infer([new ObjectName("dbo", "p")]).Expected();

        var unknown = Assert.Single(document.Unknowns, u => u.Object == "dbo.p");
        Assert.Equal(IrUnknownReason.TriggerResults, unknown.Reason);
        Assert.Contains("may fire a trigger on dbo.ingot_view that the deployment script at deploy/post.sql:1:1", unknown.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void A_procedure_whose_writes_reach_no_table_an_unread_script_names_keeps_its_results()
    {
        using var folder = new TempDirectory();
        var read = WithPost(folder, ":on error exit\nCREATE TRIGGER dbo.tr ON dbo.ingot AFTER INSERT AS SELECT 1 AS said;\n", ("p/p.sql", Proc("p", "INSERT INTO dbo.mould (id) VALUES (1); SELECT 1 AS one;")));
        var document = SqlProject.LoadProject(Path.Combine(folder.Path, "p", "p.sqlproj"), read).Infer([new ObjectName("dbo", "p")]).Expected();

        Assert.DoesNotContain(document.Unknowns, u => u.Object == "dbo.p");
    }
}
