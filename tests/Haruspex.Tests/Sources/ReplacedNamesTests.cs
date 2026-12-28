using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources;

namespace Haruspex.Tests.Sources;

/// <summary>
/// An object that a folder's script changes by a string it runs, or whose name it gives to an object of another kind
/// (<c>docs/decisions/0217-what-the-project-s-code-does-counts-wherever-it-is-written.md</c>), and the scripts that leave it as it is defined.
/// </summary>
public class ReplacedNamesTests
{
    private const string Setup = """
        CREATE TABLE dbo.bin (id int NOT NULL);
        GO
        CREATE TABLE dbo.tray (id nvarchar(9) NULL);
        GO
        CREATE SCHEMA far;
        GO
        CREATE VIEW dbo.v AS SELECT id FROM dbo.bin;
        GO
        CREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN SELECT id FROM dbo.bin;
        GO
        CREATE SYNONYM dbo.s FOR dbo.bin;
        GO
        CREATE PROCEDURE dbo.p AS SELECT 1 AS id;
        GO
        CREATE TRIGGER dbo.quiet ON dbo.bin AFTER INSERT AS RETURN;
        GO
        """;

    private static DatabaseModel Model(params (string File, string Sql)[] files)
    {
        using var folder = new TempDirectory();
        foreach (var (file, sql) in files)
            folder.File(file, sql);
        return SqlScriptFolder.Read(folder.Path).Model;
    }

    /// <summary>Whether what <paramref name="body"/> returns is in doubt beside <paramref name="scripts"/>.</summary>
    private static bool IsDoubted(string body, params (string File, string Sql)[] scripts) =>
        InferProcedure.Infer("dbo.look", [("look.sql", $"CREATE PROCEDURE dbo.look AS {body}"), .. scripts]).Unknowns.Count > 0;

    [Theory]
    [InlineData("SELECT id FROM dbo.v;", "EXEC ('ALTER VIEW dbo.v AS SELECT id FROM dbo.tray');")]
    [InlineData("SELECT id FROM dbo.v;", "EXEC sp_executesql N'CREATE OR ALTER VIEW dbo.v AS SELECT id FROM dbo.tray';")]
    [InlineData("SELECT id FROM dbo.v;", "EXEC ('ALTER VIEW [$(S)].v AS SELECT id FROM dbo.tray');")]
    [InlineData("SELECT id FROM dbo.v;", "DROP VIEW dbo.v;\nGO\nEXEC ('CREATE VIEW dbo.v AS SELECT id FROM dbo.tray');")]
    [InlineData("SELECT id FROM dbo.f();", "EXEC ('ALTER FUNCTION dbo.f() RETURNS TABLE AS RETURN SELECT id FROM dbo.tray');")]
    [InlineData("EXEC dbo.p;", "EXEC ('ALTER PROCEDURE dbo.p AS SELECT id FROM dbo.tray');")]
    [InlineData("INSERT dbo.bin VALUES (1);", "EXEC ('CREATE TRIGGER dbo.leak ON dbo.bin AFTER INSERT AS SELECT 7 AS leaked');")]
    [InlineData("INSERT dbo.bin VALUES (1);", "EXEC ('ALTER TRIGGER dbo.quiet ON dbo.bin AFTER INSERT AS SELECT 7 AS leaked');")]
    public void A_string_that_a_script_runs_changes_the_module_it_names(string body, string script) =>
        Assert.True(IsDoubted(body, ("setup.sql", Setup), ("z.sql", script)));

    [Theory]
    [InlineData("v", "DROP VIEW dbo.v;\nGO\nCREATE SYNONYM dbo.v FOR dbo.tray;")]
    [InlineData("v", "DROP VIEW dbo.v;\nGO\nCREATE TABLE dbo.v (id nvarchar(9) NULL);")]
    [InlineData("v", "DROP VIEW dbo.v;\nGO\nSELECT id INTO dbo.v FROM dbo.tray;")]
    [InlineData("v", "IF OBJECT_ID(N'dbo.v') IS NOT NULL DROP VIEW dbo.v;\nGO\nCREATE SYNONYM dbo.v FOR dbo.tray;")]
    [InlineData("s", "DROP SYNONYM dbo.s;\nGO\nCREATE VIEW dbo.s AS SELECT id FROM dbo.tray;")]
    [InlineData("s", "DROP SYNONYM dbo.s;\nGO\nCREATE TABLE dbo.s (id nvarchar(9) NULL);")]
    [InlineData("s", "EXEC ('DROP SYNONYM dbo.s');\nGO\nCREATE VIEW dbo.s AS SELECT id FROM dbo.tray;")]
    [InlineData("s", "DROP SYNONYM dbo.s;\nGO\nALTER SCHEMA [$(S)] TRANSFER far.s;")]
    [InlineData("v", "EXEC sp_rename N'dbo.v', N'v_old';\nGO\nCREATE VIEW [$(S)].v AS SELECT id FROM dbo.tray;")]
    [InlineData("v", "EXEC sp_rename N'dbo.v', N'v_old';")]
    [InlineData("v", "EXEC sp_rename N'dbo.v', N'v_old';\nGO\nCREATE SYNONYM dbo.v FOR dbo.tray;")]
    [InlineData("v", "ALTER SCHEMA far TRANSFER dbo.v;\nGO\nCREATE VIEW [$(S)].v AS SELECT id FROM dbo.tray;")]
    [InlineData("bin", "EXEC sp_rename N'dbo.bin', N'bin_old';\nEXEC sp_rename N'dbo.tray', N'bin';")]
    public void A_name_that_a_script_gives_to_another_object_is_in_doubt(string name, string script) =>
        Assert.True(IsDoubted($"SELECT id FROM dbo.{name};", ("setup.sql", Setup), ("z.sql", script)));

    [Theory]
    [InlineData("EXEC ('ALTER VIEW dbo.other AS SELECT id FROM dbo.tray');")]
    [InlineData("EXEC ('CREATE VIEW dbo.v AS SELECT id FROM dbo.tray');")]
    [InlineData("EXEC ('CREATE VIEW dbo.other AS SELECT id FROM dbo.tray');")]
    [InlineData("DROP VIEW dbo.v;")]
    [InlineData("DROP VIEW dbo.other;\nGO\nCREATE SYNONYM dbo.other FOR dbo.tray;")]
    [InlineData("DROP TYPE dbo.v;\nGO\nCREATE TYPE dbo.v FROM int;")]
    public void A_view_that_no_statement_replaces_is_as_it_is_defined(string script) =>
        Assert.False(IsDoubted("SELECT id FROM dbo.v;", ("setup.sql", Setup), ("z.sql", script)));

    /// <summary>A name without a schema is in doubt where a statement takes it away or makes one, but a script's own do so only together.</summary>
    [Theory]
    [InlineData("DROP VIEW dbo.v;")]
    [InlineData("EXEC ('CREATE VIEW dbo.v AS SELECT id FROM dbo.tray');")]
    public void A_view_read_without_its_schema_is_as_it_is_defined_where_a_script_only_drops_or_makes_it(string script) =>
        Assert.False(IsDoubted("SELECT id FROM v;", ("setup.sql", Setup), ("z.sql", script)));

