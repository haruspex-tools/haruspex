using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Sources;
using Haruspex.SqlServer.Sources.Dacpacs;

namespace Haruspex.Tests.Sources;

/// <summary>
/// <see cref="ClrAssembly"/> and a <see cref="ClrType"/>'s assembly and class, as the readers make them: from <c>CREATE ASSEMBLY</c>
/// and <c>CREATE TYPE … EXTERNAL NAME</c> in scripts, and from a package's <c>SqlAssembly</c> and <c>SqlUserDefinedType</c>
/// elements. An assembly's definition is held only where the source holds its bytes, so that nothing says an assembly is unchanged
/// that wasn't read. Why: docs/decisions/0170-the-ir-carries-an-xml-schema-collection-s-and-a-clr-type-s-definition.md.
/// </summary>
public class ClrAssemblyTests
{
    private static readonly byte[] Geo = TestClrAssembly.Bytes("GeoClr", "1.2.3.4", "mscorlib", "System.Data", "GeoCore", "GeoCore".ToLowerInvariant(), "System.Xml");

    private static SchemaReadResult Read(params (string File, string Sql)[] files)
    {
        using var dir = new TempDirectory();
        foreach (var (file, sql) in files)
            dir.File(file, sql);
        return SqlScriptFolder.Read(dir.Path);
    }

    private static ClrAssemblyDefinition? Definition(string sql, string name = "GeoClr") =>
        Read(("a.sql", sql)).Model.FindAssembly(name)?.Definition;

    [Fact]
    public void A_script_s_assembly_is_read_from_its_bytes_with_the_server_s_own_libraries_left_out()
    {
        var read = Read(
            ("a.sql", $"CREATE ASSEMBLY GeoClr FROM {TestClrAssembly.Literal(Geo)} WITH PERMISSION_SET = EXTERNAL_ACCESS;"),
            ("b.sql", "CREATE TYPE geo.point EXTERNAL NAME GeoClr.[Geo.Point];"));

        var assembly = Assert.Single(read.Model.Assemblies);
        Assert.Equal("GeoClr", assembly.Name);
        Assert.Same(assembly, read.Model.FindAssembly("GeoClr".ToUpperInvariant()));
        Assert.Equal(new ClrAssemblyDefinition("1.2.3.4", TestClrAssembly.Sha256(Geo), ClrPermissionSet.ExternalAccess, ["GeoCore"]), assembly.Definition);
        var type = Assert.IsType<ClrType>(Assert.Single(read.Model.UserTypes));
        Assert.Equal(("GeoClr", "Geo.Point"), (type.Assembly, type.Class));
        Assert.Empty(read.Diagnostics);
    }

    [Theory]
    [InlineData("", ClrPermissionSet.Safe)]
    [InlineData(" WITH PERMISSION_SET = SAFE", ClrPermissionSet.Safe)]
    [InlineData(" WITH PERMISSION_SET = UNSAFE", ClrPermissionSet.Unsafe)]
    public void An_assembly_s_permission_set_is_safe_unless_it_says_otherwise(string with, ClrPermissionSet expected) =>
        Assert.Equal(expected, Definition($"CREATE ASSEMBLY GeoClr FROM {TestClrAssembly.Literal(Geo)}{with};")?.PermissionSet);

    [Fact]
    public void An_assembly_created_from_a_file_has_no_definition() =>
        Assert.Null(Definition(@"CREATE ASSEMBLY GeoClr FROM 'C:\clr\GeoClr.dll';"));

    [Fact]
    public void An_assembly_created_with_the_ones_it_needs_has_no_definition() =>
        Assert.Null(Definition($"CREATE ASSEMBLY GeoClr FROM {TestClrAssembly.Literal(Geo)}, {TestClrAssembly.Literal(TestClrAssembly.Bytes("GeoCore"))};"));

    [Fact]
    public void An_assembly_altered_anywhere_has_no_definition()
    {
        var read = Read(
            ("a.sql", $"CREATE ASSEMBLY GeoClr FROM {TestClrAssembly.Literal(Geo)};"),
            ("b.sql", $"ALTER ASSEMBLY GeoClr FROM {TestClrAssembly.Literal(TestClrAssembly.Bytes("GeoClr", "1.2.3.5"))};"));

        Assert.Null(Assert.Single(read.Model.Assemblies).Definition);
    }

