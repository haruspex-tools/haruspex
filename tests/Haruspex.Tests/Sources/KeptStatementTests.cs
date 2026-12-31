using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Sources;
using Haruspex.SqlServer.Sources.Dacpacs;
using Haruspex.SqlServer.Sources.Projects;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.Tests.Sources;

/// <summary>What a read keeps of its statements (<see cref="DatabaseModel.Kept"/>), from a folder, a project and the package it builds.</summary>
public class KeptStatementTests
{
    private static string Package => Path.Combine(RepositoryPaths.Root, "tests", "dacpacs", "apiary", "apiary.dacpac");

    private static string Project => Path.Combine(RepositoryPaths.Root, "tests", "dacpacs", "projects", "apiary", "apiary.sqlproj");

    [Fact]
    public void A_read_keeps_none_unless_it_is_asked()
    {
        Assert.Null(SqlScriptFolder.Read(Path.GetDirectoryName(Project)!).Model.Kept);
        Assert.Null(SqlProjectReader.Read(Project).Model.Kept);
        Assert.Null(DacpacReader.Read(Package).Model.Kept);
    }

    [Fact]
    public void A_script_s_statements_are_kept_where_they_are()
    {
        using var dir = new TempDirectory();
        dir.File("tables/hive.sql", "CREATE TABLE apiary.hive (id int NOT NULL);\nGO\nCREATE VIEW apiary.v AS SELECT id FROM apiary.hive;\nGO\nIF 1 = 1\n    ALTER TABLE apiary.hive ADD CHECK (id > 0);\n");
        var kept = SqlScriptFolder.Read(dir.Path, statements: true).Model.Kept;
        Assert.NotNull(kept);
        Assert.Equal(
            ["CreateTableStatement tables/hive.sql:1:1", "IfStatement tables/hive.sql:5:1"],
            kept.Statements.Select(s => $"{Assert.Single(s.Statements.Statements).GetType().Name} {s.Span.Start}"));
        Assert.Equal(["tables/hive.sql:3:1"], kept.Definitions.Select(d => d.Span.Start.ToString()));
        Assert.Empty(kept.NotRead);
    }

    [Fact]
    public void Each_definition_of_one_module_is_kept()
    {
        using var dir = new TempDirectory();
        dir.File("a.sql", "CREATE PROCEDURE dbo.tidy AS SELECT 1 AS n;");
        dir.File("b.sql", "ALTER PROCEDURE dbo.tidy AS SELECT 2 AS n;");
        Assert.Equal(["dbo.tidy a.sql:1:1", "dbo.tidy b.sql:1:1"], SqlScriptFolder.Read(dir.Path, statements: true).Model.Kept!.Definitions.Select(d => $"{d} {d.Span.Start}"));
    }

    [Fact]
    public void What_is_kept_is_still_there_once_a_collation_is_declared() =>
        Assert.NotNull(SqlScriptFolder.Read(Path.GetDirectoryName(Project)!, statements: true).Model.WithDeclaredCollation("Latin1_General_100_CI_AS").Kept);

    // A package gives each constraint a statement of its own, and a script writes most in its table's.
    [Fact]
    public void A_package_s_statements_name_what_its_project_s_do()
    {
        var project = SqlProjectReader.Read(Project, statements: true).Model;
        var package = DacpacReader.Read(Package, statements: true).Model;
        Assert.Empty(package.Kept!.NotRead);
        Assert.Equal(Named(project), Named(package));
    }

    [Fact]
    public void A_package_s_foreign_key_does_what_it_does_in_the_project()
    {
        static List<string> Keys(DatabaseModel model)
        {
            var finder = new KeyFinder();
            foreach (var statement in model.Kept!.Statements)
                statement.Statements.Accept(finder);
            return [.. finder.Found.Order(StringComparer.Ordinal)];
        }

        var keys = Keys(DacpacReader.Read(Package, statements: true).Model);
        Assert.Equal(["ec_visits Cascade NotSpecified", "fk_hive SetDefault NotSpecified", "fk_yard SetNull Cascade"], keys);
        Assert.Equal(Keys(SqlProjectReader.Read(Project, statements: true).Model), keys);
    }

