using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources;
using Haruspex.SqlServer.Sources.Projects;

namespace Haruspex.Tests.Sources;

/// <summary>
/// Statements that weaken a claim where they can be missed: in dynamic SQL that a script's own batch runs, in the commands of
/// <c>sp_MSforeachtable</c>, and through a name that holds a variable. What the server does is observed in <c>GuaranteeObservationTests</c>.
/// </summary>
public class UnseenWeakeningTests
{
    private const string Bin = "CREATE TABLE dbo.bin (id int NOT NULL CONSTRAINT pk_bin PRIMARY KEY, qty int NOT NULL CONSTRAINT ck_bin CHECK (qty > 0));\nGO\n";

    private const string NoCheck = "ALTER TABLE dbo.bin NOCHECK CONSTRAINT ALL";

    private static DatabaseModel Read(params (string File, string Sql)[] files)
    {
        using var folder = new TempDirectory();
        foreach (var (file, sql) in files)
            folder.File(file, sql);
        return SqlScriptFolder.Read(folder.Path).Model;
    }

    private static readonly ObjectName Name = new("dbo", "bin");

    private static (bool Check, bool Key, bool Definition) Trusted(DatabaseModel model) =>
        (model.FindTable(Name)!.Checks[0].DisabledAt is null, model.FindTable(Name)!.UniqueKeys[0].DisabledAt is null, model.FindTableRedefinition(Name) is null);

    [Theory]
    [InlineData("EXEC ('ALTER TABLE dbo.bin NOCHECK CONSTRAINT ALL');", false, true, true)]
    [InlineData("EXEC sp_executesql N'ALTER TABLE dbo.bin NOCHECK CONSTRAINT ck_bin';", false, true, true)]
    [InlineData("EXEC sys.sp_executesql @stmt = N'ALTER TABLE dbo.bin NOCHECK CONSTRAINT ck_bin';", false, true, true)]
    [InlineData("IF 1 = 1 EXEC ('ALTER TABLE dbo.bin NOCHECK CONSTRAINT ALL');", false, true, true)]
    [InlineData("EXEC ('EXEC (''ALTER TABLE dbo.bin NOCHECK CONSTRAINT ALL'')');", false, true, true)]
    [InlineData("EXEC ('BULK INSERT dbo.bin FROM ''/data/bin.csv''');", false, true, true)]
    [InlineData("EXEC ('ALTER INDEX pk_bin ON dbo.bin DISABLE');", true, false, true)]
    [InlineData("EXEC ('ALTER TABLE dbo.bin DROP CONSTRAINT pk_bin');", true, false, false)]
    [InlineData("EXEC ('ALTER TABLE dbo.bin ALTER COLUMN qty int NULL');", true, true, false)]
    [InlineData("EXEC ('DROP TABLE dbo.bin');", true, true, false)]
    [InlineData("EXEC ('CREATE PROCEDURE dbo.load AS ALTER TABLE dbo.bin NOCHECK CONSTRAINT ALL');", false, true, true)]

    // The server takes the first argument for the text, whatever name it is given.
    [InlineData("EXEC sp_executesql @statement = N'ALTER TABLE dbo.bin NOCHECK CONSTRAINT ALL';", false, true, true)]
    [InlineData("EXEC sp_executesql @params = N'ALTER TABLE dbo.bin NOCHECK CONSTRAINT ALL', @stmt = N'@p int', @p = 1;", false, true, true)]

    // The text in quotation marks or brackets, which the parser gives as a name; and the rows of what runs taken by an INSERT.
    [InlineData("EXEC sp_executesql \"ALTER TABLE dbo.bin NOCHECK CONSTRAINT ALL\";", false, true, true)]
    [InlineData("EXEC sp_executesql [ALTER TABLE dbo.bin NOCHECK CONSTRAINT ALL];", false, true, true)]
    [InlineData("CREATE TABLE #t (n int); INSERT #t EXEC ('ALTER TABLE dbo.bin NOCHECK CONSTRAINT ALL; SELECT 1');", false, true, true)]
    [InlineData("CREATE TABLE #t (n int); INSERT #t EXEC sp_executesql N'ALTER TABLE dbo.bin DROP CONSTRAINT pk_bin; SELECT 1';", true, false, false)]
    [InlineData("EXEC ('ALTER TABLE stock..bin NOCHECK CONSTRAINT ALL');", false, true, true)]
    [InlineData("EXEC ('ALTER INDEX pk_bin ON stock..bin DISABLE');", true, false, true)]

