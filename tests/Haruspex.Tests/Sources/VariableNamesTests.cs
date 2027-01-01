using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Sources;
using Haruspex.SqlServer.Sources.Projects;

namespace Haruspex.Tests.Sources;

/// <summary>
/// An object that another statement names through a SQLCMD variable nothing sets, <c>[$(Schema)].stock</c>, which the deployment may make the same object
/// (<c>docs/decisions/0217-what-the-project-s-code-does-counts-wherever-it-is-written.md</c>). What the server does once the variable has its value is observed in
/// <c>SqlcmdVariableObservationTests</c>.
/// </summary>
public class VariableNamesTests
{
    private const string Xsd = "N'<xsd:schema xmlns:xsd=\"http://www.w3.org/2001/XMLSchema\"><xsd:element name=\"a\" type=\"xsd:int\"/></xsd:schema>'";

    /// <summary>One object of each kind, each in a file of its own but for the table and its trigger.</summary>
    private static readonly (string File, string Sql)[] Objects =
    [
        ("bin.sql", "CREATE TABLE dbo.bin (id int NOT NULL PRIMARY KEY, qty int NOT NULL);\nGO\nCREATE TABLE dbo.tray (id int NOT NULL);\n"),
        ("view.sql", "CREATE VIEW dbo.v AS SELECT id FROM dbo.bin;\n"),
        ("procedure.sql", "CREATE PROCEDURE dbo.p AS SELECT id FROM dbo.bin;\n"),
        ("function.sql", "CREATE FUNCTION dbo.f() RETURNS TABLE AS RETURN SELECT id FROM dbo.bin;\n"),
        ("synonym.sql", "CREATE SYNONYM dbo.s FOR dbo.bin;\n"),
        ("sequence.sql", "CREATE SEQUENCE dbo.q AS int;\n"),
        ("type.sql", "CREATE TYPE dbo.t FROM int NOT NULL;\n"),
        ("collection.sql", $"CREATE XML SCHEMA COLLECTION dbo.x AS {Xsd};\n"),
    ];

    private static DatabaseModel Read(params (string File, string Sql)[] files)
    {
        using var folder = new TempDirectory();
        foreach (var (file, sql) in files)
            folder.File(file, sql);
        var read = SqlScriptFolder.Read(folder.Path);
        Assert.DoesNotContain(read.Diagnostics, d => d.IsError);
        return read.Model;
    }

    /// <summary>The kinds of object of which <paramref name="script"/> leaves the definition in doubt, beside one of each.</summary>
    private static string Doubted(string script) => Doubted(Read([.. Objects, ("z.sql", script)]), "dbo");

    private static string Doubted(DatabaseModel model, string schema)
    {
        ObjectName Named(string name) => new(schema, name);
        var kinds = new (string Kind, bool IsDoubted)[]
        {
            ("table", model.FindTableRedefinition(Named("bin")) is not null),
            ("view", model.Views.Any(v => v.Name == Named("v") && v.Redefinition is not null)),
            ("procedure", model.FindProcedure(Named("p"))?.Redefinition is not null),
            ("function", model.FindFunction(Named("f"))?.Redefinition is not null),
            ("synonym", model.Replaced(NameSet.Objects, Named("s")) is not null),
            ("sequence", model.Replaced(NameSet.Objects, Named("q")) is not null),
            ("type", model.Replaced(NameSet.Types, Named("t")) is not null),
            ("collection", model.Replaced(NameSet.XmlSchemaCollections, Named("x")) is not null),
        };
        return string.Join(" ", kinds.Where(k => k.IsDoubted).Select(k => k.Kind));
    }