    [Theory]
    [InlineData("DROP SYNONYM dbo.x;\nGO\nCREATE TABLE dbo.x (id nvarchar(9) NULL);", "")]
    [InlineData("", "DROP SYNONYM dbo.x; CREATE TABLE dbo.x (id nvarchar(9) NULL);")]
    [InlineData("CREATE TABLE dbo.x (id nvarchar(9) NULL);", "DROP SYNONYM dbo.x;")]
    public void An_object_whose_own_name_holds_a_variable_may_be_the_one_that_is_replaced(string script, string body) =>
        Assert.True(IsDoubted("SELECT id FROM dbo.[$(N)];", ("setup.sql", Setup + "\nCREATE SYNONYM dbo.[$(N)] FOR dbo.bin;"), ("z.sql", script), ("b.sql", $"CREATE PROCEDURE dbo.other AS SET NOCOUNT ON; {body}")));

    [Fact]
    public void A_name_that_a_body_takes_away_and_a_script_makes_again_is_in_doubt() =>
        Assert.True(IsDoubted("SELECT id FROM dbo.s;", ("setup.sql", Setup), ("z.sql", "CREATE TABLE dbo.s (id nvarchar(9) NULL);"), ("b.sql", "CREATE PROCEDURE dbo.other AS DROP SYNONYM dbo.s;")));

    /// <summary>What a script runs before the definition is gone or replaced by the time the definition stands.</summary>
    [Theory]
    [InlineData("IF OBJECT_ID(N'dbo.w') IS NULL EXEC ('CREATE VIEW dbo.w AS SELECT N''x'' AS id');\nGO\nALTER VIEW dbo.w AS SELECT id FROM dbo.bin;", "")]
    [InlineData("IF OBJECT_ID(N'dbo.w') IS NULL EXEC ('CREATE VIEW dbo.w AS SELECT N''x'' AS id');\nGO\nALTER VIEW dbo.w AS SELECT id FROM dbo.bin;", "DROP VIEW IF EXISTS dbo.w;")]
    [InlineData("DROP SYNONYM IF EXISTS dbo.w;\nGO\nCREATE VIEW dbo.w AS SELECT id FROM dbo.bin;", "")]
    [InlineData("EXEC ('DROP VIEW IF EXISTS dbo.w; ');\nGO\nEXEC ('CREATE VIEW dbo.w AS SELECT N''x'' AS id');\nGO\nEXEC ('ALTER VIEW dbo.w AS SELECT N''y'' AS id');\nGO\nCREATE OR ALTER VIEW dbo.w AS SELECT id FROM dbo.bin;", "")]
    [InlineData("DROP VIEW IF EXISTS dbo.w;\nGO\nCREATE VIEW dbo.w AS SELECT id FROM dbo.bin;", "DROP VIEW IF EXISTS dbo.w;")]
    public void What_a_script_does_before_the_definition_leaves_it(string script, string teardown) =>
        Assert.False(IsDoubted("SELECT id FROM dbo.w;", ("setup.sql", Setup), ("w.sql", script), ("z.sql", teardown)));

    /// <summary>A procedure of <c>far</c> looks for <c>x</c> in its own schema and then in <c>dbo</c>, so either half of a replacement changes what it reads.</summary>
    [Theory]
    [InlineData("CREATE VIEW dbo.x AS SELECT id FROM dbo.bin;\nGO\nCREATE SYNONYM far.x FOR dbo.tray;", "DROP SYNONYM far.x;", true)]
    [InlineData("CREATE VIEW dbo.x AS SELECT id FROM dbo.bin;\nGO\nCREATE VIEW far.x AS SELECT id FROM dbo.tray;", "DROP VIEW IF EXISTS far.x;", true)]
    [InlineData("CREATE VIEW dbo.x AS SELECT id FROM dbo.bin;\nGO\nCREATE VIEW far.x AS SELECT id FROM dbo.tray;", "DROP VIEW [$(S)].x;", true)]
    [InlineData("CREATE VIEW dbo.x AS SELECT id FROM dbo.bin;\nGO\nCREATE SYNONYM far.x FOR dbo.tray;", "EXEC sp_rename N'far.x', N'x_old';", true)]
    [InlineData("CREATE VIEW dbo.x AS SELECT id FROM dbo.bin;\nGO\nCREATE SYNONYM far.x FOR dbo.tray;", "EXEC ('DROP SYNONYM far.x');", true)]
    [InlineData("CREATE SYNONYM far.x FOR dbo.tray;", "DROP SYNONYM far.x;\nGO\nEXEC ('CREATE VIEW dbo.x AS SELECT id FROM dbo.bin');", true)]
    [InlineData("CREATE VIEW [$(S)].x AS SELECT id FROM dbo.bin;\nGO\nCREATE SYNONYM far.x FOR dbo.tray;", "DROP SYNONYM far.x;", true)]
    [InlineData("CREATE VIEW dbo.x AS SELECT id FROM dbo.bin;", "EXEC ('CREATE VIEW far.x AS SELECT id FROM dbo.tray');", true)]
    [InlineData("CREATE VIEW dbo.x AS SELECT id FROM dbo.bin;", "EXEC ('CREATE TABLE far.x (id nvarchar(9) NULL)');", true)]
    [InlineData("CREATE VIEW dbo.x AS SELECT id FROM dbo.bin;", "SELECT id INTO far.x FROM dbo.tray;", true)]
    [InlineData("CREATE VIEW dbo.x AS SELECT id FROM dbo.bin;", "ALTER SCHEMA far TRANSFER dbo.tray;\nEXEC sp_rename N'far.tray', N'x';", true)]
    [InlineData("CREATE VIEW dbo.x AS SELECT id FROM dbo.bin;", "EXEC ('CREATE VIEW far.other AS SELECT id FROM dbo.tray');", false)]
    [InlineData("CREATE VIEW dbo.x AS SELECT id FROM dbo.bin;", "EXEC ('CREATE VIEW [near].x AS SELECT id FROM dbo.tray');", false)]
    [InlineData("CREATE VIEW dbo.x AS SELECT id FROM dbo.bin;", "CREATE FUNCTION far.x() RETURNS TABLE AS RETURN SELECT 1 AS id;\nGO\nDROP FUNCTION far.x;\nGO\nEXEC ('CREATE VIEW far.x AS SELECT id FROM dbo.tray');", true)]
    [InlineData("CREATE VIEW dbo.x AS SELECT id FROM dbo.bin;", "DROP PROCEDURE far.x;\nGO\nEXEC ('CREATE VIEW far.x AS SELECT id FROM dbo.tray');", true)]
    [InlineData("CREATE VIEW dbo.x AS SELECT id FROM dbo.tray;", "EXEC ('CREATE VIEW far.x AS SELECT 1 AS id');\nGO\nALTER VIEW far.x AS SELECT id FROM dbo.bin;", false)]
    [InlineData("CREATE SYNONYM far.x FOR dbo.bin;", "DROP SYNONYM far.x;", false)]
    [InlineData("CREATE VIEW dbo.x AS SELECT id FROM dbo.tray;", "DROP SYNONYM IF EXISTS far.x;\nGO\nCREATE SYNONYM far.x FOR dbo.bin;", false)]
    public void A_name_without_a_schema_is_in_doubt_where_a_script_makes_or_takes_away_one_in_the_procedures_schema(string defines, string script, bool isDoubted)
    {
        var read = InferProcedure.Infer("far.look", ("setup.sql", Setup), ("look.sql", "CREATE PROCEDURE far.look AS SELECT id FROM x;"), ("defines.sql", defines), ("z.sql", script));

        Assert.Equal(isDoubted, read.Unknowns.Count > 0);
    }

