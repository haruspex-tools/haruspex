using Haruspex.Cli;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

/// <summary>
/// A name SQL Server keeps for an object of its own never means the project's
/// (docs/decisions/0290-a-name-the-server-keeps-for-itself-is-never-the-project-s.md). What the server does with each is observed in
/// <c>ServerNameObservationTests</c>.
/// </summary>
public class ServerNameTests
{
    private const string IgnoringCase = "SQL_Latin1_General_CP1_CI_AS";
    private const string ByCase = "Latin1_General_100_CS_AS";

    private static SqlProject Load(string? collation, params string[] batches)
    {
        using var folder = new TempDirectory();
        folder.File("db.sql", string.Join("\nGO\n", ["CREATE SCHEMA shop;", .. batches]));
        return SqlProject.Load(folder.Path, collation, catalogCollation: collation is null ? null : CatalogCollations.DatabaseDefault);
    }

    private static IrDocument Infer(SqlProject project) => project.Infer(project.Procedures).Expected();

    /// <summary>What <c>dbo.p</c> returns: its columns' names, or the reason its results or its first column are unknown.</summary>
    private static string Returned(string? collation, string body, params string[] batches)
    {
        var doc = Infer(Load(collation, [.. batches, $"CREATE PROCEDURE dbo.p AS {body}"]));
        return doc.Unknowns.FirstOrDefault(u => u.Object == "dbo.p") is { } unknown ? unknown.Reason.ToString()
            : string.Join(",", (Object(doc, "dbo.p").Results ?? []).SelectMany(r => Fields(doc, r.Type)).Select(f => f.Name));
    }

    private static string[] Codes(SqlProject project) => [.. project.Diagnostics.Select(d => d.Code.ToString())];

    [Theory]
    [InlineData("dbo.sysfiles", "UnresolvedTable")]
    [InlineData("sysfiles", "UnresolvedTable")]
    [InlineData("dbo.SysFiles", "UnresolvedTable")]
    [InlineData("shop.sysfiles", "mine")]
    [InlineData("dbo.sp_who", "UnresolvedTable")]
    [InlineData("sp_who", "UnresolvedTable")]
    [InlineData("shop.sp_who", "mine")]
    [InlineData("dbo.xp_dirtree", "mine")]
    [InlineData("xp_dirtree", "UnresolvedTable")]
    [InlineData("dbo.fn_helpcollations", "mine")]
    [InlineData("fn_helpcollations", "UnresolvedTable")]
    [InlineData("dbo.sysfiles2", "mine")]
    // A trailing blank counts in a view's name, and not in a procedure's.
    [InlineData("dbo.[sysfiles ]", "mine")]
    [InlineData("dbo.[sp_who ]", "UnresolvedTable")]
    [InlineData("dbo.sp_get_orders", "mine")]
    public void A_read_by_a_name_the_server_keeps_has_no_type(string read, string expected)
    {
        var parts = read.Split('.');
        var table = parts.Length == 2 ? read : $"dbo.{read}";
        Assert.Equal(expected, Returned(IgnoringCase, $"SELECT mine FROM {read};", $"CREATE TABLE {table} (mine int NOT NULL);"));
    }

    [Theory]
    [InlineData("dbo.fn_helpcollations()", "mine")]
    [InlineData("fn_helpcollations()", "UnresolvedTable")]
    [InlineData("dbo.sp_who()", "UnresolvedTable")]
    [InlineData("dbo.sysfiles()", "UnresolvedTable")]
    [InlineData("shop.sysfiles()", "mine")]
    public void A_call_in_from_by_a_name_the_server_keeps_has_no_type(string call, string expected)
    {
        var function = call.Contains('.', StringComparison.Ordinal) ? call : $"dbo.{call}";
        Assert.Equal(expected, Returned(IgnoringCase, $"SELECT * FROM {call};", $"CREATE FUNCTION {function} RETURNS TABLE AS RETURN SELECT 1 AS mine;"));
    }

    [Fact]
    public void A_scalar_function_by_a_name_the_server_keeps_has_no_type() =>
        Assert.Equal("UnsupportedExpression", Returned(IgnoringCase, "SELECT dbo.sp_who() AS mine;", "CREATE FUNCTION dbo.sp_who() RETURNS int AS BEGIN RETURN 1; END;"));

