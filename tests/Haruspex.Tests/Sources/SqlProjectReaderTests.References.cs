using Haruspex.Cli;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources;
using Haruspex.SqlServer.Sources.Projects;

namespace Haruspex.Tests.Sources;

/// <summary>
/// What a project refers to, read as its build takes it (decision 0045): another database's project, a DACPAC by its path or in a
/// NuGet package, of the project's own database or another, and Visual Studio's own <c>master.dacpac</c>. The packages are the
/// ones in <c>tests/dacpacs</c>: harbour's, built by DacFx, and the stand-in in <c>master.dacpac</c>'s shape.
/// </summary>
public partial class SqlProjectReaderTests
{
    private static string Dacpacs => Path.Combine(RepositoryPaths.Root, "tests", "dacpacs");

    private static string MasterShape => Path.Combine(Dacpacs, "master-shape");

    /// <summary>
    /// The project <c>p/p.sqlproj</c> of <paramref name="project"/>, beside the files given, read with <paramref name="search"/> as
    /// the config file's <c>references</c> and the package cache in <c>packages</c>, which holds only what the test puts there.
    /// </summary>
    private static SqlProjectReadResult ReadWith(TempDirectory folder, string project, IReadOnlyList<string>? search = null, params (string Path, string Text)[] files) =>
        ReadWith(folder, project, search, [], files);

    /// <summary>As the other, with <paramref name="builds"/> as the config file's <c>builds</c>.</summary>
    private static SqlProjectReadResult ReadWith(TempDirectory folder, string project, IReadOnlyList<string>? search, IReadOnlyCollection<string> builds, params (string Path, string Text)[] files)
    {
        foreach (var (path, text) in files)
            folder.File(path, text);
        return SqlProjectReader.Read(folder.File("p/p.sqlproj", project), search ?? [], new PackageCache(Path.Combine(folder.Path, "packages")), builds);
    }

    /// <summary>Copies a package of <c>tests/dacpacs</c> to <paramref name="to"/>, under <paramref name="folder"/>.</summary>
    private static void Copy(TempDirectory folder, string from, string to)
    {
        var target = Path.Combine(folder.Path, to);
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        File.Copy(Path.Combine(Dacpacs, from), target);
    }

    /// <summary>The stand-in for <c>master.dacpac</c>, where a restore of the master package at <paramref name="version"/> puts it.</summary>
    private static void Restored(TempDirectory folder, string version = "170.0.0") =>
        Copy(folder, Path.Combine("master-shape", "master.dacpac"), Path.Combine("packages", "microsoft.sqlserver.dacpacs.master", version, "tools", "master.dacpac"));

    private static string[] Tables(DatabaseModel model) => [.. model.Tables.Select(t => t.Name.ToString()).Order(StringComparer.Ordinal)];

    private const string Vault = """
        <ItemGroup>
          <ProjectReference Include="..\vault\vault.sqlproj"><DatabaseSqlCmdVariable>VaultDb</DatabaseSqlCmdVariable></ProjectReference>
          <SqlCmdVariable Include="VaultDb"><DefaultValue>vault</DefaultValue><Value>$(SqlCmdVar__1)</Value></SqlCmdVariable>
        </ItemGroup>
        """;

    private static void VaultProject(TempDirectory folder, string items = "")
    {
        folder.File("vault/vault.sqlproj", Sdk(items, Dsp + "<DefaultCollation>Latin1_General_100_CS_AS</DefaultCollation>"));
        folder.File("vault/entry.sql", "CREATE TABLE books.entry (entry_id int NOT NULL, memo varchar(20) NULL);");
    }

    public static TheoryData<string> ChangesElsewhere => [.. ChangedElsewhere.All.Keys];

