using Haruspex.Cli;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Sources;
using Haruspex.SqlServer.Sources.Projects;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.Tests.Sources;

/// <summary>
/// <see cref="SqlProjectReader"/> on projects written here: which scripts a build reads, with which settings, how much MSBuild is
/// evaluated (decision 0044) and what is reported where it isn't, and how references are read. That a project reads as the
/// package its build makes is proved in <c>ProjectEquivalenceTests</c>.
/// </summary>
public partial class SqlProjectReaderTests
{
    private static string Projects => Path.Combine(RepositoryPaths.Root, "tests", "dacpacs", "projects");

    private const string Dsp = "<DSP>Microsoft.Data.Tools.Schema.Sql.Sql160DatabaseSchemaProvider</DSP>";

    /// <summary>An SDK-style project of <paramref name="body"/>, with a DSP unless <paramref name="properties"/> replaces it.</summary>
    private static string Sdk(string body = "", string properties = Dsp, string sdk = "Microsoft.Build.Sql/2.3.0") => $"""
        <Project Sdk="{sdk}">
          <PropertyGroup>
            <Name>p</Name>
            {properties}
          </PropertyGroup>
          {body}
        </Project>
        """;

    /// <summary>
    /// A legacy project as Visual Studio's newer template writes it, with the lines for a build by the .NET SDK
    /// (<c>NetCoreBuild</c>), its items <paramref name="items"/>. <c>mill</c>, in <c>tests/dacpacs/projects</c>, holds the older one.
    /// </summary>
    private static string Legacy(string items, string properties = "") => $"""
        <?xml version="1.0" encoding="utf-8"?>
        <Project DefaultTargets="Build" xmlns="http://schemas.microsoft.com/developer/msbuild/2003" ToolsVersion="4.0">
          <Import Project="$(MSBuildExtensionsPath)\$(MSBuildToolsVersion)\Microsoft.Common.props" Condition="Exists('$(MSBuildExtensionsPath)\$(MSBuildToolsVersion)\Microsoft.Common.props')" />
          <PropertyGroup>
            <Configuration Condition=" '$(Configuration)' == '' ">Debug</Configuration>
            <Platform Condition=" '$(Platform)' == '' ">AnyCPU</Platform>
            <Name>p</Name>
            {Dsp}
            {properties}
          </PropertyGroup>
          <PropertyGroup Condition=" '$(Configuration)|$(Platform)' == 'Debug|AnyCPU' ">
            <OutputPath>bin\Debug\</OutputPath>
          </PropertyGroup>
          <PropertyGroup>
            <VisualStudioVersion Condition="'$(VisualStudioVersion)' == ''">11.0</VisualStudioVersion>
            <SSDTExists Condition="Exists('$(MSBuildExtensionsPath)\Microsoft\VisualStudio\v$(VisualStudioVersion)\SSDT\Microsoft.Data.Tools.Schema.SqlTasks.targets')">True</SSDTExists>
            <VisualStudioVersion Condition="'$(SSDTExists)' == ''">11.0</VisualStudioVersion>
          </PropertyGroup>
          <Import Condition="'$(NetCoreBuild)' == 'true'" Project="$(NETCoreTargetsPath)\Microsoft.Data.Tools.Schema.SqlTasks.targets" />
          <Import Condition="'$(NetCoreBuild)' != 'true' AND '$(SQLDBExtensionsRefPath)' != ''" Project="$(SQLDBExtensionsRefPath)\Microsoft.Data.Tools.Schema.SqlTasks.targets" />
          <Import Condition="'$(NetCoreBuild)' != 'true' AND '$(SQLDBExtensionsRefPath)' == ''" Project="$(MSBuildExtensionsPath)\Microsoft\VisualStudio\v$(VisualStudioVersion)\SSDT\Microsoft.Data.Tools.Schema.SqlTasks.targets" />
          <ItemGroup>
            <PackageReference Condition="'$(NetCoreBuild)' == 'true'" Include="Microsoft.NETFramework.ReferenceAssemblies" Version="1.0.0" PrivateAssets="All" />
          </ItemGroup>
          <ItemGroup>
            {items}
          </ItemGroup>
        </Project>
        """;

    private static string Proc(string name, string body = "SELECT 1 AS one;") => $"CREATE PROCEDURE dbo.{name} AS {body}";

    /// <summary>The project <c>p/p.sqlproj</c> of <paramref name="project"/>, beside the files given, read.</summary>
    private static SqlProjectReadResult Read(TempDirectory folder, string project, params (string Path, string Text)[] files)
    {
        foreach (var (path, text) in files)
            folder.File(path, text);
        // An empty package cache of its own, so that no test depends on what this machine has restored.
        return SqlProjectReader.Read(folder.File("p/p.sqlproj", project), [], new PackageCache(Path.Combine(folder.Path, "no-packages")));
    }

    private static string[] Procedures(SqlProjectReadResult read) => [.. read.Model.Procedures.Select(p => p.Name.Name).Order(StringComparer.Ordinal)];

    private static bool QuotedIdentifierOff(SqlProjectReadResult read, string procedure)
    {
        var body = (SqlBody)read.Model.FindProcedure(new ObjectName("dbo", procedure))!.Body;
        var select = (SelectStatement)body.Statements.Statements.Single();
        var column = (SelectScalarExpression)((QuerySpecification)select.QueryExpression).SelectElements.Single();
        return column.Expression is StringLiteral;
    }

    // Which scripts a build reads.

    [Fact]
    public void An_sdk_style_project_reads_every_sql_file_under_its_folder_but_bin_and_obj_hidden_folders_and_any_case_included()
    {
        using var folder = new TempDirectory();
        var read = Read(folder, Sdk(), ("p/a.sql", Proc("a")), ("p/deep/er/b.sql", Proc("b")), ("p/.hidden/c.sql", Proc("c")), ("p/UPPER.SQL", Proc("upper")),
            ("p/bin/Debug/x.sql", Proc("in_bin")), ("p/obj/y.sql", Proc("in_obj")), ("p/notes.txt", "not sql"));

        Assert.Empty(read.Diagnostics);
        Assert.Equal(["a", "b", "c", "upper"], Procedures(read));
    }

    [Fact]
    public void Build_remove_none_and_the_deployment_scripts_are_taken_out_and_so_is_a_file_they_include_with_r()
    {
        using var folder = new TempDirectory();
        var read = Read(
            folder,
            Sdk("""
                <ItemGroup>
                  <Build Remove="gone.sql" />
                  <Build Remove="scratch\**" />
                  <None Include="none.sql" />
                  <PreDeploy Include="deploy\pre.sql" />
                  <PostDeploy Include="deploy\post.sql" />
                </ItemGroup>
                """),
            ("p/kept.sql", Proc("kept")), ("p/gone.sql", Proc("gone")), ("p/scratch/s.sql", Proc("scratch")), ("p/none.sql", Proc("none")),
            ("p/deploy/pre.sql", Proc("pre")), ("p/deploy/post.sql", "PRINT 1;\nGO\n:r .\\seed.sql\n  :R \"sub\\more.sql\"\n"),
            ("p/deploy/seed.sql", Proc("seed")), ("p/deploy/sub/more.sql", ":r ..\\deeper.sql"), ("p/deploy/deeper.sql", Proc("deeper")));

        Assert.Empty(read.Diagnostics);
        Assert.Equal(["kept"], Procedures(read));
    }

    private const string Ingot = "CREATE TABLE dbo.ingot (id int NOT NULL, grade int NOT NULL CONSTRAINT ck_grade CHECK (grade > 0));";

    [Fact]
    public void A_deployment_script_and_what_it_includes_weaken_what_they_disable_or_alter()
    {
        // Seeding with the checks off, and a procedure altered after the model is deployed: both stand in every database deployed.
        using var folder = new TempDirectory();
        var read = Read(
            folder,
            Sdk("<ItemGroup><PostDeploy Include=\"deploy\\post.sql\" /></ItemGroup>"),
            ("p/ingot.sql", Ingot),
            ("p/list.sql", Proc("list", "SELECT i.grade FROM dbo.ingot AS i;")),
            ("p/deploy/post.sql", "ALTER TABLE dbo.ingot NOCHECK CONSTRAINT ALL;\nGO\n:r .\\seed.sql\n"),
            ("p/deploy/seed.sql", "PRINT 'seeding';\nGO\nALTER PROCEDURE dbo.list AS SELECT CAST(NULL AS int) AS grade;\n"));

        Assert.Empty(read.Diagnostics);
        Assert.Equal(new SourceLocation("deploy/post.sql", 1, 1), Assert.Single(read.Model.FindTable(new ObjectName("dbo", "ingot"))!.Checks).DisabledAt);
        Assert.Equal(
            new Redefinition(new ObjectName("dbo", "list"), RedefiningStatement.AlterProcedure, new SourceLocation("deploy/seed.sql", 3, 1)) { Timing = RedefinitionTiming.Deployment },
            read.Model.FindProcedure(new ObjectName("dbo", "list"))!.Redefinition);
    }

