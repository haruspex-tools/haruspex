using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Sources;
using Haruspex.SqlServer.Sources.Projects;

namespace Haruspex.Tests.Sources;

/// <summary>
/// A string of SQL that a script or a body runs, with a SQLCMD variable where no name can go: <c>SET ROWCOUNT $(Rows)</c>
/// (<c>docs/decisions/0217-what-the-project-s-code-does-counts-wherever-it-is-written.md</c>).
/// </summary>
public class StringsWithVariablesTests
{
    private const string Bin = "CREATE TABLE dbo.bin (id int NOT NULL PRIMARY KEY, qty int NOT NULL CONSTRAINT ck_qty CHECK (qty IN (1, 2)));\nGO\nCREATE TABLE dbo.tray (id int NOT NULL);";
    private static readonly ObjectName BinName = new("dbo", "bin");
    private static readonly ObjectName Tray = new("dbo", "tray");

    private static DatabaseModel Read(params (string File, string Sql)[] files)
    {
        using var folder = new TempDirectory();
        foreach (var (file, sql) in files)
            folder.File(file, sql);
        return SqlScriptFolder.Read(folder.Path).Model;
    }

    /// <summary>What a script does to <c>dbo.bin</c>: "off" for a check that no longer holds, "unknown" for a table in doubt, "" for nothing.</summary>
    private static string Done(string script)
    {
        var model = Read(("bin.sql", Bin), ("z.sql", script));
        return model.FindTableRedefinition(BinName) is not null ? "unknown" : model.FindTable(BinName)!.Checks.All(c => c.DisabledAt is null) ? "" : "off";
    }

