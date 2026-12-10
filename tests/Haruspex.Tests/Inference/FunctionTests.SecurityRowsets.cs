using Haruspex.Ir;

namespace Haruspex.Tests.Inference;

public partial class FunctionTests
{
    [Theory]
    [InlineData("sys.fn_my_permissions(NULL, N'DATABASE')")]
    [InlineData("SYS.FN_MY_PERMISSIONS(DEFAULT, DEFAULT)")]
    [InlineData("[sys].[fn_my_permissions](t.ns, N'OBJECT')")]
    [InlineData("fn_my_permissions(t.s, NULL)")]
    public void Fn_my_permissions_gives_its_three_columns_never_null(string call)
    {
        // The_permission_rowsets_have_fixed_columns_whatever_the_level_or_the_databases_collation and
        // Fn_my_permissions_is_never_null_for_any_class_securable_or_caller: the server describes each column as nullable, but no
        // row holds NULL, whatever the arguments; "none" is ''.
        var doc = Procedure($"SELECT p.* FROM dbo.t AS t CROSS APPLY {call} AS p;");
        Assert.Equal(["entity_name", "subentity_name", "permission_name"], Fields(doc).Select(f => f.Name));
        Assert.Equal(["nvarchar(128)", "nvarchar(128)", "nvarchar(60)"], Fields(doc).Select(f => Typed(doc, f.Name!)));
    }

    [Theory]
    [InlineData("sys.fn_builtin_permissions(DEFAULT)")]
    [InlineData("sys.fn_builtin_permissions(NULL)")]
    [InlineData("fn_builtin_permissions(N'SCHEMA')")]
    public void Fn_builtin_permissions_gives_its_six_columns_never_null(string call)
    {
        // The_permission_rowsets_have_fixed_columns_whatever_the_level_or_the_databases_collation and
        // Fn_builtin_permissions_is_never_null_for_any_class.
        var doc = Procedure($"SELECT b.* FROM {call} AS b;");
        Assert.Equal(["class_desc", "permission_name", "type", "covering_permission_name", "parent_class_desc", "parent_covering_permission_name"], Fields(doc).Select(f => f.Name));
        Assert.Equal(["nvarchar(60)", "nvarchar(60)", "varchar(4)", "nvarchar(60)", "nvarchar(60)", "nvarchar(60)"], Fields(doc).Select(f => Typed(doc, f.Name!)));
    }

    [Fact]
    public void A_bare_security_rowset_is_the_servers_whatever_the_project_defines()
    {
        // A_bare_fn_name_is_the_system_rowset_whatever_the_project_defines: without a schema, the server's own is called though dbo
        // and the procedure's schema have functions of those names; named with dbo, the project's is.
        const string Mine = """
            CREATE SCHEMA own;
            GO
            CREATE FUNCTION dbo.fn_my_permissions (@a sysname, @b nvarchar(60)) RETURNS TABLE AS RETURN SELECT 1 AS dbo_mine;
            GO
            CREATE FUNCTION own.fn_my_permissions (@a sysname, @b nvarchar(60)) RETURNS TABLE AS RETURN SELECT 1 AS own_mine;
            GO
            CREATE FUNCTION dbo.fn_builtin_permissions (@a nvarchar(60)) RETURNS TABLE AS RETURN SELECT 1 AS dbo_builtin;
            GO
            CREATE FUNCTION own.fn_builtin_permissions (@a nvarchar(60)) RETURNS TABLE AS RETURN SELECT 1 AS own_builtin;
            GO
            CREATE FUNCTION dbo.fn_get_audit_file (@a nvarchar(260), @b nvarchar(260), @c bigint) RETURNS TABLE AS RETURN SELECT 1 AS dbo_audit;
            GO
            """;
        static IrDocument Own(string body) => InferProcedure.Infer("own.p", ("tables.sql", Tables), ("mine.sql", Mine), ("p.sql", $"CREATE PROCEDURE own.p AS\n{body}"));

        var mine = Own("SELECT p.permission_name FROM fn_my_permissions(NULL, N'DATABASE') AS p;");
        Assert.Equal("nvarchar(60)", Typed(mine, "permission_name"));
        var builtin = Own("SELECT b.type FROM fn_builtin_permissions(DEFAULT) AS b;");
        Assert.Equal("varchar(4)", Typed(builtin, "type"));
        var audit = Own("DECLARE @f nvarchar(260) = N'x'; SELECT a.event_time FROM fn_get_audit_file(@f, DEFAULT, DEFAULT) AS a;");
        Assert.Equal("unknown: unsupported-source", Typed(audit, "event_time"));
        var project = Own("SELECT p.dbo_mine, b.dbo_builtin FROM dbo.fn_my_permissions(NULL, N'DATABASE') AS p CROSS JOIN dbo.fn_builtin_permissions(NULL) AS b;");
        Assert.Equal("int", Typed(project, "dbo_mine"));
        Assert.Equal("int", Typed(project, "dbo_builtin"));
    }