    [Fact]
    public void A_table_a_deployment_script_alters_is_changed_at_each_deployment()
    {
        using var folder = new TempDirectory();
        var read = Read(
            folder,
            Sdk("<ItemGroup><PostDeploy Include=\"deploy\\post.sql\" /></ItemGroup>"),
            ("p/ingot.sql", Ingot),
            ("p/deploy/post.sql", "ALTER TABLE dbo.ingot ALTER COLUMN grade int NULL;\n"));

        Assert.Equal(
            "dbo.ingot is changed by ALTER TABLE at deploy/post.sql:1:1, in a script every deployment runs, and haruspex doesn't apply that change.",
            Redefinitions.Why(read.Model.FindTableRedefinition(new ObjectName("dbo", "ingot"))!));
    }

    [Fact]
    public void A_deployment_script_that_may_move_a_synonym_to_another_target_is_defined_twice()
    {
        // Which target stands once deployed isn't known: reported where the CREATE is, and the synonym is left out (decision 0112).
        using var folder = new TempDirectory();
        var read = Read(
            folder,
            Sdk("<ItemGroup><PostDeploy Include=\"deploy\\post.sql\" /></ItemGroup>"),
            ("p/ingot.sql", Ingot),
            ("p/bin.sql", "CREATE SYNONYM dbo.bin FOR dbo.ingot;"),
            ("p/deploy/post.sql", "IF @@SERVERNAME = N'x' BEGIN DROP SYNONYM dbo.bin; CREATE SYNONYM dbo.bin FOR dbo.mould; END\n"));

        var twice = Assert.Single(read.Diagnostics);
        Assert.Equal(SourceCodes.DefinedTwice, twice.Code);
        Assert.Equal(new SourceLocation("deploy/post.sql", 1, 52), twice.At);
        Assert.Empty(read.Model.Synonyms);
    }

    [Theory]
    // Another sqlcmd command: every object the script names is doubted.
    [InlineData(":on error exit\nALTER TABLE dbo.ingot ALTER COLUMN grade int NULL;\n", "deploy/post.sql:1:1", false)]
    // An include through a variable, whose value is the deployment's: what it holds isn't known, so every object is doubted.
    [InlineData("PRINT 1;\nGO\n:r $(Seeds)\\seed.sql\n", "deploy/post.sql:3:1", true)]
    // An include that isn't there: the same.
    [InlineData(":r .\\missing.sql\n", "deploy/post.sql:1:1", true)]
    public void A_deployment_script_that_can_t_be_read_is_a_warning_and_doubts_what_it_may_name(string post, string at, bool everything)
    {
        using var folder = new TempDirectory();
        var read = Read(
            folder,
            Sdk("<ItemGroup><PostDeploy Include=\"deploy\\post.sql\" /></ItemGroup>"),
            ("p/ingot.sql", Ingot),
            ("p/mould.sql", "CREATE TABLE dbo.mould (id int NOT NULL);"),
            ("p/deploy/post.sql", post));

        var warning = Assert.Single(read.Diagnostics, d => d.Code == SourceCodes.DeploymentScriptNotRead);
        Assert.Equal(at, warning.At?.ToString());
        Assert.Equal(RedefiningStatement.UnreadScript, read.Model.FindTableRedefinition(new ObjectName("dbo", "ingot"))?.Statement);
        Assert.Equal(everything, read.Model.FindTableRedefinition(new ObjectName("dbo", "mould")) is not null);
    }

    [Theory]
    // A name or a constraint through a variable that no :setvar before it defines is the deployment's to give (a project's
    // SqlCmdVariable default is only a default), and may be any object's, so every object is doubted.
    [InlineData("ALTER TABLE dbo.$(Target) NOCHECK CONSTRAINT ALL;\n")]
    [InlineData("ALTER TABLE [dbo].[$(Target)] ALTER COLUMN grade int NULL;\n")]
    [InlineData("ALTER TABLE dbo.ingot NOCHECK CONSTRAINT $(Check);\n")]
    [InlineData("ALTER PROCEDURE dbo.$(Lister) AS SELECT 1 AS one;\n")]
    [InlineData("EXEC sp_rename 'dbo.$(Target)', 'ingot_old';\n")]
    [InlineData("EXEC sp_rename 'dbo.ingot', '$(Target)';\n")]
    [InlineData("EXEC sp_rename 'dbo.ingot.$(Column)', 'weight';\n")]
    [InlineData("ALTER SCHEMA dbo TRANSFER $(Vault).ingot;\n")]
    public void A_deployment_script_that_names_an_object_through_a_variable_doubts_every_object(string post)
    {
        using var folder = new TempDirectory();
        var read = Read(
            folder,
            Sdk("<ItemGroup><PostDeploy Include=\"deploy\\post.sql\" /></ItemGroup>"),
            ("p/ingot.sql", Ingot),
            ("p/mould.sql", "CREATE TABLE dbo.mould (id int NOT NULL);"),
            ("p/list.sql", Proc("list", "SELECT i.grade FROM dbo.ingot AS i;")),
            ("p/deploy/post.sql", post));

        var warning = Assert.Single(read.Diagnostics);
        Assert.Equal(SourceCodes.DeploymentScriptNotRead, warning.Code);
        Assert.Equal("deploy/post.sql:1:1", warning.At?.ToString());
        // A statement that names the ingot itself comes first.
        Assert.Contains(read.Model.FindTableRedefinition(new ObjectName("dbo", "ingot"))?.Statement, new RedefiningStatement?[] { RedefiningStatement.UnreadScript, RedefiningStatement.Rename, RedefiningStatement.Transfer });
        Assert.Equal(RedefiningStatement.UnreadScript, read.Model.FindTableRedefinition(new ObjectName("dbo", "mould"))?.Statement);
        Assert.Equal(RedefiningStatement.UnreadScript, read.Model.FindProcedure(new ObjectName("dbo", "list"))!.Redefinition?.Statement);
    }

    // The place is the script's own, where the variable is written, and not that of what it is read as.
    [Theory]
    [InlineData("SELECT '$(Region)'; ALTER TABLE dbo.ingot ALTER COLUMN grade int NULL;", 21)]
    [InlineData("SELECT '$(EnvironmentName)', N'$(a-b)'; ALTER TABLE dbo.ingot ALTER COLUMN grade int NULL;", 41)]
    [InlineData("SELECT '$(Region)\n$(A)'; ALTER TABLE dbo.ingot ALTER COLUMN grade int NULL;", 8)]
    [InlineData("SELECT '$(Region)'; EXEC ('SELECT ''$(Region)''; ALTER TABLE dbo.ingot ALTER COLUMN grade int NULL;');", 48)]
    public void A_place_after_a_variable_on_its_line_is_where_the_script_has_it(string post, int column)
    {
        using var folder = new TempDirectory();
        var read = Read(
            folder,
            Sdk("<ItemGroup><PostDeploy Include=\"deploy\\post.sql\" /></ItemGroup>"),
            ("p/ingot.sql", Ingot),
            ("p/deploy/post.sql", post));

        Assert.Equal(column, read.Model.FindTableRedefinition(new ObjectName("dbo", "ingot"))?.At.Column);
    }

    [Fact]
    public void A_deployment_script_that_renames_what_a_t_sql_variable_names_doubts_every_object()
    {
        using var folder = new TempDirectory();
        var read = Read(
            folder,
            Sdk("<ItemGroup><PostDeploy Include=\"deploy\\post.sql\" /></ItemGroup>"),
            ("p/ingot.sql", Ingot),
            ("p/list.sql", Proc("list", "SELECT i.grade FROM dbo.ingot AS i;")),
            ("p/deploy/post.sql", "DECLARE @old sysname = N'dbo.ingot';\nEXEC sp_rename @old, 'ingot_old';\n"));

        Assert.Empty(read.Diagnostics);
        var ingot = new ObjectName("dbo", "ingot");
        Assert.Equal(
            "dbo.ingot may be changed by sp_rename at deploy/post.sql:2:1, which takes a name that isn't written as a literal, in a script every deployment runs, and haruspex doesn't apply that change.",
            read.Model.FindTableRedefinition(ingot) is { } change ? Redefinitions.Why(change) : null);
        Assert.Equal(RedefiningStatement.Rename, read.Model.FindProcedure(new ObjectName("dbo", "list"))!.Redefinition?.Statement);
        Assert.Equal(
            "dbo.ingot may mean another object: the sp_rename at deploy/post.sql:2:1, which takes a name that isn't written as a literal, may take away any object, and haruspex doesn't apply that change.",
            read.Model.Replaced(NameSet.Objects, ingot) is { } replaced ? Redefinitions.Why("dbo.ingot", replaced) : null);
    }

