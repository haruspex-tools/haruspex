using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources;
using Haruspex.SqlServer.Sources.Dacpacs;
using Haruspex.SqlServer.Sources.Projects;

namespace Haruspex.Tests.Sources;

/// <summary>
/// A check that a script turns off and validates again, in a project whose procedures and triggers may undo the validation without an error. What the
/// server does is observed in <c>GuaranteeObservationTests</c>, <c>A_procedure_or_a_trigger_can_undo_what_a_script_validated</c>.
/// </summary>
public class UndoneValidationTests
{
    private const string Bin = "CREATE TABLE dbo.bin (qty int NOT NULL CONSTRAINT ck_bin CHECK (qty > 0));\nGO\nCREATE TABLE dbo.tray (id int NOT NULL);\n";
    private const string N = "ALTER TABLE dbo.bin NOCHECK CONSTRAINT ALL;";
    private const string V = "ALTER TABLE dbo.bin WITH CHECK CHECK CONSTRAINT ALL;";
    private const string Load = "CREATE PROCEDURE dbo.load AS ";
    private const string Changed = "CREATE TRIGGER dbo.changed ON dbo.tray AFTER UPDATE AS ";
    private const string Altered = "CREATE TRIGGER altered ON DATABASE FOR ALTER_TABLE AS ";
    private const string Update = "UPDATE dbo.tray SET id = 2;";
    private const string Implicit = "SET IMPLICIT_TRANSACTIONS ON; SELECT qty FROM dbo.bin;";
    private const string Again = "ROLLBACK; BEGIN TRAN;";
    private const string Fails = "BEGIN TRAN; SELECT 1 / 0; COMMIT;";
    private const string Quiet = "END TRY BEGIN CATCH END CATCH;";

    /// <summary>The module is in a file read before the script's, and then in one read after it.</summary>
    private static bool[] Trusted(string script, params string[] modules)
    {
        bool Read(string file)
        {
            using var folder = new TempDirectory();
            folder.File("bin.sql", Bin);
            folder.File("m.sql", script);
            folder.File(file, string.Join("\nGO\n", modules));
            return Checked(SqlScriptFolder.Read(folder.Path).Model);
        }

        return [Read("a.sql"), Read("z.sql")];
    }

    private static bool Checked(DatabaseModel model) => model.FindTable(new ObjectName("dbo", "bin"))!.Checks[0].DisabledAt is null;

    [Theory]

    // A procedure that turns implicit transactions on leaves one open, whatever it is called through.
    [InlineData($"{N} EXEC dbo.load; {V}", Load + Implicit)]
    [InlineData($"{N} EXEC dbo.load; {V}", Load + "SET ANSI_DEFAULTS ON; SELECT qty FROM dbo.bin;")]
    [InlineData($"{N} EXEC dbo.load; BEGIN TRAN; {V} COMMIT;", Load + Implicit)]
    [InlineData($"{N}\nGO\nEXEC dbo.load;\nGO\n{V}", Load + Implicit)]
    [InlineData($"{N} IF 1 = 1 EXEC dbo.load; {V}", Load + Implicit)]
    [InlineData($"{N} EXEC dbo.outermost; {V}", "CREATE PROCEDURE dbo.outermost AS SET IMPLICIT_TRANSACTIONS ON; EXEC dbo.load;", Load + "SELECT qty FROM dbo.bin;")]
    [InlineData($"{N} EXEC dbo.go_load; {V}", Load + Implicit, "CREATE SYNONYM dbo.go_load FOR dbo.load;")]
    [InlineData($"{N} DECLARE @p sysname = N'dbo.load'; EXEC @p; {V}", Load + Implicit)]
    [InlineData($"{N} DECLARE @s nvarchar(99) = N'EXEC dbo.load'; EXEC (@s); {V}", Load + Implicit)]
    [InlineData($"{N} EXEC ('EXEC dbo.load'); {V}", Load + Implicit)]
    [InlineData($"{N} CREATE TABLE #t (n int); INSERT #t EXEC dbo.load; {V}", Load + Implicit)]
    [InlineData($"{N} EXEC dbo.load; {V}", Load + "EXEC ('SET IMPLICIT_TRANSACTIONS ON; SELECT qty FROM dbo.bin');")]
    [InlineData($"DECLARE @i int = 0; {N} again: {V} EXEC dbo.load; SET @i += 1; IF @i < 2 GOTO again;", Load + Implicit)]