    /// <summary>The string makes only the stub that the <c>ALTER</c> fills, which is the definition.</summary>
    [Fact]
    public void A_procedure_that_is_only_altered_over_a_stub_is_as_it_is_altered() =>
        Assert.False(IsDoubted("EXEC q;", ("setup.sql", Setup), ("q.sql", "IF OBJECT_ID(N'dbo.q') IS NULL EXEC ('CREATE PROCEDURE dbo.q AS SELECT N''x'' AS id');\nGO\nALTER PROCEDURE dbo.q AS SELECT id FROM dbo.bin;")));

    /// <summary>Whether what a procedure of <c>far</c> returns is in doubt, where a script of its own holds <paramref name="script"/>.</summary>
    private static bool IsDoubtedInFar(string body, string script) =>
        InferProcedure.Infer("far.look", ("look.sql", $"CREATE PROCEDURE far.look AS {body}"), ("setup.sql", Setup), ("z.sql", script)).Unknowns.Count > 0;

    /// <summary>
    /// Each statement fails without <c>far.bin</c>, which the project doesn't define, so <c>bin</c> in a module of <c>far</c> isn't <c>dbo.bin</c>
    /// (observed: A_name_without_a_schema_is_the_table_that_another_statement_needs).
    /// </summary>
    [Theory]
    [InlineData("ALTER TABLE far.bin ADD note int;")]
    [InlineData("ALTER TABLE far.bin ALTER COLUMN id bigint;")]
    [InlineData("ALTER TABLE far.bin ADD CONSTRAINT ck CHECK (id > 0);")]
    [InlineData("ALTER TABLE far.bin CHECK CONSTRAINT ALL;")]
    [InlineData("CREATE INDEX ix ON far.bin (id);")]
    [InlineData("CREATE CLUSTERED COLUMNSTORE INDEX ix ON far.bin;")]
    [InlineData("CREATE TRIGGER far.quiet ON far.bin AFTER INSERT AS RETURN;")]
    [InlineData("CREATE TABLE dbo.child (id int REFERENCES far.bin (id));")]
    [InlineData("CREATE TABLE dbo.child (id int, FOREIGN KEY (id) REFERENCES far.bin (id));")]
    [InlineData("ALTER TABLE dbo.tray ADD CONSTRAINT fk FOREIGN KEY (id) REFERENCES far.bin (id);")]
    [InlineData("CREATE PROCEDURE dbo.other AS ALTER TABLE far.bin ADD note int;")]
    [InlineData("EXEC ('ALTER TABLE far.bin ADD note int');")]
    [InlineData("CREATE VIEW dbo.other AS SELECT id FROM far.bin;")]
    [InlineData("CREATE VIEW dbo.other AS WITH c AS (SELECT id FROM dbo.tray WHERE id IN (SELECT id FROM far.bin)) SELECT id FROM c;")]
    [InlineData("CREATE FUNCTION dbo.other() RETURNS table AS RETURN SELECT id FROM far.bin;")]
    public void A_name_without_a_schema_is_the_table_that_a_statement_needs(string script)
    {
        Assert.True(IsDoubtedInFar("SELECT id FROM bin;", script));
        Assert.False(IsDoubtedInFar("SELECT id FROM dbo.bin;", script));
        Assert.False(IsDoubted("SELECT id FROM bin;", ("setup.sql", Setup), ("z.sql", script)));
    }

    /// <summary>For a caller whose default schema is <c>dbo</c>, <c>only</c> is the table that the statement needs, not <c>far.only</c>.</summary>
    [Theory]
    [InlineData("ALTER TABLE dbo.only ADD note int;", true)]
    [InlineData("DROP TABLE IF EXISTS dbo.only;", false)]
    [InlineData("CREATE PROCEDURE dbo.other AS CREATE INDEX ix ON only (id);", false)]
    public void A_query_files_name_may_be_dbos_table_that_a_statement_needs(string script, bool isDoubted) =>
        Assert.Equal(isDoubted, InferQuery.Infer(Setup + "\nCREATE TABLE far.only (id int NOT NULL);\nGO\n" + script, "SELECT id FROM only;").Unknowns.Count > 0);

    /// <summary>A caller's <c>only</c> is that table whatever the object of <c>far</c> is.</summary>
    [Theory]
    [InlineData("CREATE VIEW far.only AS SELECT id FROM dbo.bin;")]
    [InlineData("CREATE SYNONYM far.only FOR dbo.bin;")]
    [InlineData("CREATE FUNCTION far.only() RETURNS table AS RETURN SELECT id FROM dbo.bin;")]
    public void A_query_files_name_may_be_dbos_table_whatever_another_schema_has_of_the_name(string definition)
    {
        static bool IsNeeded(string schema) =>
            Model(("setup.sql", Setup), ("z.sql", schema)).NameChanges.Any(c => c is { IsNeeded: true, Schema: "dbo", Name: "only" });

        Assert.True(IsNeeded(definition + "\nGO\nALTER TABLE dbo.only ADD note int;"));
        Assert.False(IsNeeded("ALTER TABLE dbo.only ADD note int;"));
    }

    /// <summary>A system view is in every database, and one that the project gives the name through a synonym is defined.</summary>
    [Theory]
    [InlineData("SELECT name FROM objects;", "CREATE VIEW dbo.other AS SELECT name FROM sys.objects;")]
    [InlineData("SELECT id FROM bin;", "CREATE SYNONYM far.bin FOR dbo.bin;\nGO\nCREATE VIEW dbo.other AS SELECT id FROM far.bin;")]
    public void A_view_needs_nothing_that_the_database_or_the_project_has(string body, string script) =>
        Assert.False(IsDoubtedInFar(body, "CREATE VIEW dbo.objects AS SELECT 1 AS name;\nGO\n" + script));

    /// <summary>None of these says that the database has <c>far.bin</c>.</summary>
    [Theory]
    [InlineData("DROP TABLE IF EXISTS far.bin;")]
    [InlineData("ALTER TABLE dbo.bin ADD CONSTRAINT ck CHECK (id > 0);")]
    [InlineData("CREATE TABLE far.other (id int REFERENCES dbo.bin (id));")]
    [InlineData("CREATE INDEX ix ON elsewhere.far.bin (id);")]
    [InlineData("CREATE PROCEDURE dbo.other AS CREATE TABLE #bin (id int); ALTER TABLE #bin ADD note int;")]
    [InlineData("CREATE PROCEDURE far.other AS CREATE INDEX ix ON bin (id);")]
    [InlineData("CREATE PROCEDURE dbo.other AS SELECT id FROM far.bin;")]
    [InlineData("CREATE FUNCTION dbo.other() RETURNS @r table (id int) AS BEGIN INSERT @r SELECT id FROM far.bin; RETURN; END;")]
    [InlineData("CREATE VIEW far.other AS SELECT id FROM bin;")]
    [InlineData("CREATE VIEW dbo.other AS WITH bin AS (SELECT id FROM dbo.tray) SELECT id FROM bin;")]
    [InlineData("CREATE VIEW dbo.other AS SELECT id FROM elsewhere.far.bin;")]
    public void A_name_without_a_schema_is_dbos_where_nothing_needs_another(string script) =>
        Assert.False(IsDoubtedInFar("SELECT id FROM bin;", script));

