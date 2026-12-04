using Haruspex.Collections;
using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// What <see cref="IrFit"/>, <see cref="IrComparison"/> and <see cref="IrCombination"/> make of the <c>xml</c> schema collections
/// and CLR types the IR defines (0.48), over <see cref="IrSamples.UserTypes"/>: <c>@shape</c> is <c>xml(DOCUMENT
/// sales.spec_schema)</c>, <c>@spot</c> is <c>geo.point</c>, and <c>sales.line_list</c>, which <c>@lines</c> takes, has a column of
/// each. Only <c>sales.get_order</c>'s findings are this class's concern. Why:
/// docs/decisions/0170-the-ir-carries-an-xml-schema-collection-s-and-a-clr-type-s-definition.md.
/// </summary>
public class IrUserTypeTests
{
    /// <summary>The sample as a document of one database, which a combination takes.</summary>
    private static readonly IrDocument Sample = IrSamples.UserTypes with { Source = IrSamples.UserTypes.Source with { Baseline = null } };

    /// <summary>
    /// The sample without <c>@lines</c>, for a combination: its table type has a computed column alongside rows it types, which no
    /// combination bridges, so <c>sales.get_order</c> would be left out whatever its other parameters are.
    /// </summary>
    private static IrDocument Combinable(IrDocument document) => document with
    {
        Objects = [.. document.Objects.Select(o => o.Id != "sales.get_order" ? o : o with { Parameters = [.. o.Parameters.Where(p => p.Name != "@lines")] })],
        TableTypes = [],
    };

    private static IrDocument WithCollection(params IrXmlSchema[] schemas) => Sample with
    {
        XmlSchemaCollections = Sample.XmlSchemaCollections.SetItem("sales.spec_schema", Sample.XmlSchemaCollections["sales.spec_schema"] with { Schemas = [.. schemas] }),
    };

    private static IrDocument WithAssembly(string name, Func<IrAssembly, IrAssembly> change) => Sample with
    {
        Assemblies = Sample.Assemblies.SetItem(name, change(Sample.Assemblies[name])),
    };

    /// <summary>The sample as a document before 0.48 writes it: the types named, their definitions not held.</summary>
    private static IrDocument Undefined() => Sample with
    {
        Objects = [.. Sample.Objects.Select(o => o with { Parameters = [.. o.Parameters.Select(p => p with { XmlSchemaCollection = null, ClrType = null })] })],
        TableTypes = Sample.TableTypes.ToEquatableMap(t => t.Key, t => t.Value with { Columns = [.. t.Value.Columns.Select(c => c with { XmlSchemaCollection = null, ClrType = null })] }),
        XmlSchemaCollections = [],
        ClrTypes = [],
        Assemblies = [],
    };

    private static List<IrFitFinding> Refused(IrDocument application, IrDocument database) =>
        [.. IrFit.Of(application, database, new IrFitOptions()).Where(f => f.Verdict == IrFitVerdict.Refused && f.Change.Object == "sales.get_order")];

    [Fact]
    public void Definitions_held_alike_fit() =>
        Assert.Empty(Refused(Sample, Sample with { XmlSchemaCollections = Sample.XmlSchemaCollections.SetItem("sales.spec_schema", Sample.XmlSchemaCollections["sales.spec_schema"] with { At = "elsewhere.sql:9:1" }) }));

    [Fact]
    public void Types_whose_definitions_are_not_held_are_refused_as_unproven()
    {
        var refused = Refused(Undefined(), Undefined());

        Assert.Contains(refused, f => f.Change is { Kind: IrChangeKind.TypeUnproven, Path: "parameters[\"@shape\"]" });
        Assert.Contains(refused, f => f.Change is { Kind: IrChangeKind.TypeUnproven, Path: "parameters[\"@spot\"]" });
    }

    [Fact]
    public void A_collection_with_other_schema_documents_is_refused_where_each_value_of_it_is_sent()
    {
        var database = WithCollection(new IrXmlSchema("urn:spec", new string('1', 64)), new IrXmlSchema("", new string('5', 64)));

        var refused = Refused(Sample, database);

        Assert.Equal(
            ["parameters[\"@lines\"][].spec", "parameters[\"@shape\"]"],
            refused.Where(f => f.Change.Kind == IrChangeKind.XmlSchemaCollectionChanged).Select(f => f.Change.Path).Order(StringComparer.Ordinal));
        var shape = refused.Single(f => f.Change.Path == "parameters[\"@shape\"]");
        Assert.Equal("[sales].[spec_schema] (urn:spec 111111111111, no namespace 222222222222)", shape.Change.Before);
        Assert.Equal("[sales].[spec_schema] (urn:spec 111111111111, no namespace 555555555555)", shape.Change.After);
        Assert.Equal("the procedure's collection holds other schema documents, so a document the application may send may be refused", shape.Why);
    }