    // One that begins a transaction and fails, or leaves it open, raises an error, which only a TRY keeps from the script's caller.
    [InlineData($"{N} BEGIN TRY EXEC dbo.load; {Quiet} {V}", Load + Fails)]
    [InlineData($"{N} BEGIN TRY EXEC ('EXEC dbo.load;'); {Quiet} {V}", Load + Fails)]
    [InlineData($"{N} BEGIN TRY BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH EXEC dbo.load; END CATCH {Quiet} {V}", Load + Fails)]
    [InlineData($"{N} BEGIN TRAN; {V} BEGIN TRY EXEC dbo.load; {Quiet} COMMIT;", Load + Fails)]
    [InlineData($"{N} BEGIN TRY EXEC dbo.load; {Quiet} {V}", Load + "EXEC ('BEGIN TRAN');")]
    [InlineData($"{N} BEGIN TRY EXEC dbo.load; {Quiet} {V}", Load + Update + " SELECT 1 / 0;", Changed + "BEGIN TRAN;")]
    [InlineData($"{N} BEGIN TRAN; {V} BEGIN TRY EXEC dbo.load; {Quiet} COMMIT;", Load + Update + " SELECT 1 / 0;", Changed + "BEGIN TRAN;")]

    // One that rolls back undoes what isn't committed yet.
    [InlineData($"{N} BEGIN TRAN; {V} EXEC dbo.load; COMMIT;", Load + Again)]
    [InlineData($"{N} BEGIN TRAN; SAVE TRAN s; {V} EXEC dbo.load; COMMIT;", Load + "ROLLBACK TRAN s;")]
    [InlineData($"BEGIN TRAN; {N} SAVE TRAN s; {V} EXEC dbo.load; COMMIT;", Load + "ROLLBACK TRAN s;")]
    [InlineData($"{N} BEGIN TRAN; {V} EXEC ('EXEC dbo.load;'); COMMIT;", Load + Again)]
    [InlineData($"{N}\nGO\nBEGIN TRAN; {V}\nGO\nEXEC dbo.load;\nGO\nCOMMIT;", Load + Again)]

    // A trigger raises nothing.
    [InlineData($"{N} {Update} {V}", Changed + "BEGIN TRAN;")]
    [InlineData($"{N} BEGIN TRAN; {Update} {V} COMMIT;", Changed + "BEGIN TRAN;")]
    [InlineData($"{N} BEGIN TRAN; {V} {Update} COMMIT;", Changed + "BEGIN TRAN;")]
    [InlineData($"{N} BEGIN TRAN; {V} {Update} COMMIT;", Changed + Again)]
    [InlineData($"{N} BEGIN TRAN; SAVE TRAN s; {V} {Update} COMMIT;", Changed + "ROLLBACK TRAN s;")]
    [InlineData($"{N} BEGIN TRAN; {V} MERGE dbo.tray AS t USING (SELECT 1 AS a) AS s ON t.id = s.a WHEN MATCHED THEN UPDATE SET id = 2; COMMIT;", Changed + Again)]
    [InlineData($"{N} DELETE dbo.tray; {V}", Changed + "BEGIN TRAN;")]
    [InlineData($"{N} INSERT dbo.tray VALUES (1); {V}", Changed + "BEGIN TRAN;")]
    [InlineData($"{N} BULK INSERT dbo.tray FROM '/data/tray.csv' WITH (FIRE_TRIGGERS); {V}", Changed + "BEGIN TRAN;")]
    [InlineData($"{N} {Update} {V}", Load + "BEGIN TRAN;", Changed + "EXEC dbo.load;")]
    [InlineData($"{N} BEGIN TRAN; {V} {Update} COMMIT;", Load + Again, Changed + "EXEC dbo.load;")]
    [InlineData($"{N} BEGIN TRAN; {V} EXEC dbo.load; COMMIT;", Load + Update, Changed + Again)]
    [InlineData($"{N} INSERT dbo.tray EXEC dbo.load; {V}", Load + "SELECT 1;", Changed + "BEGIN TRAN;")]
    [InlineData($"{N} UPDATE dbo.trays SET id = 2; {V}", "CREATE VIEW dbo.trays AS SELECT id FROM dbo.tray;", "CREATE TRIGGER dbo.instead ON dbo.trays INSTEAD OF UPDATE AS BEGIN TRAN;")]