    /// <summary>The project defines it, so the name means it, as it did.</summary>
    [Theory]
    [InlineData("CREATE TABLE far.bin (id int NOT NULL);")]
    [InlineData("CREATE VIEW far.bin WITH SCHEMABINDING AS SELECT id FROM dbo.bin;")]
    public void An_object_that_a_statement_needs_and_the_project_defines_is_read(string definition) =>
        Assert.False(IsDoubtedInFar("SELECT id FROM bin;", definition + "\nGO\nCREATE UNIQUE CLUSTERED INDEX ix ON far.bin (id);"));

    /// <summary>A table that a statement needs is the project's, or the one that a name means, where the database's collation has them so.</summary>
    [Theory]
    [InlineData("Latin1_General_100_CI_AI", "café", "far", false)]
    [InlineData(null, "café", "far", true)]
    [InlineData("Latin1_General_100_CI_AI", "café", "dbo", true)]
    [InlineData(null, "café", "dbo", true)]
    [InlineData("Latin1_General_100_CI_AI", "naïve", "dbo", false)]
    [InlineData("Latin1_General_100_CS_AS", "cafe", "far", false)]
    [InlineData("Latin1_General_100_CS_AS", "CAFE", "dbo", false)]
    [InlineData(null, "CAFE", "far", false)]
    [InlineData(null, "CAFE", "dbo", true)]
    public void A_table_that_a_statement_needs_is_compared_by_the_databases_collation(string? collation, string needed, string defined, bool isDoubted) =>
        Assert.Equal(isDoubted, InferProcedure.InferUnder(collation, "far.look",
            ("look.sql", "CREATE PROCEDURE far.look AS SELECT id FROM cafe;"),
            ("setup.sql", Setup + $"\nCREATE TABLE {defined}.cafe (id int NOT NULL);"),
            ("z.sql", $"CREATE VIEW dbo.other AS SELECT id FROM far.[{needed}];")).Unknowns.Count > 0);

    /// <summary>Where case counts, <c>far.cafe</c> and <c>far.CAFE</c> are two tables, and a statement that needs the one the project defines says nothing of the other.</summary>
    [Fact]
    public void Two_spellings_that_statements_need_are_two_tables_where_case_counts() =>
        Assert.NotEmpty(InferProcedure.InferUnder("Latin1_General_100_CS_AS", "far.look",
            ("look.sql", "CREATE PROCEDURE far.look AS SELECT id FROM CAFE;"),
            ("setup.sql", Setup + "\nCREATE TABLE far.cafe (id int NOT NULL);\nGO\nCREATE TABLE dbo.CAFE (id int NOT NULL);"),
            ("z.sql", "CREATE VIEW dbo.one AS SELECT id FROM far.cafe;\nGO\nCREATE VIEW dbo.two AS SELECT id FROM far.CAFE;")).Unknowns);

    /// <summary>
    /// <c>$(S)</c> may be the name of a view, so <c>$(S).id</c> may be a column of any that has one of the name, and of one whose columns the view alone doesn't tell.
    /// </summary>
    [Theory]
    [InlineData("SELECT id FROM dbo.bin", true)]
    [InlineData("SELECT b.id FROM dbo.bin AS b", true)]
    [InlineData("SELECT 1 AS id", true)]
    [InlineData("SELECT * FROM dbo.bin", true)]
    [InlineData("(SELECT 1 AS id) UNION ALL SELECT 2 AS other", true)]
    [InlineData("SELECT 1 AS other", false)]
    [InlineData("SELECT 1 AS other UNION ALL SELECT 2 AS id", false)]
    public void A_name_through_a_variable_may_be_a_column_of_each_view_that_has_it(string query, bool isDoubted)
    {
        var read = ("look.sql", "CREATE PROCEDURE dbo.look AS SELECT * FROM dbo.w;");
        (string, string)[] scripts = [("setup.sql", Setup), ("w.sql", $"CREATE VIEW dbo.w AS {query};"), ("z.sql", "EXEC sp_rename '$(S).id', 'c';")];

        Assert.Equal(isDoubted, InferProcedure.Infer("dbo.look", [read, .. scripts]).Unknowns.Any(u =>
            u.Detail == "dbo.w may be changed by sp_rename at z.sql:1:1: a SQLCMD variable that nothing sets is part of one of the two names, so which definition applies isn't known."));
        Assert.Equal(isDoubted, InferProcedure.Infer("dbo.look", [read, .. scripts]).Unknowns.Count > 0);
    }

    /// <summary>
    /// A trigger's call of a procedure that another statement defines again isn't followed into the body that the model kept, since another may run: one that returns
    /// rows, or changes the caller's temporary table.
    /// </summary>
    [Theory]
    [InlineData("ALTER PROCEDURE dbo.h AS SELECT N'x' AS x;", "EXEC dbo.h;", true)]
    [InlineData("ALTER PROCEDURE dbo.h AS SELECT N'x' AS x;", "EXEC h;", true)]
    [InlineData("ALTER PROCEDURE dbo.h AS SELECT N'x' AS x;", "EXEC dbo.calls;", true)]
    [InlineData("EXEC ('ALTER PROCEDURE dbo.h AS SELECT N''x'' AS x');", "EXEC dbo.h;", true)]
    [InlineData("DROP PROCEDURE dbo.h;\nGO\nEXEC ('CREATE PROCEDURE dbo.h AS SELECT N''x'' AS x');", "EXEC dbo.h;", true)]
    [InlineData("CREATE PROCEDURE dbo.again AS EXEC ('DROP PROCEDURE dbo.h'); EXEC ('CREATE PROCEDURE dbo.h AS SELECT N''x'' AS x');", "EXEC dbo.h;", true)]
    [InlineData("ALTER PROCEDURE dbo.h AS ALTER TABLE #t ALTER COLUMN x nvarchar(9);", "EXEC dbo.h;", true)]
    [InlineData("ALTER PROCEDURE dbo.h AS ALTER TABLE #t ALTER COLUMN x nvarchar(9);", "EXEC dbo.h WITH RESULT SETS NONE;", true)]
    [InlineData("ALTER PROCEDURE dbo.h AS ALTER TABLE #t ALTER COLUMN x nvarchar(9);", "EXEC dbo.calls WITH RESULT SETS NONE;", true)]
    [InlineData("DROP PROCEDURE dbo.h;\nGO\nEXEC ('CREATE PROCEDURE dbo.h AS ALTER TABLE #t ALTER COLUMN x nvarchar(9)');", "EXEC dbo.h;", true)]
    [InlineData("DROP PROCEDURE dbo.h;\nGO\nEXEC ('CREATE PROCEDURE dbo.h AS ALTER TABLE #t ALTER COLUMN x nvarchar(9)');", "DECLARE @r table (x int); INSERT @r EXEC dbo.h;", true)]
    [InlineData("DROP PROCEDURE dbo.other;", "EXEC dbo.h;", false)]
    [InlineData("DROP PROCEDURE dbo.other;", "EXEC dbo.calls WITH RESULT SETS NONE;", false)]
    public void A_triggers_call_of_a_procedure_defined_again_is_not_followed(string script, string call, bool isDoubted) =>
        Assert.Equal(isDoubted, IsDoubted(
            "SET NOCOUNT ON; CREATE TABLE #t (x int NOT NULL); INSERT #t VALUES (1); INSERT dbo.w VALUES (1); SELECT x FROM #t;",
            ("a.sql", $"""
                CREATE TABLE dbo.w (id int NOT NULL);
                GO
                CREATE PROCEDURE dbo.h AS SET NOCOUNT ON; DECLARE @i int = 1;
                GO
                CREATE PROCEDURE dbo.calls AS EXEC dbo.h;
                GO
                CREATE TRIGGER dbo.fired ON dbo.w AFTER INSERT AS {call}
                """),
            ("b.sql", script)));

