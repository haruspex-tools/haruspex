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
    [InlineData("EXEC sp_rename N'dbo.v', N'v_old';")]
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

    [Fact]
    public void A_string_that_a_script_runs_after_the_definition_in_the_same_script_counts() =>
        Assert.True(IsDoubted("SELECT id FROM dbo.v;", ("setup.sql", Setup + "\nEXEC ('ALTER VIEW dbo.v AS SELECT id FROM dbo.tray');")));
}