    // Nothing that weakens a table.
    [InlineData("EXEC ('UPDATE STATISTICS dbo.bin');", true, true, true)]
    [InlineData("EXEC ('ALTER TABLE dbo.bin NOCHECK CONSTRAINT ALL') AT far;", true, true, true)]
    [InlineData("CREATE TABLE #t (n int); INSERT #t EXEC ('ALTER TABLE dbo.bin NOCHECK CONSTRAINT ALL; SELECT 1') AT far;", true, true, true)]
    [InlineData("EXEC ('ALTER TABLE dbo.other NOCHECK CONSTRAINT ALL');", true, true, true)]
    public void Dynamic_sql_a_script_s_own_batch_runs_weakens_what_the_same_statement_does(string script, bool check, bool key, bool definition) =>
        Assert.Equal((check, key, definition), Trusted(Read(("bin.sql", Bin + script))));

    [Theory]

    // Nothing that a string runs restores one: it may return first, or be in another database.
    [InlineData("EXEC ('ALTER TABLE dbo.bin WITH CHECK CHECK CONSTRAINT ALL');", false)]
    [InlineData("EXEC ('RETURN; ALTER TABLE dbo.bin WITH CHECK CHECK CONSTRAINT ALL');", false)]
    [InlineData("EXEC ('USE stock; ALTER TABLE dbo.bin WITH CHECK CHECK CONSTRAINT ALL');", false)]
    [InlineData("EXEC stock.sys.sp_executesql N'ALTER TABLE dbo.bin WITH CHECK CHECK CONSTRAINT ALL';", false)]
    [InlineData("ALTER TABLE dbo.bin WITH CHECK CHECK CONSTRAINT ALL;", true)]
    [InlineData("IF 1 = 1 EXEC ('ALTER TABLE dbo.bin WITH CHECK CHECK CONSTRAINT ALL');", false)]
    [InlineData("EXEC ('IF 1 = 1 ALTER TABLE dbo.bin WITH CHECK CHECK CONSTRAINT ALL');", false)]
    [InlineData("EXEC ('EXEC (''ALTER TABLE dbo.bin WITH CHECK CHECK CONSTRAINT ALL'')');", false)]
    [InlineData("EXEC sp_MSforeachtable 'ALTER TABLE ? WITH CHECK CHECK CONSTRAINT ALL';", false)]
    [InlineData("EXEC sp_MSforeachtable 'EXEC (''ALTER TABLE dbo.bin WITH CHECK CHECK CONSTRAINT ALL'')';", false)]
    public void A_check_is_trusted_again_only_by_a_batch_s_own_statement(string script, bool trusted)
    {
        Assert.Equal(trusted, Trusted(Read(("bin.sql", $"{Bin}{NoCheck};\nGO\n{script}"))).Check);
        Assert.Equal(trusted, Trusted(Read(("bin.sql", $"{Bin}EXEC ('{NoCheck}');\nGO\n{script}"))).Check);
        Assert.Equal(trusted, Trusted(Read(("bin.sql", $"{Bin}EXEC sp_MSforeachtable 'ALTER TABLE ? NOCHECK CONSTRAINT ALL';\nGO\n{script}"))).Check);
    }

    private const string Check = "ALTER TABLE dbo.bin WITH CHECK CHECK CONSTRAINT ALL";

    [Theory]

    // What may stop it, or have it run in another database.
    [InlineData($"{NoCheck};\nGO\nIF 1 = 1 RETURN; {Check};", false)]
    [InlineData($"{NoCheck}; IF 1 = 1 RETURN; {Check};", false)]
    [InlineData($"{NoCheck};\nGO\nIF 1 = 1 GOTO past; {Check}; past: PRINT 1;", false)]
    [InlineData($"{NoCheck};\nGO\nIF 1 = 1 THROW 50000, 'no', 1; {Check};", false)]
    [InlineData($"{NoCheck};\nGO\nUSE stock;\nGO\n{Check};", false)]
    [InlineData($"{NoCheck};\nGO\nIF @@ERROR <> 0 SET NOEXEC ON;\nGO\n{Check};", false)]
    [InlineData($"{NoCheck};\nGO\nALTER TABLE stock.dbo.bin WITH CHECK CHECK CONSTRAINT ALL;", false)]
    [InlineData($"{NoCheck};\nGO\nBEGIN TRAN; {Check}; ROLLBACK;", false)]
    [InlineData("EXEC ('USE stock; ALTER TABLE dbo.bin NOCHECK CONSTRAINT ALL');\nGO\nALTER TABLE dbo.bin WITH CHECK CHECK CONSTRAINT ALL;", false)]
    [InlineData($"{NoCheck};\nGO\nSET FMTONLY ON;\nGO\n{Check};", false)]
    [InlineData($"{NoCheck};\nGO\nSET SHOWPLAN_ALL ON;\nGO\n{Check};", false)]
    [InlineData($"{NoCheck};\nGO\nSET SHOWPLAN_TEXT ON;\nGO\n{Check};", false)]
    [InlineData($"{NoCheck};\nGO\nSET SHOWPLAN_XML ON;\nGO\n{Check};", false)]
    [InlineData($"{NoCheck};\nGO\nSET NOCOUNT, NOEXEC ON;\nGO\n{Check};", false)]
    [InlineData($"EXEC stock.sys.sp_executesql N'{NoCheck}';\nGO\n{Check};", false)]
    [InlineData($"EXEC stock.sys.sp_MSforeachtable 'ALTER TABLE ? NOCHECK CONSTRAINT ALL';\nGO\n{Check};", false)]