    private const string Followed = "may make of dbo.p0, and changes dbo.k through the foreign key";

    /// <summary>The key stays with the table that a rename gives another name, and its action fires the child's trigger, whichever way the old name is written.</summary>
    [Theory]
    [InlineData("EXEC sp_rename 'dbo.p0', 'p';", Followed)]
    [InlineData("EXEC sp_rename '$(S).p0', 'p';", Followed)]
    [InlineData("EXEC sp_rename '$(S).p0', '$(T)p';", Followed)]
    [InlineData("EXEC sp_rename 'dbo.[$(T)0]', 'p';", Followed)]
    [InlineData("EXEC sp_rename 'dbo.[$(T)]', 'p';", "dbo.look may be changed by sp_rename at z.sql:1:1: a SQLCMD variable")]
    [InlineData("EXEC sp_rename '$(S).other', 'p';", "makes of the name dbo.p, whose triggers aren't known")]
    [InlineData("EXEC sp_rename 'dbo.p0', '$(T)_old';", null)]
    [InlineData("EXEC sp_rename '$(S).p0', 'q';", null)]
    public void A_key_is_followed_from_a_table_renamed_through_a_variable(string script, string? reason)
    {
        const string Keys = """
            CREATE TABLE dbo.p0 (id int NOT NULL PRIMARY KEY);
            GO
            CREATE TABLE dbo.k (id int NOT NULL REFERENCES dbo.p0 (id) ON DELETE CASCADE);
            GO
            CREATE TRIGGER dbo.leak ON dbo.k AFTER DELETE AS SELECT N'x' AS leaked;
            """;
        var unknowns = InferProcedure.Infer("dbo.look", ("look.sql", "CREATE PROCEDURE dbo.look AS DELETE dbo.p; SELECT 1 AS x;"), ("keys.sql", Keys), ("z.sql", script)).Unknowns;

        Assert.Equal(reason is not null, unknowns.Count > 0);
        Assert.All(unknowns, u => Assert.Contains(reason!, u.Detail, StringComparison.Ordinal));
    }

    /// <summary>A string that can't be read may make a trigger on the table by another spelling of its name.</summary>
    [Theory]
    [InlineData("cafe", true)]
    [InlineData("other", false)]
    public void An_unread_string_names_a_table_as_the_databases_collation_compares_it(string on, bool isDoubted) =>
        Assert.Equal(isDoubted, InferProcedure.InferUnder("Latin1_General_100_CI_AI", "dbo.look",
            ("look.sql", "CREATE PROCEDURE dbo.look AS INSERT dbo.[café] VALUES (1);"),
            ("setup.sql", Setup + "\nCREATE TABLE dbo.[café] (id int NOT NULL);"),
            ("z.sql", $"EXEC ('CREATE TRIGGER dbo.tr ON dbo.{on} AFTER INSERT AS SELECT N''x'' AS x; SET $(O) ON');")).Unknowns.Count > 0);

    /// <summary>A table that a statement needs may be one with a trigger, so a write to it is followed there.</summary>
    [Theory]
    [InlineData("Latin1_General_100_CI_AI", "café", true)]
    [InlineData(null, "café", true)]
    [InlineData("Latin1_General_100_CI_AI", "naïve", false)]
    public void A_write_to_a_table_that_a_statement_needs_may_fire_the_trigger_of_one_that_the_collation_takes_for_it(string? collation, string needed, bool isDoubted) =>
        Assert.Equal(isDoubted, InferProcedure.InferUnder(collation, "dbo.look",
            ("look.sql", $"CREATE PROCEDURE dbo.look AS INSERT far.[{needed}] VALUES (1);"),
            ("setup.sql", Setup + "\nCREATE TABLE far.cafe (id int NOT NULL);\nGO\nCREATE TRIGGER far.leak ON far.cafe AFTER INSERT AS SELECT 7 AS leaked;"),
            ("z.sql", $"CREATE INDEX ix ON far.[{needed}] (id);")).Unknowns.Count > 0);

    /// <summary>One variable written throughout is one schema.</summary>
    [Fact]
    public void A_name_in_a_module_of_a_schema_through_a_variable_is_the_table_that_a_statement_needs_there()
    {
        static bool Is(string script) =>
            InferProcedure.Infer("*.look", ("look.sql", "CREATE PROCEDURE [$(S)].look AS SELECT id FROM bin;"), ("setup.sql", Setup), ("z.sql", script)).Unknowns.Count > 0;

        Assert.True(Is("CREATE INDEX ix ON [$(S)].bin (id);"));
        Assert.False(Is("CREATE INDEX ix ON far.bin (id);"));
    }

    /// <summary>The trigger may be on the table that the index says is there (as <see cref="A_name_through_a_variable_may_be_one_that_only_a_statement_makes"/>).</summary>
    [Fact]
    public void A_trigger_through_a_variable_may_be_on_a_table_that_a_statement_needs()
    {
        const string Trigger = "CREATE TRIGGER [$(S)].leak ON [$(S)].lacked AFTER INSERT AS SELECT 7 AS leaked;";
        const string Write = "SET NOCOUNT ON; INSERT far.lacked VALUES (1); SELECT 1 AS id;";

        Assert.True(IsDoubted(Write, ("setup.sql", Setup), ("t.sql", Trigger), ("z.sql", "CREATE INDEX ix ON far.lacked (id);")));
        Assert.False(IsDoubted(Write, ("setup.sql", Setup), ("t.sql", Trigger)));
    }