    /// <summary>The server's answers are observed by <c>RenamedObjectObservationTests</c>.</summary>
    [Theory]
    [MemberData(nameof(ChangesElsewhere))]
    public void A_table_that_another_database_s_project_changes_is_unknown_here(string name)
    {
        var one = ChangedElsewhere.All[name];
        using var folder = new TempDirectory();
        VaultProject(folder);
        folder.File("vault/entry.sql", ChangedElsewhere.Tables[0]);
        folder.File("vault/page.sql", ChangedElsewhere.Tables[1]);
        folder.File("vault/line.sql", ChangedElsewhere.Tables[2]);
        folder.File("vault/later.sql", one.Change);
        folder.File("p/a.sql", "CREATE PROCEDURE dbo.a AS SELECT entry_id FROM [$(VaultDb)].books.entry;");
        folder.File("p/s.sql", "CREATE SYNONYM dbo.entries FOR [$(VaultDb)].books.entry;");
        folder.File("p/b.sql", "CREATE PROCEDURE dbo.b AS SELECT entry_id FROM dbo.entries;");
        folder.File("p/c.sql", "CREATE PROCEDURE dbo.c AS SELECT entry_id FROM [$(VaultDb)].books.line;");

        var document = SqlProject.LoadProject(folder.File("p/p.sqlproj", Sdk(Vault)), []).Infer([new ObjectName("dbo", "a"), new ObjectName("dbo", "b"), new ObjectName("dbo", "c")]).Expected();

        if (one.Named is not { } named)
        {
            Assert.Empty(document.Unknowns);
            return;
        }

        Assert.Equal(
            ["dbo.a", "dbo.b", "dbo.c"],
            document.Unknowns.Where(u => u.Reason == IrUnknownReason.Redefined && u.Detail.Contains($"{named} at ../vault/later.sql:1:", StringComparison.Ordinal)).Select(u => u.Object.ToString()).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Another_database_s_project_is_read_into_a_model_of_its_own_by_the_name_a_body_writes_it_by()
    {
        using var folder = new TempDirectory();
        VaultProject(folder);
        folder.File("almanac/almanac.sqlproj", Sdk());
        folder.File("almanac/season.sql", "CREATE TABLE dbo.season (season_id int NOT NULL);");
        var read = ReadWith(
            folder,
            Sdk(Vault + """<ItemGroup><ProjectReference Include="../almanac/almanac.sqlproj" DatabaseVariableLiteralValue="almanac" /></ItemGroup>"""),
            files: ("p/a.sql", Proc("a")));

        Assert.Empty(read.Diagnostics);
        Assert.Equal(["$(VaultDb)", "almanac"], read.Model.Databases.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["books.entry"], Tables(read.Model.Databases["$(VaultDb)"]));
        Assert.Equal("Latin1_General_100_CS_AS", read.Model.Databases["$(VaultDb)"].Settings!.Collation);
        Assert.Equal(["dbo.season"], Tables(read.Model.Databases["almanac"]));
        Assert.Empty(read.Model.Tables);
        Assert.Equal(["p.sqlproj", "vault.sqlproj", "almanac.sqlproj"], read.Projects.Select(Path.GetFileName));
        Assert.Equal("../vault/entry.sql", read.Model.Databases["$(VaultDb)"].Tables.Single().Span.File);
    }

    [Fact]
    public void A_variable_names_its_database_by_its_name_whether_or_not_the_project_declares_it_and_never_by_its_value()
    {
        using var folder = new TempDirectory();
        VaultProject(folder);
        var undeclared = ReadWith(folder, Sdk("""<ItemGroup><ProjectReference Include="..\vault\vault.sqlproj" DatabaseSqlCmdVariable="VaultDb" /></ItemGroup>"""));
        using var other = new TempDirectory();
        VaultProject(other);
        var valued = ReadWith(other, Sdk(Vault.Replace("$(SqlCmdVar__1)", "elsewhere", StringComparison.Ordinal)));

        Assert.Equal(["$(VaultDb)"], undeclared.Model.Databases.Keys);
        Assert.Equal(["$(VaultDb)"], valued.Model.Databases.Keys);
    }

    [Fact]
    public void Another_database_is_read_one_level_down_and_its_own_references_to_a_third_are_not()
    {
        using var folder = new TempDirectory();
        VaultProject(folder, """<ItemGroup><ProjectReference Include="../almanac/almanac.sqlproj" DatabaseVariableLiteralValue="almanac" /></ItemGroup>""");
        folder.File("almanac/almanac.sqlproj", Sdk());
        var read = ReadWith(folder, Sdk(Vault));

        Assert.Empty(read.Diagnostics);
        Assert.Empty(read.Model.Databases["$(VaultDb)"].Databases);
        Assert.DoesNotContain("almanac.sqlproj", read.Projects.Select(Path.GetFileName));
    }

    [Fact]
    public void A_dacpac_of_the_same_database_is_read_into_the_model_with_the_packages_of_its_database_it_refers_to()
    {
        using var folder = new TempDirectory();
        Copy(folder, Path.Combine("harbour", "crane.dacpac"), Path.Combine("lib", "crane.dacpac"));
        Copy(folder, Path.Combine("harbour", "quay.dacpac"), Path.Combine("lib", "quay.dacpac"));
        var read = ReadWith(folder, Sdk("""<ItemGroup><ArtifactReference Include="..\lib\crane.dacpac" /></ItemGroup>"""));

        Assert.Empty(read.Diagnostics);
        Assert.Contains("dock.crane", Tables(read.Model));
        Assert.Contains("dock.berth", Tables(read.Model));
        Assert.Equal("crane.dacpac/[dock].[crane]", read.Model.FindTable(new ObjectName("dock", "crane"))!.Span.File);
        Assert.Equal(["crane.dacpac", "quay.dacpac"], read.References.Select(r => r.Name));
        Assert.All(read.References, r => Assert.NotNull(r.Found));
        Assert.All(read.References, r => Assert.Null(r.Database));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_referenced_extract_s_key_constraints_hold_only_when_the_config_file_declares_it_a_build(bool declared)
    {
        // An extract can't say whether a constraint's index is disabled, and pk_shelf's is (decision 0120).
        using var folder = new TempDirectory();
        Copy(folder, Path.Combine("versions", "atelier-extract.dacpac"), Path.Combine("lib", "atelier-extract.dacpac"));
        var read = ReadWith(folder, Sdk("""<ItemGroup><ArtifactReference Include="..\lib\atelier-extract.dacpac" /></ItemGroup>"""), null, declared ? ["atelier-extract.dacpac"] : []);

        var key = Assert.Single(read.Model.FindTable(new ObjectName("studio", "shelf"))!.UniqueKeys);
        Assert.Equal(declared, key.DisabledAt is null);
    }

    [Theory]
    [InlineData("")]
    [InlineData("lib/b.dacpac")]
    [InlineData("b/bin/Debug/b.dacpac")]
    public void A_dacpac_that_refers_to_a_project_read_from_its_scripts_takes_that_project_built_or_not(string builtCopy)
    {
        // c.dacpac, of this database, refers to b.dacpac, which project b builds: the build takes b's package as b, read here from
        // its scripts, wherever a copy of it is or isn't.
        using var folder = new TempDirectory();
        folder.File("b/b.sqlproj", Sdk());
        folder.File("b/hoop.sql", "CREATE TABLE dbo.hoop (hoop_id int NOT NULL);");
        Directory.CreateDirectory(Path.Combine(folder.Path, "lib"));
        TestPackage.Write(Path.Combine(folder.Path, "lib", "c.dacpac"), TestPackage.Table("dbo", "rivet", "rivet_id int"), references: new TestPackage.Reference("b.dacpac"));
        if (builtCopy.Length > 0)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(folder.Path, builtCopy))!);
            TestPackage.Write(Path.Combine(folder.Path, builtCopy), TestPackage.Table("dbo", "hoop", "hoop_id int"));
        }

        var read = ReadWith(folder, Sdk("""<ItemGroup><ProjectReference Include="../b/b.sqlproj" /><ArtifactReference Include="../lib/c.dacpac" /></ItemGroup>"""));

        Assert.Empty(read.Diagnostics);
        Assert.Empty(read.Model.Unread);
        Assert.Equal(["dbo.hoop", "dbo.rivet"], Tables(read.Model));
        Assert.Equal("../b/hoop.sql", read.Model.FindTable(new ObjectName("dbo", "hoop"))!.Span.File);
    }