    // A transaction that began after the NOCHECK and that nothing certainly commits: closing the connection undoes it.
    [InlineData($"{NoCheck};\nGO\nBEGIN TRAN; {Check};", false)]
    [InlineData($"{NoCheck};\nGO\nBEGIN TRAN; {Check}; IF @@ERROR = 0 COMMIT;", false)]
    [InlineData($"{NoCheck};\nGO\nBEGIN TRAN; {Check}; IF 1 = 1 RETURN; COMMIT;", false)]
    [InlineData($"{NoCheck};\nGO\nBEGIN TRAN; BEGIN TRAN; {Check}; COMMIT;", false)]
    [InlineData($"{NoCheck};\nGO\nBEGIN TRAN; BEGIN TRAN; {Check}; IF 1 = 1 RETURN; COMMIT;\nGO\nCOMMIT;", false)]
    [InlineData($"BEGIN TRAN; {NoCheck}; COMMIT; BEGIN TRAN; {Check};", false)]
    [InlineData($"BEGIN TRAN; {NoCheck}; IF 1 = 1 COMMIT; BEGIN TRAN; {Check};", false)]
    [InlineData($"SET IMPLICIT_TRANSACTIONS ON; {NoCheck}; COMMIT; SELECT 1 FROM dbo.bin; {Check};", false)]
    [InlineData($"SET ANSI_DEFAULTS ON; {NoCheck}; COMMIT; SELECT 1 FROM dbo.bin; {Check};", false)]
    [InlineData($"BEGIN TRAN; {NoCheck}; INSERT dbo.bin VALUES (1, 1); {Check}; COMMIT;", true)]
    [InlineData($"BEGIN TRAN; {NoCheck}; INSERT dbo.bin VALUES (1, 1); {Check};", true)]
    [InlineData($"{NoCheck};\nGO\nBEGIN TRAN; {Check};\nGO\nCOMMIT;", true)]
    [InlineData($"{NoCheck};\nGO\nBEGIN TRAN; BEGIN TRAN; {Check}; COMMIT; COMMIT;", true)]
    [InlineData($"BEGIN TRAN; {NoCheck}; COMMIT; {Check};", true)]
    [InlineData($"{NoCheck};\nGO\nBEGIN TRAN; {Check}; IF 1 = 1 RETURN;\nGO\nCOMMIT;", true)]
    [InlineData($"IF 1 = 2 RETURN; {NoCheck}; BEGIN TRAN; {Check}; COMMIT;", true)]
    [InlineData($"{NoCheck};\nGO\nSET NOCOUNT, XACT_ABORT ON; SET ANSI_NULLS ON;\nGO\n{Check};", true)]
    [InlineData($"EXEC sys.sp_executesql N'{NoCheck}';\nGO\n{Check};", true)]
    [InlineData($"SET IMPLICIT_TRANSACTIONS ON; {NoCheck}; COMMIT; BEGIN TRAN; {Check}; COMMIT;", false)]
    [InlineData($"{NoCheck};\nGO\nBEGIN TRAN; {Check};\nGO\nSET NOEXEC ON;\nGO\nCOMMIT;", false)]
    [InlineData($"{NoCheck}; IF 1 = 1 RETURN; BEGIN TRAN; {Check}; COMMIT;", false)]
    [InlineData($"BULK INSERT stock.dbo.bin FROM '/data/bin.csv';\nGO\n{Check};", false)]
    [InlineData($"BEGIN TRAN; {NoCheck}; ROLLBACK; {Check};", true)]
    [InlineData($"BEGIN TRAN; {NoCheck}; IF 1 = 1 COMMIT; {Check};", true)]
    [InlineData($"SET IMPLICIT_TRANSACTIONS OFF; {NoCheck}; {Check};", true)]
    [InlineData($"{NoCheck};\nGO\n{Check};\nGO\nCREATE PROCEDURE dbo.undo AS ROLLBACK;", true)]