    public static TheoryData<string, string> Statements => new()
    {
        // Each kind, by each statement that may change it.
        { "ALTER VIEW [$(S)].v AS SELECT N'x' AS id;", "view" },
        { "CREATE OR ALTER VIEW [$(S)].v AS SELECT N'x' AS id;", "view" },
        { "DROP VIEW IF EXISTS [$(S)].v;\nGO\nCREATE VIEW [$(S)].v AS SELECT N'x' AS id;", "view" },
        { "ALTER PROCEDURE [$(S)].p AS SELECT N'x' AS id;", "procedure" },
        { "CREATE OR ALTER PROCEDURE [$(S)].p AS SELECT N'x' AS id;", "procedure" },
        { "IF OBJECT_ID(N'[$(S)].p') IS NOT NULL DROP PROCEDURE [$(S)].p;\nGO\nCREATE PROCEDURE [$(S)].p AS SELECT N'x' AS id;", "procedure" },
        { "ALTER FUNCTION [$(S)].f() RETURNS TABLE AS RETURN SELECT N'x' AS id;", "function" },
        { "CREATE OR ALTER FUNCTION [$(S)].f() RETURNS TABLE AS RETURN SELECT N'x' AS id;", "function" },
        { "DROP FUNCTION IF EXISTS [$(S)].f;\nGO\nCREATE FUNCTION [$(S)].f() RETURNS TABLE AS RETURN SELECT N'x' AS id;", "function" },
        { "DROP TABLE IF EXISTS [$(S)].bin;\nCREATE TABLE [$(S)].bin (id varchar(5) NOT NULL);", "table" },
        { "DROP SYNONYM IF EXISTS [$(S)].s;\nCREATE SYNONYM [$(S)].s FOR dbo.tray;", "synonym" },
        { "DROP SYNONYM IF EXISTS [$(S)].s;\nCREATE TABLE [$(S)].s (id varchar(5) NOT NULL);", "synonym" },
        { "DROP SEQUENCE IF EXISTS [$(S)].q;\nCREATE SEQUENCE [$(S)].q AS bigint;", "sequence" },
        { "DROP TYPE IF EXISTS [$(S)].t;\nCREATE TYPE [$(S)].t FROM varchar(5) NOT NULL;", "type" },
        { $"DROP XML SCHEMA COLLECTION [$(S)].x;\nCREATE XML SCHEMA COLLECTION [$(S)].x AS {Xsd};", "collection" },

        // The variable in the name, as part of it, and a DROP by the plain name beside a CREATE through one.
        { "ALTER VIEW dbo.[$(V)] AS SELECT N'x' AS id;", "view" },
        { "DROP SYNONYM IF EXISTS dbo.[$(Any)];\nCREATE SYNONYM dbo.[$(Any)] FOR dbo.tray;", "synonym sequence" },
        { "DROP SYNONYM IF EXISTS dbo.s;\nGO\nCREATE SYNONYM [$(S)].s FOR dbo.tray;", "synonym" },

        // In a body, where it may run at any time.
        { "CREATE PROCEDURE dbo.change AS EXEC (N'ALTER VIEW [$(S)].v AS SELECT 2 AS id');", "view" },
        { "CREATE PROCEDURE dbo.change AS EXEC (N'ALTER PROCEDURE [$(P)] AS SELECT 2 AS id');", "procedure" },
        { "CREATE PROCEDURE dbo.change AS BEGIN DROP SEQUENCE [$(S)].q; CREATE SEQUENCE [$(S)].q AS bigint; END;", "sequence" },
        { "CREATE PROCEDURE dbo.change AS BEGIN DROP SYNONYM [$(S)].s; CREATE SYNONYM [$(S)].s FOR dbo.tray; END;", "synonym" },

        // What the name can't be, or what is refused where the object is there.
        { "ALTER VIEW [$(S)].other AS SELECT N'x' AS id;", "" },
        { "ALTER VIEW dbo.[$(V)_x] AS SELECT N'x' AS id;", "" },
        { "ALTER VIEW far.[$(V)] AS SELECT N'x' AS id;", "" },
        { "ALTER PROCEDURE [$(S)].v AS SELECT N'x' AS id;", "" },
        { "CREATE VIEW [$(S)].v AS SELECT N'x' AS id;", "" },
        { "CREATE PROCEDURE [$(S)].p AS SELECT N'x' AS id;", "" },
        { "CREATE TABLE [$(S)].bin (id varchar(5) NOT NULL);", "" },
        { "CREATE SYNONYM [$(S)].s FOR dbo.tray;", "" },
        { "CREATE SEQUENCE [$(S)].q AS bigint;", "" },
        { "CREATE TYPE [$(S)].t FROM varchar(5) NOT NULL;", "" },
        { "DROP SYNONYM IF EXISTS [$(S)].s;", "" },
        { "DROP TYPE IF EXISTS [$(S)].t;", "" },
        { ":setvar S far\nALTER VIEW [$(S)].v AS SELECT N'x' AS id;", "" },
        { "DROP TRIGGER IF EXISTS [$(S)].tr;", "" },
    };