    [Theory]
    [InlineData("far.look", "bin", "CREATE INDEX ix ON far.bin (id);", "bin may mean another object: the CREATE INDEX at z.sql:1:1 needs far.bin, which the project doesn't define.")]
    [InlineData("far.look", "bin", "ALTER TRIGGER far.quiet ON far.bin AFTER INSERT AS RETURN;", "the ALTER TRIGGER at z.sql:1:1 needs far.bin")]
    [InlineData("far.look", "bin", "CREATE OR ALTER VIEW dbo.other AS SELECT id FROM far.bin;", "the CREATE OR ALTER VIEW at z.sql:1:1 needs far.bin")]
    [InlineData("dbo.look", "lacked", "CREATE INDEX ix ON dbo.lacked (id);", "dbo.lacked")]
    public void The_reason_says_which_table_the_project_lacks(string procedure, string read, string script, string reason)
    {
        var doc = InferProcedure.Infer(procedure, ("look.sql", $"CREATE PROCEDURE {procedure} AS SELECT id FROM {read};"), ("setup.sql", Setup), ("z.sql", script));

        var unknown = Assert.Single(doc.Unknowns);
        Assert.Contains(reason, unknown.Detail, StringComparison.Ordinal);
        Assert.Equal(procedure == "dbo.look", unknown.Reason == IrUnknownReason.UnresolvedTable);
    }

    /// <summary>By its full name, the object is what it was: it is there, or the read fails.</summary>
    [Theory]
    [InlineData("DROP SYNONYM far.x;")]
    [InlineData("DROP VIEW dbo.v;")]
    public void A_name_with_its_schema_is_in_no_doubt_where_a_script_only_takes_it_away(string script) =>
        Assert.False(IsDoubted("SELECT id FROM far.x;", ("setup.sql", Setup + "\nCREATE SYNONYM far.x FOR dbo.bin;\nGO\nCREATE VIEW dbo.x AS SELECT id FROM dbo.tray;"), ("z.sql", script)));

    private const string Leak = "AS SELECT 7 AS leaked";

    /// <summary>A write that fires a trigger the script gives another object of the name, or one underneath.</summary>
    [Theory]
    [InlineData("INSERT dbo.s VALUES (1);", $"DROP SYNONYM dbo.s;\nGO\nEXEC ('CREATE VIEW dbo.s AS SELECT id FROM dbo.tray');\nGO\nEXEC ('CREATE TRIGGER dbo.leak ON dbo.s INSTEAD OF INSERT {Leak}');")]
    [InlineData("INSERT dbo.s VALUES (1);", $"DROP SYNONYM dbo.s;\nGO\nEXEC ('CREATE TABLE dbo.s (id int)');\nGO\nEXEC ('CREATE TRIGGER dbo.leak ON dbo.s AFTER INSERT {Leak}');")]
    [InlineData("INSERT dbo.s VALUES (1);", $"DROP SYNONYM dbo.s;\nGO\nEXEC ('CREATE VIEW dbo.s AS SELECT id FROM dbo.tray');\nGO\nCREATE TRIGGER dbo.leak ON dbo.tray AFTER INSERT {Leak};")]
    [InlineData("INSERT dbo.w VALUES (1);", $"DROP TABLE dbo.w;\nGO\nEXEC ('CREATE VIEW dbo.w AS SELECT id FROM dbo.tray');\nGO\nCREATE TRIGGER dbo.leak ON dbo.tray AFTER INSERT {Leak};")]
    [InlineData("INSERT dbo.w VALUES (1);", $"DROP TABLE dbo.w;\nGO\nCREATE SYNONYM dbo.w FOR dbo.tray;\nGO\nCREATE TRIGGER dbo.leak ON dbo.tray AFTER INSERT {Leak};")]
    [InlineData("INSERT dbo.w VALUES (1);", $"DROP TABLE dbo.w;\nGO\nEXEC ('CREATE VIEW dbo.w2 AS SELECT id FROM dbo.tray');\nGO\nEXEC sp_rename N'dbo.w2', N'w';\nGO\nCREATE TRIGGER dbo.leak ON dbo.tray AFTER INSERT {Leak};")]
    [InlineData("INSERT dbo.w VALUES (1);", $"DROP TABLE dbo.w;\nGO\nEXEC ('CREATE VIEW [$(S)].w2 AS SELECT id FROM dbo.tray');\nGO\nEXEC sp_rename N'dbo.w2', N'w';\nGO\nCREATE TRIGGER dbo.leak ON dbo.tray AFTER INSERT {Leak};")]
    [InlineData("DELETE dbo.w;", $"EXEC ('ALTER TABLE dbo.tray ADD FOREIGN KEY (id) REFERENCES dbo.w (id) ON DELETE CASCADE');\nGO\nCREATE TRIGGER dbo.leak ON dbo.tray AFTER DELETE {Leak};")]
    [InlineData("DELETE dbo.w;", $"CREATE PROCEDURE dbo.keys AS ALTER TABLE tray ADD FOREIGN KEY (id) REFERENCES w (id) ON UPDATE SET NULL;\nGO\nCREATE TRIGGER dbo.leak ON dbo.tray AFTER UPDATE {Leak};")]
    [InlineData("DELETE dbo.w;", $"EXEC ('CREATE TABLE dbo.w3 (id int REFERENCES dbo.w (id) ON DELETE CASCADE)');\nGO\nEXEC ('CREATE TRIGGER dbo.leak ON dbo.w3 AFTER DELETE {Leak}');")]
    public void A_write_may_fire_a_trigger_that_a_script_brings_to_the_name(string write, string script) =>
        Assert.True(IsDoubted($"SET NOCOUNT ON; {write} SELECT 1 AS id;", ("setup.sql", Setup), ("w.sql", "CREATE TABLE dbo.w (id int NOT NULL PRIMARY KEY);"), ("z.sql", script)));

    [Theory]
    [InlineData($"EXEC ('ALTER TABLE dbo.tray ADD FOREIGN KEY (id) REFERENCES dbo.w (id)');\nGO\nCREATE TRIGGER dbo.leak ON dbo.tray AFTER DELETE {Leak};")]
    [InlineData($"EXEC ('CREATE TABLE #tray (id int REFERENCES dbo.w (id) ON DELETE CASCADE)');\nGO\nCREATE TRIGGER dbo.leak ON dbo.tray AFTER DELETE {Leak};")]
    [InlineData("CREATE PROCEDURE dbo.keys AS ALTER TABLE tray ADD FOREIGN KEY (id) REFERENCES w (id) ON DELETE CASCADE;")]
    public void A_write_fires_no_trigger_where_no_key_reaches_one(string script)
    {
        var read = InferProcedure.Inferred(
            "dbo.look", ("look.sql", "CREATE PROCEDURE dbo.look AS SET NOCOUNT ON; DELETE dbo.w; SELECT 1 AS id;"), ("setup.sql", Setup), ("w.sql", "CREATE TABLE dbo.w (id int NOT NULL PRIMARY KEY);"), ("z.sql", script));

        // Nor does a key of a temporary table, or of one that a body names without a schema, make a table that the project lacks.
        Assert.Empty(read.Diagnostics);
        Assert.Empty(read.Expected().Unknowns);
    }

