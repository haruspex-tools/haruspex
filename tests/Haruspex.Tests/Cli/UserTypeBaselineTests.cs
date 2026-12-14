using Haruspex.Cli;
using Haruspex.Ir;
using Haruspex.Tests.Sources;

namespace Haruspex.Tests.Cli;

/// <summary>
/// <c>haruspex check --baseline</c> and <c>generate --baseline</c> over a parameter of <c>xml</c> typed by a schema collection and
/// one of a CLR type, and table types with a column of each, as the IR carries their definitions (0.48): unchanged, each fits;
/// changed, each is refused, saying what changed. Before 0.48 the IR named such a type without its definition, so every one was
/// refused, unchanged ones included, and a table type's CLR column fitted on its name whatever its class or assembly became. Why:
/// docs/decisions/0170-the-ir-carries-an-xml-schema-collection-s-and-a-clr-type-s-definition.md.
/// </summary>
public class UserTypeBaselineTests
{
    private const string Config = """{ "source": "db", "out": "generated", "schemas": { "shop": { "include": ["*"] }, "geo": { "include": ["*"] } } }""";

    private const string Order = """<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"><xs:element name="order"><xs:complexType><xs:sequence><xs:element name="qty" type="xs:int"/><xs:any processContents="lax" minOccurs="0" maxOccurs="unbounded"/></xs:sequence></xs:complexType></xs:element></xs:schema>""";

    private const string Notes = """<xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:notes"><xs:element name="note" type="xs:string"/></xs:schema>""";

    private const string Procedures = """
        CREATE PROCEDURE shop.save_order @doc xml(shop.order_schema) AS SELECT 1 AS ok;
        GO
        CREATE PROCEDURE geo.save_point @p geo.point AS SELECT 1 AS ok;
        GO
        CREATE PROCEDURE shop.save_orders @docs shop.order_list READONLY AS SELECT 1 AS ok;
        GO
        CREATE PROCEDURE geo.save_points @ps geo.point_list READONLY AS SELECT 1 AS ok;
        """;

    private static readonly byte[] Geo = TestClrAssembly.Bytes("GeoClr", "1.0.0.0", "mscorlib", "System.Data", "GeoCore");

    private static readonly byte[] Core = TestClrAssembly.Bytes("GeoCore", "1.0.0.0", "mscorlib");

    /// <summary>The types: the collection's schemas, the CLR type's class, and its assembly's and the one it needs' bytes, each as given.</summary>
    private static string Types(
        string collection = $"N'{Order}'",
        string? added = null,
        string document = "",
        string type = "GeoClr.[Geo.Point]",
        byte[]? geo = null,
        byte[]? core = null,
        string? geoFrom = null) => $"""
        CREATE SCHEMA shop;
        GO
        CREATE SCHEMA geo;
        GO
        CREATE XML SCHEMA COLLECTION shop.order_schema AS {collection};
        GO
        {(added is null ? "" : $"ALTER XML SCHEMA COLLECTION shop.order_schema ADD {added};\nGO")}
        CREATE ASSEMBLY GeoCore FROM {TestClrAssembly.Literal(core ?? Core)};
        GO
        CREATE ASSEMBLY GeoClr FROM {geoFrom ?? TestClrAssembly.Literal(geo ?? Geo)};
        GO
        CREATE TYPE geo.point EXTERNAL NAME {type};
        GO
        CREATE TYPE shop.order_list AS TABLE (id int NOT NULL, doc xml({document}shop.order_schema) NULL);
        GO
        CREATE TYPE geo.point_list AS TABLE (id int NOT NULL, p geo.point NULL);
        """;