    // What is repeated runs after what is written after it too.
    [InlineData($"{NoCheck};\nGO\nDECLARE @i int = 0; WHILE @i < 2 BEGIN BEGIN TRAN; SET @i += 1; END; {Check}; COMMIT;", false)]
    [InlineData($"DECLARE @i int = 0; WHILE @i < 2 BEGIN IF @i = 1 BEGIN TRAN; IF @i = 0 {NoCheck}; SET @i += 1; END; {Check};", false)]
    [InlineData($"DECLARE @i int = 0; WHILE @i < 2 BEGIN IF @i = 1 RETURN; {NoCheck}; SET @i += 1; END; {Check};", false)]
    [InlineData($"DECLARE @i int = 0; WHILE @i < 2 BEGIN IF @i = 1 USE stock; IF @i = 0 {NoCheck}; SET @i += 1; END;\nGO\n{Check};", false)]
    [InlineData($"DECLARE @i int = 0; again: IF @i = 1 BEGIN USE stock; GOTO done; END; {NoCheck}; SET @i = 1; GOTO Again; done:\nGO\n{Check};", false)]
    [InlineData($"DECLARE @i int = 0; again: BEGIN TRAN; SET @i += 1; IF @i < 2 GOTO again;\nGO\n{NoCheck};\nGO\nBEGIN TRAN; {Check}; COMMIT;", false)]
    [InlineData($"DECLARE @i int = 0; {NoCheck}; WHILE @i < 2 BEGIN INSERT dbo.bin VALUES (1, 1); SET @i += 1; IF @i = 9 BREAK; END; {Check};", true)]
    [InlineData($"DECLARE @i int = 0; WHILE @i < 2 BEGIN IF @i = 1 RETURN; SET @i += 1; END;\nGO\n{NoCheck}; {Check};", true)]
    [InlineData($"DECLARE @i int = 0; WHILE @i < 2 BEGIN IF @i = 1 RETURN; SET @i += 1; END; {NoCheck}; {Check};", true)]
    [InlineData($"{NoCheck};\nGO\nDECLARE @i int = 0; WHILE @i < 2 BEGIN IF @@TRANCOUNT > 0 ROLLBACK; SET @i += 1; END; {Check};", true)]
    [InlineData($"IF 1 = 2 GOTO done; USE stock; done:\nGO\n{NoCheck}; {Check};", true)]

    // So does a SET that makes the next pass's validation the start of a transaction, written after it.
    [InlineData($"DECLARE @i int = 0; again: {NoCheck}; IF @@TRANCOUNT > 0 COMMIT; {Check}; SET IMPLICIT_TRANSACTIONS ON; SET @i += 1; IF @i < 2 GOTO again;", false)]
    [InlineData($"DECLARE @i int = 0; again: {NoCheck}; IF @@TRANCOUNT > 0 COMMIT; {Check}; SET ANSI_DEFAULTS ON; SET @i += 1; IF @i < 2 GOTO again;", false)]
    [InlineData($"DECLARE @i int = 0; again: IF @i = 1 SET NOEXEC ON; {NoCheck}; SET @i += 1; IF @i < 2 GOTO again;\nGO\n{Check};", false)]
    [InlineData($"DECLARE @i int = 0; again: {NoCheck}; {Check}; SET @i += 1; IF @i < 2 GOTO again;", true)]
    [InlineData($"DECLARE @i int = 0; again: {NoCheck}; {Check}; SET IMPLICIT_TRANSACTIONS OFF; SET @i += 1; IF @i < 2 GOTO again;", true)]
    [InlineData($"{NoCheck}; {Check}; SET IMPLICIT_TRANSACTIONS ON;", true)]

    // Only what is between a label and a jump back to that label is repeated, and a body's labels are its own.
    [InlineData($"DECLARE @i int = 0; first: USE stock; again: SET @i += 1; IF @i < 2 GOTO again;\nGO\n{NoCheck}; {Check};", true)]
    [InlineData($"IF 1 = 2 GOTO done; done: USE stock;\nGO\nCREATE PROCEDURE dbo.load AS IF 1 = 2 GOTO done; done: RETURN;\nGO\n{NoCheck}; {Check};", true)]

    // A transaction that a string leaves open, or rolls back, is the script's own.
    [InlineData($"{NoCheck}; EXEC ('BEGIN TRAN'); {Check};", false)]
    [InlineData($"{NoCheck}; BEGIN TRAN; {Check}; EXEC ('ROLLBACK; BEGIN TRAN'); COMMIT;", false)]
    [InlineData($"{NoCheck}; EXEC ('EXEC (''BEGIN TRAN'')'); {Check};", false)]
    [InlineData($"{NoCheck}; EXEC ('SET IMPLICIT_TRANSACTIONS ON; SELECT qty FROM dbo.bin'); {Check};", false)]
    [InlineData($"{NoCheck}; BEGIN TRAN; {Check}; EXEC ('ROLLBACK'); COMMIT;", false)]
    [InlineData($"{NoCheck}; BEGIN TRAN; {Check}; EXEC ('EXEC (''ROLLBACK'')'); COMMIT;", false)]
    [InlineData($"{NoCheck}; EXEC ('BEGIN TRAN; INSERT dbo.bin VALUES (1, 1); COMMIT'); {Check};", true)]
    [InlineData($"{NoCheck};\nGO\nCREATE PROCEDURE dbo.load AS EXEC ('BEGIN TRAN');\nGO\n{Check};", true)]
    [InlineData($"{NoCheck}; {Check};\nGO\nCREATE PROCEDURE dbo.load AS EXEC ('ROLLBACK');", true)]