    [Fact]
    public void A_dacpac_of_another_database_is_read_into_a_model_of_its_own()
    {
        using var folder = new TempDirectory();
        Copy(folder, Path.Combine("harbour", "tally.dacpac"), Path.Combine("lib", "tally.dacpac"));
        var read = ReadWith(folder, Sdk("""<ItemGroup><ArtifactReference Include="../lib/tally.dacpac"><DatabaseSqlCmdVariable>Tally</DatabaseSqlCmdVariable></ArtifactReference></ItemGroup>"""));

        Assert.Empty(read.Diagnostics);
        Assert.Equal(["ledger.entry"], Tables(read.Model.Databases["$(Tally)"]));
        var reference = Assert.Single(read.References);
        Assert.Equal(("tally.dacpac", "$(Tally)"), (reference.Name, reference.Database));
    }

    [Fact]
    public void A_dacpac_not_found_is_one_warning_and_one_part_the_model_lacks_naming_every_project_that_refers_to_it()
    {
        using var folder = new TempDirectory();
        const string Gone = """<ItemGroup><ArtifactReference Include="../lib/gone.dacpac" /></ItemGroup>""";
        folder.File("q/q.sqlproj", Sdk(Gone));
        var read = ReadWith(folder, Sdk(Gone + """<ItemGroup><ProjectReference Include="../q/q.sqlproj" /></ItemGroup>"""));

        var reported = Assert.Single(read.Diagnostics);
        Assert.Equal(SourceCodes.ReferenceNotFound, reported.Code);
        Assert.Contains($"p.sqlproj refers to the DACPAC ../lib/gone.dacpac, of its own database, which isn't found: looked for at {DiagnosticFormatter.PathAsShown(Path.Combine(folder.Path, "lib", "gone.dacpac"))}.", reported.Message, StringComparison.Ordinal);
        var reference = Assert.Single(read.References);
        Assert.Equal(("gone.dacpac", null), (reference.Name, reference.Found));
        Assert.Equal([new UnreadPart("gone.dacpac", "p.sqlproj, q.sqlproj")], read.Model.Unread);
    }