    [Theory]
    [InlineData("SELECT mine FROM shop.s;")]
    [InlineData("INSERT dbo.sysfiles (mine) OUTPUT inserted.mine VALUES (1);")]
    [InlineData("UPDATE dbo.sysfiles SET mine = 2 OUTPUT inserted.mine;")]
    [InlineData("WITH c AS (SELECT mine FROM dbo.sysfiles) SELECT mine FROM c;")]
    public void A_synonym_a_write_and_a_cte_reach_the_servers_too(string body) =>
        Assert.NotEqual("mine", Returned(IgnoringCase, body, "CREATE TABLE dbo.sysfiles (mine int NOT NULL);", "CREATE SYNONYM shop.s FOR dbo.sysfiles;"));

    [Theory]
    [InlineData("WITH sysfiles AS (SELECT 1 AS mine) SELECT mine FROM sysfiles;")]
    [InlineData("TRUNCATE TABLE dbo.sysfiles; SELECT 1 AS mine;")]
    public void A_cte_and_a_truncate_mean_what_they_say(string body) =>
        Assert.Equal("mine", Returned(IgnoringCase, body, "CREATE TABLE dbo.sysfiles (other int NOT NULL);"));

    [Theory]
    // Turkish keeps I apart from i, so SYSFILES is the project's there; haruspex doesn't claim it.
    [InlineData("Turkish_CI_AS", "SYSFILES", "UnresolvedTable")]
    [InlineData("Turkish_CI_AS", "sysfiles", "UnresolvedTable")]
    [InlineData("Latin1_General_BIN2", "SYSFILES", "mine")]
    [InlineData("Latin1_General_BIN2", "sysfiles", "UnresolvedTable")]
    [InlineData(null, "SYSFILES", "UnresolvedTable")]
    // The server never takes an accent for none, whatever the collation does; haruspex doesn't claim it.
    [InlineData("Latin1_General_100_CI_AI", "sp_whó", "UnresolvedTable")]
    public void The_databases_collation_compares_the_name(string? collation, string name, string expected) =>
        Assert.Equal(expected, Returned(collation, $"SELECT mine FROM dbo.{name};", $"CREATE TABLE dbo.{name} (mine int NOT NULL);"));

    [Theory]
    [InlineData(IgnoringCase, "shop.sp_who", "shop.sp_who", "mine")]
    [InlineData(IgnoringCase, "shop.sp_releaseapplock", "shop.sp_releaseapplock", "mine")]
    [InlineData(IgnoringCase, "shop.sp_executesql", "shop.sp_executesql", "mine")]
    [InlineData(IgnoringCase, "dbo.xp_dirtree", "dbo.xp_dirtree", "mine")]
    [InlineData(IgnoringCase, "dbo.xp_dirtree", "xp_dirtree", "SystemProcedure")]
    [InlineData(IgnoringCase, "dbo.sp_who", "dbo.sp_who", "SystemProcedure")]
    [InlineData(IgnoringCase, "dbo.sp_who", "sp_who", "SystemProcedure")]
    [InlineData(IgnoringCase, "dbo.sp_get_orders", "dbo.sp_get_orders", "SystemProcedure")]
    [InlineData(IgnoringCase, "dbo.sysfiles", "dbo.sysfiles", "MissingProcedure")]
    [InlineData(IgnoringCase, "dbo.fn_helpcollations", "dbo.fn_helpcollations", "mine")]
    [InlineData(IgnoringCase, "dbo.fn_helpcollations", "fn_helpcollations", "SystemProcedure")]
    [InlineData(IgnoringCase, "dbo.[ｓｐ＿releaseapplock]", "dbo.[ｓｐ＿releaseapplock]", "SystemProcedure")]
    // The catalogue's: no result set.
    [InlineData(IgnoringCase, "dbo.sp_releaseapplock", "dbo.sp_releaseapplock", "")]
    [InlineData(ByCase, "dbo.SP_RELEASEAPPLOCK", "dbo.SP_RELEASEAPPLOCK", "mine")]
    [InlineData(null, "dbo.SP_RELEASEAPPLOCK", "dbo.SP_RELEASEAPPLOCK", "SystemProcedure")]
    public void An_exec_runs_the_projects_procedure_only_where_the_name_is_the_projects(string? collation, string defined, string run, string expected) =>
        Assert.Equal(expected, Returned(collation, $"EXEC {run};", $"CREATE PROCEDURE {defined} AS SELECT 1 AS mine;"));