    // What stops both or neither, or another batch than its own.
    [InlineData($"{NoCheck};\nGO\n{Check};", true)]
    [InlineData($"USE stock;\nGO\n{NoCheck};\nGO\n{Check};", true)]
    [InlineData($"IF 1 = 1 RETURN; {NoCheck}; {Check};", true)]
    [InlineData($"{NoCheck}; IF 1 = 1 RETURN;\nGO\n{Check};", true)]
    [InlineData($"{NoCheck};\nGO\nCREATE PROCEDURE dbo.load AS RETURN;\nGO\n{Check};", true)]
    [InlineData($"{NoCheck}; {Check}; IF 1 = 1 RETURN; PRINT 1;", true)]
    [InlineData("ALTER TABLE stock.dbo.bin NOCHECK CONSTRAINT ALL; ALTER TABLE stock.dbo.bin WITH CHECK CHECK CONSTRAINT ALL;", true)]
    public void A_script_s_own_statement_validates_a_check_only_where_it_certainly_runs_on_that_table(string script, bool trusted) =>
        Assert.Equal(trusted, Trusted(Read(("bin.sql", Bin + script))).Check);

    [Fact]
    public void A_rollback_in_one_script_undoes_nothing_another_validated() =>
        Assert.True(Trusted(Read(("bin.sql", $"{Bin}{NoCheck};\nGO\n{Check};"), ("later.sql", "BEGIN TRAN; ROLLBACK;"))).Check);

    [Fact]
    public void A_body_or_a_deployment_script_restores_no_check_by_dynamic_sql()
    {
        const string fix = "EXEC ('ALTER TABLE dbo.bin NOCHECK CONSTRAINT ALL'); IF @again = 1 EXEC ('ALTER TABLE dbo.bin WITH CHECK CHECK CONSTRAINT ALL');";

        Assert.False(Trusted(Read(("bin.sql", $"{Bin}CREATE PROCEDURE dbo.load @again bit AS BEGIN {fix} END"))).Check);
        Assert.False(Trusted(Project($"DECLARE @again bit = 0; {fix}")).Check);
        Assert.False(Trusted(Project($"{NoCheck}; EXEC ('ALTER TABLE dbo.bin WITH CHECK CHECK CONSTRAINT ALL');")).Check);
        Assert.True(Trusted(Project($"EXEC ('{NoCheck}'); ALTER TABLE dbo.bin WITH CHECK CHECK CONSTRAINT ALL;")).Check);
    }

    /// <summary>The model of a project with the table and a post-deployment script.</summary>
    private static DatabaseModel Project(string deployed)
    {
        using var folder = new TempDirectory();
        folder.File("bin.sql", Bin);
        folder.File("after.sql", deployed);
        folder.File("db.sqlproj", """<Project Sdk="Microsoft.Build.Sql/1.0.0"><ItemGroup><Build Remove="after.sql" /><PostDeploy Include="after.sql" /></ItemGroup></Project>""");
        return SqlProjectReader.Read(Path.Combine(folder.Path, "db.sqlproj")).Model;
    }