    [Fact]
    public void The_kinds_the_model_does_not_hold_are_kept()
    {
        static List<string> Others(DatabaseModel model) => [.. model.Kept!.Others.Select(o => $"{o.Kind} {o.Name}").Order(StringComparer.Ordinal)];
        var expected = new[] { "Default apiary.no_name", "Queue apiary.arrivals", "Queue apiary.departures", "Rule apiary.positive", "SecurityPolicy apiary.keep" };
        Assert.Equal(expected, Others(SqlProjectReader.Read(Project, statements: true).Model));
        Assert.Equal(expected, Others(DacpacReader.Read(Package, statements: true).Model));
    }

    [Fact]
    public void What_a_referenced_project_and_package_define_is_marked()
    {
        using var dir = new TempDirectory();
        dir.File("own/own.sqlproj", "<Project Sdk=\"Microsoft.Build.Sql/2.3.0\"><ItemGroup><ProjectReference Include=\"../base/base.sqlproj\" /><ArtifactReference Include=\"../lib/apiary.dacpac\" /></ItemGroup></Project>");
        dir.File("own/swarm.sql", "CREATE TABLE dbo.swarm (id int NOT NULL);");
        dir.File("base/base.sqlproj", "<Project Sdk=\"Microsoft.Build.Sql/2.3.0\" />");
        dir.File("base/comb.sql", "CREATE TABLE dbo.comb (id int NOT NULL);");
        Directory.CreateDirectory(Path.Combine(dir.Path, "lib"));
        File.Copy(Package, Path.Combine(dir.Path, "lib", "apiary.dacpac"));
        var model = SqlProjectReader.Read(Path.Combine(dir.Path, "own", "own.sqlproj"), statements: true).Model;
        bool IsReferred(string schema, string name) => model.Kept!.IsReferred(model.FindTable(new ObjectName(schema, name))!.Span);
        Assert.False(IsReferred("dbo", "swarm"));
        Assert.True(IsReferred("dbo", "comb"));
        Assert.True(IsReferred("apiary", "hive"));
        Assert.Empty(DacpacReader.Read(Package, statements: true).Model.Kept!.References);
    }

    // A graph follows a call into another database, whichever way the source refers to it.
    [Fact]
    public void Another_database_keeps_its_statements_too()
    {
        var harbour = Path.Combine(RepositoryPaths.Root, "tests", "dacpacs", "harbour", "harbour.dacpac");
        using var dir = new TempDirectory();
        dir.File("own/own.sqlproj", "<Project Sdk=\"Microsoft.Build.Sql/2.3.0\"><ItemGroup><ProjectReference Include=\"../ledger/ledger.sqlproj\" DatabaseVariableLiteralValue=\"ledger\" /><ArtifactReference Include=\"../lib/apiary.dacpac\" DatabaseVariableLiteralValue=\"bees\" /></ItemGroup></Project>");
        dir.File("ledger/ledger.sqlproj", "<Project Sdk=\"Microsoft.Build.Sql/2.3.0\" />");
        dir.File("ledger/entry.sql", "CREATE TABLE dbo.entry (id int NOT NULL);");
        Directory.CreateDirectory(Path.Combine(dir.Path, "lib"));
        File.Copy(Package, Path.Combine(dir.Path, "lib", "apiary.dacpac"));
        var project = Path.Combine(dir.Path, "own", "own.sqlproj");

        Assert.NotEmpty(DacpacReader.Read(harbour, statements: true).Model.Databases["$(Tally)"].Kept!.Statements);
        Assert.Equal(["bees", "ledger"], SqlProjectReader.Read(project, statements: true).Model.Databases.Where(d => d.Value.Kept is { Statements.Count: > 0 }).Select(d => d.Key).Order(StringComparer.Ordinal));
        Assert.All(SqlProjectReader.Read(project).Model.Databases.Values, d => Assert.Null(d.Kept));
    }