    [Theory]
    [MemberData(nameof(Statements))]
    public void A_statement_through_a_variable_counts_for_each_object_it_may_name(string script, string doubted) => Assert.Equal(doubted, Doubted(script));

    [Theory]
    [InlineData("DROP VIEW IF EXISTS [$(S)].v;\nGO\nCREATE VIEW dbo.v AS SELECT id FROM dbo.bin;", "view.sql", "")]
    [InlineData("CREATE VIEW dbo.v AS SELECT id FROM dbo.bin;\nGO\nDROP VIEW IF EXISTS [$(S)].v;", "view.sql", "view")]
    [InlineData("DROP PROCEDURE IF EXISTS [$(S)].p;\nGO\nCREATE PROCEDURE dbo.p AS SELECT id FROM dbo.bin;", "procedure.sql", "")]
    [InlineData("DROP SYNONYM IF EXISTS [$(S)].s;\nCREATE SYNONYM [$(S)].s FOR dbo.tray;\nGO\nDROP SYNONYM IF EXISTS dbo.s;\nCREATE SYNONYM dbo.s FOR dbo.bin;", "synonym.sql", "")]
    [InlineData("DROP SYNONYM IF EXISTS dbo.s;\nCREATE SYNONYM dbo.s FOR dbo.bin;\nGO\nDROP SYNONYM IF EXISTS [$(S)].s;\nCREATE SYNONYM [$(S)].s FOR dbo.tray;", "synonym.sql", "synonym")]
    [InlineData("DROP TABLE IF EXISTS [$(S)].bin;\nCREATE TABLE dbo.bin (id int NOT NULL PRIMARY KEY, qty int NOT NULL);\nCREATE TABLE dbo.tray (id int NOT NULL);", "bin.sql", "")]
    public void A_drop_through_a_variable_before_the_definition_in_its_script_leaves_it(string script, string file, string doubted) =>
        Assert.Equal(doubted, Doubted(Read([.. Objects.Where(o => o.File != file), (file, script)]), "dbo"));

    [Fact]
    public void Objects_that_a_source_names_alike_through_one_variable_throughout_are_not_doubted()
    {
        (string File, string Sql)[] through = [.. Objects.Select(o => (o.File, o.Sql.Replace("dbo.", "[$(S)].", StringComparison.Ordinal)))];

        Assert.Equal("", Doubted(Read(through), "$(S)"));
    }

    [Theory]
    [InlineData("ALTER VIEW dbo.v AS SELECT N'x' AS id;", "view")]
    [InlineData("ALTER VIEW [$(Other)].v AS SELECT N'x' AS id;", "view")]
    [InlineData("CREATE OR ALTER PROCEDURE dbo.p AS SELECT N'x' AS id;", "procedure")]
    [InlineData("DROP TABLE IF EXISTS dbo.bin;\nCREATE TABLE dbo.bin (id varchar(5));", "table")]
    [InlineData("DROP SYNONYM IF EXISTS dbo.s;\nCREATE SYNONYM dbo.s FOR dbo.tray;", "synonym")]
    [InlineData("DROP TYPE IF EXISTS dbo.t;\nCREATE TYPE dbo.t FROM varchar(5) NOT NULL;", "type")]
    [InlineData("CREATE VIEW dbo.v AS SELECT N'x' AS id;", "")]
    [InlineData("ALTER VIEW dbo.other AS SELECT N'x' AS id;", "")]
    public void An_object_defined_through_a_variable_may_be_the_one_another_statement_names(string script, string doubted)
    {
        (string File, string Sql)[] through = [.. Objects.Select(o => (o.File, o.Sql.Replace("dbo.", "[$(S)].", StringComparison.Ordinal)))];

        Assert.Equal(doubted, Doubted(Read([.. through, ("z.sql", script)]), "$(S)"));
    }