    [Theory]
    [InlineData("EXEC sp_MSforeachtable 'ALTER TABLE ? NOCHECK CONSTRAINT ALL';", false, true, true)]
    [InlineData("EXEC sys.sp_msforeachtable @command1 = N'ALTER TABLE ? NOCHECK CONSTRAINT ALL';", false, true, true)]
    [InlineData("EXEC sp_MSforeachtable 'PRINT ''?''', '#', 'ALTER TABLE # NOCHECK CONSTRAINT ALL';", false, true, true)]
    [InlineData("EXEC sp_MSforeachtable @command1 = 'PRINT 1', @command3 = 'ALTER TABLE ? NOCHECK CONSTRAINT ALL';", false, true, true)]
    [InlineData("EXEC sp_MSforeachtable @command1 = 'PRINT 1', @precommand = 'ALTER TABLE dbo.bin NOCHECK CONSTRAINT ALL';", false, true, true)]
    [InlineData("EXEC sp_MSforeachtable @command1 = 'PRINT 1', @postcommand = 'ALTER TABLE dbo.bin NOCHECK CONSTRAINT ALL';", false, true, true)]
    [InlineData("EXEC sp_MSforeachtable 'ALTER INDEX ALL ON ? DISABLE';", true, false, true)]
    [InlineData("EXEC sp_MSforeachtable 'DROP TABLE ?';", true, true, false)]
    [InlineData("EXEC sp_MSforeachdb 'USE [?]; ALTER TABLE dbo.bin NOCHECK CONSTRAINT ALL';", false, true, true)]
    [InlineData("EXEC sp_MSforeachdb 'ALTER TABLE [?].dbo.bin NOCHECK CONSTRAINT ALL';", false, true, true)]
    [InlineData("EXEC sp_MSforeachdb 'ALTER TABLE ?..bin NOCHECK CONSTRAINT ALL';", false, true, true)]
    [InlineData("EXEC sp_MSforeachtable \"ALTER TABLE ? NOCHECK CONSTRAINT all\";", false, true, true)]
    [InlineData("EXEC sp_MSforeachtable @command1 = [ALTER TABLE ? NOCHECK CONSTRAINT all];", false, true, true)]
    [InlineData("EXEC sp_MSforeachdb \"USE [?]; ALTER TABLE dbo.bin NOCHECK CONSTRAINT ALL\";", false, true, true)]
    [InlineData("EXEC sp_MSforeachtable 'ALTER TABLE # NOCHECK CONSTRAINT ALL', @replacechar = \"#\";", false, true, true)]
    [InlineData("EXEC sp_MSforeachtable 'ALTER TABLE ? NOCHECK CONSTRAINT ALL', DEFAULT;", false, true, true)]
    [InlineData("DECLARE @c nchar(1) = N'#'; EXEC sp_MSforeachtable 'PRINT ''#''', @c, @precommand = 'ALTER TABLE dbo.bin NOCHECK CONSTRAINT ALL';", false, true, true)]
    [InlineData("CREATE TABLE #t (n int); INSERT #t EXEC sp_MSforeachtable 'ALTER TABLE ? NOCHECK CONSTRAINT ALL; SELECT 1';", false, true, true)]

    // Maintenance, a condition that isn't a command, a command that isn't a literal, and another replacement character.
    [InlineData("EXEC sp_MSforeachtable 'UPDATE STATISTICS ?';", true, true, true)]
    [InlineData("EXEC sp_MSforeachtable 'ALTER INDEX ALL ON ? REBUILD';", true, true, true)]
    [InlineData("EXEC sp_MSforeachtable 'ALTER TABLE ? DISABLE TRIGGER ALL';", true, true, true)]
    [InlineData("EXEC sp_MSforeachtable @command1 = 'PRINT 1', @whereand = 'ALTER TABLE dbo.bin NOCHECK CONSTRAINT ALL';", true, true, true)]
    [InlineData("DECLARE @c nvarchar(99) = N'ALTER TABLE ? NOCHECK CONSTRAINT ALL'; EXEC sp_MSforeachtable @c;", true, true, true)]
    [InlineData("EXEC sp_MSforeachtable 'ALTER TABLE ? NOCHECK CONSTRAINT ALL', '#';", true, true, true)]
    public void The_commands_run_for_each_table_weaken_every_table(string script, bool check, bool key, bool definition)
    {
        Assert.Equal((check, key, definition), Trusted(Read(("bin.sql", Bin), ("load.sql", script))));
        Assert.Equal((check, key, definition), Trusted(Read(("bin.sql", $"{Bin}CREATE PROCEDURE dbo.load AS BEGIN {script} END"))));
        Assert.Equal((check, key, definition), Trusted(Project(script)));
    }

    [Fact]
    public void A_table_a_script_creates_after_it_drops_every_table_stands()
    {
        const string drop = "EXEC sp_MSforeachtable 'DROP TABLE ?';\nGO\n";

        Assert.True(Trusted(Read(("bin.sql", drop + Bin))).Definition);
        Assert.True(Trusted(Read(("bin.sql", "IF OBJECT_ID('dbo.bin') IS NOT NULL EXEC ('DROP TABLE dbo.bin');\nGO\n" + Bin))).Definition);
        Assert.False(Trusted(Read(("bin.sql", Bin), ("drop.sql", drop))).Definition);
        Assert.False(Trusted(Read(("bin.sql", "CREATE PROCEDURE dbo.clear AS EXEC ('DROP TABLE dbo.bin');\nGO\n" + Bin))).Definition);

        // Through a variable too, but a body may run after the table is made.
        Assert.True(Trusted(Read(("bin.sql", "DROP TABLE dbo.[$(Table)];\nGO\n" + Bin))).Definition);
        Assert.False(Trusted(Read(("bin.sql", "CREATE PROCEDURE dbo.clear AS DROP TABLE dbo.[$(Table)];\nGO\n" + Bin))).Definition);
    }