    [Fact]
    public void An_artifact_is_where_its_include_says_and_its_hint_path_isn_t_used_as_its_build_observed()
    {
        using var folder = new TempDirectory();
        Copy(folder, Path.Combine("harbour", "tally.dacpac"), Path.Combine("lib", "tally.dacpac"));
        var read = ReadWith(folder, Sdk("""<ItemGroup><ArtifactReference Include="../lib/gone.dacpac"><HintPath>../lib/tally.dacpac</HintPath></ArtifactReference></ItemGroup>"""));

        Assert.Equal(SourceCodes.ReferenceNotFound, Assert.Single(read.Diagnostics).Code);
        Assert.Empty(read.Model.Tables);
    }

    [Fact]
    public void A_dacpac_not_where_its_build_takes_it_is_found_by_its_name_in_a_references_folder()
    {
        using var folder = new TempDirectory();
        Copy(folder, Path.Combine("harbour", "tally.dacpac"), Path.Combine("shared", "tally.dacpac"));
        var read = ReadWith(
            folder,
            Sdk("""<ItemGroup><ArtifactReference Include="..\elsewhere\tally.dacpac" DatabaseVariableLiteralValue="tally" /></ItemGroup>"""),
            [Path.Combine(folder.Path, "shared")]);

        Assert.Empty(read.Diagnostics);
        Assert.Equal(Path.Combine(folder.Path, "shared", "tally.dacpac"), Assert.Single(read.References).Found!.Path);
        Assert.Equal(["ledger.entry"], Tables(read.Model.Databases["tally"]));
    }

    [Theory]
    [InlineData("170.0.0")]
    [InlineData("170.0")]
    [InlineData("170.0.0.0")]
    public void The_master_package_s_dacpac_is_read_from_where_its_restore_put_it_as_the_database_master(string version)
    {
        using var folder = new TempDirectory();
        Restored(folder);
        var read = ReadWith(folder, Sdk($"""<ItemGroup><PackageReference Include="Microsoft.SqlServer.Dacpacs.Master" Version="{version}" /></ItemGroup>"""));

        Assert.Empty(read.Diagnostics);
        Assert.True(read.Model.Databases.ContainsKey("master"));
        var reference = Assert.Single(read.References);
        Assert.Equal(("master.dacpac", "master"), (reference.Name, reference.Database));
        Assert.EndsWith(Path.Combine("170.0.0", "tools", "master.dacpac"), reference.Found!.Path, StringComparison.Ordinal);
    }

    [Fact]
    public void A_package_restored_without_the_dacpac_its_build_looks_for_is_no_reference_as_its_build_makes_none()
    {
        using var folder = new TempDirectory();
        Restored(folder);
        folder.File("packages/rules.package/1.0.0/lib/netstandard2.1/Rules.dll", "");
        Copy(folder, Path.Combine("harbour", "tally.dacpac"), Path.Combine("packages", "shared.schema", "2.0.0", "tools", "other.dacpac"));
        var read = ReadWith(folder, Sdk("""
            <ItemGroup>
              <PackageReference Include="Rules.Package" Version="1.0.0" />
              <PackageReference Include="Shared.Schema" Version="2.0.0" />
              <PackageReference Include="Microsoft.SqlServer.Dacpacs.Master" Version="170.0.0" DacpacName="absent" />
            </ItemGroup>
            """));

        Assert.Empty(read.Diagnostics);
        Assert.Empty(read.References);
        Assert.Empty(read.Model.Databases);
    }