    [Theory]
    [InlineData("SELECT 1 AS n;", true)]
    [InlineData(":setvar DatabaseName other\nSELECT 1 AS n;", false)]
    [InlineData(":setvar DATABASEname other\nSELECT 1 AS n;", false)]
    public void The_variable_a_deployment_gives_names_the_project_s_database_unless_a_script_sets_it(string deployed, bool isOwn)
    {
        using var dir = new TempDirectory();
        dir.File("own.sqlproj", "<Project Sdk=\"Microsoft.Build.Sql/2.3.0\"><ItemGroup><PreDeploy Include=\"pre.sql\" /></ItemGroup></Project>");
        dir.File("pre.sql", deployed);
        dir.File("swarm.sql", "CREATE TABLE dbo.swarm (id int NOT NULL);");
        var kept = SqlProjectReader.Read(Path.Combine(dir.Path, "own.sqlproj"), statements: true).Model.Kept!;
        Assert.Equal(isOwn, kept.NamesItsDatabase);
        Assert.Equal(["False swarm.sql", "True pre.sql"], kept.Statements.Select(s => $"{s.IsDeployed} {s.Span.File}"));
        Assert.False(SqlScriptFolder.Read(dir.Path, statements: true).Model.Kept!.NamesItsDatabase);
    }

    [Theory]
    [InlineData("CREATE VIEW dbo.m WITH SCHEMABINDING AS SELECT 1 AS n;", true)]
    [InlineData("CREATE FUNCTION dbo.m () RETURNS TABLE WITH SCHEMABINDING AS RETURN SELECT 1 AS n;", true)]
    [InlineData("CREATE FUNCTION dbo.m () RETURNS int WITH SCHEMABINDING AS BEGIN RETURN 1; END;", true)]
    [InlineData("CREATE FUNCTION dbo.m () RETURNS @t TABLE (n int NULL) WITH SCHEMABINDING AS BEGIN RETURN; END;", true)]
    [InlineData("CREATE PROCEDURE dbo.m WITH NATIVE_COMPILATION, SCHEMABINDING AS BEGIN ATOMIC WITH (TRANSACTION ISOLATION LEVEL = SNAPSHOT, LANGUAGE = N'us_english') SELECT 1 AS n; END;", true)]
    [InlineData("CREATE FUNCTION dbo.m () RETURNS int AS BEGIN RETURN 1; END;", false)]
    [InlineData("CREATE PROCEDURE dbo.m AS SELECT 1 AS n;", false)]
    public void A_module_says_whether_it_is_bound_to_what_it_names(string sql, bool isBound)
    {
        using var dir = new TempDirectory();
        dir.File("m.sql", sql);
        var model = SqlScriptFolder.Read(dir.Path).Model;
        Module[] modules = [.. model.Views, .. model.Functions, .. model.Procedures];
        Assert.Equal(isBound, Assert.Single(modules).IsSchemaBound);
    }

    [Fact]
    public void What_a_package_leaves_out_a_name_of_is_said()
    {
        using var dir = new TempDirectory();
        var path = Path.Combine(dir.Path, "apiary.dacpac");
        TestPackage.Copy(Package, path, model => model.Replace("<References Name=\"[apiary].[yard]\" />", "", StringComparison.Ordinal));
        var kept = DacpacReader.Read(path, statements: true).Model.Kept!;
        Assert.Equal(["SqlForeignKeyConstraint"], kept.NotRead.Select(n => n.Type));
        Assert.StartsWith("apiary.dacpac/[apiary].[hive]:", kept.NotRead[0].At.ToString(), StringComparison.Ordinal);
    }

    /// <summary>Each name that the statements write of an object they don't make or change, with what is done to it.</summary>
    private static List<string> Named(DatabaseModel model) =>
    [
        .. model.Kept!.Statements.SelectMany(s => WrittenNames.In(s.Statements, model, new NamePlace(s.Span, SchemaSearch.Caller)).Names)
            .Where(n => n.Use != NameUse.Writes).Select(n => $"{n.Use} {n.Text}").Distinct().Order(StringComparer.Ordinal),
    ];

    private sealed class KeyFinder : TSqlFragmentVisitor
    {
        public List<string> Found { get; } = [];

        public override void Visit(ForeignKeyConstraintDefinition node) => Found.Add($"{node.ConstraintIdentifier.Value} {node.DeleteAction} {node.UpdateAction}");

        public override void Visit(GraphConnectionConstraintDefinition node) => Found.Add($"{node.ConstraintIdentifier.Value} {node.DeleteAction} NotSpecified");
    }
}
