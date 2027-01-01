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
    [InlineData("dbo.bin", "SET ROWCOUNT $(DatabaseName)", "off")]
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

    private const string Leak = "AS SELECT 7 AS leaked";

    private static bool IsWriteDoubted(string write, string script) =>
        InferProcedure.Inferred(
            "dbo.look",
            ("bin.sql", "CREATE TABLE dbo.bin (id int NOT NULL PRIMARY KEY);\nGO\nCREATE TABLE dbo.tray (id int);\nGO\nCREATE TABLE dbo.crate (id int);\nGO\nCREATE VIEW dbo.v AS SELECT id FROM dbo.bin;"),
            ("look.sql", $"CREATE PROCEDURE dbo.look AS SET NOCOUNT ON; {write} SELECT 1 AS id;"),
            ("z.sql", $"{script}\nGO\nCREATE TRIGGER dbo.leak ON dbo.tray AFTER INSERT, UPDATE, DELETE {Leak};")).Expected().Unknowns.Count > 0;

    /// <summary>A key that such a string may add, between two tables it names, passes a delete on to the triggers of the other.</summary>
    [Theory]
    [InlineData("DELETE dbo.bin;", "ALTER TABLE dbo.tray ADD FOREIGN KEY (id) REFERENCES dbo.bin (id) ON DELETE CASCADE; SET $(O) ON", true)]
    [InlineData("UPDATE dbo.bin SET id = 1;", "ALTER TABLE dbo.tray ADD FOREIGN KEY (id) REFERENCES dbo.bin (id) ON UPDATE $(act)", true)]
    [InlineData("DELETE dbo.bin;", "ALTER TABLE dbo.crate ADD FOREIGN KEY (id) REFERENCES dbo.bin (id) ON DELETE CASCADE; EXEC (''ALTER TABLE dbo.tray ADD FOREIGN KEY (id) REFERENCES dbo.crate (id) ON DELETE CASCADE''); SET $(O) ON", true)]
    [InlineData("INSERT dbo.bin VALUES (1);", "ALTER TABLE dbo.tray ADD FOREIGN KEY (id) REFERENCES dbo.bin (id) ON DELETE CASCADE; SET $(O) ON", false)]
    [InlineData("DELETE dbo.crate;", "ALTER TABLE dbo.tray ADD FOREIGN KEY (id) REFERENCES dbo.bin (id) ON DELETE CASCADE; SET $(O) ON", false)]
    [InlineData("DELETE dbo.bin;", "ALTER TABLE dbo.crate ADD FOREIGN KEY (id) REFERENCES dbo.bin (id) ON DELETE CASCADE; SET $(O) ON", false)]
    [InlineData("DELETE dbo.bin;", "UPDATE STATISTICS dbo.bin; UPDATE STATISTICS dbo.tray; SET $(O) ON", false)]
    public void A_string_that_can_t_be_read_may_add_a_foreign_key_with_an_action(string write, string text, bool isDoubted) =>
        Assert.Equal(isDoubted, IsWriteDoubted(write, $"EXEC ('{text}');"));

    [Fact]
    public void A_key_that_an_unread_string_may_add_leads_on_to_the_keys_that_are_read() =>
        Assert.True(IsWriteDoubted(
            "DELETE dbo.bin;",
            "ALTER TABLE dbo.tray ADD FOREIGN KEY (id) REFERENCES dbo.crate (id) ON DELETE CASCADE;\nGO\nEXEC ('ALTER TABLE dbo.crate ADD FOREIGN KEY (id) REFERENCES dbo.bin (id) ON DELETE CASCADE; SET $(O) ON');"));

    [Fact]
    public void A_key_that_an_unread_string_may_add_from_a_table_only_a_string_makes_is_followed() =>
        Assert.True(IsWriteDoubted(
            "DELETE dbo.bin;",
            $"EXEC ('CREATE TABLE dbo.pot (id int REFERENCES dbo.bin (id) ON DELETE CASCADE); SET $(O) ON');\nGO\nEXEC ('CREATE TRIGGER dbo.other ON dbo.pot AFTER DELETE {Leak}');"));

    /// <summary>A name in it that holds a variable may be any that the rest allows, though not the procedure's own here.</summary>
    [Theory]
    [InlineData("CREATE TRIGGER dbo.other ON dbo.[b$(T)] AFTER INSERT AS SET $(O) ON; SELECT 7 AS leaked", true)]
    [InlineData("CREATE TRIGGER dbo.other ON dbo.pot AFTER INSERT AS SET $(O) ON; SELECT 7 AS leaked", false)]
    public void A_string_that_can_t_be_read_may_create_a_trigger_on_any_table_that_its_variable_may_name(string text, bool isDoubted) =>
        Assert.Equal(isDoubted, IsWriteDoubted("INSERT dbo.bin VALUES (1);", $"EXEC ('{text}');"));

    /// <summary>The key is from a table that has its name, and its trigger, by a rename.</summary>
    [Fact]
    public void A_key_that_an_unread_string_may_add_from_a_renamed_table_is_followed() =>
        Assert.True(IsWriteDoubted(
            "DELETE dbo.bin;",
            "EXEC sp_rename N'dbo.tray', N'pot';\nGO\nEXEC ('ALTER TABLE dbo.pot ADD FOREIGN KEY (id) REFERENCES dbo.bin (id) ON DELETE CASCADE; SET $(O) ON');"));

    /// <summary>Such a string may take the table away, so that a statement which makes the name gives it to another object.</summary>
    [Theory]
    [InlineData("DROP TABLE dbo.crate; SET $(O) ON", "EXEC ('CREATE VIEW dbo.crate AS SELECT id FROM dbo.tray');", true)]
    [InlineData("DROP TABLE dbo.crate; SET $(O) ON", "EXEC sp_rename N'dbo.tray', N'crate';", true)]
    [InlineData("DROP TABLE dbo.other; SET $(O) ON", "EXEC ('CREATE VIEW dbo.crate AS SELECT id FROM dbo.tray');", false)]
    [InlineData("DROP TABLE dbo.crate; SET $(O) ON", "EXEC ('CREATE VIEW dbo.other AS SELECT id FROM dbo.tray');", false)]
    public void A_string_that_can_t_be_read_may_take_away_a_name_that_another_statement_makes(string text, string makes, bool isDoubted) =>
        Assert.Equal(isDoubted, IsWriteDoubted("INSERT dbo.crate VALUES (1);", $"EXEC ('{text}');\nGO\n{makes}"));

    /// <summary>A name such a string may give to another object, whether the project defines one of the name or none.</summary>
    [Theory]
    [InlineData("INSERT dbo.pot VALUES (1);", "CREATE SYNONYM dbo.pot FOR dbo.tray; SET $(O) ON", true)]
    [InlineData("INSERT dbo.pot VALUES (1);", "EXEC (''CREATE VIEW dbo.pot AS SELECT id FROM dbo.tray''); SET $(O) ON", true)]
    [InlineData("INSERT dbo.pot VALUES (1);", "EXEC sp_rename N''dbo.tray'', N''pot''; SET $(O) ON", true)]
    [InlineData("INSERT dbo.pot VALUES (1);", "ALTER SCHEMA dbo TRANSFER far.pot; SET $(O) ON", true)]
    [InlineData("INSERT dbo.pot VALUES (1);", $"CREATE TABLE dbo.pot (id int); EXEC (''CREATE TRIGGER dbo.other ON dbo.pot AFTER INSERT {Leak}''); SET $(O) ON", true)]
    [InlineData("INSERT dbo.crate VALUES (1);", "DROP TABLE dbo.crate; CREATE SYNONYM dbo.crate FOR dbo.tray; SET $(O) ON", true)]
    [InlineData("INSERT dbo.pot VALUES (1);", "CREATE TABLE dbo.pot (id int); SET $(O) ON", false)]
    [InlineData("INSERT dbo.pot VALUES (1);", "CREATE SYNONYM dbo.other FOR dbo.tray; SET $(O) ON", false)]
    public void A_string_that_can_t_be_read_may_give_a_written_name_to_another_object(string write, string text, bool isDoubted) =>
        Assert.Equal(isDoubted, IsWriteDoubted(write, $"EXEC ('{text}');"));

    /// <summary>A name in quotation marks or brackets may be an argument's text or a string to run, and one in a string needs no brackets.</summary>
    [Theory]
    [InlineData("v", "EXEC sp_rename [dbo.v], N''old''")]
    [InlineData("v", "EXEC sp_rename \"dbo.v\", \"old\"")]
    [InlineData("v", "EXEC (\"ALTER VIEW dbo.v AS SELECT id FROM dbo.tray\")")]
    [InlineData("v", "EXEC sp_executesql \"ALTER VIEW dbo.v AS SELECT id FROM dbo.tray\"")]
    [InlineData("v", "EXEC (\"ALTER VIEW [$(S)].v AS SELECT id FROM dbo.tray\")")]
    [InlineData("[v w]", "EXEC sp_rename N''dbo.v w'', N''old''")]
    [InlineData("[v-w]", "EXEC sp_rename N''dbo.v-w'', N''old''")]
    [InlineData("[v w]", "EXEC sp_rename N''v w'', N''old''")]
    [InlineData("[v w]", "EXEC (\"EXEC sp_rename ''dbo.[v w]'', ''old''\")")]
    public void A_string_that_can_t_be_read_names_what_its_arguments_do(string name, string text) =>
        Assert.NotEmpty(InferProcedure.Infer(
            "dbo.look",
            ("bin.sql", $"CREATE TABLE dbo.bin (id int NOT NULL);\nGO\nCREATE VIEW dbo.{name} AS SELECT id FROM dbo.bin;"),
            ("look.sql", $"CREATE PROCEDURE dbo.look AS SELECT id FROM dbo.{name};"),
            ("z.sql", $"EXEC ('{text}; SET $(O) ON');")).Unknowns);
}