    // A trigger on the database may be fired by the validation itself.
    [InlineData($"{N} {V}", Altered + "BEGIN TRAN;")]
    [InlineData($"{N} {V}", Altered + Again)]
    [InlineData($"{N} {V}", Load + Again, Altered + "EXEC dbo.load;")]
    [InlineData($"{N} {V}", Altered + "ROLLBACK; SET IMPLICIT_TRANSACTIONS ON; DECLARE @n int = (SELECT COUNT(*) FROM dbo.tray);")]
    [InlineData($"{N} BEGIN TRAN; {V} COMMIT;", Altered + "BEGIN TRAN;")]
    [InlineData($"{N} BEGIN TRAN; SAVE TRAN s; {V} COMMIT;", Altered + "ROLLBACK TRAN s;")]
    [InlineData($"{N} CREATE TABLE dbo.other (id int); {V}", "CREATE TRIGGER made ON DATABASE FOR CREATE_TABLE AS BEGIN TRAN;")]
    [InlineData($"{N} BEGIN TRAN; {V} CREATE TABLE dbo.other (id int); COMMIT;", "CREATE TRIGGER made ON DATABASE FOR CREATE_TABLE AS ROLLBACK; BEGIN TRAN;")]
    [InlineData($"{N} UPDATE STATISTICS dbo.tray; {V}", "CREATE TRIGGER counted ON DATABASE FOR UPDATE_STATISTICS AS BEGIN TRAN;")]
    [InlineData($"{N} GRANT SELECT ON dbo.tray TO public; {V}", "CREATE TRIGGER granted ON DATABASE FOR GRANT_DATABASE AS BEGIN TRAN;")]
    [InlineData($"{N} SELECT id INTO dbo.other FROM dbo.tray; {V}", "CREATE TRIGGER made ON DATABASE FOR CREATE_TABLE AS BEGIN TRAN;")]
    [InlineData($"{N} {V}", "CREATE TRIGGER altered ON ALL SERVER FOR ALTER_TABLE AS BEGIN TRAN;")]

    // One kind of trigger may fire the other.
    [InlineData($"{N} {Update} {V}", Changed + "CREATE TABLE dbo.other (id int);", "CREATE TRIGGER made ON DATABASE FOR CREATE_TABLE AS BEGIN TRAN;")]
    [InlineData($"{N} BEGIN TRAN; {V} {Update} COMMIT;", Changed + "CREATE TABLE dbo.other (id int);", "CREATE TRIGGER made ON DATABASE FOR CREATE_TABLE AS ROLLBACK; BEGIN TRAN;")]
    [InlineData($"{N} {V}", Changed + "BEGIN TRAN;", Altered + Update)]
    [InlineData($"{N} BEGIN TRAN; {V} COMMIT;", Changed + Again, Altered + Update)]
    [InlineData($"{N} {Update} {V}", Load + "CREATE TABLE dbo.other (id int);", Changed + "EXEC dbo.load;", "CREATE TRIGGER made ON DATABASE FOR CREATE_TABLE AS BEGIN TRAN;")]