    [Fact]
    public void An_object_defined_through_a_variable_may_be_the_one_a_deployment_script_names()
    {
        using var folder = new TempDirectory();
        folder.File("view.sql", "CREATE VIEW [$(S)].v AS SELECT 1 AS id;");
        folder.File("other.sql", "CREATE VIEW dbo.[$(S)_w] AS SELECT 1 AS id;");
        folder.File("after.sql", "ALTER VIEW dbo.v AS SELECT N'x' AS id;\nGO\nALTER VIEW dbo.a_w AS SELECT N'x' AS id;");
        folder.File("db.sqlproj", """<Project Sdk="Microsoft.Build.Sql/1.0.0"><ItemGroup><Build Remove="after.sql" /><PostDeploy Include="after.sql" /></ItemGroup></Project>""");

        Assert.All(SqlProjectReader.Read(Path.Combine(folder.Path, "db.sqlproj")).Model.Views, v => Assert.NotNull(v.Redefinition));
    }

    // Any value of a variable may be the name of the project's own synonym, and two variables may hold one value.
    [Theory]
    [InlineData("CREATE SYNONYM dbo.[$(First)] FOR dbo.tray;\nGO\nCREATE SYNONYM dbo.[$(Second)] FOR dbo.bin;", false)]
    [InlineData("DROP SYNONYM dbo.[$(First)];\nGO\nCREATE SYNONYM dbo.[$(First)] FOR dbo.tray;", true)]
    [InlineData("DROP SYNONYM dbo.[$(First)];\nGO\nCREATE SYNONYM dbo.[$(Second)] FOR dbo.tray;", true)]
    [InlineData("DROP SYNONYM dbo.s;\nGO\nCREATE SYNONYM dbo.[$(First)] FOR dbo.tray;", true)]
    [InlineData("DROP SYNONYM far.[$(First)];\nGO\nCREATE SYNONYM far.[$(First)] FOR dbo.tray;", false)]
    [InlineData("EXEC (N'DROP SYNONYM dbo.[$(First)]; CREATE SYNONYM dbo.[$(Second)] FOR dbo.tray;');", true)]
    public void A_deployment_script_s_synonyms_through_variables_stop_no_run_and_leave_only_a_synonym_in_doubt(string after, bool doubted)
    {
        var read = Deployed(after);

        Assert.DoesNotContain(read.Diagnostics, d => d.Code == SourceCodes.DefinedTwice);
        Assert.Equal(doubted, read.Model.Replaced(NameSet.Objects, new ObjectName("dbo", "s")) is not null);
        Assert.Null(read.Model.Replaced(NameSet.Objects, new ObjectName("dbo", "bin")));
    }

    [Fact]
    public void One_variable_s_synonym_for_two_targets_is_an_error_whatever_its_case() => Assert.Contains(
        Deployed("CREATE SYNONYM dbo.[$(First)] FOR dbo.tray;\nGO\nCREATE SYNONYM dbo.[$(FIRST)] FOR dbo.bin;").Diagnostics,
        d => d.Code == SourceCodes.DefinedTwice);

    private static SqlProjectReadResult Deployed(string after)
    {
        using var folder = new TempDirectory();
        folder.File("schema.sql", "CREATE TABLE dbo.bin (qty int);\nGO\nCREATE TABLE dbo.tray (qty nvarchar(9));\nGO\nCREATE SYNONYM dbo.s FOR dbo.bin;");
        folder.File("after.sql", after);
        folder.File("db.sqlproj", """<Project Sdk="Microsoft.Build.Sql/1.0.0"><ItemGroup><Build Remove="after.sql" /><PostDeploy Include="after.sql" /></ItemGroup></Project>""");
        return SqlProjectReader.Read(Path.Combine(folder.Path, "db.sqlproj"));
    }