    [Fact]
    public void A_package_s_dacpac_is_named_by_its_id_or_dacpac_name_or_given_by_its_hint_path_and_of_the_project_s_database_unless_it_names_another()
    {
        using var folder = new TempDirectory();
        Copy(folder, Path.Combine("harbour", "tally.dacpac"), Path.Combine("packages", "shared.schema", "2.0.0", "tools", "Shared.Schema.dacpac"));
        Copy(folder, Path.Combine("harbour", "crane.dacpac"), Path.Combine("packages", "cranes", "1.0.0", "tools", "crane.dacpac"));
        Copy(folder, Path.Combine("harbour", "quay.dacpac"), Path.Combine("packages", "cranes", "1.0.0", "tools", "quay.dacpac"));
        Copy(folder, Path.Combine("harbour", "tally.dacpac"), Path.Combine("lib", "tally.dacpac"));
        var read = ReadWith(folder, Sdk("""
            <ItemGroup>
              <PackageReference Include="Shared.Schema" Version="2.0.0" />
              <PackageReference Include="Cranes" Version="1.0.0" DacpacName="crane" />
              <PackageReference Include="Tally.Package" Version="9.9.9" HintPath="../lib/tally.dacpac" DatabaseVariableLiteralValue="tally" />
            </ItemGroup>
            """));

        Assert.Empty(read.Diagnostics);
        Assert.Contains("ledger.entry", Tables(read.Model));
        Assert.Contains("dock.crane", Tables(read.Model));
        Assert.Equal(["ledger.entry"], Tables(read.Model.Databases["tally"]));
    }

    [Theory]
    [InlineData("Version=\"170.*\"", "its version 170.* isn't one version")]
    [InlineData("Version=\"[170.0.0,)\"", "its version [170.0.0,) isn't one version")]
    [InlineData("", "it gives no version")]
    public void A_package_whose_version_isn_t_one_version_in_the_project_is_reported_and_not_read(string version, string why)
    {
        using var folder = new TempDirectory();
        Restored(folder);
        var read = ReadWith(folder, Sdk($"""<ItemGroup><PackageReference Include="Microsoft.SqlServer.Dacpacs.Master" {version} /></ItemGroup>"""));

        var reported = Assert.Single(read.Diagnostics);
        Assert.Equal(SourceCodes.PartNotRead, reported.Code);
        Assert.Contains(why, reported.Message, StringComparison.Ordinal);
        Assert.Empty(read.References);
    }

    [Fact]
    public void A_package_not_restored_is_a_warning_saying_to_restore_unless_a_references_folder_holds_its_dacpac()
    {
        const string Master = """<ItemGroup><PackageReference Include="Microsoft.SqlServer.Dacpacs.Master" Version="170.0.0" /></ItemGroup>""";
        using var folder = new TempDirectory();
        var missing = ReadWith(folder, Sdk(Master));
        using var other = new TempDirectory();
        var found = ReadWith(other, Sdk(Master), [MasterShape]);

        var reported = Assert.Single(missing.Diagnostics);
        Assert.Equal(SourceCodes.ReferenceNotFound, reported.Code);
        Assert.Contains("refers to master.dacpac of the package Microsoft.SqlServer.Dacpacs.Master 170.0.0, the database master, which isn't found", reported.Message, StringComparison.Ordinal);
        Assert.EndsWith("Restore the project, or name a folder holding master.dacpac in \"references\" in the config file.", reported.Message, StringComparison.Ordinal);
        Assert.Empty(found.Diagnostics);
        Assert.True(found.Model.Databases.ContainsKey("master"));
    }

    [Fact]
    public void A_restore_folder_the_project_names_is_where_its_packages_are()
    {
        using var folder = new TempDirectory();
        Copy(folder, Path.Combine("master-shape", "master.dacpac"), Path.Combine("p", "restored", "microsoft.sqlserver.dacpacs.master", "170.0.0", "tools", "master.dacpac"));
        var read = ReadWith(folder, Sdk(
            """<ItemGroup><PackageReference Include="Microsoft.SqlServer.Dacpacs.Master" Version="170.0.0" /></ItemGroup>""",
            Dsp + "<RestorePackagesPath>restored</RestorePackagesPath>"));

        Assert.Empty(read.Diagnostics);
        Assert.True(read.Model.Databases.ContainsKey("master"));
    }