    [Fact]
    public void An_assembly_created_twice_has_no_definition()
    {
        var read = Read(
            ("a.sql", $"CREATE ASSEMBLY GeoClr FROM {TestClrAssembly.Literal(Geo)};"),
            ("b.sql", $"CREATE ASSEMBLY {"GeoClr".ToLowerInvariant()} FROM {TestClrAssembly.Literal(Geo)};"));

        Assert.Null(Assert.Single(read.Model.Assemblies).Definition);
    }

    [Fact]
    public void Bytes_named_for_another_assembly_give_no_definition() =>
        Assert.Null(Definition($"CREATE ASSEMBLY GeoClr FROM {TestClrAssembly.Literal(TestClrAssembly.Bytes("Other"))};"));

    [Fact]
    public void Bytes_that_are_no_assembly_give_no_definition() =>
        Assert.Null(Definition("CREATE ASSEMBLY GeoClr FROM 0x4D5A0000;"));

    [Fact]
    public void Any_change_to_an_assembly_s_bytes_changes_its_digest() =>
        Assert.NotEqual(
            Definition($"CREATE ASSEMBLY GeoClr FROM {TestClrAssembly.Literal(Geo)};")?.Sha256,
            Definition($"CREATE ASSEMBLY GeoClr FROM {TestClrAssembly.Literal(TestClrAssembly.Bytes("GeoClr", "1.2.3.4", "GeoCore"))};")?.Sha256);

    private static string AssemblyElement(byte[] bytes, string? permissionSet = null, string name = "GeoClr") =>
        $"""<Element Type="SqlAssembly" Name="[{name}]">{(permissionSet is null ? "" : $"""<Property Name="PermissionSet" Value="{permissionSet}" />""")}<Relationship Name="AssemblySources"><Entry><Element Type="SqlAssemblySource"><Property Name="Source"><Value><![CDATA[{TestClrAssembly.Literal(bytes)}]]></Value></Property></Element></Entry></Relationship></Element>""";

    private const string PointElement = """<Element Type="SqlUserDefinedType" Name="[geo].[point]"><Property Name="ClassName" Value="Geo.Point" /><Relationship Name="Assembly"><Entry><References Name="[GeoClr]" /></Entry></Relationship><Relationship Name="Schema"><Entry><References Name="[geo]" /></Entry></Relationship></Element>""";

    private static DatabaseModel Package(string elements)
    {
        using var dir = new TempDirectory();
        var path = Path.Combine(dir.Path, "geo.dacpac");
        TestPackage.Write(path, elements);
        return DacpacReader.Read(path).Model;
    }

    [Theory]
    [InlineData(null, ClrPermissionSet.Safe)]
    [InlineData("1", ClrPermissionSet.Safe)]
    [InlineData("2", ClrPermissionSet.ExternalAccess)]
    [InlineData("3", ClrPermissionSet.Unsafe)]
    public void A_package_s_assembly_is_read_from_its_source_s_bytes(string? permissionSet, ClrPermissionSet expected)
    {
        var model = Package(AssemblyElement(Geo, permissionSet) + PointElement);

        Assert.Equal(new ClrAssemblyDefinition("1.2.3.4", TestClrAssembly.Sha256(Geo), expected, ["GeoCore"]), Assert.Single(model.Assemblies).Definition);
        var type = Assert.IsType<ClrType>(Assert.Single(model.UserTypes));
        Assert.Equal(("GeoClr", "Geo.Point"), (type.Assembly, type.Class));
    }

    [Fact]
    public void A_package_s_permission_set_this_reader_does_not_know_gives_no_definition() =>
        Assert.Null(Assert.Single(Package(AssemblyElement(Geo, "0")).Assemblies).Definition);

    [Fact]
    public void A_folder_and_a_package_holding_the_same_bytes_read_alike() =>
        Assert.Equal(
            Definition($"CREATE ASSEMBLY GeoClr FROM {TestClrAssembly.Literal(Geo)};"),
            Assert.Single(Package(AssemblyElement(Geo)).Assemblies).Definition);

    [Fact]
    public void An_extracted_package_s_assembly_is_read()
    {
        var model = DacpacReader.Read(Path.Combine(RepositoryPaths.Root, "tests", "dacpacs", "versions", "kiln-clr-extract.dacpac")).Model;

        var definition = Assert.Single(model.Assemblies).Definition;
        Assert.NotNull(definition);
        Assert.Equal(ClrPermissionSet.Safe, definition.PermissionSet);
        Assert.Empty(definition.References);
    }
}