    // A module counts wherever it is created.
    [InlineData($"CREATE PROCEDURE #p AS {Implicit}\nGO\n{N} EXEC #p; {V}")]
    [InlineData($"EXEC ('{Changed} BEGIN TRAN;');\nGO\n{N} {Update} {V}")]
    [InlineData($"{N} EXEC dbo.load; {V}", $"EXEC ('CREATE PROCEDURE dbo.load AS {Implicit}');")]
    [InlineData($"{N} EXEC dbo.load; {V}", "ALTER PROCEDURE dbo.load AS " + Implicit)]
    public void A_procedure_or_a_trigger_of_the_project_may_undo_a_validation(string script, params string[] modules) =>
        Assert.Equal([false, false], Trusted(script, modules));

    [Theory]

    // An ordinary load: what a procedure begins it commits or rolls back, and one that doesn't is an error of the deployment.
    [InlineData($"{N} EXEC dbo.load; {V}", Load + "BEGIN TRY BEGIN TRAN; INSERT dbo.bin VALUES (3); COMMIT; END TRY BEGIN CATCH IF @@TRANCOUNT > 0 ROLLBACK; THROW; END CATCH")]
    [InlineData($"BEGIN TRAN; {N} EXEC dbo.load; {V} COMMIT;", Load + "BEGIN TRY BEGIN TRAN; INSERT dbo.bin VALUES (3); COMMIT; END TRY BEGIN CATCH IF @@TRANCOUNT > 0 ROLLBACK; THROW; END CATCH")]
    [InlineData($"{N} INSERT dbo.bin VALUES (3); {V}", Changed + "PRINT 'changed';", Load + Fails)]
    [InlineData($"{N} BEGIN TRY EXEC dbo.load; {Quiet} {V}", Load + "INSERT dbo.bin VALUES (3);")]
    [InlineData($"{N} BEGIN TRY SELECT 1 / 0; END TRY BEGIN CATCH EXEC dbo.load; END CATCH; {V}", Load + Fails)]

    // What runs after the validation is committed, and what only turns an option off or sets another.
    [InlineData($"{N} {V} EXEC dbo.load;", Load + Implicit)]
    [InlineData($"{N} {V} BEGIN TRAN; EXEC dbo.load; COMMIT;", Load + Again)]
    [InlineData($"{N} BEGIN TRAN; {V} COMMIT; EXEC dbo.load;", Load + Again)]
    [InlineData($"{N} BEGIN TRAN; EXEC dbo.load; {V} COMMIT;", Load + Again)]
    [InlineData($"{N} EXEC dbo.load; {V}", Load + "SET IMPLICIT_TRANSACTIONS OFF; SET NOEXEC ON; SET FMTONLY ON; SET ROWCOUNT 1;")]

    // A trigger that nothing fires, whatever it would do: a write fires none on the database, a definition none on a table, and a TRUNCATE neither.
    [InlineData($"{N} {V}", Changed + Again)]
    [InlineData($"{N} TRUNCATE TABLE dbo.tray; {V}", Changed + Again)]
    [InlineData($"{N} CREATE TABLE dbo.other (id int); {V}", Changed + Again)]
    [InlineData($"{N} {Update} {V}", Changed + "INSERT dbo.log VALUES (1);")]
    [InlineData($"{N} {V}", Altered + "INSERT dbo.log VALUES (1);")]
    [InlineData($"{N} {V}", Altered + "ROLLBACK;")]

    // Another script's session is another.
    [InlineData($"{N} {V}", Load + Implicit, "EXEC dbo.load;")]
    [InlineData($"{N} {V}", "CREATE FUNCTION dbo.one() RETURNS int AS BEGIN RETURN 1; END;")]
    public void A_validation_that_no_module_can_undo_unseen_counts(string script, params string[] modules) =>
        Assert.Equal([true, true], Trusted(script, modules));