    /// <summary>A project released with the types <paramref name="released"/>, then changed to <paramref name="now"/>, with its IR generated from each.</summary>
    private static TempDirectory Released(string released, string now, string procedures = Procedures, string? proceduresNow = null, string config = Config)
    {
        var folder = new TempDirectory();
        folder.File("haruspex.json", config);
        folder.File("release/db/types.sql", released);
        folder.File("release/db/procedures.sql", procedures);
        folder.File("db/types.sql", now);
        folder.File("db/procedures.sql", proceduresNow ?? procedures);
        Assert.Equal(0, Run(folder, "generate").ExitCode);
        return folder;
    }

    /// <summary>A config file that reads one schema's procedures.</summary>
    private static string Only(string schema) => $$"""{ "source": "db", "out": "generated", "schemas": { "{{schema}}": { "include": ["*"] } } }""";

    private static (int ExitCode, string Output, string Error) Run(TempDirectory folder, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = HaruspexCli.Run(args, output, error, folder.Path, FixedBuild.Terminal);
        return (exitCode, CliOutput.Shown(output.ToString(), folder.Path), CliOutput.Shown(error.ToString(), folder.Path));
    }

    /// <summary>The lines <c>check --fit-only</c> gives against the release, each finding's code and place.</summary>
    private static (int ExitCode, string Output) Check(TempDirectory folder)
    {
        var (exitCode, output, error) = Run(folder, "check", "--baseline", "release/db", "--fit-only");
        return (exitCode, output + error);
    }

    /// <summary>The objects <c>generate --baseline</c> keeps in the combined document, and what it says.</summary>
    private static (int ExitCode, string Output) Generate(TempDirectory folder)
    {
        var (exitCode, output, error) = Run(folder, "generate", "--baseline", "release/db");
        return (exitCode, output + error);
    }

    [Fact]
    public void Unchanged_types_fit_and_are_kept()
    {
        using var folder = Released(Types(), Types());

        var (checkExit, checkOutput) = Check(folder);
        var (generateExit, generateOutput) = Generate(folder);

        Assert.Equal(0, checkExit);
        Assert.DoesNotContain("HAR60", checkOutput, StringComparison.Ordinal);
        Assert.Equal(0, generateExit);
        Assert.DoesNotContain("HAR6033", generateOutput, StringComparison.Ordinal);
        var ir = File.ReadAllText(Path.Combine(folder.Path, "generated", HaruspexCli.IrFileName));
        Assert.Contains("\"irVersion\": \"0.48\"", ir, StringComparison.Ordinal);
        Assert.Contains("\"shop.order_schema\"", ir, StringComparison.Ordinal);
        Assert.Contains("\"geo.point\"", ir, StringComparison.Ordinal);
        Assert.Contains("\"GeoCore\"", ir, StringComparison.Ordinal);
    }