    [Fact]
    public void A_variable_a_deployment_script_uses_only_in_a_string_or_a_statement_that_changes_nothing_doubts_nothing()
    {
        using var folder = new TempDirectory();
        var read = Read(
            folder,
            Sdk("<ItemGroup><PostDeploy Include=\"deploy\\post.sql\" /></ItemGroup>"),
            ("p/ingot.sql", Ingot),
            ("p/deploy/post.sql", "PRINT 'Deploying $(DatabaseName)';\nGO\nUSE [$(DatabaseName)];\n"));

        Assert.Empty(read.Diagnostics);
        Assert.Null(read.Model.FindTableRedefinition(new ObjectName("dbo", "ingot")));
    }

    [Theory]
    // sqlcmd keeps one set of variables for a script and what it includes: an include sees what was set before its :r, a
    // variable may name the include, and what the include sets stands after it.
    [InlineData(":setvar Target ingot\n:r .\\inner.sql\n", "ALTER TABLE dbo.$(Target) NOCHECK CONSTRAINT ALL;\n", "deploy/inner.sql:1:1")]
    [InlineData(":setvar Here .\n:r $(Here)\\inner.sql\n", "ALTER TABLE dbo.ingot NOCHECK CONSTRAINT ALL;\n", "deploy/inner.sql:1:1")]
    [InlineData(":r .\\inner.sql\nGO\nALTER TABLE dbo.$(Target) NOCHECK CONSTRAINT ALL;\n", ":setvar Target ingot\n", "deploy/post.sql:3:1")]
    public void An_include_reads_with_the_variables_its_script_has_set(string post, string inner, string disabledAt)
    {
        using var folder = new TempDirectory();
        var read = Read(
            folder,
            Sdk("<ItemGroup><PostDeploy Include=\"deploy\\post.sql\" /></ItemGroup>"),
            ("p/ingot.sql", Ingot),
            ("p/mould.sql", "CREATE TABLE dbo.mould (id int NOT NULL);"),
            ("p/deploy/post.sql", post),
            ("p/deploy/inner.sql", inner));

        // An include through a variable is still HAR1008, whether the build takes that file out of Build not being known.
        Assert.DoesNotContain(read.Diagnostics, d => d.Code == SourceCodes.DeploymentScriptNotRead);
        Assert.Equal(disabledAt, Assert.Single(read.Model.FindTable(new ObjectName("dbo", "ingot"))!.Checks).DisabledAt?.ToString());
        Assert.Null(read.Model.FindTableRedefinition(new ObjectName("dbo", "mould")));
    }

    [Fact]
    public void A_content_item_neither_adds_to_build_nor_takes_out_of_it()
    {
        using var folder = new TempDirectory();
        var read = Read(
            folder,
            Sdk("""
                <ItemGroup>
                  <Content Include="inside.sql" />
                  <Content Include="..\outside\out.sql" />
                  <Build Remove="taken.sql" />
                  <Content Include="taken.sql" />
                </ItemGroup>
                """),
            ("p/inside.sql", Proc("inside")), ("outside/out.sql", Proc("outside")), ("p/taken.sql", Proc("taken")));

        Assert.Equal(["inside"], Procedures(read));
    }

    [Fact]
    public void A_build_item_outside_the_folder_is_read_and_located_from_the_project_s_folder()
    {
        using var folder = new TempDirectory();
        var read = Read(folder, Sdk("<ItemGroup><Build Include=\"$(Shared)\\shared.sql\" /></ItemGroup>", Dsp + "<Shared>..\\common</Shared>"), ("common/shared.sql", Proc("shared")));

        Assert.Equal(["shared"], Procedures(read));
        Assert.Equal("../common/shared.sql", read.Model.FindProcedure(new ObjectName("dbo", "shared"))!.Span.File);
    }

    [Fact]
    public void A_parameters_default_is_read_from_the_projects_script_as_written()
    {
        // A project's script is parsed as a folder's: the literal NULL is a NullLiteral, and the string 'NULL' and a bare word are not.
        using var folder = new TempDirectory();
        var read = Read(folder, Sdk(), ("p/one.sql", "CREATE PROCEDURE dbo.one @a int = NULL, @b nvarchar(10) = N'NULL', @c nvarchar(10) = none, @d int AS SELECT @a AS a;"));

        var parameters = read.Model.Procedures.Single().Parameters;
        Assert.IsType<NullLiteral>(parameters[0].Default);
        Assert.IsType<StringLiteral>(parameters[1].Default);
        Assert.IsNotType<NullLiteral>(parameters[2].Default);
        Assert.Null(parameters[3].Default);
    }

    [Fact]
    public void Default_items_can_be_turned_off_and_their_excludes_added_to()
    {
        using var folder = new TempDirectory();
        var off = Read(folder, Sdk("<ItemGroup><Build Include=\"one.sql\" /></ItemGroup>", Dsp + "<EnableDefaultSqlItems>False</EnableDefaultSqlItems>"), ("p/one.sql", Proc("one")), ("p/two.sql", Proc("two")));
        using var other = new TempDirectory();
        var excluded = Read(other, Sdk(properties: Dsp + "<DefaultSqlItemExcludes>drafts/**</DefaultSqlItemExcludes><BaseOutputPath>out\\</BaseOutputPath>"),
            ("p/one.sql", Proc("one")), ("p/drafts/d.sql", Proc("draft")), ("p/out/o.sql", Proc("built")), ("p/bin/b.sql", Proc("bin")));

        Assert.Equal(["one"], Procedures(off));
        Assert.Equal(["bin", "one"], Procedures(excluded));
    }

    [Fact]
    public void A_legacy_project_reads_the_scripts_it_lists_and_none_else_and_its_boilerplate_says_nothing()
    {
        using var folder = new TempDirectory();
        var read = Read(
            folder,
            Legacy("""
                <Build Include="Tables\Kiln.sql" />
                <Build Include="Procedures\*.sql" />
                <None Include="Notes.sql" />
                <PostDeploy Include="Post.sql" />
                """),
            ("p/Tables/Kiln.sql", "CREATE TABLE dbo.kiln (id int NOT NULL);"), ("p/Procedures/a.sql", Proc("a")), ("p/Procedures/b.sql", Proc("b")),
            ("p/Notes.sql", Proc("notes")), ("p/Post.sql", "PRINT 1;"), ("p/Stray.sql", Proc("stray")));

        Assert.Empty(read.Diagnostics);
        Assert.Equal(["a", "b"], Procedures(read));
        Assert.NotNull(read.Model.FindTable(new ObjectName("dbo", "kiln")));
    }

    [Fact]
    public void A_path_is_found_whatever_the_case_of_its_names_as_a_build_on_windows_finds_it()
    {
        using var folder = new TempDirectory();
        var read = Read(folder, Legacy("<Build Include=\"TABLES\\kiln.SQL\" />"), ("p/Tables/Kiln.sql", "CREATE TABLE dbo.kiln (id int NOT NULL);"));

        Assert.Empty(read.Diagnostics);
        Assert.NotNull(read.Model.FindTable(new ObjectName("dbo", "kiln")));
        Assert.Equal("Tables/Kiln.sql", read.Model.FindTable(new ObjectName("dbo", "kiln"))!.Span.File);
    }