    /// <summary>
    /// The rule takes a validation outside any transaction of the script's own as committed at once, so that no <c>ROLLBACK</c> of a trigger it fires undoes it
    /// without an error. That rests on this: inside <c>TRY</c>, which keeps the error 3609 from the caller, a validation gives nothing back whatever the project holds. Whoever
    /// lets one count there has to ask then whether a trigger may roll back too.
    /// </summary>
    [Theory]
    [InlineData($"{N} BEGIN TRY {V} {Quiet}")]
    [InlineData($"{N} BEGIN TRY EXEC ('{V}'); {Quiet}")]
    [InlineData($"{N} BEGIN TRY BEGIN TRAN; {V} COMMIT; {Quiet}")]
    public void A_validation_inside_TRY_never_counts_so_a_trigger_that_only_rolls_back_undoes_none_that_does(string script)
    {
        Assert.Equal([false, false], Trusted(script, Altered + "ROLLBACK;"));
        Assert.Equal([false, false], Trusted(script));
    }

    // ---- a module whose text can't be read -------------------------------------------------------------------------------

    [Theory]
    [InlineData($"{N} EXEC dbo.load; {V}", Load + "SET IMPLICIT_TRANSACTIONS ON; SELECT 1 FROM;", false)]
    [InlineData($"{N} EXEC dbo.load; {V}", Load + "BEGIN TRAN; ROLLBACK; SELECT 1 FROM;", true)]
    [InlineData($"{N} BEGIN TRY EXEC dbo.load; {Quiet} {V}", Load + "begin tran; SELECT 1 FROM;", false)]
    [InlineData($"{N} {Update} {V}", Changed + "BEGIN TRAN; SELECT 1 FROM;", false)]
    [InlineData($"{N} {V}", Altered + "BEGIN TRAN; SELECT 1 FROM;", false)]
    [InlineData($"{N} {V}", Load + "BEGIN TRAN; SELECT 1 FROM;", true)]
    [InlineData($"{N} {Update} {V}", Changed + "PRINT 1; SELECT 1 FROM;", true)]
    [InlineData($"{N} EXEC dbo.load; {V}", Load + "SET ANSI_DEFAULTS ON; SELECT 1 FROM;", false)]
    [InlineData($"{N} BEGIN TRAN; {V} EXEC dbo.load; COMMIT;", Load + "ROLLBACK; SELECT 1 FROM;", false)]
    [InlineData($"{N} BEGIN TRAN; {V} EXEC dbo.load; COMMIT;", Load + "PRINT 1; SELECT 1 FROM;", true)]
    [InlineData($"{N} EXEC dbo.load; {V}", Load + "SET $(Option) ON; SELECT 1 FROM;", false)]
    public void A_script_that_does_not_parse_may_hold_a_module_that_does_what_its_words_say(string script, string module, bool trusted) =>
        Assert.Equal([trusted, trusted], Trusted(script, module));

    [Fact]
    public void A_trigger_that_does_not_parse_and_says_EXEC_may_run_a_procedure()
    {
        using var folder = new TempDirectory();
        folder.File("bin.sql", Bin);
        folder.File("load.sql", Load + Again);
        folder.File("m.sql", $"{N} {Update} {V}");
        folder.File("t.sql", Changed + "EXEC dbo.load; SELECT 1 FROM;");

        Assert.False(Checked(SqlScriptFolder.Read(folder.Path).Model));
    }

    [Fact]
    public void A_string_in_a_body_that_does_not_parse_does_what_its_words_say()
    {
        Assert.Equal([false, false], Trusted($"{N} EXEC dbo.load; {V}", Load + "EXEC ('SET IMPLICIT_TRANSACTIONS ON; SELECT 1 FROM');"));
        Assert.Equal([true, true], Trusted($"{N} EXEC dbo.load; {V}", Load + "EXEC ('SELECT 1 FROM');"));
    }