    [Fact]
    public void A_stub_that_a_script_creates_by_dynamic_sql_and_then_alters_stays_its_definition()
    {
        var model = Read(("p.sql", "IF OBJECT_ID('dbo.p') IS NULL EXEC ('CREATE PROCEDURE dbo.p AS RETURN');\nGO\nALTER PROCEDURE dbo.p AS SELECT 1 AS a;"));

        Assert.Null(model.FindProcedure(new ObjectName("dbo", "p"))!.Redefinition);
    }

    [Theory]
    [InlineData("ALTER TABLE [$(Schema)].bin NOCHECK CONSTRAINT ALL;", false, true, true)]
    [InlineData("ALTER TABLE dbo.[$(Table)] NOCHECK CONSTRAINT ALL;", false, true, true)]
    [InlineData("ALTER TABLE [$(Schema)].[$(Table)] NOCHECK CONSTRAINT ALL;", false, true, true)]
    [InlineData("ALTER TABLE dbo.[b$(Rest)] NOCHECK CONSTRAINT ALL;", false, true, true)]
    [InlineData("ALTER TABLE dbo.bin NOCHECK CONSTRAINT [$(Check)];", false, true, true)]
    [InlineData("BULK INSERT [$(Schema)].bin FROM '/data/bin.csv';", false, true, true)]
    [InlineData("ALTER INDEX pk_bin ON [$(Schema)].bin DISABLE;", true, false, true)]
    [InlineData("ALTER INDEX [$(Key)] ON dbo.bin DISABLE;", true, false, true)]
    [InlineData("ALTER TABLE [$(Schema)].bin ALTER COLUMN qty int NULL;", true, true, false)]
    [InlineData("IF 1 = 1 CREATE TABLE [$(Schema)].bin (id int);", true, true, false)]
    [InlineData("DROP TABLE [$(Schema)].[$(Table)];", true, true, false)]

    // What is written of the name says it is another table, constraint or key.
    [InlineData("ALTER TABLE [$(Schema)].other NOCHECK CONSTRAINT ALL;", true, true, true)]
    [InlineData("ALTER TABLE far.[$(Table)] NOCHECK CONSTRAINT ALL;", true, true, true)]
    [InlineData("ALTER TABLE dbo.[$(Prefix)_x] NOCHECK CONSTRAINT ALL;", true, true, true)]
    [InlineData("ALTER TABLE dbo.bin NOCHECK CONSTRAINT [uq_$(Check)];", true, true, true)]
    [InlineData("ALTER TABLE [$(Schema)].other ALTER COLUMN qty int NULL;", true, true, true)]
    [InlineData("ALTER TABLE [$(Schema)].bin REBUILD;", true, true, true)]

    // The script sets it, so it is known.
    [InlineData(":setvar Schema far\nALTER TABLE [$(Schema)].bin NOCHECK CONSTRAINT ALL;", true, true, true)]
    [InlineData(":setvar Schema dbo\nALTER TABLE [$(Schema)].bin NOCHECK CONSTRAINT ALL;", false, true, true)]
    public void A_name_through_a_variable_nothing_sets_may_be_any_table_the_rest_of_it_allows(string script, bool check, bool key, bool definition) =>
        Assert.Equal((check, key, definition), Trusted(Read(("bin.sql", Bin), ("load.sql", script))));

    [Theory]
    [InlineData("EXEC ('ALTER TABLE $(Schema).bin NOCHECK CONSTRAINT ALL');", false)]
    [InlineData("EXEC ('ALTER TABLE [$(Schema)].bin NOCHECK CONSTRAINT ALL');", false)]
    [InlineData("EXEC ('ALTER TABLE dbo.b$(Rest) NOCHECK CONSTRAINT ALL');", false)]
    [InlineData("EXEC ('ALTER TABLE $(Database).dbo.bin NOCHECK CONSTRAINT ALL; PRINT ''$(Rest)''');", false)]
    [InlineData("EXEC sp_MSforeachtable 'PRINT ''$(Rest)''; ALTER TABLE ? NOCHECK CONSTRAINT $(Check)';", false)]
    [InlineData("EXEC ('/* it''s $(Rest) */ ALTER TABLE [dbo].$(Table) NOCHECK CONSTRAINT [ck $(Rest) x], ck_bin -- $(Rest)');", false)]
    [InlineData("EXEC ('ALTER TABLE $(Schema).other NOCHECK CONSTRAINT ALL');", true)]
    [InlineData("EXEC ('ALTER TABLE dbo.$(Prefix)_x NOCHECK CONSTRAINT ALL');", true)]
    public void Dynamic_sql_with_a_variable_outside_brackets_is_read(string script, bool trusted)
    {
        // A script's own statement with one doesn't parse, and says so (HAR1001). A literal's text would be passed over without a word.
        Assert.Equal(trusted, Trusted(Read(("bin.sql", Bin), ("load.sql", script))).Check);
        Assert.Equal(trusted, Trusted(Read(("bin.sql", $"{Bin}CREATE PROCEDURE dbo.load AS {script}"))).Check);
    }