    [Fact]
    public void A_project_read_as_debug_and_as_release_lists_each_folder_once_however_many_scripts_it_builds()
    {
        // Each script's path was walked folder by folder, listing each afresh, for the Debug read and again for the Release
        // one. The walk is forced here, as a file system that ignores case makes it, and the project lists its scripts, as a
        // legacy one does, in another case than the disk's and not always the same one, so that a folder kept by its path as
        // written would be listed twice. A script in a hidden folder is found too, and one only the Release read builds is in a folder of its
        // own, which only that read lists: so the folders listed are these only if the Release read lists through the same
        // listings.
        using var folder = new TempDirectory();
        var scripts = Enumerable.Range(0, 30).Select(i => (Path: $"p/Tables/t{i}.sql", Text: $"CREATE TABLE dbo.t{i} (id int NOT NULL);")).ToArray();
        foreach (var (path, text) in scripts)
            folder.File(path, text);
        folder.File("p/.hidden/h.sql", "CREATE TABLE dbo.h (id int NOT NULL);");
        folder.File("p/Rel/r.sql", "CREATE TABLE dbo.r (id int NOT NULL);");
        var items = string.Concat(scripts.Select((s, i) => $"<Build Include=\"{(i % 2 == 0 ? "TABLES" : "tables")}\\{Path.GetFileName(s.Path)}\" />"))
            + "<Build Include=\".Hidden\\H.sql\" /><Build Include=\"REL\\r.sql\" Condition=\"'$(Configuration)' == 'Release'\" />";
        var listings = new FolderListings(caseIgnored: true);

        var read = SqlProjectReader.Read(folder.File("p/p.sqlproj", Legacy(items)), [], new PackageCache(Path.Combine(folder.Path, "no-packages")), listings: listings);

        var reported = Assert.Single(read.Diagnostics);
        Assert.Contains("builds differently as Release than as Debug: the scripts r.sql", reported.Message, StringComparison.Ordinal);
        Assert.Equal(31, read.Model.Tables.Count);
        Assert.Equal(".hidden/h.sql", read.Model.FindTable(new ObjectName("dbo", "h"))!.Span.File);
        Assert.All(read.Model.Tables.Where(t => t.Name.Name != "h"), t => Assert.StartsWith("Tables/", t.Span.File, StringComparison.Ordinal));
        // The folders on a script's path, and .hidden and Rel beside Tables, each once.
        var p = Path.Join(folder.Path, "p");
        FolderWalk.Listed(FolderWalk.To(Path.Join(p, "Tables", "t0.sql")).Append(Path.Join(p, ".hidden")).Append(Path.Join(p, "Rel")), listings);
    }

    [Fact]
    public void A_deployment_script_s_includes_are_found_through_the_read_s_listings_each_folder_once()
    {
        // A post-deployment script that includes a seed file a table, written in another case than the disk's, walked each include
        // from the root twice, listing every folder afresh. A legacy project builds none of them, so only the deployment script's
        // reading lists their folder. They name it in two cases, as one folder.
        using var folder = new TempDirectory();
        var includes = string.Concat(Enumerable.Range(0, 40).Select(i => $":r .\\{(i % 2 == 0 ? "SEED" : "seed")}\\s{i}.sql\n"));
        foreach (var i in Enumerable.Range(0, 40))
            folder.File($"p/deploy/Seed/s{i}.sql", $"PRINT {i};\n");
        folder.File("p/deploy/post.sql", "PRINT 0;\nGO\n" + includes);
        var listings = new FolderListings(caseIgnored: true);

        var read = SqlProjectReader.Read(
            folder.File("p/p.sqlproj", Legacy("<PostDeploy Include=\"DEPLOY\\post.sql\" />")), [], new PackageCache(Path.Combine(folder.Path, "no-packages")), listings: listings);

        Assert.Empty(read.Diagnostics);
        FolderWalk.Listed(FolderWalk.To(Path.Join(folder.Path, "p", "deploy", "Seed", "s0.sql")), listings);
    }

    [Fact]
    public void A_script_a_project_builds_that_isn_t_there_is_an_error_and_so_is_one_rooted_the_windows_way_read_elsewhere()
    {
        using var folder = new TempDirectory();
        var read = Read(folder, Legacy("<Build Include=\"Missing.sql\" />" + (OperatingSystem.IsWindows() ? "" : "<Build Include=\"C:\\build\\x.sql\" />")));

        Assert.Contains(read.Diagnostics, d => d.Code == SourceCodes.ScriptNotFound && d.Message.Contains("Missing.sql", StringComparison.Ordinal));
        if (!OperatingSystem.IsWindows())
            Assert.Contains(read.Diagnostics, d => d.Code == SourceCodes.ScriptNotFound && d.Message.Contains(@"C:\build\x.sql", StringComparison.Ordinal) && d.Message.Contains("rooted", StringComparison.Ordinal));
    }

    [Fact]
    public void A_preplan_script_is_built_by_2_0_0_and_not_by_2_3_0_and_an_unobserved_version_says_it_isn_t_known()
    {
        static SqlProjectReadResult With(TempDirectory folder, string version) =>
            Read(folder, Sdk("<ItemGroup><PrePlan Include=\"plan.sql\" /></ItemGroup>", sdk: $"Microsoft.Build.Sql/{version}"), ("p/plan.sql", Proc("planned")), ("p/a.sql", Proc("a")));
        using var a = new TempDirectory();
        using var b = new TempDirectory();
        using var c = new TempDirectory();

        Assert.Equal(["a", "planned"], Procedures(With(a, "2.0.0")));
        Assert.Equal(["a"], Procedures(With(b, "2.3.0")));
        var unknown = With(c, "2.2.0");
        Assert.Equal(["a"], Procedures(unknown));
        Assert.Contains(unknown.Diagnostics, d => d.Code == SourceCodes.PartNotRead && d.Message.Contains("PrePlan", StringComparison.Ordinal));
    }

    // The settings each script starts with.

    [Fact]
    public void A_script_starts_with_its_item_s_settings_or_else_the_project_s()
    {
        using var folder = new TempDirectory();
        var read = Read(
            folder,
            Sdk("""
                <ItemGroup>
                  <Build Update="on.sql" QuotedIdentifier="On" />
                  <Build Update="nulls.sql"><AnsiNulls>off</AnsiNulls></Build>
                </ItemGroup>
                """, Dsp + "<QuotedIdentifier>False</QuotedIdentifier>"),
            ("p/plain.sql", Proc("plain", "SELECT \"ripe\" AS state;")), ("p/on.sql", Proc("quoted", "SELECT \"ripe\" AS state;")), ("p/nulls.sql", Proc("nulls")));

        Assert.True(QuotedIdentifierOff(read, "plain"));
        Assert.False(QuotedIdentifierOff(read, "quoted"));
        Assert.True(read.Model.FindProcedure(new ObjectName("dbo", "nulls"))!.AnsiNullsOff);
        Assert.False(read.Model.FindProcedure(new ObjectName("dbo", "plain"))!.AnsiNullsOff);
    }

    [Fact]
    public void Item_definitions_give_every_later_item_its_metadata()
    {
        using var folder = new TempDirectory();
        var read = Read(folder, Legacy("<Build Include=\"a.sql\" />").Replace("<ItemGroup>", "<ItemDefinitionGroup><Build><AnsiNulls>Off</AnsiNulls></Build></ItemDefinitionGroup><ItemGroup>", StringComparison.Ordinal), ("p/a.sql", Proc("a")));

        Assert.True(read.Model.FindProcedure(new ObjectName("dbo", "a"))!.AnsiNullsOff);
    }

    [Fact]
    public void A_setting_neither_on_nor_off_is_reported_and_its_script_not_read()
    {
        using var folder = new TempDirectory();
        var read = Read(folder, Legacy("<Build Include=\"a.sql\" AnsiNulls=\"Maybe\" /><Build Include=\"b.sql\" />"), ("p/a.sql", Proc("a")), ("p/b.sql", Proc("b")));

        Assert.Equal(["b"], Procedures(read));
        Assert.Contains(read.Diagnostics, d => d.Code == SourceCodes.PartNotRead && d.Message.Contains("\"Maybe\"", StringComparison.Ordinal));
    }

    // The database's settings.

    [Fact]
    public void A_project_that_sets_nothing_has_the_settings_a_build_gives_it()
    {
        using var folder = new TempDirectory();
        var read = Read(folder, Sdk(), ("p/a.sql", Proc("a")));

        Assert.Equal(new DatabaseSettings("SQL_Latin1_General_CP1_CI_AS", 160, true, true, true, true, true, true, false, true), read.Model.Settings);
    }

    [Fact]
    public void A_project_s_settings_are_its_properties()
    {
        using var folder = new TempDirectory();
        var read = Read(folder, Sdk(properties: Dsp + """
            <DefaultCollation>Latin1_General_100_CS_AS</DefaultCollation>
            <CompatibilityMode>130</CompatibilityMode>
            <AnsiNulls>false</AnsiNulls><AnsiNullDefault>False</AnsiNullDefault><AnsiPadding>False</AnsiPadding><AnsiWarnings>False</AnsiWarnings>
            <ArithAbort>False</ArithAbort><ConcatNullYieldsNull>False</ConcatNullYieldsNull><NumericRoundAbort>True</NumericRoundAbort><QuotedIdentifier>False</QuotedIdentifier>
            """));

        Assert.Equal(new DatabaseSettings("Latin1_General_100_CS_AS", 130, false, false, false, false, false, false, true, false), read.Model.Settings);
    }

    private const string AzureDsp = "<DSP>Microsoft.Data.Tools.Schema.Sql.SqlAzureV12DatabaseSchemaProvider</DSP>";