    [Fact]
    public void A_collection_spelt_otherwise_fits()
    {
        var spelt = Order.Replace("<xs:element name=\"qty\" type=\"xs:int\"/>", "<!-- the quantity -->\n  <xs:element type='xs:int' name='qty'></xs:element>", StringComparison.Ordinal);
        using var folder = Released(Types(), Types(collection: $"N'{spelt.Replace("'", "''", StringComparison.Ordinal)}'"));

        Assert.Equal(0, Check(folder).ExitCode);
    }

    [Fact]
    public void A_collection_given_at_once_or_added_to_fits()
    {
        using var folder = Released(Types(collection: $"N'{Order}{Notes}'"), Types(added: $"N'{Notes}'"));

        Assert.Equal(0, Check(folder).ExitCode);
    }

    [Theory]
    [InlineData("narrowed", "type=\"xs:int\"", "type=\"xs:byte\"")]
    [InlineData("widened", "name=\"qty\" type=\"xs:int\"", "name=\"qty\" type=\"xs:int\" minOccurs=\"0\"")]
    [InlineData("replaced", "name=\"qty\"", "name=\"quantity\"")]
    public void A_collection_that_changed_is_refused_naming_it(string how, string from, string to)
    {
        Assert.NotNull(how);
        using var folder = Released(Types(), Types(collection: $"N'{Order.Replace(from, to, StringComparison.Ordinal)}'"));

        var (exitCode, output) = Check(folder);
        var (generateExit, generateOutput) = Generate(folder);

        Assert.Equal(1, exitCode);
        Assert.Contains("shop.save_order parameters[\"@doc\"]: xml schema collection changed from [shop].[order_schema] (no namespace ", output, StringComparison.Ordinal);
        Assert.Contains("the procedure's collection holds other schema documents, so a document the application may send may be refused", output, StringComparison.Ordinal);
        Assert.Contains("shop.save_orders parameters[\"@docs\"][].doc: xml schema collection changed", output, StringComparison.Ordinal);
        Assert.NotEqual(0, generateExit);
        Assert.Contains("HAR6033", generateOutput, StringComparison.Ordinal);
        Assert.Contains("its type is defined otherwise in the two databases (xml schema collection changed from [shop].[order_schema] (no namespace ", generateOutput, StringComparison.Ordinal);
        Assert.DoesNotContain("doesn't hold its definition", generateOutput, StringComparison.Ordinal);
    }

    [Fact]
    public void A_collection_added_to_is_refused_since_a_lax_wildcard_may_now_meet_a_declaration()
    {
        using var folder = Released(Types(), Types(added: $"N'{Notes}'"));

        var (exitCode, output) = Check(folder);

        Assert.Equal(1, exitCode);
        Assert.Contains("which may declare an element a lax wildcard let through, so a document the application may send may be refused (error 6926)", output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_parameter_that_now_takes_only_a_document_is_refused()
    {
        using var folder = Released(Types(), Types(), proceduresNow: Procedures.Replace("@doc xml(shop.order_schema)", "@doc xml(DOCUMENT shop.order_schema)", StringComparison.Ordinal));

        var (exitCode, output) = Check(folder);

        Assert.Equal(1, exitCode);
        Assert.Contains("the procedure takes only a whole document, and the application may send content of several top-level nodes", output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("its class", "class")]
    [InlineData("its assembly's bytes", "geo")]
    [InlineData("the bytes of an assembly its assembly needs", "core")]
    public void A_clr_type_that_changed_is_refused_naming_it(string how, string what)
    {
        Assert.NotNull(how);
        var now = what switch
        {
            "class" => Types(type: "GeoClr.[Geo.Place]"),
            "geo" => Types(geo: TestClrAssembly.Bytes("GeoClr", "1.0.0.1", "mscorlib", "System.Data", "GeoCore")),
            _ => Types(core: TestClrAssembly.Bytes("GeoCore", "1.0.0.1", "mscorlib")),
        };
        using var folder = Released(Types(), now);

        var (exitCode, output) = Check(folder);

        Assert.Equal(1, exitCode);
        Assert.Contains("geo.save_point parameters[\"@p\"]: CLR type changed from [geo].[point] (Geo.Point in GeoClr 1.0.0.0 safe ", output, StringComparison.Ordinal);
        Assert.Contains(what == "class" ? "the type's values now come from another class" : "an assembly the type's values come from changed", output, StringComparison.Ordinal);
        Assert.Contains("geo.save_points parameters[\"@ps\"][].p: CLR type changed", output, StringComparison.Ordinal);
    }

    /// <summary>
    /// What <c>generate</c> writes of a CLR type: every assembly its values come from, or no definition of it at all. So no name in
    /// the file names an assembly it lacks, which the reader refuses.
    /// </summary>
    [Theory]
    [InlineData("an assembly the source lacks", "GeoBase", false)]
    [InlineData("the server's own libraries alone", "System.Data", true)]
    [InlineData("an assembly the source holds", "GeoCore", true)]
    public void A_clr_type_is_written_with_every_assembly_it_needs_or_not_at_all(string refersTo, string assembly, bool written)
    {
        var types = Types(geo: TestClrAssembly.Bytes("GeoClr", "1.0.0.0", "mscorlib", assembly));
        using var folder = new TempDirectory();
        folder.File("haruspex.json", Only("geo"));
        folder.File("db/types.sql", types);
        folder.File("db/procedures.sql", "CREATE PROCEDURE geo.save_point @p geo.point AS SELECT 1 AS ok;");

        var (exitCode, _, error) = Run(folder, "generate");

        Assert.True(exitCode == 0, $"{refersTo}: {error}");
        var ir = IrJsonReader.Read(File.ReadAllText(Path.Combine(folder.Path, "generated", HaruspexCli.IrFileName)));
        Assert.Equal(written ? ["geo.point"] : [], ir.ClrTypes.Keys);
        Assert.Equal(!written ? [] : assembly == "GeoCore" ? ["GeoClr", "GeoCore"] : ["GeoClr"], ir.Assemblies.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(assembly == "GeoCore" ? ["GeoCore"] : [], ir.Assemblies.Values.SelectMany(a => a.References));
    }

    [Fact]
    public void A_clr_type_whose_assembly_the_source_does_not_hold_is_refused_as_unproven()
    {
        using var folder = Released(Types(geoFrom: @"'C:\clr\GeoClr.dll'"), Types(geoFrom: @"'C:\clr\GeoClr.dll'"));

        var (exitCode, output) = Check(folder);

        Assert.Equal(1, exitCode);
        Assert.Contains("geo.save_point parameters[\"@p\"]: type geo.point can't be shown unchanged", output, StringComparison.Ordinal);

        // Before 0.48 this column fitted on its name; now, without its definition, it is refused as the parameter is.
        Assert.Contains("geo.save_points parameters[\"@ps\"][].p: type point can't be shown unchanged", output, StringComparison.Ordinal);
    }

    [Fact]
    public void A_table_type_s_clr_column_whose_assembly_changed_is_refused()
    {
        // A soundness fix: the parameter's rows aren't typed, so the application builds them itself, and the procedure's class reads
        // them. Before 0.48 the column fitted on its name, and check passed (exit 0).
        const string Points = "CREATE PROCEDURE geo.save_points @ps geo.point_list READONLY AS SELECT 1 AS ok;";
        using var folder = Released(Types(), Types(geo: TestClrAssembly.Bytes("GeoClr", "1.0.0.1", "mscorlib", "System.Data", "GeoCore")), procedures: Points, config: Only("geo"));

        var (exitCode, output) = Check(folder);
        var (generateExit, generateOutput) = Generate(folder);

        Assert.Equal(1, exitCode);
        Assert.Contains("geo.save_points parameters[\"@ps\"][].p: CLR type changed", output, StringComparison.Ordinal);
        Assert.NotEqual(0, generateExit);
        Assert.Contains("its type is defined otherwise in the two databases (CLR type changed from [geo].[point] (Geo.Point in GeoClr 1.0.0.0 ", generateOutput, StringComparison.Ordinal);
        Assert.DoesNotContain("doesn't hold its definition", generateOutput, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("xml(shop.order_schema)", "xml", 0)]
    [InlineData("xml(shop.order_schema)", "xml(shop.other_schema)", 1)]
    public void A_table_type_s_xml_column_fits_only_where_the_procedure_s_takes_what_the_application_sends(string released, string now, int exitCode)
    {
        const string Docs = "CREATE PROCEDURE shop.save_orders @docs shop.order_list READONLY AS SELECT 1 AS ok;";
        var other = $"\nGO\nCREATE XML SCHEMA COLLECTION shop.other_schema AS N'{Order.Replace("xs:int", "xs:byte", StringComparison.Ordinal)}';";
        using var folder = Released(
            Types() + other,
            Types().Replace("doc xml(shop.order_schema)", "doc " + now, StringComparison.Ordinal) + other,
            procedures: Docs,
            config: Only("shop"));
        Assert.Contains(released, Types(), StringComparison.Ordinal);

        Assert.Equal(exitCode, Check(folder).ExitCode);
    }
}