    [Theory]
    [InlineData("EXEC ('ALTER TABLE dbo.bin NOCHECK CONSTRAINT ALL; SET ROWCOUNT $(N)');", "off")]
    [InlineData("EXEC ('SET ROWCOUNT $(N); ALTER TABLE dbo.bin NOCHECK CONSTRAINT ALL');", "off")]
    [InlineData("EXEC ('SET ROWCOUNT $(N); ALTER TABLE $(S).bin NOCHECK CONSTRAINT ALL; SET LOCK_TIMEOUT $(M)');", "off")]
    [InlineData("EXEC sp_executesql N'ALTER TABLE dbo.bin NOCHECK CONSTRAINT ALL; DELETE TOP ($(N)) FROM dbo.tray';", "off")]
    [InlineData("EXEC sp_MSforeachtable 'ALTER TABLE ? NOCHECK CONSTRAINT ALL; SET ROWCOUNT $(N)';", "off")]
    [InlineData("CREATE PROCEDURE dbo.load_bins AS EXEC ('ALTER TABLE dbo.bin NOCHECK CONSTRAINT ALL; SET ROWCOUNT $(N)');", "off")]
    [InlineData("EXEC ('ALTER TABLE dbo.bin NOCHECK CONSTRAINT ALL; SET $(O) ON');", "unknown")]
    [InlineData("EXEC ('ALTER TABLE dbo.bin NOCHECK CONSTRAINT ALL; SET ROWCOUNT 1$(N)');", "unknown")]
    [InlineData("EXEC ('ALTER TABLE $(S).bin NOCHECK CONSTRAINT ALL; SET $(O) ON');", "unknown")]
    [InlineData("EXEC ('ALTER TABLE [$(S)].bin NOCHECK CONSTRAINT ALL; SET $(O) ON');", "unknown")]
    [InlineData("EXEC ('ALTER TABLE $(T) NOCHECK CONSTRAINT ALL; SET $(O) ON');", "unknown")]
    [InlineData("EXEC ('ALTER TABLE $(T) NOCHECK CONSTRAINT ALL; SET ROWCOUNT $(N)');", "off")]
    [InlineData("EXEC ('ALTER TABLE dbo.[b$(T)] NOCHECK CONSTRAINT ALL; SET $(O) ON');", "unknown")]
    [InlineData("EXEC sp_MSforeachtable 'ALTER TABLE ? NOCHECK CONSTRAINT ALL; SET $(O) ON';", "unknown")]
    [InlineData("CREATE PROCEDURE dbo.load_bins AS EXEC ('ALTER TABLE dbo.bin NOCHECK CONSTRAINT ALL; SET $(O) ON');", "unknown")]
    [InlineData("EXEC ('ALTER TABLE dbo.tray NOCHECK CONSTRAINT ALL; SET ROWCOUNT $(N)');", "")]
    [InlineData("EXEC ('ALTER TABLE dbo.tray NOCHECK CONSTRAINT ALL; SET $(O) ON');", "")]
    [InlineData("EXEC ('DROP INDEX $(T).ix; SET $(O) ON');", "unknown")]
    [InlineData("EXEC ('EXEC (''ALTER TABLE dbo.bin NOCHECK CONSTRAINT ALL''); SET $(O) ON');", "unknown")]
    [InlineData("EXEC ('EXEC (''EXEC (ALTER TABLE [dbo].[bin] NOCHECK CONSTRAINT ALL)''); SET $(O) ON');", "unknown")]
    [InlineData("EXEC ('EXEC sp_rename N''dbo.bin'', N''old''; SET $(O) ON');", "unknown")]
    [InlineData("EXEC ('EXEC (''ALTER TABLE dbo.b$(T) NOCHECK CONSTRAINT ALL''); SET $(O) ON');", "unknown")]
    [InlineData("EXEC ('DECLARE @c nvarchar(9) = N''a''; EXEC (''SELECT 1 AS \"'' + @c + ''\"; ALTER TABLE dbo.bin NOCHECK CONSTRAINT ALL''); SET $(O) ON');", "unknown")]
    [InlineData("EXEC ('EXEC (''ALTER TABLE dbo.tray NOCHECK CONSTRAINT ALL''); SET $(O) ON');", "")]
    [InlineData("EXEC ('ALTER TABLE dbo.bin NOCHECK CONSTRAINT ALL; SET ON');", "")]
    [InlineData("EXEC sp_MSforeachtable 'ALTER TABLE ? NOCHECK CONSTRAINT ALL; SET ON';", "")]
    [InlineData("EXEC ('$(Command)');", "")]
    public void A_string_with_a_variable_where_no_name_can_go_counts(string script, string done) => Assert.Equal(done, Done(script));

    [Theory]
    [InlineData("dbo.bin", "SET ROWCOUNT $(N)", "off")]
    [InlineData("dbo.bin", "SET $(O) ON", "unknown")]
    [InlineData("dbo.$(T)", "SET $(O) ON", "unknown")]
    [InlineData("dbo.tray", "SET $(O) ON", "")]
    public void A_deployment_script_s_string_counts_too(string table, string last, string done)
    {
        using var folder = new TempDirectory();
        folder.File("bin.sql", Bin);
        folder.File("after.sql", $"EXEC ('ALTER TABLE {table} NOCHECK CONSTRAINT ALL; {last}');");
        folder.File("db.sqlproj", """<Project Sdk="Microsoft.Build.Sql/1.0.0"><ItemGroup><Build Remove="after.sql" /><PostDeploy Include="after.sql" /></ItemGroup></Project>""");
        var model = SqlProjectReader.Read(Path.Combine(folder.Path, "db.sqlproj")).Model;

        Assert.Equal(done, model.FindTableRedefinition(BinName) is not null ? "unknown" : model.FindTable(BinName)!.Checks.All(c => c.DisabledAt is null) ? "" : "off");
    }