    [Theory]
    [InlineData(AzureDsp, null)]
    [InlineData(AzureDsp + "<CatalogCollation>DATABASE_DEFAULT</CatalogCollation>", "DATABASE_DEFAULT")]
    [InlineData(AzureDsp + "<CatalogCollation>sql_latin1_general_cp1_ci_as</CatalogCollation>", "SQL_Latin1_General_CP1_CI_AS")]
    [InlineData(AzureDsp + "<CatalogCollation>Latin1_General_100_CS_AS</CatalogCollation>", null)]
    [InlineData(AzureDsp + "<Containment>Partial</Containment>", "Latin1_General_100_CI_AS_KS_WS_SC")]
    // A build for a version of SQL Server drops the property.
    [InlineData(Dsp + "<CatalogCollation>SQL_Latin1_General_CP1_CI_AS</CatalogCollation>", null)]
    [InlineData(Dsp + "<CatalogCollation>DATABASE_DEFAULT</CatalogCollation>", null)]
    [InlineData(Dsp + "<Containment>partial</Containment>", "Latin1_General_100_CI_AS_KS_WS_SC")]
    [InlineData(Dsp + "<Containment>None</Containment>", null)]
    public void A_project_s_catalog_collation_is_the_one_its_package_would_record(string properties, string? catalog)
    {
        using var folder = new TempDirectory();
        var read = Read(folder, Sdk(properties: properties), ("p/a.sql", Proc("a")));

        Assert.Equal(catalog, read.Model.CatalogCollation);
        Assert.Empty(read.Diagnostics);
    }

    [Fact]
    public void A_project_whose_containment_is_not_evaluated_has_no_catalog_collation()
    {
        using var folder = new TempDirectory();
        var read = Read(folder, Sdk(properties: AzureDsp + "<Containment>$(FromTheBuildServer)</Containment><CatalogCollation>DATABASE_DEFAULT</CatalogCollation>"), ("p/a.sql", Proc("a")));

        Assert.Null(read.Model.CatalogCollation);
        Assert.Contains(read.Diagnostics, d => d.Message.Contains("Containment", StringComparison.Ordinal));
    }

    [Fact]
    public void A_project_without_a_dsp_is_reported_and_its_level_is_compatibility_mode_or_unknown()
    {
        using var folder = new TempDirectory();
        var bare = Read(folder, Sdk(properties: ""));
        using var other = new TempDirectory();
        var given = Read(other, Sdk(properties: "<CompatibilityMode>150</CompatibilityMode>"));
        using var azure = new TempDirectory();
        var cloud = Read(azure, Sdk(properties: "<DSP>Microsoft.Data.Tools.Schema.Sql.SqlAzureV12DatabaseSchemaProvider</DSP>"));

        Assert.Contains(bare.Diagnostics, d => d.Code == SourceCodes.PartNotRead && d.Message.Contains("names no DSP", StringComparison.Ordinal));
        Assert.Null(bare.Model.Settings!.CompatibilityLevel);
        Assert.Equal(150, given.Model.Settings!.CompatibilityLevel);
        Assert.Null(cloud.Model.Settings!.CompatibilityLevel);
        Assert.Empty(cloud.Diagnostics);
    }

    [Theory]
    [InlineData("SqlDwDatabaseSchemaProvider")]
    [InlineData("SqlDwUnifiedDatabaseSchemaProvider")]
    public void A_project_built_for_a_warehouse_is_read_with_a_warning_and_none_of_its_keys_holds(string provider)
    {
        // A warehouse checks no key. A Fabric build accepts one not declared NOT ENFORCED, so neither key below is read as holding.
        using var folder = new TempDirectory();
        var read = Read(
            folder,
            Sdk(properties: $"<DSP>Microsoft.Data.Tools.Schema.Sql.{provider}</DSP>"),
            ("p/t.sql", "CREATE TABLE dbo.gadget (id int NOT NULL, CONSTRAINT pk_gadget PRIMARY KEY NONCLUSTERED (id) NOT ENFORCED);"),
            ("p/u.sql", "CREATE TABLE dbo.widget (id int NOT NULL, CONSTRAINT pk_widget PRIMARY KEY NONCLUSTERED (id));"));

        var warning = Assert.Single(read.Diagnostics);
        Assert.Equal(SourceCodes.OtherPlatform, warning.Code);
        Assert.Equal(new SourceLocation("p.sqlproj", 1, 2), warning.At);
        Assert.Contains($"p.sqlproj is built for Microsoft.Data.Tools.Schema.Sql.{provider}, which isn't SQL Server", warning.Message, StringComparison.Ordinal);
        Assert.Contains("its keys are read as not holding.", warning.Message, StringComparison.Ordinal);
        foreach (var name in (string[])["gadget", "widget"])
        {
            var table = read.Model.FindTable(new ObjectName("dbo", name))!;
            Assert.NotNull(Assert.Single(table.UniqueKeys).DisabledAt);
            Assert.Empty(table.PrimaryKey);
        }
    }

    [Fact]
    public void A_setting_from_the_nearest_directory_build_props_is_read_and_one_further_up_only_if_it_imports_it()
    {
        using var folder = new TempDirectory();
        folder.File("Directory.Build.props", "<Project><PropertyGroup><DefaultCollation>Latin1_General_100_CI_AI</DefaultCollation><AnsiWarnings>False</AnsiWarnings></PropertyGroup></Project>");
        folder.File("p/Directory.Build.props", "<Project><PropertyGroup><ArithAbort>False</ArithAbort></PropertyGroup></Project>");
        var nearest = Read(folder, Sdk());
        folder.File("p/Directory.Build.props", "<Project><Import Project=\"$([MSBuild]::GetPathOfFileAbove('Directory.Build.props', '$(MSBuildThisFileDirectory)../'))\" /><PropertyGroup><ArithAbort>False</ArithAbort></PropertyGroup></Project>");
        var importing = Read(folder, Sdk());

        Assert.Equal("SQL_Latin1_General_CP1_CI_AS", nearest.Model.Settings!.Collation);
        Assert.False(nearest.Model.Settings.ArithAbort);
        Assert.True(nearest.Model.Settings.AnsiWarnings);
        Assert.Contains(importing.Diagnostics, d => d.Code == SourceCodes.PartNotRead && d.Message.Contains("property function", StringComparison.Ordinal) && d.At is SourceLocation { File: "Directory.Build.props" });
    }

    [Fact]
    public void A_project_reads_the_same_wherever_it_is_copied()
    {
        using var folder = new TempDirectory();
        foreach (var project in (string[])["orchard", "orchard-beyond", "press", "cellar"])
        {
            foreach (var file in Directory.EnumerateFiles(Path.Combine(Projects, project), "*", SearchOption.AllDirectories))
            {
                var copy = Path.Combine(folder.Path, project, Path.GetRelativePath(Path.Combine(Projects, project), file));
                Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                File.Copy(file, copy);
            }
        }

        var here = SqlProject.LoadProject(Path.Combine(Projects, "orchard", "orchard.sqlproj"), []);
        var there = SqlProject.LoadProject(Path.Combine(folder.Path, "orchard", "orchard.sqlproj"), []);

        Assert.Empty(here.Diagnostics);
        Assert.Empty(there.Diagnostics);
        Assert.Equal(IrJsonWriter.Write(here.Infer(here.Procedures).Expected()), IrJsonWriter.Write(there.Infer(there.Procedures).Expected()));
    }

    // What isn't evaluated: each names itself once, and only what it touches isn't read.

    public static TheoryData<string, string, string> Unevaluated { get; } = new()
    {
        { "a property function", "<Build Include=\"$([System.IO.Path]::Combine('x', 'a.sql'))\" />", "the property function $([System.IO.Path]::Combine('x', 'a.sql')) isn't evaluated" },
        { "an item list", "<Build Include=\"@(Other)\" />", "the item list @(Other) isn't evaluated" },
        { "a property defined nowhere", "<Build Include=\"$(Elsewhere)\\a.sql\" />", "$(Elsewhere) is defined nowhere in the project" },
        { "a condition it can't evaluate", "<Build Include=\"a.sql\" Condition=\"$([MSBuild]::IsOSPlatform('Windows'))\" />", "isn't evaluated" },
        { "a condition function it doesn't know", "<Build Include=\"a.sql\" Condition=\"Exists('a.sql') And IsWindows()\" />", "the condition function IsWindows() isn't evaluated" },
        { "metadata batching", "<Build Include=\"a.sql\" Condition=\"'%(Extension)' == '.sql'\" />", "the metadata %(Extension) isn't evaluated" },
    };