    [Theory]

    // At the script's own level: a module it creates, and what it does itself.
    [InlineData($"EXEC ('{Changed} BEGIN TRAN; SET ROWCOUNT $(Rows);');\nGO\n{N} {Update} {V}")]
    [InlineData($"EXEC ('{Changed} BEGIN TRAN; SELECT 1 FROM;');\nGO\n{N} {Update} {V}")]
    [InlineData($"EXEC sp_MSforeachdb '{Changed} BEGIN TRAN; SELECT 1 FROM;';\nGO\n{N} {Update} {V}")]
    [InlineData($"{N} EXEC ('BEGIN TRAN; SELECT 1 FROM;'); {V}")]
    [InlineData($"{N} EXEC ('SET IMPLICIT_TRANSACTIONS ON; SELECT 1 FROM;'); {V}")]
    [InlineData($"{N} EXEC ('SET ANSI_DEFAULTS ON; SELECT 1 FROM;'); {V}")]
    [InlineData($"{N} EXEC ('SET $(Option) ON; SELECT 1 FROM;'); {V}")]
    [InlineData($"{N} BEGIN TRAN; {V} EXEC ('ROLLBACK; SELECT 1 FROM;'); COMMIT;")]
    [InlineData($"{N} EXEC sp_MSforeachtable 'BEGIN TRAN; SET ROWCOUNT $(Rows)'; {V}")]

    // In a body, whatever runs it.
    [InlineData($"{N} {Update} {V}", Changed + "EXEC sp_MSforeachtable 'BEGIN TRAN; SET ROWCOUNT $(Rows)';")]
    [InlineData($"{N} {Update} {V}", Changed + "EXEC sp_MSforeachdb 'BEGIN TRAN; SELECT 1 FROM';")]
    [InlineData($"{N} {Update} {V}", Load + "EXEC ('CREATE TRIGGER dbo.made ON dbo.tray AFTER UPDATE AS BEGIN TRAN; SELECT 1 FROM;');")]
    public void A_string_that_does_not_parse_does_what_its_words_say_wherever_it_is_run(string script, params string[] modules) =>
        Assert.Equal([false, false], Trusted(script, modules));

    [Theory]
    [InlineData($"{N} EXEC ('SELECT 1 FROM;'); {V}")]
    [InlineData($"{N} EXEC sp_MSforeachtable 'SELECT 1 FROM ? ? ?'; {V}")]
    [InlineData($"{N} {V} EXEC ('BEGIN TRAN; SELECT 1 FROM;');")]
    public void A_string_that_does_not_parse_and_says_nothing_of_a_transaction_undoes_nothing(string script) =>
        Assert.Equal([true, true], Trusted(script));

    // ---- a package, and a deployment script ------------------------------------------------------------------------------

    private static string Module(string type, string name, string header, string body, string properties = "", bool text = true) =>
        $"""<Element Type="{type}" Name="{name}"><Property Name="BodyScript"><Value><![CDATA[ {body}]]></Value></Property>{properties}{(type == "SqlDmlTrigger" ? """<Relationship Name="Parent"><Entry><References Name="[dbo].[tray]" /></Entry></Relationship>""" : "")}{(text ? $"""<Annotation Type="SysCommentsObjectAnnotation"><Property Name="HeaderContents" Value="{header}" /></Annotation>""" : "")}</Element>""";

    private static string Procedure(string body, string properties = "", bool text = true) => Module("SqlProcedure", "[dbo].[load]", "CREATE PROCEDURE dbo.load AS", body, properties, text);

    private static string Trigger(string body, string properties = "", bool text = true) => Module("SqlDmlTrigger", "[dbo].[changed]", "CREATE TRIGGER dbo.changed ON dbo.tray AFTER UPDATE AS", body, properties, text);