    [Theory]
    [InlineData("[$(S)].bin.qty", "table")]
    [InlineData("$(S).bin.qty", "table")]
    [InlineData("$(T).qty", "table view")]
    [InlineData("dbo.b$(T).qty", "table")]
    [InlineData("[$(S)].other.qty", "")]
    [InlineData("far.$(T).qty", "")]
    public void A_column_that_a_body_renames_through_a_variable_leaves_each_object_it_may_be_of_in_doubt(string column, string doubted) =>
        Assert.Equal(doubted, Doubted($"CREATE PROCEDURE dbo.change AS EXEC sp_rename N'{column}', N'count', 'COLUMN';"));

    [Theory]
    [InlineData("dbo", "[$(S)].ck_qty", false)]
    [InlineData("dbo", "dbo.ck_$(Name)", false)]
    [InlineData("dbo", "[$(S)].ck_other", true)]
    [InlineData("[$(S)]", "dbo.ck_qty", false)]
    public void A_check_that_a_body_renames_through_a_variable_may_be_turned_off_by_its_new_name(string schema, string check, bool holds)
    {
        var model = Read(
            ("bin.sql", $"CREATE TABLE {schema}.bin (qty int NOT NULL CONSTRAINT ck_qty CHECK (qty < 6));"),
            ("z.sql", $"CREATE PROCEDURE dbo.change AS EXEC sp_rename N'{check}', N'ck_new', 'OBJECT';"));

        Assert.Equal(holds, model.Tables.Single().Checks[0].DisabledAt is null);
    }

    [Theory]
    [InlineData("[$(S)].pk_bin", 1)]
    [InlineData("dbo.pk_$(Name)", 1)]
    [InlineData("dbo.pk_other_$(Name)", 0)]
    public void A_key_that_a_body_renames_through_a_variable_may_be_disabled_by_its_new_name(string key, int disabled)
    {
        var model = Read(
            ("bin.sql", "CREATE TABLE dbo.bin (id int NOT NULL CONSTRAINT pk_bin PRIMARY KEY);"),
            ("z.sql", $"CREATE PROCEDURE dbo.change AS EXEC sp_rename N'{key}', N'pk_new', 'OBJECT';"));

        Assert.Equal(1 - disabled, model.Tables.Single().UniqueKeys.Count(k => k.DisabledAt is null));
    }

    [Theory]
    [InlineData("[$(V)]", true)]
    [InlineData("[$(V)_x]", false)]
    public void A_body_s_name_without_a_schema_may_be_of_an_object_in_any(string named, bool doubted)
    {
        var model = Read(("view.sql", "CREATE VIEW far.v AS SELECT 1 AS id;"), ("z.sql", $"CREATE PROCEDURE dbo.change AS EXEC (N'ALTER VIEW {named} AS SELECT 2 AS id');"));

        Assert.Equal(doubted, model.Views.Single().Redefinition is not null);
    }

    [Theory]
    [InlineData("dbo.$(T)", true)]
    [InlineData("dbo.b$(T)", true)]
    [InlineData("dbo.t$(T)", false)]
    public void An_object_that_a_script_renames_through_a_variable_may_not_stand(string renamed, bool doubted)
    {
        var model = Read(("bin.sql", "CREATE TABLE dbo.bin (id int NOT NULL);"), ("z.sql", $"EXEC sp_rename N'{renamed}', N'old';"));

        Assert.Equal(doubted, model.Tables.Single().MayNotStand is not null);
    }