    [Theory]
    [MemberData(nameof(Unevaluated))]
    public void An_item_that_isn_t_evaluated_names_itself_once_and_only_it_isn_t_read(string what, string item, string why)
    {
        using var folder = new TempDirectory();
        var read = Read(folder, Legacy(item + "<Build Include=\"b.sql\" />"), ("p/a.sql", Proc("a")), ("p/b.sql", Proc("b")));

        _ = what;
        var reported = Assert.Single(read.Diagnostics);
        Assert.Equal(SourceCodes.PartNotRead, reported.Code);
        Assert.Contains(why, reported.Message, StringComparison.Ordinal);
        Assert.StartsWith("p.sqlproj:", reported.At!.ToString(), StringComparison.Ordinal);
        Assert.Equal(["b"], Procedures(read));
    }

    [Fact]
    public void A_setting_that_isn_t_evaluated_names_itself_once_and_the_rest_are_read()
    {
        using var folder = new TempDirectory();
        var read = Read(folder, Sdk(properties: Dsp + "<DefaultCollation>Latin1_General_100_CI_AS</DefaultCollation><ArithAbort>$(FromTheBuildServer)</ArithAbort>"), ("p/a.sql", Proc("a")));

        var reported = Assert.Single(read.Diagnostics);
        Assert.Contains("ArithAbort, a setting of the database, isn't read: $(FromTheBuildServer) is defined nowhere", reported.Message, StringComparison.Ordinal);
        Assert.Null(read.Model.Settings);
        Assert.Equal("Latin1_General_100_CI_AS", read.Model.DefaultCollation);
        Assert.Equal(["a"], Procedures(read));
    }

    [Theory]
    [InlineData(Dsp + "<CompatibilityMode>120</CompatibilityMode><ArithAbort>$(FromTheBuildServer)</ArithAbort>", 120)]
    [InlineData(Dsp + "<ArithAbort>$(FromTheBuildServer)</ArithAbort>", 160)]
    [InlineData(Dsp + "<CompatibilityMode>120</CompatibilityMode><DefaultCollation>$(FromTheBuildServer)</DefaultCollation>", 120)]
    [InlineData("<DSP>$(FromTheBuildServer)</DSP><CompatibilityMode>120</CompatibilityMode>", 120)]
    [InlineData(Dsp + "<CompatibilityMode>$(FromTheBuildServer)</CompatibilityMode>", null)]
    [InlineData(Dsp + "<CompatibilityMode>newest</CompatibilityMode>", null)]
    [InlineData("<DSP>$(FromTheBuildServer)</DSP>", null)]
    public void A_level_the_project_is_sure_of_is_read_alone_when_another_setting_isn_t(string properties, int? level)
    {
        // CompatibilityMode decides whatever the DSP is, so a doubt about the DSP leaves it sure; a doubt about CompatibilityMode
        // leaves nothing sure, since the DSP's number is the level only where CompatibilityMode isn't set.
        using var folder = new TempDirectory();
        var read = Read(folder, Sdk(properties: properties), ("p/a.sql", Proc("a")));

        Assert.Null(read.Model.Settings);
        Assert.Equal(level, read.Model.CompatibilityLevel);
        Assert.Contains(read.Diagnostics, d => d.Code == SourceCodes.PartNotRead);
    }

    [Fact]
    public void A_level_that_differs_as_release_is_said_where_another_setting_isn_t_read()
    {
        using var folder = new TempDirectory();
        var read = Read(
            folder,
            Sdk(properties: Dsp + "<ArithAbort>$(FromTheBuildServer)</ArithAbort><CompatibilityMode>150</CompatibilityMode><CompatibilityMode Condition=\"'$(Configuration)' == 'Release'\">120</CompatibilityMode>"),
            ("p/a.sql", Proc("a")));

        Assert.Equal(150, read.Model.CompatibilityLevel);
        Assert.Contains(read.Diagnostics, d => d.Message.Contains("builds differently as Release than as Debug: the database's settings", StringComparison.Ordinal));
    }

    [Fact]
    public void A_choose_doubts_what_it_sets_and_nothing_else_and_a_script_it_may_take_out_isn_t_read()
    {
        using var folder = new TempDirectory();
        var read = Read(folder, Sdk("""
            <Choose>
              <When Condition="'$(Configuration)' == 'Debug'"><PropertyGroup><DefaultCollation>Latin1_General_100_CI_AS</DefaultCollation></PropertyGroup></When>
              <Otherwise><ItemGroup><None Include="a.sql" /></ItemGroup></Otherwise>
            </Choose>
            """), ("p/a.sql", Proc("a")), ("p/b.sql", Proc("b")));

        Assert.Equal(2, read.Diagnostics.Count(d => d.Message.Contains("Choose isn't evaluated", StringComparison.Ordinal)));
        Assert.Contains(read.Diagnostics, d => d.Message.StartsWith("a.sql isn't read: the None Include", StringComparison.Ordinal));
        Assert.Null(read.Model.DefaultCollation);
        Assert.Equal(["b"], Procedures(read));
    }