    /// <summary>What a string or a deployment script that can't be read may make again: an object that has no <c>ALTER</c> to change it.</summary>
    [Theory]
    [InlineData("SELECT id FROM dbo.s;", "DROP SYNONYM dbo.s; CREATE SYNONYM dbo.s FOR dbo.tray;", true)]
    [InlineData("SELECT NEXT VALUE FOR dbo.n AS id;", "DROP SEQUENCE dbo.n; CREATE SEQUENCE dbo.n AS bigint;", true)]
    [InlineData("DECLARE @id dbo.code = 1; SELECT @id AS id;", "DROP TYPE dbo.code; CREATE TYPE dbo.code FROM nvarchar(9);", true)]
    [InlineData("SET NOCOUNT ON; INSERT dbo.s VALUES (1, 1); SELECT 1 AS id;", "DROP SYNONYM dbo.s; CREATE SYNONYM dbo.s FOR dbo.tray;", true)]
    [InlineData("SELECT id FROM dbo.s;", "DROP SYNONYM dbo.other;", false)]
    [InlineData("SELECT NEXT VALUE FOR dbo.n AS id;", "DROP SEQUENCE dbo.other;", false)]
    public void What_can_t_be_read_may_make_again_each_synonym_sequence_and_type_it_names(string body, string statement, bool isDoubted)
    {
        const string more = "CREATE SYNONYM dbo.s FOR dbo.bin;\nGO\nCREATE SEQUENCE dbo.n AS int;\nGO\nCREATE TYPE dbo.code FROM int NOT NULL;";
        var look = $"CREATE PROCEDURE dbo.look AS {body}";
        Assert.Equal(isDoubted, InferProcedure.Infer("dbo.look", ("bin.sql", Bin), ("more.sql", more), ("look.sql", look), ("z.sql", $"EXEC ('{statement} SET $(O) ON');")).Unknowns.Count > 0);

        using var folder = new TempDirectory();
        folder.File("bin.sql", Bin);
        folder.File("more.sql", more);
        folder.File("after.sql", $"{statement}\nSET ON");
        folder.File("db.sqlproj", """<Project Sdk="Microsoft.Build.Sql/1.0.0"><ItemGroup><Build Remove="after.sql" /><PostDeploy Include="after.sql" /></ItemGroup></Project>""");
        var read = SqlProjectReader.Read(Path.Combine(folder.Path, "db.sqlproj"));
        Assert.Contains(read.Diagnostics, d => d.Code.ToString() == "HAR1021");
        Assert.Equal(isDoubted, read.Model.Replaced(NameSet.Objects, new ObjectName("dbo", "s")) is not null || read.Model.Replaced(NameSet.Objects, new ObjectName("dbo", "n")) is not null
            || read.Model.Replaced(NameSet.Types, new ObjectName("dbo", "code")) is not null);
    }

    [Fact]
    public void The_reason_says_which_string_can_t_be_read()
    {
        var model = Read(("bin.sql", Bin), ("z.sql", "EXEC ('ALTER TABLE dbo.bin ADD note int; SET $(O) ON');"));

        Assert.Equal("dbo.bin is named in a string at z.sql:1:1 that can't be read, since nothing sets a SQLCMD variable in it, so what it does to it isn't known.", Redefinitions.Why(model.FindTableRedefinition(BinName)!));
        Assert.Null(model.FindTableRedefinition(Tray));
    }

    [Theory]
    [InlineData("EXEC ('CREATE TRIGGER dbo.tr ON dbo.tray AFTER INSERT AS SET $(O) ON');", true)]
    [InlineData("EXEC ('CREATE TABLE dbo.other (id int); SET $(O) ON');", false)]
    public void A_string_that_can_t_be_read_may_create_a_trigger_where_it_says_so(string script, bool leaks)
    {
        var results = InferProcedure.Infer("dbo.put", ("bin.sql", Bin), ("put.sql", "CREATE PROCEDURE dbo.put AS INSERT dbo.tray (id) VALUES (1);"), ("z.sql", script));

        Assert.Equal(leaks, results.Unknowns.Count > 0);
    }
}