    [Theory]
    [InlineData("CREATE VIEW [$(S)].[$(V)] AS SELECT 1 AS id;", true)]
    [InlineData("CREATE VIEW dbo.[v$(V)] AS SELECT 1 AS id;", true)]
    [InlineData("CREATE VIEW dbo.[w$(V)] AS SELECT 1 AS id;", false)]
    public void A_deployment_script_that_can_t_be_read_may_name_an_object_defined_through_a_variable(string view, bool doubted)
    {
        using var folder = new TempDirectory();
        folder.File("view.sql", view);
        folder.File("after.sql", "ALTER VIEW dbo.v1 AS SELECT N'x' AS id FROM;");
        folder.File("db.sqlproj", """<Project Sdk="Microsoft.Build.Sql/1.0.0"><ItemGroup><Build Remove="after.sql" /><PostDeploy Include="after.sql" /></ItemGroup></Project>""");

        Assert.Equal(doubted, SqlProjectReader.Read(Path.Combine(folder.Path, "db.sqlproj")).Model.Views.Single().Redefinition is not null);
    }

    [Fact]
    public void The_reason_names_the_statement_and_the_variable()
    {
        var model = Read([.. Objects, ("z.sql", "ALTER VIEW [$(S)].v AS SELECT N'x' AS id;")]);

        Assert.Equal(
            "dbo.v may be changed by ALTER VIEW at z.sql:1:1: a SQLCMD variable that nothing sets is part of one of the two names, so which definition applies isn't known.",
            Redefinitions.Why(model.Views.Single(v => v.Name.Schema == "dbo").Redefinition!));
    }

    [Theory]
    [InlineData("CREATE TRIGGER [$(S)].tr ON [$(S)].bin AFTER INSERT AS SELECT 7 AS leaked;", true)]
    [InlineData("ALTER TRIGGER [$(S)].tr ON [$(S)].bin AFTER INSERT AS SELECT 7 AS leaked;", true)]
    [InlineData("CREATE TRIGGER dbo.tr ON dbo.[$(T)] AFTER INSERT AS SELECT 7 AS leaked;", true)]
    [InlineData("CREATE TRIGGER [$(S)].tr ON [$(S)].bin AFTER INSERT AS SELECT 7 AS leaked;\nGO\nDROP TRIGGER [$(S)].tr;", true)]
    [InlineData("CREATE TRIGGER [$(S)].tr ON [$(S)].tray AFTER INSERT AS SELECT 7 AS leaked;", false)]
    [InlineData("CREATE TRIGGER [$(S)].tr ON [$(S)].bin AFTER UPDATE AS SELECT 7 AS leaked;", false)]
    [InlineData("CREATE TRIGGER dbo.tr ON dbo.tray AFTER INSERT AS SELECT 7 AS leaked;\nGO\nDROP SYNONYM [$(S)].s;\nCREATE SYNONYM [$(S)].s FOR dbo.tray;", false)]
    public void A_trigger_through_a_variable_is_on_each_table_it_may_be_on(string script, bool leaks)
    {
        var results = InferProcedure.Infer("dbo.put", [.. Objects, ("put.sql", "CREATE PROCEDURE dbo.put AS INSERT dbo.bin (id, qty) VALUES (1, 1);"), ("z.sql", script)]);

        Assert.Equal(leaks, results.Unknowns.Count > 0);
    }

    /// <summary>The body reads a column that only one of the two tables has: nothing says that the trigger is on the other, so nothing there is an error.</summary>
    [Fact]
    public void A_trigger_through_a_variable_is_judged_by_no_table_it_may_be_on()
    {
        var results = InferProcedure.Infer("dbo.look",
        [
            .. Objects,
            ("far.sql", "CREATE TABLE far.bin (id int NOT NULL, weight int NOT NULL);"),
            ("look.sql", "CREATE PROCEDURE dbo.look AS SELECT id FROM dbo.bin;"),
            ("z.sql", "CREATE TRIGGER [$(S)].tr ON [$(S)].bin AFTER INSERT AS UPDATE dbo.tray SET id = i.weight FROM inserted AS i;"),
        ]);
        var model = Read([.. Objects, ("far.sql", "CREATE TABLE far.bin (id int NOT NULL);"), ("z.sql", "CREATE TRIGGER [$(S)].tr ON [$(S)].bin AFTER INSERT AS PRINT 'x';")]);

        Assert.Empty(results.Unknowns);
        Assert.Equal(["$(S).bin"], model.Triggers.Select(t => t.Parent.ToString()));
        Assert.Equal(["dbo.bin", "far.bin"], model.TriggersThroughVariable.Select(t => t.Parent.ToString()).Order(StringComparer.Ordinal));
        Assert.Single(model.TriggersOn(new ObjectName("far", "bin")));
    }