    [Fact]
    public void A_restore_folder_that_isn_t_evaluated_is_reported_and_the_package_not_read()
    {
        using var folder = new TempDirectory();
        Restored(folder);
        var read = ReadWith(folder, Sdk(
            """<ItemGroup><PackageReference Include="Microsoft.SqlServer.Dacpacs.Master" Version="170.0.0" /></ItemGroup>""",
            Dsp + "<RestorePackagesPath>$(SharedPackages)restored</RestorePackagesPath>"));

        var reported = Assert.Single(read.Diagnostics);
        Assert.Equal(SourceCodes.PartNotRead, reported.Code);
        Assert.StartsWith("The PackageReference Microsoft.SqlServer.Dacpacs.Master of p.sqlproj isn't read", reported.Message, StringComparison.Ordinal);
        Assert.Empty(read.References);
    }

    [Fact]
    public void A_legacy_project_s_package_reference_is_no_reference_as_its_build_makes_none()
    {
        using var folder = new TempDirectory();
        Restored(folder);
        var read = ReadWith(
            folder,
            Legacy("""<Build Include="a.sql" /><PackageReference Include="Microsoft.SqlServer.Dacpacs.Master" Version="170.0.0" />"""),
            files: ("p/a.sql", Proc("a")));

        Assert.Empty(read.Diagnostics);
        Assert.Empty(read.References);
        Assert.Empty(read.Model.Databases);
    }

    private const string VisualStudioMaster = """
        <Build Include="a.sql" />
        <ArtifactReference Include="$(DacPacRootPath)\Extensions\Microsoft\SQLDB\Extensions\SqlServer\150\SqlSchemas\master.dacpac">
          <HintPath>$(DacPacRootPath)\Extensions\Microsoft\SQLDB\Extensions\SqlServer\150\SqlSchemas\master.dacpac</HintPath>
          <SuppressMissingDependenciesErrors>False</SuppressMissingDependenciesErrors>
          <DatabaseVariableLiteralValue>master</DatabaseVariableLiteralValue>
        </ArtifactReference>
        """;