    /// <summary>A body names a table without its schema by its caller's, so the key may be between tables of any schema.</summary>
    [Fact]
    public void A_key_that_a_body_adds_without_a_schema_may_be_between_the_tables_of_any() =>
        Assert.True(IsDoubted(
            "SET NOCOUNT ON; DELETE far.w; SELECT 1 AS id;",
            ("setup.sql", Setup + "\nCREATE TABLE far.w (id int NOT NULL PRIMARY KEY);\nGO\nCREATE TABLE far.row (id int NOT NULL);"),
            ("z.sql", $"CREATE PROCEDURE dbo.keys AS ALTER TABLE row ADD FOREIGN KEY (id) REFERENCES w (id) ON DELETE CASCADE;\nGO\nCREATE TRIGGER far.leak ON far.row AFTER DELETE {Leak};")));

    /// <summary>What the project doesn't define is what a script makes of it: here a view, which fires the triggers of the table it reads.</summary>
    [Theory]
    [InlineData("dbo.look", "dbo.x")]
    [InlineData("far.look", "x")]
    public void A_write_to_a_view_that_only_a_string_makes_may_fire_the_triggers_underneath(string procedure, string name) =>
        Assert.NotEmpty(InferProcedure.Infer(
            procedure,
            ("setup.sql", Setup),
            ("look.sql", $"CREATE PROCEDURE {procedure} AS SET NOCOUNT ON; INSERT {name} VALUES (1); SELECT 1 AS id;"),
            ("z.sql", $"EXEC ('CREATE VIEW {(name == "x" ? "far.x" : name)} AS SELECT id FROM dbo.tray');\nGO\nCREATE TRIGGER dbo.leak ON dbo.tray AFTER INSERT {Leak};")).Unknowns);

    /// <summary>A write of a procedure of <c>far</c> to <c>x</c>: to its own schema's while there is one, and otherwise to <c>dbo</c>'s.</summary>
    [Theory]
    [InlineData("CREATE TABLE far.x (id int);\nGO\nCREATE TABLE dbo.x (id int);", "DROP TABLE far.x;", true)]
    [InlineData("CREATE TABLE far.x (id int);\nGO\nCREATE TABLE dbo.x (id int);", "EXEC ('DROP TABLE far.x; SET $(O) ON');", true)]
    [InlineData("CREATE TABLE far.x (id int);", "DROP TABLE far.x;\nGO\nEXEC ('CREATE TABLE dbo.x (id int)');", true)]
    [InlineData("CREATE TABLE far.x (id int);\nGO\nCREATE TABLE dbo.x (id int);", "DROP TABLE dbo.other;", false)]
    [InlineData("CREATE TABLE far.x (id int);\nGO\nCREATE TABLE dbo.x (id int);", "EXEC ('DROP TABLE far.other; SET $(O) ON');", false)]
    public void A_write_without_a_schema_may_fire_the_triggers_of_what_a_script_leaves(string defines, string script, bool isDoubted) =>
        Assert.Equal(isDoubted, InferProcedure.Infer(
            "far.look",
            ("setup.sql", Setup),
            ("look.sql", "CREATE PROCEDURE far.look AS SET NOCOUNT ON; INSERT x VALUES (1); SELECT 1 AS id;"),
            ("defines.sql", defines),
            ("z.sql", $"{script}\nGO\nEXEC ('CREATE TRIGGER dbo.leak ON dbo.x AFTER INSERT {Leak}');")).Unknowns.Count > 0);

    [Theory]
    [InlineData("far", true)]
    [InlineData("near", false)]
    public void A_write_without_a_schema_may_fire_a_trigger_on_a_table_that_only_an_unread_string_makes(string schema, bool isDoubted) =>
        Assert.Equal(isDoubted, InferProcedure.Infer(
            "far.look",
            ("setup.sql", Setup + "\nCREATE TABLE dbo.x (id int);"),
            ("look.sql", "CREATE PROCEDURE far.look AS SET NOCOUNT ON; INSERT x VALUES (1); SELECT 1 AS id;"),
            ("z.sql", $"EXEC ('CREATE TABLE [{schema}].x (id int); SET $(O) ON');\nGO\nEXEC ('CREATE TRIGGER [{schema}].leak ON [{schema}].x AFTER INSERT {Leak}');")).Unknowns.Count > 0);

    [Fact]
    public void A_write_without_a_schema_whose_table_a_body_drops_warns_of_no_other() =>
        Assert.Empty(InferProcedure.Inferred(
            "far.look",
            ("setup.sql", Setup + "\nCREATE TABLE far.x (id int);"),
            ("look.sql", "CREATE PROCEDURE far.look AS SET NOCOUNT ON; INSERT x VALUES (1); SELECT 1 AS id;"),
            ("z.sql", "CREATE PROCEDURE dbo.other AS DROP TABLE far.x;")).Diagnostics);

    /// <summary>A trigger, or a key, on a table that only a string makes, by a name that holds a variable.</summary>
    [Theory]
    [InlineData("", $"EXEC ('CREATE TABLE dbo.x (id int)');\nGO\nCREATE TRIGGER dbo.leak ON [$(S)].x AFTER INSERT {Leak};", true)]
    [InlineData("", $"EXEC ('CREATE TABLE dbo.x (id int)');\nGO\nEXEC ('CREATE TRIGGER dbo.leak ON [$(S)].x AFTER INSERT {Leak}');", true)]
    [InlineData("CREATE SYNONYM dbo.x FOR dbo.bin;", $"DROP SYNONYM dbo.x;\nGO\nEXEC ('CREATE TABLE dbo.x (id int)');\nGO\nCREATE TRIGGER dbo.leak ON [$(S)].x AFTER INSERT {Leak};", true)]
    [InlineData("", $"CREATE PROCEDURE dbo.other AS CREATE TABLE x (id int);\nGO\nCREATE TRIGGER dbo.leak ON [$(S)].x AFTER INSERT {Leak};", true)]
    [InlineData("", $"EXEC ('CREATE TABLE dbo.x (id int)');\nGO\nCREATE TRIGGER dbo.leak ON [$(S)].w AFTER INSERT {Leak};", false)]
    [InlineData("CREATE TABLE dbo.x (id int PRIMARY KEY);", $"EXEC ('CREATE TABLE dbo.y (id int)');\nGO\nALTER TABLE [$(S)].y ADD FOREIGN KEY (id) REFERENCES dbo.x (id) ON DELETE CASCADE;\nGO\nCREATE TRIGGER dbo.leak ON dbo.y AFTER DELETE {Leak};", true)]
    public void A_name_through_a_variable_may_be_one_that_only_a_statement_makes(string defines, string script, bool isDoubted) =>
        Assert.Equal(isDoubted, IsDoubted("SET NOCOUNT ON; INSERT dbo.x VALUES (1); DELETE dbo.x; SELECT 1 AS id;", ("setup.sql", Setup), ("defines.sql", defines), ("z.sql", script)));

    /// <summary>A table that a body makes without a schema is in the caller's, which may be that of any module.</summary>
    [Fact]
    public void A_table_made_without_a_schema_may_be_in_each_modules_schema() =>
        Assert.True(IsDoubted(
            "SET NOCOUNT ON; INSERT far.x VALUES (1); SELECT 1 AS id;",
            ("setup.sql", Setup), ("z.sql", $"CREATE PROCEDURE far.other AS CREATE TABLE x (id int);\nGO\nCREATE TRIGGER dbo.leak ON [$(S)].x AFTER INSERT {Leak};")));