    [Fact]
    public void A_variable_passed_to_a_bare_security_rowset_takes_no_type_from_the_projects_function_of_that_name()
    {
        // A_bare_fn_name_is_the_system_rowset_whatever_the_project_defines: the call is the server's, so the project's
        // dbo.fn_my_permissions, whose parameters are int, says nothing of what a query file passes it; named with dbo, it does.
        const string Schema = InferQuery.Shop + """

            GO
            CREATE FUNCTION dbo.fn_my_permissions (@a int, @b int) RETURNS TABLE AS RETURN SELECT 1 AS mine;
            """;
        Assert.Equal(["@who unknown"], InferQuery.Infer(Schema, "SELECT p.permission_name FROM fn_my_permissions(@who, N'OBJECT') AS p;").Parameters());
        Assert.Equal(["@who int"], InferQuery.Infer(Schema, "SELECT p.mine FROM dbo.fn_my_permissions(@who, 1) AS p;").Parameters());
    }

    [Theory]
    [InlineData("sys.fn_get_audit_file(N'x', DEFAULT, DEFAULT)")]
    [InlineData("fn_get_audit_file(N'x', NULL, NULL)")]
    public void Fn_get_audit_file_is_unknown_since_its_columns_depend_on_the_servers_version(string call)
    {
        // Fn_get_audit_file_gives_the_columns_of_the_servers_version_whatever_the_level: what it gives depends on the server's
        // version, which a project doesn't record.
        var doc = Procedure($"SELECT a.event_time FROM {call} AS a;");
        Assert.Equal("unknown: unsupported-source", Typed(doc, "event_time"));
        Assert.Contains(doc.Unknowns, u => u.Detail.Contains("depend on the version of SQL Server", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("SELECT p.permission_name FROM sys.fn_my_permissions(NULL) AS p;")]
    [InlineData("SELECT b.type FROM sys.fn_builtin_permissions() AS b;")]
    [InlineData("SELECT b.type FROM sys.fn_builtin_permissions(DEFAULT) AS b(class_desc, permission_name, type, a, b, c);")]
    [InlineData("SELECT p.permission_name FROM master.sys.fn_my_permissions(NULL, N'DATABASE') AS p;")]
    [InlineData("SELECT p.permission_name FROM ::fn_my_permissions(NULL, N'DATABASE') AS p;")]
    public void A_security_rowset_called_as_the_server_refuses_or_not_modelled_is_unknown(string body) =>
        // The wrong number of arguments (313, 8144) and a column list (317) are refused; a name with a database isn't modelled;
        // the ::fn_ form is refused at every level (The_security_rowsets_are_there_at_every_compatibility_level_and_the_colon_form_at_none).
        Unknown(Procedure(body), body.Contains("b.type", StringComparison.Ordinal) ? "type" : "permission_name");
}