    private static string OnDatabase(string body, string properties = "", bool text = true) => Module("SqlDatabaseDdlTrigger", "[altered]", "CREATE TRIGGER altered ON DATABASE FOR ALTER_TABLE AS", body, properties, text);

    private const string Encrypted = """<Property Name="IsEncrypted" Value="True" />""";

    public static TheoryData<string, string, bool> Packages => new()
    {
        { $"{N} EXEC dbo.load; {V}", Procedure(Implicit), false },
        { $"{N} EXEC dbo.load; {V}", Procedure("BEGIN TRAN; COMMIT;"), true },
        { $"{N} {Update} {V}", Trigger("BEGIN TRAN;"), false },
        { $"{N} {Update} {V}", Trigger("PRINT 1;"), true },
        { $"{N} {V}", OnDatabase("BEGIN TRAN;"), false },
        { $"{N} {V}", OnDatabase("PRINT 1;"), true },

        // Its text is there and doesn't parse.
        { $"{N} EXEC dbo.load; {V}", Procedure("SET IMPLICIT_TRANSACTIONS ON; SELECT 1 FROM;"), false },
        { $"{N} EXEC dbo.load; {V}", Procedure("SELECT 1 FROM;"), true },
        { $"{N} {Update} {V}", Trigger("BEGIN TRAN; SELECT 1 FROM;"), false },
        { $"{N} {V}", OnDatabase("BEGIN TRAN; SELECT 1 FROM;"), false },

        // An extract has no text for one that is encrypted, so it may do anything.
        { $"{N} EXEC dbo.load; {V}", Procedure("", Encrypted, text: false), false },
        { $"{N} {V}", Procedure("", Encrypted, text: false), true },
        { $"{N} {Update} {V}", Trigger("", Encrypted, text: false), false },
        { $"{N} {V}", Trigger("", Encrypted, text: false), true },
        { $"{N} {V}", OnDatabase("", Encrypted, text: false), false },
    };

    [Theory]
    [MemberData(nameof(Packages))]
    public void A_module_of_a_package_counts_as_one_of_a_folder_does(string script, string module, bool trusted)
    {
        using var folder = new TempDirectory();
        var path = Path.Combine(folder.Path, "bin.dacpac");
        TestPackage.Write(path, TestPackage.Table("dbo", "bin", "qty int")[..^"</Element>".Length] + "<AttachedAnnotation Disambiguator=\"1\" /></Element>" + TestPackage.Check("dbo", "bin", "qty > 0") + TestPackage.Table("dbo", "tray", "id int") + module);
        TestPackage.Part(path, "postdeploy.sql", script);

        Assert.Equal(trusted, Checked(DacpacReader.Read(path).Model));
    }

    [Theory]
    [InlineData($"{N} EXEC dbo.load; {V}", Load + Implicit, false)]
    [InlineData($"{N} EXEC dbo.load; {V}", Load + Fails, true)]
    [InlineData($"{N} {V}", "CREATE TABLE dbo.other (", true)]
    [InlineData($"{N} {V}", "CREATE TABLE $(name) (", false)]
    [InlineData($"{N} {V}", Altered + "BEGIN TRAN; SELECT 1 FROM;", false)]
    public void A_module_that_a_deployment_script_creates_counts(string script, string before, bool trusted)
    {
        using var folder = new TempDirectory();
        folder.File("bin.sql", Bin);
        folder.File("before.sql", before);
        folder.File("after.sql", script);
        folder.File("db.sqlproj", """<Project Sdk="Microsoft.Build.Sql/1.0.0"><ItemGroup><Build Remove="before.sql;after.sql" /><PreDeploy Include="before.sql" /><PostDeploy Include="after.sql" /></ItemGroup></Project>""");

        Assert.Equal(trusted, Checked(SqlProjectReader.Read(Path.Combine(folder.Path, "db.sqlproj")).Model));
    }
}