    [Fact]
    public void An_import_that_isn_t_found_or_evaluated_is_reported_and_one_that_is_is_read()
    {
        using var folder = new TempDirectory();
        var read = Read(
            folder,
            Sdk("""
                <Import Project="shared.props" />
                <Import Project="missing.props" />
                <Import Project="$(Elsewhere)\x.props" />
                <Import Project="*.props" />
                """),
            ("p/shared.props", "<Project><PropertyGroup><DefaultCollation>Latin1_General_100_CI_AI</DefaultCollation></PropertyGroup></Project>"));

        Assert.Equal("Latin1_General_100_CI_AI", read.Model.DefaultCollation);
        Assert.Equal(3, read.Diagnostics.Count(d => d.Code == SourceCodes.PartNotRead && d.Message.StartsWith("The import of", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_target_with_something_in_it_is_reported_as_not_read()
    {
        using var folder = new TempDirectory();
        var read = Read(folder, Sdk("<Target Name=\"AddScripts\" BeforeTargets=\"Build\"><ItemGroup><Build Include=\"extra.sql\" /></ItemGroup></Target><Target Name=\"Empty\" />"));

        var reported = Assert.Single(read.Diagnostics);
        Assert.Contains("The target AddScripts runs during a build", reported.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void What_a_property_or_condition_touches_that_isn_t_read_says_nothing()
    {
        using var folder = new TempDirectory();
        var read = Read(folder, Sdk("<ItemGroup Condition=\"'$(GITHUB_ACTIONS)' == 'true'\"><PackageDownload Include=\"x\" /></ItemGroup>", Dsp + "<Odd>$([System.DateTime]::Now)</Odd><Ci Condition=\"$(Weird)\">1</Ci>"), ("p/a.sql", Proc("a")));

        Assert.Empty(read.Diagnostics);
    }

    [Fact]
    public void What_differs_as_release_is_reported_and_debug_is_read()
    {
        using var folder = new TempDirectory();
        var read = Read(folder, Sdk("<ItemGroup Condition=\"'$(Configuration)' == 'Release'\"><Build Remove=\"debug_only.sql\" /></ItemGroup>"), ("p/a.sql", Proc("a")), ("p/debug_only.sql", Proc("debug_only")));

        Assert.Equal(["a", "debug_only"], Procedures(read));
        var reported = Assert.Single(read.Diagnostics);
        Assert.Contains("builds differently as Release than as Debug: the scripts debug_only.sql", reported.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_project_of_another_sdk_isn_t_read()
    {
        using var folder = new TempDirectory();
        var read = Read(folder, Sdk(sdk: "MSBuild.Sdk.SqlProj/3.0.0"), ("p/a.sql", Proc("a")));

        var reported = Assert.Single(read.Diagnostics);
        Assert.Equal(SourceCodes.UnreadableProject, reported.Code);
        Assert.Empty(read.Model.Procedures);
    }

    [Theory]
    [InlineData("not XML")]
    [InlineData("<Project><ItemGroup>")]
    public void Why_a_file_isn_t_xml_ends_with_one_full_stop(string text)
    {
        using var folder = new TempDirectory();
        folder.File("part.props", text);

        var project = Assert.Single(SqlProjectReader.Read(folder.File("p.sqlproj", text)).Diagnostics);
        var import = Assert.Single(SqlProjectReader.Read(folder.File("q.sqlproj", Sdk().Replace("</Project>", "<Import Project=\"part.props\" /></Project>", StringComparison.Ordinal))).Diagnostics, d => d.Code == SourceCodes.PartNotRead);

        Assert.StartsWith("p.sqlproj can't be read as a project: ", project.Message, StringComparison.Ordinal);
        Assert.Matches("[^.]\\.$", project.Message);
        Assert.Matches("[^.]\\. What it defines is not seen\\.$", import.Message);
    }

    [Fact]
    public void A_file_that_isn_t_a_project_isn_t_read()
    {
        using var folder = new TempDirectory();
        var read = SqlProjectReader.Read(folder.File("p.sqlproj", "<NotAProject />"));

        Assert.Equal(SourceCodes.UnreadableProject, Assert.Single(read.Diagnostics).Code);
    }

    [Fact]
    public void Csharp_files_a_project_compiles_are_reported_as_not_read()
    {
        using var folder = new TempDirectory();
        var read = Read(folder, Legacy("<Compile Include=\"Clr.cs\" /><Build Include=\"a.sql\" />"), ("p/a.sql", Proc("a")), ("p/Clr.cs", "class C { }"));

        Assert.Contains("compiles C# files", Assert.Single(read.Diagnostics).Message, StringComparison.Ordinal);
    }

    // References.

    [Fact]
    public void A_project_of_the_same_database_is_read_with_its_own_settings_transitively_and_each_once()
    {
        using var folder = new TempDirectory();
        folder.File("q/q.sqlproj", Sdk("<ItemGroup><ProjectReference Include=\"..\\r\\r.sqlproj\" /></ItemGroup>", Dsp + "<QuotedIdentifier>False</QuotedIdentifier>"));
        folder.File("q/q.sql", Proc("in_q", "SELECT \"ripe\" AS state;"));
        folder.File("r/r.sqlproj", Sdk());
        folder.File("r/r.sql", Proc("in_r", "SELECT \"ripe\" AS state;"));
        var read = Read(
            folder,
            Sdk("<ItemGroup><ProjectReference Include=\"../q/q.sqlproj\" /><ProjectReference Include=\"../R/R.sqlproj\" /></ItemGroup>", Dsp + "<DefaultCollation>Latin1_General_100_CI_AS</DefaultCollation>"),
            ("p/p.sql", Proc("in_p", "SELECT \"ripe\" AS state;")));

        Assert.Empty(read.Diagnostics);
        Assert.Equal(["in_p", "in_q", "in_r"], Procedures(read));
        Assert.Equal(3, read.Projects.Count);
        Assert.False(QuotedIdentifierOff(read, "in_p"));
        Assert.True(QuotedIdentifierOff(read, "in_q"));
        Assert.False(QuotedIdentifierOff(read, "in_r"));
        Assert.Equal("Latin1_General_100_CI_AS", read.Model.Settings!.Collation);
        Assert.Equal("../q/q.sql", read.Model.FindProcedure(new ObjectName("dbo", "in_q"))!.Span.File);
    }

    [Fact]
    public void A_project_of_the_same_database_not_found_is_one_warning_and_the_model_says_what_it_lacks()
    {
        using var folder = new TempDirectory();
        var read = Read(folder, Sdk("<ItemGroup><ProjectReference Include=\"..\\gone\\gone.sqlproj\" /></ItemGroup>"), ("p/a.sql", Proc("a")));

        var reported = Assert.Single(read.Diagnostics);
        Assert.Equal(SourceCodes.ProjectNotFound, reported.Code);
        Assert.Equal([new UnreadPart("gone.sqlproj", "p.sqlproj")], read.Model.Unread);
    }

    [Fact]
    public void An_object_two_projects_define_is_defined_twice()
    {
        using var folder = new TempDirectory();
        folder.File("q/q.sqlproj", Sdk());
        folder.File("q/a.sql", Proc("a"));
        var read = Read(folder, Sdk("<ItemGroup><ProjectReference Include=\"..\\q\\q.sqlproj\" /></ItemGroup>"), ("p/a.sql", Proc("a")));

        Assert.Equal(SourceCodes.DefinedTwice, Assert.Single(read.Diagnostics).Code);
    }

    [Fact]
    public void A_reference_to_a_project_that_isn_t_a_database_project_is_passed_over()
    {
        using var folder = new TempDirectory();
        var read = Read(folder, Sdk("<ItemGroup><ProjectReference Include=\"..\\clr\\Clr.csproj\" /></ItemGroup>"), ("p/a.sql", Proc("a")));

        Assert.Empty(read.Diagnostics);
    }

    // Round 1 of the review.

    public static TheoryData<string, string, string> DoubtedTakeOuts { get; } = new()
    {
        { "<Build Remove=\"$(NotDefinedAnywhere)gone.sql\" />", "No script of p.sqlproj is read: the Build Remove", "" },
        { "<PostDeploy Include=\"$(DeployFolder)post.sql\" />", "No script of p.sqlproj is read: the PostDeploy Include", "" },
        { "<None Include=\"gone.sql\" Condition=\"$([System.OperatingSystem]::IsWindows())\" />", "gone.sql isn't read: the None Include", "kept" },
        { "<Build Update=\"gone.sql\" Condition=\"'$(Quoting)' == 'off'\" QuotedIdentifier=\"Off\" />", "gone.sql isn't read: the Build Update", "kept" },
    };

    [Theory]
    [MemberData(nameof(DoubtedTakeOuts))]
    public void A_script_a_doubted_item_may_take_out_or_change_isn_t_read_and_that_is_said(string item, string said, string read)
    {
        using var folder = new TempDirectory();
        var result = Read(folder, Sdk($"<ItemGroup>{item}</ItemGroup>"), ("p/gone.sql", Proc("gone")), ("p/kept.sql", Proc("kept")), ("p/post.sql", "PRINT 1;"));

        Assert.Equal(read.Length == 0 ? [] : [read], Procedures(result));
        var reported = Assert.Single(result.Diagnostics);
        Assert.Equal(SourceCodes.PartNotRead, reported.Code);
        Assert.StartsWith(said, reported.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_doubted_none_in_a_legacy_project_takes_nothing_out_and_says_nothing()
    {
        using var folder = new TempDirectory();
        var read = Read(folder, Legacy("<Build Include=\"a.sql\" /><None Include=\"$(Elsewhere)a.sql\" />"), ("p/a.sql", Proc("a")));

        Assert.Empty(read.Diagnostics);
        Assert.Equal(["a"], Procedures(read));
    }

    [Fact]
    public void An_include_with_r_in_a_comment_or_a_string_takes_nothing_out_as_the_build_observed()
    {
        using var folder = new TempDirectory();
        var read = Read(
            folder,
            Sdk("<ItemGroup><PostDeploy Include=\"deploy\\post.sql\" /></ItemGroup>"),
            ("p/deploy/post.sql", "/*\n:r .\\in_block.sql\n/* nested */\n:r .\\in_nested.sql\n*/\n-- :r .\\in_dash.sql\nPRINT '\n:r .\\in_string.sql\n';\nGO\n:r .\\real.sql\n"),
            ("p/deploy/in_block.sql", Proc("in_block")), ("p/deploy/in_nested.sql", Proc("in_nested")), ("p/deploy/in_dash.sql", Proc("in_dash")),
            ("p/deploy/in_string.sql", Proc("in_string")), ("p/deploy/real.sql", Proc("real")));

        Assert.Empty(read.Diagnostics);
        Assert.Equal(["in_block", "in_dash", "in_nested", "in_string"], Procedures(read));
    }

    [Fact]
    public void A_missing_project_is_reported_once_naming_every_project_that_refers_to_it()
    {
        using var folder = new TempDirectory();
        folder.File("b/b.sqlproj", Sdk("<ItemGroup><ProjectReference Include=\"../gone/gone.sqlproj\" /></ItemGroup>"));
        folder.File("c/c.sqlproj", Sdk("<ItemGroup><ProjectReference Include=\"..\\GONE\\Gone.sqlproj\" /></ItemGroup>"));
        var read = Read(folder, Sdk("<ItemGroup><ProjectReference Include=\"../b/b.sqlproj\" /><ProjectReference Include=\"../c/c.sqlproj\" /><ProjectReference Include=\"../gone/gone.sqlproj\" /></ItemGroup>"));

        var reported = Assert.Single(read.Diagnostics);
        Assert.Equal(SourceCodes.ProjectNotFound, reported.Code);
        Assert.StartsWith("p.sqlproj, b.sqlproj, c.sqlproj refer to", reported.Message, StringComparison.Ordinal);
        Assert.Equal([new UnreadPart("gone.sqlproj", "p.sqlproj, b.sqlproj, c.sqlproj")], read.Model.Unread);
    }

    [Fact]
    public void A_problem_in_a_referenced_project_is_printed_where_that_project_is()
    {
        using var folder = new TempDirectory();
        folder.File("q/q.sqlproj", Sdk("<ItemGroup><Build Include=\"missing.sql\" /></ItemGroup>"));
        folder.File("p/p.sqlproj", Sdk("<ItemGroup><ProjectReference Include=\"../q/q.sqlproj\" /></ItemGroup>"));
        folder.File("p/a.sql", "CREATE PROCEDURE dbo.a AS SELECT 1 AS one;");
        using var output = new StringWriter();
        using var error = new StringWriter();

        HaruspexCli.Run(["generate", "p/p.sqlproj", "--include", "*.*", "--out", "out"], output, error, folder.Path);

        Assert.StartsWith("q/q.sqlproj:", error.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("..", error.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(FolderLinkKind.Symbolic)]
    [InlineData(FolderLinkKind.Junction)]
    public void A_link_that_loops_back_is_walked_once_and_a_link_to_a_folder_elsewhere_is_read(FolderLinkKind kind)
    {
        using var folder = new TempDirectory();
        folder.File("p/real.sql", Proc("real"));
        folder.File("shared/linked.sql", Proc("linked"));
        FolderLink.Make(kind, Path.Combine(folder.Path, "p", "loop"), Path.Combine(folder.Path, "p"));
        FolderLink.Make(kind, Path.Combine(folder.Path, "p", "elsewhere"), Path.Combine(folder.Path, "shared"));
        var read = Read(folder, Sdk());

        Assert.Empty(read.Diagnostics);
        Assert.Equal(["linked", "real"], Procedures(read));
    }

    [Theory]
    [InlineData(FolderLinkKind.Symbolic)]
    [InlineData(FolderLinkKind.Junction)]
    public void A_link_to_a_folder_that_isn_t_there_stops_a_build_on_windows_and_is_passed_over_elsewhere(FolderLinkKind kind)
    {
        // Windows lists such a link as a folder, which can't be entered: a build then takes **/*.sql as a file's name and stops
        // (SQL72001, observed). Linux lists it as no folder, so the walk passes it by. It crashed on Windows before.
        using var folder = new TempDirectory();
        folder.File("p/real.sql", Proc("real"));
        Directory.CreateDirectory(Path.Combine(folder.Path, "p", "sub"));
        FolderLink.Make(kind, Path.Combine(folder.Path, "p", "sub", "dangling"), Path.Combine(folder.Path, "gone"));
        var read = Read(folder, Sdk());

        if (OperatingSystem.IsWindows())
        {
            var stops = Assert.Single(read.Diagnostics);
            Assert.Equal(SourceCodes.ScriptNotFound, stops.Code);
            Assert.Equal(
                $"p.sqlproj builds **/*.sql, which a build can't expand: {DiagnosticFormatter.PathAsShown(Path.Combine(folder.Path, "p", "sub", "dangling"))} is a link to {Path.Combine(folder.Path, "gone")}, which isn't there, so the build takes the pattern for a file's name, and stops (SQL72001).",
                stops.Message);
            Assert.Empty(Procedures(read));
        }
        else
        {
            Assert.Empty(read.Diagnostics);
            Assert.Equal(["real"], Procedures(read));
        }
    }

    [Fact]
    public void A_project_read_through_a_share_follows_its_junctions()
    {
        // A junction's end, asked for through \\localhost\C$, named a folder under the working one, and the read crashed (observed on Windows).
        using var folder = new TempDirectory();
        folder.File("p/real.sql", Proc("real"));
        folder.File("shared/linked.sql", Proc("linked"));
        FolderLink.Make(FolderLinkKind.Junction, Path.Combine(folder.Path, "p", "elsewhere"), Path.Combine(folder.Path, "shared"));
        var project = folder.File("p/p.sqlproj", Sdk());

        var read = SqlProjectReader.Read(LocalShare.Of(project), [], new PackageCache(Path.Combine(folder.Path, "no-packages")));

        Assert.Empty(read.Diagnostics);
        Assert.Equal(["linked", "real"], Procedures(read));
    }

    [Fact]
    public void A_script_the_default_items_already_hold_included_again_is_said_and_read_once()
    {
        using var folder = new TempDirectory();
        var read = Read(folder, Sdk("<ItemGroup><Build Include=\"dup.sql\" /></ItemGroup>"), ("p/dup.sql", Proc("dup")));

        Assert.Equal(["dup"], Procedures(read));
        Assert.Contains("NETSDK1022", Assert.Single(read.Diagnostics).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Item_metadata_false_is_off_and_true_is_on()
    {
        using var folder = new TempDirectory();
        var read = Read(folder, Legacy("<Build Include=\"off.sql\" QuotedIdentifier=\"False\" AnsiNulls=\"FALSE\" /><Build Include=\"on.sql\" QuotedIdentifier=\"true\" />", "<QuotedIdentifier>False</QuotedIdentifier>"),
            ("p/off.sql", Proc("off_quoted", "SELECT \"ripe\" AS state;")), ("p/on.sql", Proc("on_quoted", "SELECT \"ripe\" AS state;")));

        Assert.True(QuotedIdentifierOff(read, "off_quoted"));
        Assert.True(read.Model.FindProcedure(new ObjectName("dbo", "off_quoted"))!.AnsiNullsOff);
        Assert.False(QuotedIdentifierOff(read, "on_quoted"));
    }

    [Fact]
    public void Exists_is_true_for_a_file_that_is_there_and_false_for_one_that_isn_t()
    {
        using var folder = new TempDirectory();
        var read = Read(
            folder,
            Legacy("<Build Include=\"a.sql\" Condition=\"Exists('a.sql')\" /><Build Include=\"b.sql\" Condition=\"Exists('no_such.sql')\" /><Build Include=\"c.sql\" Condition=\"!Exists('NO_SUCH\\c.sql')\" />"),
            ("p/a.sql", Proc("a")), ("p/b.sql", Proc("b")), ("p/c.sql", Proc("c")));

        Assert.Empty(read.Diagnostics);
        Assert.Equal(["a", "c"], Procedures(read));
    }

    [Fact]
    public void Microsoft_build_sql_2_3_0_takes_a_preplan_script_out_and_says_nothing()
    {
        using var folder = new TempDirectory();
        var read = Read(folder, Sdk("<ItemGroup><PrePlan Include=\"plan.sql\" /></ItemGroup>"), ("p/plan.sql", Proc("planned")), ("p/a.sql", Proc("a")));

        Assert.Empty(read.Diagnostics);
        Assert.Equal(["a"], Procedures(read));
    }

    [Fact]
    public void A_target_is_reported_once_however_many_projects_define_it()
    {
        const string Target = "<Target Name=\"Stamp\" AfterTargets=\"Build\"><Message Text=\"built\" /></Target>";
        using var folder = new TempDirectory();
        folder.File("q/q.sqlproj", Sdk(Target));
        var read = Read(folder, Sdk(Target + "<ItemGroup><ProjectReference Include=\"../q/q.sqlproj\" /></ItemGroup>"));

        var reported = Assert.Single(read.Diagnostics);
        Assert.Contains("The target Stamp, which 2 projects import or define, runs during a build", reported.Message, StringComparison.Ordinal);
    }

    // Round 2 of the review.

    [Fact]
    public void A_dash_comment_ends_at_its_line_so_an_apostrophe_or_a_block_start_in_it_hides_no_include_after_it()
    {
        using var folder = new TempDirectory();
        var read = Read(
            folder,
            Sdk("<ItemGroup><PostDeploy Include=\"post.sql\" /></ItemGroup>"),
            ("p/post.sql", "-- don't seed twice\n:r .\\first.sql\n-- /* not a comment's start\n:r .\\second.sql\n"),
            ("p/first.sql", Proc("first")), ("p/second.sql", Proc("second")), ("p/kept.sql", Proc("kept")));

        Assert.Empty(read.Diagnostics);
        Assert.Equal(["kept"], Procedures(read));
    }

    [Fact]
    public void One_script_a_doubted_item_may_take_out_is_it_and_more_are_them()
    {
        using var folder = new TempDirectory();
        var one = Read(folder, Sdk("<ItemGroup><None Include=\"a.sql\" Condition=\"$(Elsewhere)\" /></ItemGroup>"), ("p/a.sql", Proc("a")), ("p/b.sql", Proc("b")));
        using var other = new TempDirectory();
        var two = Read(other, Sdk("<ItemGroup><None Include=\"*.sql\" Condition=\"$(Elsewhere)\" /></ItemGroup>"), ("p/a.sql", Proc("a")), ("p/b.sql", Proc("b")));

        Assert.Contains("a.sql isn't read: the None Include \"a.sql\" of p.sqlproj may take it out of the build", Assert.Single(one.Diagnostics).Message, StringComparison.Ordinal);
        Assert.Contains("a.sql, b.sql aren't read: the None Include \"*.sql\" of p.sqlproj may take them out of the build", Assert.Single(two.Diagnostics).Message, StringComparison.Ordinal);
    }
}