    [Fact]
    public void An_exec_in_a_schema_that_has_no_such_procedure_is_of_a_missing_one() =>
        Assert.Equal("MissingProcedure", Returned(IgnoringCase, "EXEC shop.sp_releaseapplock;"));

    [Theory]
    [InlineData("dbo.sp_who")]
    [InlineData("dbo.SP_Who")]
    [InlineData("dbo.sysfiles")]
    public void A_procedure_no_call_can_run_is_left_out_with_a_warning(string name)
    {
        var project = Load(IgnoringCase, $"CREATE PROCEDURE {name} @a int AS SELECT 1 AS mine;", "CREATE PROCEDURE dbo.p AS SELECT 1 AS one;");

        Assert.Equal(["HAR1029"], Codes(project));
        Assert.Equal(["dbo.p"], Infer(project).Objects.Select(o => o.Id));
    }

    [Theory]
    [InlineData(null, "dbo.SP_WHO")]
    [InlineData(IgnoringCase, "dbo.[ｓｐ＿who]")]
    [InlineData("Latin1_General_100_CI_AI", "dbo.sp_whó")]
    public void A_procedure_whose_name_may_be_the_servers_claims_nothing(string? collation, string name)
    {
        var project = Load(collation, $"CREATE PROCEDURE {name} @a int, @b varchar(9) OUTPUT AS SELECT 1 AS mine;");
        var only = Assert.Single(Infer(project).Objects);

        Assert.Equal(["HAR1029"], Codes(project));
        Assert.Contains("may not be what a call runs", project.Diagnostics[0].Message, StringComparison.Ordinal);
        Assert.Null(only.Results);
        Assert.All(only.Parameters, p => Assert.Equal(IrUnknownReason.SystemProcedure, Assert.IsType<IrUnknownType>(p.Type).Reason));
    }

    [Theory]
    [InlineData("CREATE TABLE dbo.sysfiles (mine int);", "SQL Server uses its own view sysfiles by this name, so dbo.sysfiles can't be read. What names it has no type. Rename it, or move it to another schema.")]
    [InlineData("CREATE VIEW dbo.sysusers AS SELECT 1 AS mine;", "SQL Server uses its own view sysusers by this name, so dbo.sysusers can't be read. What names it has no type. Rename it, or move it to another schema.")]
    [InlineData("CREATE FUNCTION dbo.sp_who() RETURNS int AS BEGIN RETURN 1; END;", "SQL Server has a procedure of its own named sp_who, in some versions or all, and looks for that one by this name, so dbo.sp_who can't be called. What names it has no type. Rename it, or move it to another schema.")]
    [InlineData("CREATE PROCEDURE dbo.sp_who AS SELECT 1 AS mine;", "SQL Server has a procedure of its own named sp_who, in some versions or all, and looks for that one by this name, so dbo.sp_who can't be run. It has no schemas and no function. Rename it, or move it to another schema.")]
    public void The_warning_says_what_the_server_does_and_what_to_do(string definition, string message) =>
        Assert.Equal(message, Assert.Single(Load(IgnoringCase, definition).Diagnostics).Message);

    [Theory]
    [InlineData("CREATE TABLE shop.sysfiles (mine int);")]
    [InlineData("CREATE PROCEDURE shop.sp_who AS SELECT 1 AS mine;")]
    [InlineData("CREATE PROCEDURE dbo.xp_dirtree AS SELECT 1 AS mine;")]
    [InlineData("CREATE FUNCTION dbo.fn_helpcollations() RETURNS TABLE AS RETURN SELECT 1 AS mine;")]
    [InlineData("CREATE PROCEDURE dbo.sp_get_orders AS SELECT 1 AS mine;")]
    [InlineData("CREATE SEQUENCE dbo.sysfiles AS int;")]
    public void An_object_that_its_dbo_name_reaches_has_no_warning(string definition) =>
        Assert.Empty(Load(IgnoringCase, definition).Diagnostics);

    [Fact]
    public void The_list_is_in_order_and_each_name_once()
    {
        Assert.Equal(ServerNames.All.Order(StringComparer.Ordinal), ServerNames.All);
        Assert.Equal(38, ServerNames.All.Count(n => n.StartsWith("sys", StringComparison.Ordinal)));
        Assert.All(ServerNames.All, n => Assert.Matches("^(sp_|xp_|fn_|sys)", n));
    }
}