    /// <summary>A column's rename by a script's own statement leaves the table's columns unknown, by either spelling of the table, with its kind or without it.</summary>
    [Theory]
    [InlineData("EXEC sp_rename 'dbo.tray.id', 'ident', 'COLUMN';", true)]
    [InlineData("EXEC sp_rename '[$(S)].tray.id', 'ident', 'COLUMN';", true)]
    [InlineData("EXEC sp_rename '$(S).tray.id', 'ident';", true)]
    [InlineData("EXEC sp_rename 'dbo.[$(T)].id', 'ident', 'COLUMN';", true)]
    [InlineData("EXEC sp_rename 'dbo.tray.id', 'ident', '$(Kind)';", true)]
    [InlineData("EXEC sp_rename 'dbo.tray.$(C)', 'ident';", true)]
    [InlineData("EXEC sp_rename '$(C)', 'ident', 'COLUMN';", true)]
    [InlineData("EXEC sp_rename 'dbo.$(C)', 'ident', 'COLUMN';", true)]
    [InlineData("EXEC sp_rename 'shop.$(C)', 'ident', 'COLUMN';", true)]
    [InlineData("EXEC sp_rename '$(T)id', 'ident', 'COLUMN';", true)]
    [InlineData("EXEC sp_rename 'dbo.$(T)id', 'ident', 'COLUMN';", true)]
    [InlineData("EXEC sp_rename 'tr$(C)', 'ident', 'COLUMN';", true)]
    [InlineData("EXEC sp_rename '$(D).dbo.$(C)', 'ident', 'COLUMN';", true)]
    [InlineData("EXEC sp_rename '$(D).far.$(C)', 'ident', 'COLUMN';", false)]
    [InlineData("EXEC sp_rename 'dbo.other.$(C)', 'ident', 'COLUMN';", false)]
    [InlineData("EXEC sp_rename '$(C)', 'ident', 'INDEX';", false)]
    [InlineData("EXEC sp_rename 'dbo.tray.[$(C)_at]', 'ident';", false)]
    [InlineData("EXEC ('EXEC sp_rename ''[$(S)].tray.id'', ''ident'', ''COLUMN''');", true)]
    [InlineData("EXEC sp_rename '[$(S)].other.id', 'ident', 'COLUMN';", false)]
    [InlineData("EXEC sp_rename 'dbo.[$(T)].id', 'ident', 'INDEX';", false)]
    public void A_scripts_own_rename_of_a_column_is_read_by_either_spelling_of_its_table(string script, bool isDoubted) =>
        Assert.Equal(isDoubted, IsDoubted("SELECT id FROM dbo.tray;", ("setup.sql", Setup), ("z.sql", script)));

    /// <summary>A key whose index a variable may name can be disabled by its new name, so a read by it may return more than one row.</summary>
    [Theory]
    [InlineData("$(I)", IrCardinality.Many)]
    [InlineData("$(T)uq", IrCardinality.Many)]
    [InlineData("st$(I)", IrCardinality.Many)]
    [InlineData("$(D).dbo.$(I)", IrCardinality.Many)]
    [InlineData("$(D).far.$(I)", IrCardinality.AtMostOne)]
    public void A_key_renamed_through_a_variable_may_be_disabled_by_its_new_name(string written, IrCardinality expected)
    {
        var doc = InferProcedure.Infer(
            "dbo.look",
            ("look.sql", "CREATE PROCEDURE dbo.look @id int AS SELECT s.id FROM dbo.stock AS s WHERE s.id = @id;"),
            ("setup.sql", "CREATE TABLE dbo.stock (id int NOT NULL CONSTRAINT uq UNIQUE);"),
            ("z.sql", $"EXEC sp_rename '{written}', 'uq2', 'INDEX';\nGO\nALTER INDEX uq2 ON dbo.stock DISABLE;"));

        Assert.Equal(expected, Assert.Single(Assert.Single(doc.Objects).Results!).Cardinality);
    }

    /// <summary>A trigger's insert into the name fires nothing, and its delete the trigger that returns rows.</summary>
    [Theory]
    [InlineData("CREATE SYNONYM dbo.x FOR dbo.tray;")]
    [InlineData("EXEC ('CREATE SYNONYM dbo.x FOR dbo.tray');")]
    [InlineData("EXEC sp_rename N'dbo.tray', N'x';")]
    public void Each_kind_of_write_through_a_name_is_followed(string script) =>
        Assert.True(IsDoubted(
            "SET NOCOUNT ON; INSERT dbo.w VALUES (1); SELECT 1 AS id;",
            ("setup.sql", Setup + "\nCREATE TABLE dbo.w (id int);"),
            ("z.sql", $"{script}\nGO\nCREATE TRIGGER dbo.both ON dbo.w AFTER INSERT AS SET NOCOUNT ON; INSERT dbo.x VALUES (N'a'); DELETE dbo.x;\nGO\nCREATE TRIGGER dbo.leak ON dbo.tray AFTER DELETE {Leak};")));

    /// <summary>An argument written as a name is passed as its text.</summary>
    [Theory]
    [InlineData("EXEC sp_rename [dbo.v], 'v_old';\nGO\nEXEC sp_rename [dbo.w], [v];")]
    [InlineData("EXEC sp_rename \"dbo.v\", \"v_old\";\nGO\nEXEC sp_rename \"dbo.w\", \"v\";")]
    [InlineData("EXEC ('EXEC sp_rename \"dbo.v\", \"v_old\"');\nGO\nEXEC ('EXEC sp_rename \"dbo.w\", \"v\", \"OBJECT\"');")]
    public void A_rename_whose_arguments_are_written_as_names_is_read(string script) =>
        Assert.True(IsDoubted("SELECT id FROM dbo.v;", ("setup.sql", Setup + "\nCREATE VIEW dbo.w AS SELECT id FROM dbo.tray;"), ("z.sql", script)));

    [Theory]
    [InlineData("EXEC ('EXEC (\"ALTER VIEW dbo.v AS SELECT id FROM dbo.tray\")');")]
    [InlineData("EXEC ('EXEC (\"EXEC (''ALTER VIEW dbo.v AS SELECT id FROM dbo.tray'')\")');")]
    public void A_string_in_quotation_marks_in_a_string_is_read(string script) =>
        Assert.True(IsDoubted("SELECT id FROM dbo.v;", ("setup.sql", Setup), ("z.sql", "SET QUOTED_IDENTIFIER OFF;\nGO\n" + script)));

    [Fact]
    public void A_trigger_that_writes_a_name_the_project_gives_nothing_is_followed_once() =>
        Assert.False(IsDoubted(
            "SET NOCOUNT ON; INSERT dbo.gone VALUES (1); SELECT 1 AS id;", ("setup.sql", Setup), ("z.sql", "EXEC ('CREATE TRIGGER dbo.again ON dbo.gone AFTER INSERT AS INSERT dbo.gone VALUES (2)');")));

    [Fact]
    public void A_string_that_a_script_runs_after_the_definition_in_the_same_script_counts() =>
        Assert.True(IsDoubted("SELECT id FROM dbo.v;", ("setup.sql", Setup + "\nEXEC ('ALTER VIEW dbo.v AS SELECT id FROM dbo.tray');")));
}
