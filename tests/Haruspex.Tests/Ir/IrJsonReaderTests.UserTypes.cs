using System.Text.Json.Nodes;
using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// What the reader reads and refuses of the definitions of xml schema collections, CLR types and assemblies (0.48): the round trip,
/// each reference resolved and each definition named, and the label held to them both ways, as decisions 0024 and 0162 label by
/// content. Why: docs/decisions/0170-the-ir-carries-an-xml-schema-collection-s-and-a-clr-type-s-definition.md.
/// </summary>
public partial class IrJsonReaderTests
{
    /// <summary>The sample written, then changed by <paramref name="change"/>, then read.</summary>
    private static IrFormatException RefusedUserTypes(Action<JsonObject> change)
    {
        var json = JsonNode.Parse(IrJsonWriter.Write(IrSamples.UserTypes))!.AsObject(); // Never null: the writer writes an object.
        change(json);
        return Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json.ToJsonString()));
    }

    /// <summary>The sample's <c>sales.get_order</c> as written, and its index among the objects.</summary>
    private static (JsonObject Object, int Index) GetOrder(JsonObject json)
    {
        var objects = json["objects"]!.AsArray();
        var i = objects.Select((o, i) => (o, i)).Single(p => (string?)p.o!["id"] == "sales.get_order").i;
        return (objects[i]!.AsObject(), i);
    }

    private static (JsonObject Parameter, string Path) GetOrderParameter(JsonObject json, string name)
    {
        var (obj, i) = GetOrder(json);
        var parameters = obj["parameters"]!.AsArray();
        var j = parameters.Select((p, j) => (p, j)).Single(p => (string?)p.p!["name"] == name).j;
        return (parameters[j]!.AsObject(), $"$.objects[{i}].parameters[{j}]");
    }

    [Fact]
    public void Definitions_of_user_types_read_back_equal_under_the_label_0_48()
    {
        var json = IrJsonWriter.Write(IrSamples.UserTypes);

        Assert.StartsWith("{\n  \"irVersion\": \"0.48\",\n", json, StringComparison.Ordinal);
        Assert.Equal(IrSamples.UserTypes, IrJsonReader.Read(json));
        Assert.Equal(json, IrJsonWriter.Write(IrJsonReader.Read(json)));
    }

    [Fact]
    public void A_document_with_no_definition_keeps_its_label()
    {
        Assert.Equal("0.46", IrSamples.NullDefault.Version);
        Assert.Equal("0.47", IrSamples.OptionalSide.Version);
        Assert.Equal("0.48", IrSamples.UserTypes.Version);
        Assert.Equal("0.48", (IrSamples.NullDefault with { XmlSchemaCollections = IrSamples.UserTypes.XmlSchemaCollections }).Version);
    }

    [Theory]
    [InlineData("0.46")]
    [InlineData("0.47")]
    public void A_definition_in_a_document_labelled_before_0_48_is_refused_where_it_is_given(string label)
    {
        var e = RefusedUserTypes(json => json["irVersion"] = label);

        Assert.Equal("$.xmlSchemaCollections", e.Path);
        Assert.Equal($"$.xmlSchemaCollections is given, which a document holds only labelled 0.48 or later, and this one is labelled {label}.", e.Message);
    }

    [Fact]
    public void A_document_labelled_0_48_that_holds_no_definition_is_refused_at_its_label()
    {
        var json = JsonNode.Parse(IrJsonWriter.Write(IrSamples.OptionalSide))!.AsObject(); // Never null: the writer writes an object.
        json["irVersion"] = "0.48";

        var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json.ToJsonString()));

        Assert.Equal("$.irVersion", e.Path);
        Assert.Equal(
            "$.irVersion is \"0.48\", which labels a document holding the definition of an xml schema collection, a CLR type or an assembly, and this one holds none. One that holds none is labelled 0.47.",
            e.Message);
    }

    [Fact]
    public void A_parameter_naming_a_collection_the_document_does_not_define_is_refused()
    {
        string? at = null;
        var e = RefusedUserTypes(json =>
        {
            var (parameter, path) = GetOrderParameter(json, "@shape");
            parameter["xmlSchemaCollection"] = "sales.other_schema";
            at = path + ".xmlSchemaCollection";
        });

        Assert.Equal(at, e.Path);
        Assert.Equal($"{at} is \"sales.other_schema\", which names no collection in $.xmlSchemaCollections.", e.Message);
    }

    [Theory]
    [InlineData("xml")]
    [InlineData("xml(sales.other_schema)")]
    public void A_parameter_naming_a_collection_its_type_is_not_typed_by_is_refused(string sql)
    {
        string? at = null;
        var e = RefusedUserTypes(json =>
        {
            var (parameter, path) = GetOrderParameter(json, "@shape");
            parameter["type"]!["sql"] = sql;
            at = path + ".xmlSchemaCollection";
        });

        Assert.Equal(at, e.Path);
        Assert.Equal($"{at} is \"sales.spec_schema\", but the type isn't xml typed by that collection.", e.Message);
    }

    [Fact]
    public void A_parameter_naming_a_clr_type_the_document_does_not_define_is_refused()
    {
        string? at = null;
        var e = RefusedUserTypes(json =>
        {
            var (parameter, path) = GetOrderParameter(json, "@spot");
            parameter["clrType"] = "geo.other";
            at = path + ".clrType";
        });

        Assert.Equal(at, e.Path);
        Assert.Equal($"{at} is \"geo.other\", which names no type in $.clrTypes.", e.Message);
    }

    [Fact]
    public void A_clr_type_on_a_parameter_of_a_modelled_type_is_refused()
    {
        string? at = null;
        var e = RefusedUserTypes(json =>
        {
            var (parameter, path) = GetOrderParameter(json, "@shape");
            parameter["clrType"] = "geo.point";
            at = path + ".clrType";
        });

        Assert.Equal(at, e.Path);
        Assert.Equal($"{at} is \"geo.point\", but the type is one haruspex models, which a CLR type isn't.", e.Message);
    }

    [Fact]
    public void A_definition_nothing_names_is_refused()
    {
        var collection = RefusedUserTypes(json => json["xmlSchemaCollections"]!["sales.unused"] = json["xmlSchemaCollections"]!["sales.spec_schema"]!.DeepClone());
        var type = RefusedUserTypes(json => json["clrTypes"]!["geo.unused"] = json["clrTypes"]!["geo.point"]!.DeepClone());
        var assembly = RefusedUserTypes(json => json["assemblies"]!["Unused"] = json["assemblies"]!["GeoCore"]!.DeepClone());

        Assert.Equal("$.xmlSchemaCollections[\"sales.unused\"]", collection.Path);
        Assert.Equal("$.clrTypes[\"geo.unused\"]", type.Path);
        Assert.Equal("$.assemblies.Unused", assembly.Path);
        Assert.EndsWith("is an assembly no CLR type's class is in or depends on; a document holds only those.", assembly.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_assembly_reached_only_through_a_reference_is_held()
    {
        var json = JsonNode.Parse(IrJsonWriter.Write(IrSamples.UserTypes))!.AsObject(); // Never null: the writer writes an object.
        json["assemblies"]!["GeoClr"]!["references"] = new JsonArray();

        var e = Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json.ToJsonString()));

        Assert.Equal("$.assemblies.GeoCore", e.Path);
    }

    [Fact]
    public void A_reference_given_twice_and_digests_not_in_lower_case_hexadecimal_are_refused()
    {
        var order = RefusedUserTypes(json => json["assemblies"]!["GeoClr"]!["references"] = new JsonArray("GeoCore", "GeoCore".ToLowerInvariant()));
        var digest = RefusedUserTypes(json => json["xmlSchemaCollections"]!["sales.spec_schema"]!["schemas"]![0]!["sha256"] = new string('A', 64));
        var empty = RefusedUserTypes(json => json["xmlSchemaCollections"]!["sales.spec_schema"]!["schemas"] = new JsonArray());

        Assert.Equal("$.assemblies.GeoClr.references", order.Path);
        Assert.Equal("$.xmlSchemaCollections[\"sales.spec_schema\"].schemas[0].sha256", digest.Path);
        Assert.Equal("$.xmlSchemaCollections[\"sales.spec_schema\"].schemas", empty.Path);
    }
}