    [Fact]
    public void A_collection_added_to_is_refused_saying_why()
    {
        var database = WithCollection([.. Sample.XmlSchemaCollections["sales.spec_schema"].Schemas, new IrXmlSchema("urn:more", new string('6', 64))]);

        var shape = Refused(Sample, database).Single(f => f.Change.Path == "parameters[\"@shape\"]");

        Assert.Contains("lax wildcard", shape.Why, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("GeoClr", "version")]
    [InlineData("GeoCore", "sha256")]
    [InlineData("GeoCore", "permission set")]
    [InlineData("GeoCore", "references")]
    public void A_change_to_any_assembly_a_clr_type_needs_is_refused(string assembly, string what)
    {
        var database = WithAssembly(assembly, a => what switch
        {
            "version" => a with { Version = "1.0.0.1" },
            "sha256" => a with { Sha256 = new string('9', 64) },
            "permission set" => a with { PermissionSet = IrPermissionSet.Unsafe },
            _ => a with { References = ["GeoClr"] },
        });

        var refused = Refused(Sample, database);

        Assert.Equal(
            ["parameters[\"@lines\"][].spot", "parameters[\"@spot\"]"],
            refused.Where(f => f.Change.Kind == IrChangeKind.ClrTypeChanged).Select(f => f.Change.Path).Order(StringComparer.Ordinal));
        Assert.Equal(
            "[geo].[point] (Geo.Point in GeoClr 1.0.0.0 safe 333333333333; GeoCore 2.1.0.0 external-access 444444444444)",
            refused.First(f => f.Change.Kind == IrChangeKind.ClrTypeChanged).Change.Before);
    }

    [Fact]
    public void A_clr_type_of_another_class_is_refused()
    {
        var database = Sample with { ClrTypes = Sample.ClrTypes.SetItem("geo.point", Sample.ClrTypes["geo.point"] with { Class = "Geo.Place" }) };

        Assert.Contains(Refused(Sample, database), f => f.Change is { Kind: IrChangeKind.ClrTypeChanged, Path: "parameters[\"@spot\"]" } && f.Why.Contains("another class", StringComparison.Ordinal));
    }

    [Fact]
    public void A_comparison_says_a_definition_changed_where_both_documents_hold_it()
    {
        var changes = IrComparison.Compare(Sample, WithAssembly("GeoCore", a => a with { Version = "2.2.0.0" }));

        Assert.Equal(
            ["parameters[\"@lines\"][].spot", "parameters[\"@spot\"]"],
            changes.Where(c => c.Kind == IrChangeKind.ClrTypeChanged).Select(c => c.Path).Order(StringComparer.Ordinal));
        Assert.Empty(IrComparison.Compare(Sample, Sample));
    }

    [Fact]
    public void A_comparison_says_nothing_of_a_definition_only_one_document_holds() =>
        Assert.DoesNotContain(
            IrComparison.Compare(Undefined(), Sample),
            c => c.Kind is IrChangeKind.XmlSchemaCollectionChanged or IrChangeKind.ClrTypeChanged or IrChangeKind.TableTypeChanged);

    [Fact]
    public void A_combination_keeps_the_definitions_both_databases_hold_alike()
    {
        var combined = IrCombination.Of(Combinable(Sample), Combinable(Sample), new IrFitOptions()).Document;

        Assert.Equal(Sample.XmlSchemaCollections, combined.XmlSchemaCollections);
        Assert.Equal(Sample.ClrTypes, combined.ClrTypes);
        Assert.Equal(Sample.Assemblies, combined.Assemblies);
    }

    [Fact]
    public void A_combination_keeps_no_definition_the_two_databases_hold_otherwise()
    {
        var combined = IrCombination.Of(Combinable(Sample), Combinable(WithAssembly("GeoCore", a => a with { Version = "2.2.0.0" })), new IrFitOptions()).Document;

        Assert.Empty(combined.ClrTypes);
        Assert.Empty(combined.Assemblies);
        Assert.Equal(Sample.XmlSchemaCollections, combined.XmlSchemaCollections);
        Assert.All(combined.Objects.SelectMany(o => o.Parameters), p => Assert.Null(p.ClrType));
    }

    [Fact]
    public void A_combination_keeps_no_collection_the_two_databases_define_otherwise_and_names_the_change()
    {
        var candidate = WithCollection(new IrXmlSchema("urn:spec", new string('1', 64)), new IrXmlSchema("", new string('5', 64)));

        var combined = IrCombination.Of(Combinable(Sample), Combinable(candidate), new IrFitOptions());

        Assert.Empty(combined.Document.XmlSchemaCollections);
        var finding = Assert.Single(combined.Findings, f => f.Object == "sales.get_order");
        Assert.Equal((IrCombinationKind.Unbridgeable, "parameters[\"@shape\"]"), (finding.Kind, finding.Path));
        Assert.StartsWith(
            "its type is defined otherwise in the two databases (xml schema collection changed from [sales].[spec_schema] (urn:spec 111111111111, no namespace 222222222222) to [sales].[spec_schema] (urn:spec 111111111111, no namespace 555555555555), and the procedure's collection holds other schema documents",
            finding.What,
            StringComparison.Ordinal);
    }
}