    [Fact]
    public void A_check_validated_through_a_variable_is_not_trusted_again()
    {
        Assert.False(Trusted(Read(("bin.sql", $"{Bin}{NoCheck};\nGO\nALTER TABLE [$(Schema)].bin WITH CHECK CHECK CONSTRAINT ALL;"))).Check);
        Assert.True(Trusted(Read(("bin.sql", $"{Bin}ALTER TABLE [$(Schema)].bin NOCHECK CONSTRAINT ALL;\nGO\nALTER TABLE dbo.bin WITH CHECK CHECK CONSTRAINT ALL;"))).Check);
    }

    [Fact]
    public void A_table_defined_through_a_variable_may_be_the_one_a_statement_names()
    {
        const string defined = "CREATE TABLE [$(Schema)].bin (id int NOT NULL PRIMARY KEY, qty int NOT NULL CHECK (qty > 0));\nGO\n";
        static Table Defined(string script, out Redefinition? changed)
        {
            var model = Read(("bin.sql", defined), ("load.sql", script));
            changed = model.FindTableRedefinition(new ObjectName("$(Schema)", "bin"));
            return model.FindTable(new ObjectName("$(Schema)", "bin"))!;
        }

        Assert.NotNull(Defined(NoCheck, out _).Checks[0].DisabledAt);
        Assert.Null(Defined("ALTER TABLE dbo.other NOCHECK CONSTRAINT ALL", out _).Checks[0].DisabledAt);

        // Both through a variable, whose values the deployment may make the same.
        Assert.NotNull(Defined("ALTER TABLE [$(Owner)].bin NOCHECK CONSTRAINT ALL", out _).Checks[0].DisabledAt);
        Assert.Null(Defined("ALTER TABLE [$(Owner)].other NOCHECK CONSTRAINT ALL", out _).Checks[0].DisabledAt);
        Defined("ALTER TABLE dbo.bin ALTER COLUMN qty int NULL", out var altered);
        Defined("ALTER TABLE dbo.other ALTER COLUMN qty int NULL", out var other);
        Assert.NotNull(altered);
        Assert.Null(other);
    }

    [Theory]
    [InlineData("dbo.bin", true)]
    [InlineData("dbo.[$(Table)]", true)]
    [InlineData("[$(Schema)].bin", true)]
    [InlineData("[$(Schema)].other", false)]
    public void A_period_dropped_through_a_variable_may_show_a_hidden_column(string table, bool changed)
    {
        const string versioned = "CREATE TABLE dbo.bin (id int NOT NULL PRIMARY KEY, since datetime2 GENERATED ALWAYS AS ROW START HIDDEN NOT NULL, until datetime2 GENERATED ALWAYS AS ROW END HIDDEN NOT NULL, PERIOD FOR SYSTEM_TIME (since, until));\nGO\n";

        Assert.Equal(changed, Read(("bin.sql", versioned), ("drop.sql", $"ALTER TABLE {table} DROP PERIOD FOR SYSTEM_TIME;")).FindTableRedefinition(Name) is not null);
    }

    [Fact]
    public void A_mask_added_through_a_variable_masks_and_one_dropped_through_one_stays()
    {
        const string masked = "CREATE TABLE dbo.bin (id int NOT NULL, tag varchar(9) MASKED WITH (FUNCTION = 'default()') NOT NULL);\nGO\n";
        static string?[] Masks(string sql) => [.. Read(("bin.sql", sql)).FindTable(Name)!.Columns.Select(c => c.Mask)];

        Assert.Equal([null, "default()"], Masks(masked));
        Assert.Equal(["default()", "default()"], Masks(masked + "ALTER TABLE [$(Schema)].bin ALTER COLUMN id ADD MASKED WITH (FUNCTION = 'default()');"));
        Assert.Equal([null, null], Masks(masked + "ALTER TABLE dbo.bin ALTER COLUMN tag DROP MASKED;"));
        Assert.Equal([null, "default()"], Masks(masked + "ALTER TABLE [$(Schema)].bin ALTER COLUMN tag DROP MASKED;"));
        Assert.Equal([null, "default()"], Masks(masked + "ALTER TABLE dbo.bin ALTER COLUMN [$(Column)] DROP MASKED;"));
    }
}