    [Fact]
    public void Visual_studio_s_own_master_is_read_from_a_references_folder_and_said_when_it_isn_t_there()
    {
        using var folder = new TempDirectory();
        var found = ReadWith(folder, Legacy(VisualStudioMaster), [MasterShape], ("p/a.sql", Proc("a")));
        using var other = new TempDirectory();
        var missing = ReadWith(other, Legacy(VisualStudioMaster), null, ("p/a.sql", Proc("a")));

        Assert.Empty(found.Diagnostics);
        Assert.Equal(("master.dacpac", "master"), (Assert.Single(found.References).Name, found.References[0].Database));
        Assert.True(found.Model.Databases.ContainsKey("master"));
        var reported = Assert.Single(missing.Diagnostics);
        Assert.Equal(SourceCodes.ReferenceNotFound, reported.Code);
        Assert.Contains("p.sqlproj refers to SSDT's own master.dacpac at $(DacPacRootPath)\\Extensions\\Microsoft\\SQLDB\\Extensions\\SqlServer\\150\\SqlSchemas\\master.dacpac, the database master, which isn't found. Only a Visual Studio install has it", reported.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Visual_studio_s_own_master_whose_condition_isn_t_evaluated_is_reported_and_not_read()
    {
        using var folder = new TempDirectory();
        var conditional = VisualStudioMaster.Replace("<ArtifactReference Include=", "<ArtifactReference Condition=\"'$(UseVsMaster)' == 'true'\" Include=", StringComparison.Ordinal);
        var read = ReadWith(folder, Legacy(conditional), [MasterShape], ("p/a.sql", Proc("a")));

        var reported = Assert.Single(read.Diagnostics);
        Assert.Equal(SourceCodes.PartNotRead, reported.Code);
        Assert.Contains("$(UseVsMaster)", reported.Message, StringComparison.Ordinal);
        Assert.Empty(read.References);
        Assert.Empty(read.Model.Databases);
    }

    [Fact]
    public void The_msdb_package_s_dacpac_is_the_database_msdb_unless_it_names_another()
    {
        using var folder = new TempDirectory();
        Copy(folder, Path.Combine("harbour", "tally.dacpac"), Path.Combine("packages", "microsoft.sqlserver.dacpacs.msdb", "170.0.0", "tools", "msdb.dacpac"));
        var read = ReadWith(folder, Sdk("""<ItemGroup><PackageReference Include="Microsoft.SqlServer.Dacpacs.Msdb" Version="170.0.0" /></ItemGroup>"""));

        Assert.Empty(read.Diagnostics);
        Assert.Equal(["msdb"], read.Model.Databases.Keys);
        Assert.Equal(["ledger.entry"], Tables(read.Model.Databases["msdb"]));
        Assert.Empty(read.Model.Tables);
        Assert.Equal(("msdb.dacpac", "msdb"), (Assert.Single(read.References).Name, read.References[0].Database));
    }

    [Fact]
    public void Visual_studio_s_own_master_is_read_where_the_project_says_when_it_defines_where()
    {
        using var folder = new TempDirectory();
        Copy(folder, Path.Combine("master-shape", "master.dacpac"), Path.Combine("vs", "Extensions", "Microsoft", "SQLDB", "Extensions", "SqlServer", "150", "SqlSchemas", "master.dacpac"));
        var read = ReadWith(folder, Legacy(VisualStudioMaster, "<DacPacRootPath>..\\vs</DacPacRootPath>"), null, ("p/a.sql", Proc("a")));

        Assert.Empty(read.Diagnostics);
        Assert.StartsWith(Path.Combine(folder.Path, "vs"), Assert.Single(read.References).Found!.Path, StringComparison.Ordinal);
    }

    [Fact]
    public void A_reference_to_a_database_on_another_server_is_one_note_and_isn_t_read()
    {
        using var folder = new TempDirectory();
        VaultProject(folder);
        var read = ReadWith(folder, Sdk("""<ItemGroup><ProjectReference Include="..\vault\vault.sqlproj" DatabaseSqlCmdVariable="VaultDb" ServerSqlCmdVariable="Annexe" /></ItemGroup>"""));

        var reported = Assert.Single(read.Diagnostics);
        Assert.Equal(SourceCodes.OtherServer, reported.Code);
        Assert.StartsWith("p.sqlproj refers to the project ..\\vault\\vault.sqlproj, the database $(VaultDb) on the server $(Annexe), which isn't read", reported.Message, StringComparison.Ordinal);
        Assert.Empty(read.Model.Databases);
        Assert.Equal(["p.sqlproj"], read.Projects.Select(Path.GetFileName));
    }

    [Fact]
    public void A_reference_to_another_server_many_projects_make_is_one_note_saying_how_many()
    {
        const string Annexe = """<ItemGroup><ProjectReference Include="..\vault\vault.sqlproj" DatabaseSqlCmdVariable="VaultDb" ServerSqlCmdVariable="Annexe" /></ItemGroup>""";
        using var folder = new TempDirectory();
        VaultProject(folder);
        folder.File("q/q.sqlproj", Sdk(Annexe));
        var read = ReadWith(folder, Sdk(Annexe + """<ItemGroup><ProjectReference Include="../q/q.sqlproj" /></ItemGroup>"""));

        var reported = Assert.Single(read.Diagnostics);
        Assert.Equal(SourceCodes.OtherServer, reported.Code);
        Assert.StartsWith("p.sqlproj and 1 other project refer to the project ..\\vault\\vault.sqlproj, the database $(VaultDb) on the server $(Annexe)", reported.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_dacpac_of_the_same_database_two_projects_refer_to_is_read_once_with_its_own_references()
    {
        using var folder = new TempDirectory();
        Copy(folder, Path.Combine("harbour", "crane.dacpac"), Path.Combine("lib", "crane.dacpac"));
        Copy(folder, Path.Combine("harbour", "quay.dacpac"), Path.Combine("lib", "quay.dacpac"));
        const string Crane = """<ItemGroup><ArtifactReference Include="..\lib\crane.dacpac" /></ItemGroup>""";
        folder.File("q/q.sqlproj", Sdk(Crane));
        var read = ReadWith(folder, Sdk(Crane + """<ItemGroup><ProjectReference Include="../q/q.sqlproj" /></ItemGroup>"""));

        Assert.Empty(read.Diagnostics);
        Assert.Equal(["crane.dacpac", "quay.dacpac"], read.References.Select(r => r.Name));
        Assert.Single(read.Model.Tables, t => t.Name == new ObjectName("dock", "crane"));
    }

    [Theory]
    [InlineData("""<ArtifactReference Include="$(Nowhere)\tally.dacpac" DatabaseVariableLiteralValue="tally" />""")]
    [InlineData("""<ArtifactReference Include="../lib/tally.dacpac" DatabaseSqlCmdVariable="$(Nowhere)" />""")]
    [InlineData("""<ArtifactReference Include="../lib/tally.dacpac" DatabaseVariableLiteralValue="tally" Condition="'$(Nowhere)' == 'yes'" />""")]
    [InlineData("""<ProjectReference Include="../vault/vault.sqlproj" DatabaseVariableLiteralValue="$(Nowhere)" />""")]
    [InlineData("""<PackageReference Include="Microsoft.SqlServer.Dacpacs.Master" Version="$(Nowhere)" />""")]
    public void A_reference_with_something_not_evaluated_is_reported_once_and_not_read(string reference)
    {
        using var folder = new TempDirectory();
        Copy(folder, Path.Combine("harbour", "tally.dacpac"), Path.Combine("lib", "tally.dacpac"));
        Restored(folder);
        VaultProject(folder);
        var read = ReadWith(folder, Sdk($"<ItemGroup>{reference}</ItemGroup>"));

        var reported = Assert.Single(read.Diagnostics);
        Assert.Equal(SourceCodes.PartNotRead, reported.Code);
        Assert.Contains("isn't read: ", reported.Message, StringComparison.Ordinal);
        Assert.Empty(read.References);
        Assert.Empty(read.Model.Databases);
        Assert.Empty(read.Model.Tables);
    }

    [Fact]
    public void A_reference_naming_its_database_both_ways_is_reported_and_not_read()
    {
        using var folder = new TempDirectory();
        VaultProject(folder);
        var read = ReadWith(folder, Sdk("""<ItemGroup><ProjectReference Include="..\vault\vault.sqlproj" DatabaseSqlCmdVariable="VaultDb" DatabaseVariableLiteralValue="vault" /></ItemGroup>"""));

        var reported = Assert.Single(read.Diagnostics);
        Assert.Equal(SourceCodes.PartNotRead, reported.Code);
        Assert.Contains("names its database both by DatabaseSqlCmdVariable and by DatabaseVariableLiteralValue", reported.Message, StringComparison.Ordinal);
        Assert.Empty(read.Model.Databases);
    }

    [Fact]
    public void Another_database_s_project_not_found_is_one_warning_and_this_database_lacks_nothing()
    {
        using var folder = new TempDirectory();
        var read = ReadWith(folder, Sdk(Vault));

        var reported = Assert.Single(read.Diagnostics);
        Assert.Equal(SourceCodes.ProjectNotFound, reported.Code);
        Assert.StartsWith("p.sqlproj refers to the project ..\\vault\\vault.sqlproj, of the database $(VaultDb), which isn't found", reported.Message, StringComparison.Ordinal);
        Assert.Empty(read.Model.Unread);
        Assert.Empty(read.Model.Databases);
    }

    [Fact]
    public void A_reference_made_only_as_release_is_reported_and_read_as_debug()
    {
        using var folder = new TempDirectory();
        Copy(folder, Path.Combine("harbour", "tally.dacpac"), Path.Combine("lib", "tally.dacpac"));
        var read = ReadWith(folder, Sdk("""<ItemGroup Condition="'$(Configuration)' == 'Release'"><ArtifactReference Include="../lib/tally.dacpac" DatabaseVariableLiteralValue="tally" /></ItemGroup>"""));

        var reported = Assert.Single(read.Diagnostics);
        Assert.Equal(SourceCodes.PartNotRead, reported.Code);
        Assert.Contains("builds differently as Release than as Debug: what it refers to", reported.Message, StringComparison.Ordinal);
        Assert.Empty(read.Model.Databases);
    }

    [Fact]
    public void The_ir_of_a_project_records_the_packages_it_refers_to_and_no_package_of_its_own()
    {
        using var folder = new TempDirectory();
        Copy(folder, Path.Combine("harbour", "tally.dacpac"), Path.Combine("lib", "tally.dacpac"));
        var path = folder.File("p/p.sqlproj", Sdk("""<ItemGroup><ArtifactReference Include="../lib/tally.dacpac" DatabaseSqlCmdVariable="Tally" /></ItemGroup>"""));
        folder.File("p/p.sql", "CREATE PROCEDURE dbo.p AS SELECT e.fee FROM [$(Tally)].ledger.entry AS e;");
        var read = SqlProjectReader.Read(path, [], new PackageCache(Path.Combine(folder.Path, "packages")));
        var document = SqlProject.LoadProject(path, read).Infer([new ObjectName("dbo", "p")]).Expected();

        Assert.Null(document.Source.Package);
        var reference = Assert.Single(document.Source.References);
        Assert.Equal(("tally.dacpac", "$(Tally)", read.References[0].Found!.Sha256), (reference.Name, reference.Database, reference.Sha256));
        Assert.Empty(document.Unknowns);
    }
}