    [Theory]
    [InlineData("[$(S)].s", "dbo.tray", true)]
    [InlineData("[$(S)].s", "tray", true)]
    [InlineData("[$(S)].s", "dbo.bin", false)]
    [InlineData("[$(S)].other", "dbo.tray", false)]
    public void A_write_through_a_synonym_made_again_through_a_variable_may_fire_its_new_table_s_trigger(string synonym, string target, bool leaks)
    {
        var results = InferProcedure.Infer("dbo.put",
        [
            .. Objects,
            ("put.sql", "CREATE PROCEDURE dbo.put AS INSERT dbo.s (id) VALUES (1);"),
            ("tray.sql", "CREATE TRIGGER dbo.tr ON dbo.tray AFTER INSERT AS SELECT 7 AS leaked;"),
            ("z.sql", $"DROP SYNONYM IF EXISTS {synonym};\nCREATE SYNONYM {synonym} FOR {target};"),
        ]);

        Assert.Equal(leaks, results.Unknowns.Count > 0);
    }

    [Theory]
    [InlineData("CREATE TABLE [$(S)].part (id int REFERENCES [$(S)].bin ON DELETE CASCADE);\nGO\nCREATE TRIGGER [$(S)].tr ON [$(S)].part AFTER DELETE AS SELECT 7 AS leaked;", true)]
    [InlineData("CREATE TABLE dbo.part (id int);\nGO\nALTER TABLE [$(S)].part ADD FOREIGN KEY (id) REFERENCES dbo.bin ON DELETE CASCADE;\nGO\nCREATE TRIGGER dbo.tr ON dbo.part AFTER DELETE AS SELECT 7 AS leaked;", true)]
    [InlineData("CREATE TABLE [$(S)].part (id int REFERENCES [$(S)].tray ON DELETE CASCADE);\nGO\nCREATE TRIGGER [$(S)].tr ON [$(S)].part AFTER DELETE AS SELECT 7 AS leaked;", false)]
    public void A_foreign_key_through_a_variable_carries_a_delete_to_each_table_it_may_be_on(string script, bool leaks)
    {
        var results = InferProcedure.Infer("dbo.clear_out", [.. Objects, ("put.sql", "CREATE PROCEDURE dbo.clear_out AS DELETE dbo.bin WHERE id = 1;"), ("z.sql", script)]);

        Assert.Equal(leaks, results.Unknowns.Count > 0);
    }

    [Theory]
    [InlineData("CREATE VIEW [$(S)].v AS SELECT N'x' AS id;", true)]
    [InlineData("CREATE VIEW far.[$(V)] AS SELECT N'x' AS id;", true)]
    [InlineData("CREATE VIEW [$(S)].other AS SELECT N'x' AS id;", false)]
    [InlineData("CREATE VIEW near.[$(V)] AS SELECT N'x' AS id;", false)]
    public void A_name_without_a_schema_may_mean_one_made_through_a_variable_in_the_module_s_own(string script, bool unknown)
    {
        var results = InferProcedure.Infer("far.look", [.. Objects, ("look.sql", "CREATE PROCEDURE far.look AS SELECT id FROM v;"), ("z.sql", script)]);

        Assert.Equal(unknown, results.Unknowns.Count > 0);
        Assert.False(InferProcedure.Infer("dbo.look", [.. Objects, ("look.sql", "CREATE PROCEDURE dbo.look AS SELECT id FROM v;"), ("z.sql", script)]).Unknowns.Count > 0);
    }
}
