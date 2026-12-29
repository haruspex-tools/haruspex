using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Haruspex.Ir;
using Haruspex.Schemas;
using Haruspex.Tests.Packaging;
using Haruspex.Tests.Schemas;

namespace Haruspex.Tests.Ir;

/// <summary>
/// The reader and the published schema agree on every property of every object of the format: removing a property is
/// refused by the reader exactly when the schema refuses it, and adding one the format doesn't have is refused by both. Each
/// case is one edit to the file of <see cref="IrSamples.SchemaFacts"/>, which holds every property at least once, so a reader
/// that read a required property with a default, or an object the schema left open, fails here. And they agree on values: each way of breaking a file in <see cref="Breakages"/> says which side refuses it, and a rule only the reader checks is
/// one the IR README lists, so a disagreement in either direction fails here.
/// </summary>
/// <remarks>
/// When the reader refuses, it names the property: the one removed or added. Two kinds of object say themselves through a
/// key rather than a value (an identity, keyed by its owner's kind, and a fact source, keyed by its kind), and a reference
/// is the one type node without a kind; their refusals name the object instead, or the kind it then lacks.
/// </remarks>
public class IrReaderSchemaAgreementTests
{
    /// <summary>A key no object of the format has.</summary>
    private const string Stranger = "notInTheFormat";

    private static readonly string File = IrJsonWriter.Write(IrSamples.Inferred);

    /// <summary>Every property of every object in the sample's file, as the JSON Pointer of the object and the key.</summary>
    public static TheoryData<string, string> Properties { get; } = [.. PropertyLocations()];

    /// <summary>
    /// Every object in the sample's file, as its JSON Pointer, but a fold's <c>classes</c> and a source's <c>files</c>: their keys are
    /// names and paths, any string, so no key is one the format lacks.
    /// </summary>
    public static TheoryData<string> AllObjects { get; } = [.. ObjectLocations()];

    [Theory]
    [MemberData(nameof(Properties))]
    public void Removing_a_property_is_refused_by_the_reader_exactly_when_the_schema_refuses_it(string location, string key)
    {
        var json = JsonNode.Parse(File)!;
        var target = At(json, location).AsObject();
        var removed = target[key];
        target.Remove(key);
        var text = json.ToJsonString();

        var schemaErrors = SchemaErrors(text);
        var refusal = Refusal(text);

        // A value set removed that named a fold no other set names: the table then holds a fold nothing uses, which the schema can't see.
        if (key == "values" && removed is JsonObject { } set && set["fold"]?.GetValue<string>() is { } fold && File.Split($"\"fold\": \"{fold}\"").Length == 2)
        {
            Assert.Empty(schemaErrors);
            Assert.EndsWith("is named by no canonical value set: folds holds exactly the folds the sets name.", refusal?.Problem, StringComparison.Ordinal);
            return;
        }

        // The things the reader refuses that the schema can't see: a type or a fold removed while something still names it.
        if (location == "/types" && File.Contains($"\"ref\": \"{key}\"", StringComparison.Ordinal))
        {
            Assert.Empty(schemaErrors);
            Assert.EndsWith($"which names no type in $.types.", refusal?.Problem, StringComparison.Ordinal);
            return;
        }

        if (location == "/folds" && File.Contains($"\"fold\": \"{key}\"", StringComparison.Ordinal))
        {
            Assert.Empty(schemaErrors);
            Assert.EndsWith($"which names no fold in $.folds.", refusal?.Problem, StringComparison.Ordinal);
            return;
        }

        // What ties a package declared a build to a package the source read (0.31), which the schema can't follow from one place to
        // another: the references as a whole, and the hash that says a reference declared a build was found.
        if ((location == "/source" && key == "references") || (location == "/source/references/0" && key == "sha256"))
        {
            Assert.Empty(schemaErrors);
            Assert.EndsWith("which names no package the source read: a build is its package or a reference found.", refusal?.Problem, StringComparison.Ordinal);
            return;
        }

        // What ties a table-valued parameter to its rows and their type, which the schema can't follow from one place to another:
        // the type a parameter names, the name, and the row's identity; the table types as a whole, which a document of 0.27 may
        // leave out when no parameter names one; and a column that declares no type, which only a computed one may, its kind removed.
        if ((location == "/tableTypes" && File.Contains($"\"tableType\": \"{key}\"", StringComparison.Ordinal))
            || (location.Length == 0 && key == "tableTypes")
            || (key == "tableType" && location.Contains("/parameters/", StringComparison.Ordinal))
            || (key == "identity" && At(JsonNode.Parse(File)!, location)["identity"]?["tableType"] is not null)
            || (key == "generated" && location.StartsWith("/tableTypes/", StringComparison.Ordinal) && target["sql"] is null))
        {
            Assert.DoesNotContain(schemaErrors, e => !e.Contains("tableTypes", StringComparison.Ordinal));
            Assert.NotNull(refusal);
            return;
        }

        // What ties a parameter or a table type's column to the definition of its xml schema collection or CLR type, and an assembly
        // to a CLR type that needs it (0.48), which the schema can't follow from one place to another: a definition something names,
        // the maps as a whole, and an xml type's own SQL type, which must name the collection its definition is of. The reader
        // refuses each by the name that no longer resolves, an assembly's by the type or the assembly that needs it, or its map, left
        // with none in it.
        var parent = location.Length == 0 ? null : At(JsonNode.Parse(File)!, location[..location.LastIndexOf('/')]);
        if ((location.Length == 0 && key is "xmlSchemaCollections" or "clrTypes" or "assemblies")
            || (location is "/xmlSchemaCollections" or "/clrTypes" or "/assemblies")
            || (location.EndsWith("/type", StringComparison.Ordinal) && key == "sql" && parent?["xmlSchemaCollection"] is not null)
            || (location.StartsWith("/tableTypes/", StringComparison.Ordinal) && key == "type" && target["xmlSchemaCollection"] is not null))
        {
            Assert.NotNull(refusal);
            Assert.True(
                refusal.Path.EndsWith(".xmlSchemaCollection", StringComparison.Ordinal) || refusal.Path.EndsWith(".clrType", StringComparison.Ordinal)
                || refusal.Path.StartsWith("$.assemblies", StringComparison.Ordinal) || refusal.Path.EndsWith(".assembly", StringComparison.Ordinal)
                || (target.Count == 0 && refusal.Path == ReaderPath(location)),
                $"Without {location}/{key}, the reader refuses {refusal.Path}, not a name of a definition.");
            return;
        }

        // What ties a claim to the declared column, endpoint, parameter or function it rests on, and a declaration to the hash of its
        // own file (0.28, 0.36, 0.37, 0.40), which the schema can't follow from one place to another: the claim's column, endpoint,
        // parameter or function, and a function's column, which the claim names with it; the columns, endpoints, parameters and
        // functions as a whole; and the file's own hash.
        if ((key == "via" && target["setting"]?.GetValue<string>() is "column-json" or "endpoint-json" or "parameter-json" or "function-json")
            || (location.Length == 0 && key == "declarations")
            || (location == "/declarations" && key is "columns" or "endpoints" or "parameters" or "functions")
            || (location.StartsWith("/declarations/functions/", StringComparison.Ordinal) && key == "column")
            || (location.StartsWith("/declarations/", StringComparison.Ordinal)
                && location.EndsWith("/files", StringComparison.Ordinal) && At(JsonNode.Parse(File)!, location[..^"/files".Length])["schema"]?.GetValue<string>() == key))
        {
            Assert.Empty(schemaErrors);
            Assert.NotNull(refusal);
            return;
        }

        // A column without a name (0.44) says so in its name's place, so a field without it lacks a name, which the reader names.
        if (key == "unnamed")
        {
            Assert.NotEmpty(schemaErrors);
            Assert.Equal(ReaderPath(location) + ".name", refusal?.Path);
            return;
        }

        // An object's sets are named all or none, so a name taken from one set is refused as its object's list of sets.
        if (key == "name" && location.Contains("/results/", StringComparison.Ordinal))
        {
            Assert.NotEmpty(schemaErrors);
            Assert.Equal(ReaderPath(location[..location.LastIndexOf('/')]), refusal?.Path);
            return;
        }

        // A combined document's fields say how each database gave them (0.25), which a document of one database can't: without its
        // baseline, the first field's sides are refused.
        if (location == "/source" && key == "baseline")
        {
            Assert.NotEmpty(schemaErrors);
            Assert.Equal("$.types.FindOrdersRow.fields[0].sides", refusal?.Path);
            return;
        }

        // Sides that name neither database, or a source's files with none left, are refused as a whole.
        if ((location.EndsWith("/sides", StringComparison.Ordinal) || location.EndsWith("/files", StringComparison.Ordinal)) && target.Count == 0)
        {
            Assert.NotEmpty(schemaErrors);
            Assert.Equal(ReaderPath(location), refusal?.Path);
            return;
        }

        if (schemaErrors.Count == 0)
        {
            Assert.True(refusal is null, $"The schema accepts the file without {location}/{key}, but the reader refuses it: {refusal?.Message}");
            return;
        }

        Assert.True(refusal is not null, $"The schema refuses the file without {location}/{key} ({string.Join("; ", schemaErrors)}), but the reader reads it.");
        var path = ReaderPath(location);
        Assert.Equal(ExpectedPathAfterRemoving(target, path, key), refusal.Path);
    }

    [Theory]
    [MemberData(nameof(AllObjects))]
    public void A_property_the_format_lacks_is_refused_by_the_reader_and_the_schema(string location)
    {
        var json = JsonNode.Parse(File)!;
        var target = At(json, location).AsObject();
        var keyed = IsKeyedByKind(target);
        target.Add(Stranger, "x");
        var text = json.ToJsonString();

        Assert.NotEmpty(SchemaErrors(text));
        var refusal = Refusal(text);
        Assert.NotNull(refusal);
        var path = ReaderPath(location);
        Assert.Equal(keyed ? path : path + IrPath.Key(Stranger), refusal.Path);
    }

    /// <summary>The rules only the reader checks, as the IR README's "Rules only the reader checks" names them.</summary>
    private const string NumberForm = "a number's form";
    private const string NamesNothing = "a name that names nothing";
    private const string NamedTwice = "a name given twice";
    private const string KeyTwice = "a key given twice";
    private const string ReadTwice = "a read given twice";
    private const string NothingUses = "a definition nothing uses";
    private const string ValueOfAnother = "a value that must be another's";
    private const string RowsOnly = "a column without a name outside a rowset's row";

    /// <summary>
    /// Ways to break a file of a sample, by a value rather than a property: each says which side refuses it. The reader
    /// refuses every one; the schema refuses each whose rule is null, and the rest are the rules only the reader checks, by the name the
    /// IR README gives them. A rule JSON Schema could state that the schema left to the reader fails here, and so does one the schema
    /// states that the reader doesn't check.
    /// </summary>
    private static readonly Dictionary<string, (Func<string> Sample, Action<JsonObject> Break, string? OnlyTheReader)> Breakages = new(StringComparer.Ordinal)
    {
        ["another version"] = (Everything, json => json["irVersion"] = "0.14", null),
        ["a required property missing"] = (Everything, json => Result(json).Remove("cardinality"), null),
        ["a flag that is not a boolean"] = (Everything, json => json["objects"]![0]!["parameters"]![0]!["hasDefault"] = "no", null),
        ["an unknown property"] = (Everything, json => FirstField(json)["colour"] = "red", null),
        ["an unknown null rule"] = (Everything, json => FirstField(json)["nullableBecause"]![0]!["rule"] = "outer-applied", null),
        ["an unknown type kind"] = (Everything, json => FirstField(json)["type"]!["kind"] = "money", null),
        ["a named type that is not an object"] = (Everything, json => json["types"]!["OrderRow"]!["kind"] = "record", null),
        ["nullable without reasons"] = (Everything, json => FirstField(json).Remove("nullableBecause"), null),
        ["reasons for a value never null"] = (Everything, json => FirstField(json)["nullable"] = false, null),
        ["an empty list of reasons"] = (Everything, json => FirstField(json)["nullableBecause"] = new JsonArray(), null),
        ["a fact source of an unknown kind"] = (Everything, json => FirstField(json)["type"]!["maxLength"]!["from"] = new JsonObject { ["guess"] = "x" }, null),
        ["a fact with two sources"] = (Everything, json => FirstField(json)["type"]!["maxLength"]!["from"]!["check"] = "ck", null),
        ["a fixed length and a maximum"] = (Everything, json => FirstField(json)["type"]!["length"] = FirstField(json)["type"]!["maxLength"]!.DeepClone(), null),
        ["a union of one variant"] = (Everything, json => Field(json, "OrderRow", 8)["type"]!["variants"]!.AsArray().RemoveAt(1), null),
        ["a canonical set without its fold"] = (Everything, json => Field(json, "OrderRow", 2)["type"]!["values"]!.AsObject().Remove("fold"), null),
        ["a fold on a set that is not canonical"] = (Everything, json => Field(json, "OrderRow", 2)["type"]!["values"]!["match"] = "exact", null),
        ["an identity with two owners"] = (Everything, json => json["types"]!["OrderRow"]!["identity"]!["function"] = "sales.line_tree", null),
        ["results that are neither listed nor null"] = (Everything, json => json["objects"]![0]!["results"] = "none", null),
        ["an absent result without reasons"] = (Everything, json => Result(json).Remove("absentBecause"), null),
        ["sets named some but not all"] = (Everything, json => Result(json).Remove("name"), null),
        ["a negative count"] = (Everything, json => FirstField(json)["type"]!["maxLength"]!["value"] = -1, null),
        ["a count past 32 bits"] = (Everything, json => Field(json, "OrderRow", 3)["type"]!["maxItems"] = 4294967296, null),
        ["a rowset typed as a string"] = (Everything, json => Rowset(json)["type"] = new JsonObject { ["kind"] = "string" }, null),
        ["a rowset of strings"] = (Everything, json => Rowset(json)["type"]!["items"] = new JsonObject { ["kind"] = "string" }, null),
        ["a package's hash that is not one"] = (Everything, json => json["source"]!["sha256"] = "not-a-hash", null),
        ["a reference's hash that is not one"] = (Everything, json => json["source"]!["references"]![1]!["sha256"] = "zzz", null),
        ["a source file's hash that is not one"] = (Derived, json => FirstFile(json["source"]!["files"]!).ReplaceWith("zzz"), null),
        ["a declared column's file hash in capitals"] = (Declared, json => FirstFile(json["declarations"]!["columns"]![0]!["files"]!).ReplaceWith(new string('E', 64)), null),
        ["a fold's class of no characters"] = (Everything, json => json["folds"]!.AsObject().Single().Value!["classes"]!["A"] = "", null),
        ["a fold no value set names"] = (Everything, json => json["folds"]!["Aaa_unused.codepage"] = json["folds"]!.AsObject().Single().Value!.DeepClone(), NothingUses),

        // What only a document combining two databases says, in a document of one database; and a combined one without its baseline,
        // whose fields' sides then say what one database can't.
        // A label held to what the document holds (0.47): a side that says optional only under 0.47, and 0.47 only with one.
        ["a side that says optional in a document labelled 0.46"] = (Derived, json => Field(json, "FindOrdersRow", 0)["sides"]!["candidate"]!["presence"] = "optional", null),
        ["a side's reason a key may not be usable in a document labelled 0.46"] = (Derived, json => Field(json, "FindOrdersRow", 1)["sides"]!["candidate"]!["nullableBecause"]![0]!["rule"] = "key-unusable", null),
        ["a document labelled 0.47 in which no side says optional"] = (Derived, json => json["irVersion"] = "0.47", null),
        ["one database: a field's sides"] = (Everything, json => FirstField(json)["sides"] = Sides(), null),
        ["one database: a field null because not in both"] = (Everything, json => FirstField(json)["nullableBecause"]![0]!["rule"] = "not-in-both", null),
        ["one database: a result missing because not in both"] = (Everything, json =>
        {
            Result(json)["mayBeMissing"] = true;
            Result(json)["missingBecause"] = new JsonArray(new JsonObject { ["rule"] = "not-in-both", ["at"] = "sales.get_order" });
        }, null),
        ["a result absent because it may not run"] = (Everything, json => Result(json)["absentBecause"]![0]!["rule"] = "not-run", null),
        ["a result missing without reasons"] = (Everything, json => Result(json)["mayBeMissing"] = true, null),
        ["a combined document without its baseline"] = (Combined, json => json["source"]!.AsObject().Remove("baseline"), null),

        // A number's text, which JSON Schema never sees: a count of 99.0 or 1e1 is an integer to it.
        ["a count written 99.0"] = (Everything, json => FirstField(json)["type"]!["maxLength"]!["value"] = JsonNode.Parse("99.0"), NumberForm),
        ["a count written 1e1"] = (Everything, json => FirstField(json)["type"]!["maxLength"]!["value"] = JsonNode.Parse("1e1"), NumberForm),
        ["a bound written 1e5"] = (Everything, json => Field(json, "OrderRow", 3)["type"]!["max"]!["value"] = JsonNode.Parse("1e5"), NumberForm),

        // A name the schema can't look up, and names it can't compare.
        ["a reference to no type"] = (Everything, json => Field(json, "OrderRow", 4)["type"]!["items"]!["ref"] = "Nowhere", NamesNothing),
        ["a fold that names none"] = (Everything, json => Field(json, "OrderRow", 2)["type"]!["values"]!["fold"] = "nowhere", NamesNothing),
        ["two objects of one id"] = (Everything, json => json["objects"]!.AsArray().Add(json["objects"]![0]!.DeepClone()), NamedTwice),
        ["two fields of one name"] = (Everything, json => json["types"]!["OrderRow"]!["fields"]!.AsArray().Add(FirstField(json).DeepClone()), NamedTwice),
        ["two parameters of one name"] = (Everything, json => json["objects"]![0]!["parameters"]!.AsArray().Add(json["objects"]![0]!["parameters"]![0]!.DeepClone()), NamedTwice),

        // The build that wrote a document (0.30): a version and, when known, a whole commit; and the document's own whenever it names
        // its baseline's.
        ["a baseline's writer without the document's own"] = (Stamped, json => json["source"]!.AsObject().Remove("writtenBy"), null),
        ["a writer's empty version"] = (Stamped, json => json["source"]!["writtenBy"]!["version"] = "", null),
        ["a writer's commit in capitals"] = (Stamped, json => json["source"]!["writtenBy"]!["commit"] = new string('E', 40), null),
        ["a writer's commit cut short"] = (Stamped, json => json["source"]!["writtenBy"]!["commit"] = "0123abcd", null),
        // Packages declared builds (0.31): only in 0.31, where a source records one; each a package the source read, once.
        ["no build listed"] = (Built, json => json["source"]!["builds"] = new JsonArray(), null),
        ["a build listed twice"] = (Built, json => json["source"]!["builds"] = new JsonArray("shop.dacpac", "shop.dacpac"), null),
        ["a build that is no package read"] = (Built, json => json["source"]!["builds"] = new JsonArray("elsewhere.dacpac"), NamesNothing),
        ["a build that is a reference not found"] = (Built, json => json["source"]!["builds"] = new JsonArray("master.dacpac"), NamesNothing),
        ["a baseline's build that is no package read"] = (Built, json => json["source"]!["baseline"]!["builds"] = new JsonArray("shop.dacpac"), NamesNothing),
        // A source read from several folders (0.32): only in 0.32, where a source records two or more, each once, never beside path.
        ["no folder listed"] = (Folders, json => json["source"]!["baseline"]!["paths"] = new JsonArray(), null),
        ["one folder listed"] = (Folders, json => json["source"]!["baseline"]!["paths"] = new JsonArray("release"), null),
        ["a folder listed twice"] = (Folders, json => json["source"]!["baseline"]!["paths"] = new JsonArray("release/tables", "release/tables"), null),
        ["a folder with no name"] = (Folders, json => json["source"]!["baseline"]!["paths"] = new JsonArray("release/tables", ""), null),
        ["a folder that is no name"] = (Folders, json => json["source"]!["baseline"]!["paths"] = new JsonArray("release/tables", 3), null),
        ["a path beside folders"] = (Folders, json => json["source"]!["baseline"]!["path"] = "release", null),
        ["the source's folders beside its path"] = (Folders, json => json["source"]!["paths"] = new JsonArray("tables", "procedures"), null),
        // A description (0.33): only in 0.33, where a document records one, and never empty or other than text.
        ["an empty description"] = (Described, json => json["objects"]![0]!["description"] = "", null),
        ["an empty field description"] = (Described, json => json["types"]!["FindOrdersRow"]!["fields"]![0]!["description"] = "", null),
        ["a description that is no text"] = (Described, json => json["objects"]![0]!["parameters"]![0]!["description"] = 7, null),
        ["a baseline writer's commit cut short"] = (Stamped, json => json["source"]!["baseline"]!["writtenBy"]!["commit"] = "4567cdef", null),

        // An XML value (0.34): only in 0.34, where a document holds one, and with no format and no facets.
        ["an XML value's format"] = (Xml, json => Spec(json)["format"] = "int32", null),
        ["an XML value's length"] = (Xml, json => Spec(json)["maxLength"] = JsonNode.Parse("""{ "value": 10, "unit": "utf16", "from": { "type": "xml" } }"""), null),
        ["an XML value's length in bytes"] = (Xml, json => Spec(json)["length"] = JsonNode.Parse("""{ "value": 10, "unit": "bytes", "from": { "type": "xml" } }"""), null),
        ["an XML value's value set"] = (Xml, json => Spec(json)["values"] = JsonNode.Parse("""{ "items": ["<a/>"], "match": "exact", "from": [{ "type": "xml" }] }"""), null),

        // A fact an XML schema collection proves (0.35): only in 0.35, where a document holds one.

        // A declared endpoint's response (0.36): only in 0.36, where a document declares one, each once, with its file's hash.
        ["an endpoint of a method no reply has a body for"] = (Endpoints, json => json["declarations"]!["endpoints"]![0]!["method"] = "HEAD", null),
        ["an endpoint of a method in lower case"] = (Endpoints, json => Methods(json, "get"), null),
        ["an endpoint of a method the format lacks, named by its claims"] = (Endpoints, json => Methods(json, "FETCH"), null),
        ["an operation whose schema isn't its document"] = (Inferred, json => Operation(json)["document"]!["openapi"] = "openapi/other.json", ValueOfAnother),
        ["an empty list of endpoints"] = (Endpoints, json => json["declarations"]!["endpoints"] = new JsonArray(), null),
        ["a declared endpoint's file hash in capitals"] = (Endpoints, json => FirstFile(json["declarations"]!["endpoints"]![0]!["files"]!).ReplaceWith(new string('C', 64)), null),

        // A declared parameter (0.37): only in 0.37, where a document declares one, each once, with its file's hash; and a parameter's
        // content only there.
        ["an empty list of parameters"] = (Parameters, json => json["declarations"]!["parameters"] = new JsonArray(), null),
        ["a declared parameter's file hash in capitals"] = (Parameters, json => FirstFile(json["declarations"]!["parameters"]![0]!["files"]!).ReplaceWith(new string('C', 64)), null),
        ["a parameter's content with no parameter declared"] = (Endpoints, json => json["objects"]![0]!["parameters"]![0]!["content"] = JsonNode.Parse("""{ "kind": "string" }"""), NamesNothing),
        ["a claim on a declared column the document doesn't declare"] = (Everything, json => json["overrides"]![0]!["setting"] = "column-json", NamesNothing),

        // The definitions of a user's types (0.48): only under 0.48, and 0.48 only with one; each named where its type says so.
        ["a definition in a document labelled 0.47"] = (UserTypes, json => json["irVersion"] = "0.47", null),
        ["a document labelled 0.48 that holds no definition"] = (NullDefault, json => json["irVersion"] = "0.48", null),
        ["a CLR type on a table-valued parameter"] = (UserTypes, json => TableValuedParameter(json)["clrType"] = "geo.point", null),
        ["a CLR type on a parameter of a modelled type"] = (UserTypes, json => UserTypeParameter(json, "@shape")["clrType"] = "geo.point", null),
        ["a CLR type on a column of a modelled type"] = (UserTypes, json => json["tableTypes"]!["sales.line_list"]!["columns"]![0]!["clrType"] = "geo.point", null),
        ["a collection on a parameter of untyped xml"] = (UserTypes, json => UserTypeParameter(json, "@shape")["type"]!["sql"] = "xml", null),
        ["a collection on a parameter that isn't xml"] = (UserTypes, json => json["objects"]![0]!["parameters"]![0]!["xmlSchemaCollection"] = "sales.spec_schema", null),
        ["a collection with no schema"] = (UserTypes, json => json["xmlSchemaCollections"]!["sales.spec_schema"]!["schemas"] = new JsonArray(), null),
        ["a schema's digest in capitals"] = (UserTypes, json => json["xmlSchemaCollections"]!["sales.spec_schema"]!["schemas"]![0]!["sha256"] = new string('A', 64), null),
        ["an assembly's digest cut short"] = (UserTypes, json => json["assemblies"]!["GeoClr"]!["sha256"] = "0123abcd", null),
        ["an unknown permission set"] = (UserTypes, json => json["assemblies"]!["GeoClr"]!["permissionSet"] = "trusted", null),
        ["a parameter's collection that names none"] = (UserTypes, json => UserTypeParameter(json, "@shape")["xmlSchemaCollection"] = "sales.nowhere", NamesNothing),
        ["a parameter's CLR type that names none"] = (UserTypes, json => UserTypeParameter(json, "@spot")["clrType"] = "geo.nowhere", NamesNothing),
        ["a collection on an xml type of another collection"] = (UserTypes, json => UserTypeParameter(json, "@shape")["type"]!["sql"] = "xml(sales.other_schema)", NamesNothing),
        ["a collection nothing is typed by"] = (UserTypes, json => json["xmlSchemaCollections"]!["sales.unused"] = json["xmlSchemaCollections"]!["sales.spec_schema"]!.DeepClone(), NothingUses),
        ["an assembly no CLR type needs"] = (UserTypes, json => json["assemblies"]!["GeoClr"]!["references"] = new JsonArray(), NothingUses),
        ["a CLR type nothing is of"] = (UserTypes, json => json["clrTypes"]!["geo.unused"] = json["clrTypes"]!["geo.point"]!.DeepClone(), NothingUses),
        ["an assembly's reference to one the document lacks"] = (UserTypes, json => json["assemblies"]!["GeoCore"]!["references"]!.AsArray().Add("GeoBase"), NamesNothing),
        ["a CLR type of an assembly the document lacks"] = (UserTypes, json => json["clrTypes"]!["geo.point"]!["assembly"] = "GeoBase", NamesNothing),

        // The type above leaves GeoClr with no type that needs it, which another rule refuses. Here every assembly held is needed, so
        // only the type's own name is wrong.
        ["a second CLR type of an assembly the document lacks"] = (UserTypes, json =>
        {
            var type = json["clrTypes"]!["geo.point"]!.DeepClone();
            type["name"] = "region";
            type["assembly"] = "GeoBase";
            json["clrTypes"]!["geo.region"] = type;
            var spot = UserTypeParameter(json, "@spot");
            var parameter = spot.DeepClone();
            parameter["name"] = "@region";
            parameter["clrType"] = "geo.region";
            spot.Parent!.AsArray().Add(parameter);
        }, NamesNothing),
        ["a CLR type in a document with no assemblies"] = (UserTypes, json => json.Remove("assemblies"), null),

        // A map of definitions with none in it, which the format leaves out: one way to say "none".
        ["an empty map of assemblies beside a CLR type"] = (UserTypes, json => json["assemblies"] = new JsonObject(), null),
        ["an empty map of assemblies"] = (Everything, json => json["assemblies"] = new JsonObject(), null),
        ["an empty map of CLR types"] = (Everything, json => json["clrTypes"] = new JsonObject(), null),
        ["an empty map of xml schema collections"] = (Everything, json => json["xmlSchemaCollections"] = new JsonObject(), null),
        ["an empty map of table types"] = (Everything, json => json["tableTypes"] = new JsonObject(), null),

        // A reason only a parameter is given, wherever else a reason is.
        ["null-accepted on a field"] = (Everything, json => FirstField(json)["nullableBecause"]![0]!["rule"] = "null-accepted", null),
        ["null-accepted in a field's side"] = (Derived, json => Field(json, "FindOrdersRow", 1)["sides"]!["candidate"]!["nullableBecause"]![0]!["rule"] = "null-accepted", null),
        ["null-accepted on an array's items"] = (Inferred, json => InferredItems(json)["itemsNullableBecause"]![0]!["rule"] = "null-accepted", null),
        ["null-accepted on an absent result"] = (Everything, json => Result(json)["absentBecause"]![0]!["rule"] = "null-accepted", null),

        // What a strict read that may not run would require (0.49): only of a key that may be left out, and of an item that may be null.
        ["mayBeRequired on a key always there"] = (Inferred, json => Field(json, "GetOrderItemsJson", 0)["mayBeRequired"] = true, null),
        ["mayBeRequired on a key left out when null"] = (Inferred, json => Field(json, "GetOrderItemsJson", 1)["presence"] = "omitted-when-null", null),
        ["mayBeRequired written false"] = (Inferred, json => Field(json, "GetOrderItemsJson", 1)["mayBeRequired"] = false, null),

        // How a key is read (0.49).
        ["an empty list of reads"] = (Inferred, json => Field(json, "GetOrderItemsJson", 0)["reads"] = new JsonArray(), null),
        ["two reads alike but for whether each is certain"] = (Inferred, json =>
        {
            var again = KeyRead(json, 0).DeepClone().AsObject();
            again.Remove("certain");
            Field(json, "GetOrderItemsJson", 0)["reads"]!.AsArray().Add(again);
        }, ReadTwice),
        ["a read by JSON_VALUE without a type"] = (Inferred, json => KeyRead(json, 1).Remove("type"), null),
        ["a read of the object around a key with a type"] = (Inferred, json => KeyRead(json, 2)["type"] = KeyRead(json, 1)["type"]!.DeepClone(), null),
        ["a read by JSON_VALUE with a collation"] = (Inferred, json => KeyRead(json, 1)["collation"] = "Latin1_General_CI_AS", null),
        ["a read of the object around a key with a collation"] = (Inferred, json => KeyRead(json, 2)["collation"] = "Latin1_General_CI_AS", null),
        ["a read as something that is no scalar"] = (Inferred, json => KeyRead(json, 0)["type"] = new JsonObject { ["ref"] = "GetOrderItemsJson" }, null),
        ["a read's certain written false"] = (Inferred, json => KeyRead(json, 1)["certain"] = false, null),
        ["itemsMayBeNonNull on an array of items never null"] = (Inferred, json => ItemsNeverNull(InferredItems(json)), null),
        ["itemsMayBeNonNull where itemsNullable is false"] = (Inferred, json =>
        {
            ItemsNeverNull(InferredItems(json));
            InferredItems(json)["itemsNullable"] = false;
        }, null),

        // A table type's row has its columns' types, each a scalar or JSON text.
        ["a table type's row with an array in it"] = (UserTypes, json => Field(json, "LineListRow", 0)["type"] = JsonNode.Parse("""{ "kind": "array", "items": { "kind": "boolean" } }"""), null),
        ["a table type's row with an unknown in it"] = (UserTypes, json => Field(json, "LineListRow", 0)["type"] = JsonNode.Parse("""{ "kind": "unknown", "reason": "unsupported-sql-type" }"""), null),
        ["an assembly referenced twice"] = (UserTypes, json => json["assemblies"]!["GeoClr"]!["references"] = new JsonArray("GeoCore", "GeoCore".ToLowerInvariant()), NamedTwice),

        // A parameter's inferred content, or why it isn't inferred (0.49): only under 0.49, and 0.49 only with one; never beside a
        // declared content or each other, and only for a reason the format names.
        ["inferred content in a document labelled 0.48"] = (Inferred, json => json["irVersion"] = "0.48", null),
        ["a document labelled 0.49 that holds no inferred content"] = (UserTypes, json => json["irVersion"] = "0.49", null),

        // A whole number (0.49): only a number, only under 0.49, wherever the type node is, however deep.
        ["a whole string"] = (Inferred, json => Field(json, "GetOrderItemsJson", 0)["type"]!["whole"] = Whole(), null),
        ["a whole number in a document labelled 0.48"] = (UserTypes, json => Numbers(json).First()["whole"] = Whole(), null),
        ["a whole number in a union in a document labelled 0.46"] = (Everything, json => Numbers(json).First(n => n.GetPath().Contains("variants", StringComparison.Ordinal))["whole"] = Whole(), null),

        // A step (0.49): only a number, above 0, only under 0.49, wherever the type node is, however deep.
        ["a string with a step"] = (Inferred, json => Field(json, "GetOrderItemsJson", 0)["type"]!["step"] = Step("0.01"), null),
        ["a step of 0"] = (Inferred, json => Numbers(json).First()["step"] = Step("0"), null),
        ["a step below 0"] = (Inferred, json => Numbers(json).First()["step"] = Step("-0.01"), null),
        ["a step in a document labelled 0.48"] = (UserTypes, json => Numbers(json).First()["step"] = Step("0.01"), null),
        ["a step in a union in a document labelled 0.46"] = (Everything, json => Numbers(json).First(n => n.GetPath().Contains("variants", StringComparison.Ordinal))["step"] = Step("0.01"), null),
        // What is assumed (0.49): a list of names, each once and none empty, only under 0.49, the baseline's too.
        ["no assumption in the list"] = (Inferred, json => json["source"]!["assumptions"] = new JsonArray(), null),
        ["an assumption named twice"] = (Inferred, json => json["source"]!["assumptions"] = new JsonArray("a", "a"), null),
        ["an assumption without a name"] = (Inferred, json => json["source"]!["assumptions"] = new JsonArray(""), null),
        ["an assumption that isn't a name"] = (Inferred, json => json["source"]!["assumptions"] = new JsonArray(true), null),
        ["assumptions written as one name"] = (Inferred, json => json["source"]!["assumptions"] = "scansFindEachKeyOnce", null),
        ["an assumption in a document labelled 0.48"] = (UserTypes, json => json["source"]!["assumptions"] = new JsonArray("scansFindEachKeyOnce"), null),
        ["an assumption in a document labelled 0.46"] = (Everything, json => json["source"]!["assumptions"] = new JsonArray("scansFindEachKeyOnce"), null),
        ["a baseline's assumption in a document labelled 0.46"] = (Combined, json => json["source"]!["baseline"]!["assumptions"] = new JsonArray("scansFindEachKeyOnce"), null),

        // A declared compatibility level (0.49): a whole number above 0, only under 0.49, the baseline's too.
        ["a compatibility level of 0"] = (Inferred, json => json["source"]!["compatibilityLevel"] = 0, null),
        ["a compatibility level below 0"] = (Inferred, json => json["source"]!["compatibilityLevel"] = -120, null),
        ["a compatibility level written as text"] = (Inferred, json => json["source"]!["compatibilityLevel"] = "120", null),
        ["a compatibility level written null"] = (Inferred, json => json["source"]!["compatibilityLevel"] = null, null),
        ["a compatibility level in a document labelled 0.48"] = (UserTypes, json => json["source"]!["compatibilityLevel"] = 120, null),
        ["a compatibility level in a document labelled 0.46"] = (Everything, json => json["source"]!["compatibilityLevel"] = 120, null),
        ["a baseline's compatibility level in a document labelled 0.46"] = (Combined, json => json["source"]!["baseline"]!["compatibilityLevel"] = 120, null),

        ["inferred content beside declared content"] = (Inferred, json => InferredParameter(json, "@items")["content"] = JsonNode.Parse("""{ "kind": "string" }"""), null),
        ["inferred content beside why it isn't inferred"] = (Inferred, json => InferredParameter(json, "@items")["contentNotInferred"] = InferredParameter(json, "@notes")["contentNotInferred"]!.DeepClone(), null),
        ["why it isn't inferred beside declared content"] = (Inferred, json => InferredParameter(json, "@notes")["content"] = JsonNode.Parse("""{ "kind": "string" }"""), null),
        ["a reason not inferred the format doesn't name"] = (Inferred, json => InferredParameter(json, "@notes")["contentNotInferred"]!["because"] = "guessed", null),
        ["inferred content of a type the document doesn't have"] = (Inferred, json => InferredParameter(json, "@items")["inferredContent"] = JsonNode.Parse("""{ "ref": "Nowhere" }"""), NamesNothing),

        // A column without a name (0.44) says so in its name's place, and only in a rowset's row.
        ["a field both named and unnamed"] = (Unnamed, json => UnnamedField(json)["name"] = "extra", null),
        ["a field neither named nor unnamed"] = (Unnamed, json => UnnamedField(json).Remove("unnamed"), null),
        // A refused parameter's NULL default (0.45): only true, and only beside nullable false and a default.
        ["a refused default false"] = (NullDefault, json => DefaultRefusedParameter(json)["defaultRefused"] = false, null),
        ["a refused default without a default"] = (NullDefault, json => DefaultRefusedParameter(json)["hasDefault"] = false, null),
        ["a refused default of a parameter that accepts NULL"] = (NullDefault, json => AcceptingParameter(json)["defaultRefused"] = true, null),
        ["refuses NULL written false"] = (NullDefault, json => DefaultRefusedParameter(json)["refusesNull"] = false, null),
        ["refused by errors without refusing NULL"] = (NullDefault, json => DefaultRefusedParameter(json).Remove("refusesNull"), null),
        ["refusing NULL with reasons it is accepted"] = (NullDefault, json => DefaultRefusedParameter(json)["acceptedBecause"] = AcceptingParameter(json)["acceptedBecause"]!.DeepClone(), null),

        // An OUTPUT or a table-valued parameter's NULL argument is untested: inference walks neither, so neither is refused nor says
        // why NULL is accepted, a refused default included.
        ["refusing NULL on an OUTPUT parameter"] = (NullDefault, json => Refused(OutputParameter(json), json, defaultRefused: false), null),
        ["refusing an OUTPUT parameter's NULL default"] = (NullDefault, json => Refused(OutputParameter(json), json, defaultRefused: true), null),
        ["reasons an OUTPUT parameter's NULL is accepted"] = (NullDefault, json => Accepted(OutputParameter(json), json), null),
        ["refusing NULL on a table-valued parameter"] = (NullDefault, json => Refused(TableValuedParameter(json), json, defaultRefused: false), null),
        ["refusing a table-valued parameter's NULL default"] = (NullDefault, json => Refused(TableValuedParameter(json), json, defaultRefused: true), null),
        ["reasons a table-valued parameter's NULL is accepted"] = (NullDefault, json => Accepted(TableValuedParameter(json), json), null),
        // A table-valued parameter is never OUTPUT, which SQL Server can't declare (error 352).
        ["an OUTPUT table-valued parameter"] = (NullDefault, json => TableValuedParameter(json)["output"] = true, null),

        ["a field unnamed false"] = (Unnamed, json => UnnamedField(json)["unnamed"] = false, null),
        ["a column without a name in an object of JSON"] = (Unnamed, json => json["types"]!["OrderRow"]!["fields"]!.AsArray().Add(JsonNode.Parse("""{ "unnamed": true, "type": { "kind": "number", "format": "int32", "sql": "int" }, "presence": "always", "nullable": false }""")), RowsOnly),

        // A binary value says only its length, in bytes.
        ["a binary value's length in code units"] = (Binary, json => Signature(json)["length"]!["unit"] = "utf16", null),
        ["a binary value's length with an encoding"] = (Binary, json => Signature(json)["length"]!["encoding"] = "single-byte", null),
        ["a binary value's minimum length"] = (Binary, json => Signature(json)["minLength"] = JsonNode.Parse("""{ "value": 1, "from": { "type": "binary(32)" } }"""), null),
        ["a binary value's format"] = (Binary, json => Signature(json)["format"] = "int32", null),
        ["a binary value's value set"] = (Binary, json => Signature(json)["values"] = JsonNode.Parse("""{ "items": ["AQ=="], "match": "exact", "from": [{ "type": "binary(32)" }] }"""), null),
    };

    public static TheoryData<string> BreakageNames { get; } = [.. Breakages.Keys];

    /// <summary>
    /// The other half of the table: ways to change a file of a sample, each beside one of <see cref="Breakages"/>, that leave it right.
    /// Without them a schema or a reader that refused too much would pass.
    /// </summary>
    private static readonly Dictionary<string, (Func<string> Sample, Action<JsonObject> Change)> Sound = new(StringComparer.Ordinal)
    {
        ["an assembly that refers to itself"] = (UserTypes, json => json["assemblies"]!["GeoCore"]!["references"]!.AsArray().Add("GeoCore")),
        ["two assemblies that refer to each other"] = (UserTypes, json => json["assemblies"]!["GeoCore"]!["references"]!.AsArray().Add("GeoClr")),
        ["an assembly the server's own libraries are all it needs"] = (UserTypes, json =>
        {
            json["assemblies"]!.AsObject().Remove("GeoCore");
            json["assemblies"]!["GeoClr"]!["references"] = new JsonArray();
        }
        ),
        ["a reason a side's key may not be usable under 0.49"] = (Inferred, json => Field(json, "FindOrdersRow", 1)["sides"]!["candidate"]!["nullableBecause"]![0]!["rule"] = "key-unusable"),
        ["two reasons a parameter's NULL is accepted"] = (NullDefault, json =>
        {
            var because = AcceptingParameter(json)["acceptedBecause"]!.AsArray();
            because.Add(because[0]!.DeepClone());
        }
        ),
        ["a key whose reads aren't given"] = (Inferred, json => Field(json, "GetOrderItemsJson", 0).Remove("reads")),
        ["a WITH column's read whose type isn't known"] = (Inferred, json => KeyRead(json, 0).Remove("type")),
        ["an optional key no strict read may require"] = (Inferred, json => Field(json, "GetOrderItemsJson", 1).Remove("mayBeRequired")),
        ["an array of nullable items no strict read may fail on"] = (Inferred, json => InferredItems(json).Remove("itemsMayBeNonNull")),
        ["an array of items never null"] = (Inferred, json =>
        {
            ItemsNeverNull(InferredItems(json));
            InferredItems(json).Remove("itemsMayBeNonNull");
        }
        ),
        ["a table type's row with JSON text in it"] = (Inferred, json => Field(json, "LineListRow", 0)["type"] = JsonNode.Parse("""{ "kind": "json-text" }""")),
        ["a row that is no table type's with an array in it"] = (UserTypes, json => Field(json, "OrderRow", 0)["type"] = JsonNode.Parse("""{ "kind": "array", "items": { "kind": "boolean" } }""")),
        ["an endpoint declared for POST"] = (Endpoints, json => Methods(json, "POST")),
        ["an endpoint declared for PUT"] = (Endpoints, json => Methods(json, "PUT")),
        ["an endpoint declared for PATCH"] = (Endpoints, json => Methods(json, "PATCH")),
        ["an endpoint declared for DELETE"] = (Endpoints, json => Methods(json, "DELETE")),
        ["an operation whose schema is its document, renamed"] = (Inferred, json =>
        {
            var operation = Operation(json);
            operation["document"]!["openapi"] = "openapi/other.json";
            operation["schema"] = "openapi/other.json";
            operation["files"] = new JsonObject { ["openapi/other.json"] = new string('c', 64) };
        }
        ),
    };

    public static TheoryData<string> SoundNames { get; } = [.. Sound.Keys];

    /// <summary>Every file of <see cref="Sound"/>, by what is changed in it, for the IR package's reader to read as this one does.</summary>
    internal static Dictionary<string, string> SoundFiles() => Sound.Keys.ToDictionary(name => name, Changed, StringComparer.Ordinal);

    [Theory]
    [MemberData(nameof(SoundNames))]
    public void A_file_changed_and_still_right_is_read_by_the_reader_and_accepted_by_the_schema(string change)
    {
        var text = Changed(change);

        Assert.Null(Refusal(text));
        Assert.Empty(SchemaErrors(text));
    }

    /// <summary>
    /// The rules only the reader checks, as a sweep meets them: what the reader says of a file that breaks each. A number's form has
    /// a predicate on the edit instead, since the reader says the same of a count the schema refuses.
    /// </summary>
    private static readonly (string Rule, string Says)[] OnlyTheReaderSays =
    [
        (KeyTwice, "appears twice."),
        (NamesNothing, "which names no "),
        (NamesNothing, " claim names a"),
        (NamesNothing, "is missing: a document that "),
        (NamesNothing, "has no hash of "),
        (NamesNothing, "isn't xml typed by that collection"),
        (NamesNothing, "refers to a named type, which only a table-valued parameter does"),
        (NamesNothing, "names no column, or a column the type doesn't have"),
        (NothingUses, "a document defines only those its parameters take"),
        (NothingUses, "is an assembly no CLR type's class is in or depends on"),
        (NothingUses, "is named by no canonical value set"),
        (NamedTwice, "an id an earlier object has"),
        (NamedTwice, "the name of an earlier "),
        (NamedTwice, "each set's name is its own"),
        (NamedTwice, "is declared once"),
        (NamedTwice, "names a column twice"),
        (NamedTwice, "names an assembly twice"),
        (ReadTwice, "is a read the list already gives"),
        (ValueOfAnother, "but an operation's schema is its document"),
        (RowsOnly, "is given in a type that is no rowset's row"),
    ];

    /// <summary>
    /// Every single edit of the samples, and each optional key given to each object of its sort that lacks it: what the schema refuses
    /// the reader refuses, and what the reader alone refuses breaks a rule the IR README leaves to it. The table above says what each
    /// side does of the breakages thought of; this finds the one that wasn't.
    /// </summary>
    [Theory]
    [InlineData("Inferred")]
    [InlineData("Everything")]
    [InlineData("Derived")]
    public void Every_edit_gets_one_verdict_but_for_the_rules_only_the_reader_checks(string sample)
    {
        var text = sample switch { "Inferred" => Inferred(), "Everything" => Everything(), _ => Derived() };
        var bytes = Encoding.UTF8.GetBytes(text);
        var edits = JsonEdit.Of(bytes).Select(e => (e.What, Text: e.In(bytes), NotPlain: e.Text == "1e2")).Concat(KeysGiven(text).Select(g => (g.What, g.Text, NotPlain: false))).ToList();

        var differing = edits.AsParallel().AsOrdered().Select(e =>
        {
            var refusal = Refusal(e.Text);
            var errors = SchemaErrors(e.Text);
            return (errors.Count > 0) == (refusal is not null) ? null
                : refusal is null ? $"{e.What}: only the schema refuses it ({errors[0]})"
                : e.NotPlain || OnlyTheReaderSays.Any(r => refusal.Problem.Contains(r.Says, StringComparison.Ordinal)) ? null
                : $"{e.What}: only the reader refuses it ({refusal.Message})";
        }).OfType<string>().ToList();

        Assert.True(differing.Count == 0, $"{differing.Count} of {edits.Count} edits get two verdicts:\n{string.Join("\n", differing.Take(40))}");
        Assert.True(edits.Count > 5000);
    }

    /// <summary>
    /// The file with one key more, for each key an object of it lacks that another of its sort has, in any sample: with that one's value.
    /// No edit of a single value gives such a file, since the key and what it needs beside it go together wherever a sample has it.
    /// </summary>
    private static IEnumerable<(string What, string Text)> KeysGiven(string text)
    {
        var known = ((string[])[Inferred(), Everything(), Derived(), NullDefault()])
            .SelectMany(sample => Objects(JsonNode.Parse(sample)!, ""))
            .Where(o => Sort(o.Location) is not null)
            .SelectMany(o => o.Node.AsObject().Where(p => p.Value is not null).Select(p => (Sort: Sort(o.Location)!, p.Key, p.Value)))
            .DistinctBy(k => (k.Sort, k.Key))
            .ToLookup(k => k.Sort, StringComparer.Ordinal);
        foreach (var (location, node) in Objects(JsonNode.Parse(text)!, ""))
        {
            foreach (var (_, key, value) in Sort(location) is { } sort ? known[sort] : [])
            {
                if (node.AsObject().ContainsKey(key))
                    continue;
                var json = JsonNode.Parse(text)!;
                At(json, location).AsObject().Add(key, value!.DeepClone());
                yield return ($"{location}: given {key}", json.ToJsonString());
            }
        }
    }

    /// <summary>The sort of object at a location, by the key that holds it or the list it is in; null for a map, whose keys are names.</summary>
    private static string? Sort(string location)
    {
        var parts = location.Split('/');
        var last = parts.LastOrDefault(p => p.Length > 0 && !char.IsAsciiDigit(p[0])) ?? "";
        return parts switch
        {
            ["", "types" or "tableTypes" or "folds" or "clrTypes" or "assemblies" or "xmlSchemaCollections"] => null,
            ["", var map, _] when map is "types" or "tableTypes" or "folds" or "clrTypes" or "assemblies" or "xmlSchemaCollections" => map,
            _ when last is "files" or "classes" => null,
            _ when last is "type" or "items" or "variants" or "content" or "inferredContent" => "type",
            _ when last is "values" => parts[^2] == "type" && location.EndsWith("/values", StringComparison.Ordinal) ? "values" : "type",
            _ when last.EndsWith("Because", StringComparison.Ordinal) => "reason",
            _ when last is "baseline" or "candidate" && location.Contains("/sides/", StringComparison.Ordinal) => "side",
            _ when last is "baseline" => "source",
            _ => last,
        };
    }

    /// <summary>Every broken file, by what is broken in it, for the IR package's reader to refuse as this one does (<c>IrPackageReaderTests</c>).</summary>
    internal static Dictionary<string, string> BrokenFiles() => Breakages.Keys.ToDictionary(name => name, Broken, StringComparer.Ordinal);

    /// <summary>Every breakage is refused by the reader, and by the schema exactly when its case says JSON Schema can state the rule.</summary>
    [Theory]
    [MemberData(nameof(BreakageNames))]
    public void A_broken_file_is_refused_by_the_reader_and_by_the_schema_where_json_schema_can_say_so(string breakage)
    {
        var (_, _, onlyTheReader) = Breakages[breakage];
        var text = Broken(breakage);

        Assert.NotNull(Refusal(text));
        var schemaErrors = SchemaErrors(text);
        if (onlyTheReader is null)
            Assert.True(schemaErrors.Count > 0, $"The reader refuses \"{breakage}\", and JSON Schema can say why, but the schema accepts it.");
        else
            Assert.True(schemaErrors.Count == 0, $"The schema refuses \"{breakage}\" ({string.Join("; ", schemaErrors)}), which its case says is {onlyTheReader}, a rule only the reader checks.");
    }

    /// <summary>Each rule a case leaves to the reader is one the IR README lists as JSON Schema's limit, by the same name.</summary>
    [Fact]
    public void Each_rule_only_the_reader_checks_is_named_in_the_specification()
    {
        var specification = System.IO.File.ReadAllText(Path.Combine(RepositoryPaths.Root, "src", "Haruspex.Ir", "README.md"));
        var section = specification[specification.IndexOf("**Rules only the reader checks.**", StringComparison.Ordinal)..];

        Assert.All(Breakages.Values.Select(b => b.OnlyTheReader).OfType<string>().Concat(OnlyTheReaderSays.Select(r => r.Rule)).Distinct(), rule => Assert.Contains($"- **{rule}**", section, StringComparison.Ordinal));
    }

    /// <summary>
    /// Ajv, a validator a consumer would use, compiled strictly, gives every breakage and every sound file the verdict the tests' own validator gives, so a
    /// keyword the writers' validator (<see cref="HaruspexSchema"/>) read differently from Ajv can't pass the schema and these tests both.
    /// </summary>
    [Fact]
    public void Ajv_gives_every_broken_and_every_sound_file_the_verdict_the_writers_validator_gives()
    {
        var documents = BrokenFiles().Concat(SoundFiles()).ToDictionary(d => d.Key, d => d.Value, StringComparer.Ordinal);

        var verdicts = AjvVerdicts.Of(Path.Combine(RepositoryPaths.Root, IrJsonSchema.PublishedPath), documents);

        Assert.All(documents, d =>
        {
            var ours = SchemaErrors(d.Value);
            Assert.True(ours.Count == 0 == (verdicts[d.Key].Count == 0), $"{d.Key}: Ajv says {Verdict(verdicts[d.Key])}, the writers' validator {Verdict(ours)}.");
        });
    }

    /// <summary>
    /// 0.46's own schema, which the write-time check uses for a document labelled 0.46 (decision 0166), gives every broken file
    /// the verdict the current schema gives, in the writers' validator and in Ajv: a rule corrected in place in the current schema,
    /// refusing only what the reader already refused, is corrected in 0.46's too (schemas/ir/README.md), so the check holds it for
    /// the documents most runs write. The breakages of the label itself, which make a document of another version, are left out.
    /// </summary>
    [Fact]
    public void The_0_46_schema_gives_every_broken_file_the_verdict_the_current_schema_gives()
    {
        var path = Path.Combine(RepositoryPaths.Root, "schemas", "ir", IrDocument.ResetVersion + ".schema.json");
        var reset = HaruspexSchema.FromText("schemas/ir/0.46.schema.json", System.IO.File.ReadAllText(path));
        var documents = BrokenFiles().Concat(SoundFiles()).Select(d => (Name: d.Key, Text: d.Value))
            .Where(d => JsonNode.Parse(d.Text)!["irVersion"]!.GetValue<string>() == IrDocument.ResetVersion)
            .ToDictionary(d => d.Name, d => d.Text, StringComparer.Ordinal);
        Assert.Contains("an OUTPUT table-valued parameter", documents.Keys);

        var verdicts = AjvVerdicts.Of(path, documents);

        Assert.All(documents, d =>
        {
            var current = SchemaErrors(d.Value).Count == 0;
            Assert.True(Schemas.SchemaErrors.Of(reset, d.Value).Count == 0 == current, $"{d.Key}: the current schema says {(current ? "valid" : "invalid")}, 0.46's the opposite.");
            Assert.True(verdicts[d.Key].Count == 0 == current, $"{d.Key}: the current schema says {(current ? "valid" : "invalid")}, Ajv with 0.46's {Verdict(verdicts[d.Key])}.");
        });
    }

    /// <summary>
    /// Ajv gives every file of the two tests above, a property removed or one the format lacks added, the verdict the writers'
    /// validator gives: those are the files that exercise <c>required</c>, <c>additionalProperties</c> and <c>dependentRequired</c> in
    /// both branches of the schema.
    /// </summary>
    [Fact]
    public void Ajv_gives_every_file_with_a_property_removed_or_added_the_verdict_the_writers_validator_gives()
    {
        var documents = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (location, key) in PropertyLocations())
        {
            var json = JsonNode.Parse(File)!;
            At(json, location).AsObject().Remove(key);
            documents[$"{location}/{Escape(key)} removed"] = json.ToJsonString();
        }

        foreach (var location in ObjectLocations())
        {
            var json = JsonNode.Parse(File)!;
            At(json, location).AsObject().Add(Stranger, "x");
            documents[$"{location}/{Stranger} added"] = json.ToJsonString();
        }

        var verdicts = AjvVerdicts.Of(Path.Combine(RepositoryPaths.Root, IrJsonSchema.PublishedPath), documents);

        Assert.All(documents, d =>
        {
            var ours = SchemaErrors(d.Value);
            Assert.True(ours.Count == 0 == (verdicts[d.Key].Count == 0), $"{d.Key}: Ajv says {Verdict(verdicts[d.Key])}, the writers' validator {Verdict(ours)}.");
        });
    }

    private static IEnumerable<(string Location, string Key)> PropertyLocations() =>
        Objects(JsonNode.Parse(File)!, "").SelectMany(o => o.Node.AsObject().Select(p => (o.Location, p.Key)));

    private static IEnumerable<string> ObjectLocations() =>
        Objects(JsonNode.Parse(File)!, "").Select(o => o.Location).Where(l => !l.EndsWith("/classes", StringComparison.Ordinal) && !l.EndsWith("/files", StringComparison.Ordinal));

    private static string Verdict(List<string> errors) => errors.Count == 0 ? "valid" : string.Join("; ", errors);

    private static string Broken(string breakage)
    {
        var (sample, change, _) = Breakages[breakage];
        var json = JsonNode.Parse(sample())!.AsObject();
        change(json);
        return json.ToJsonString();
    }

    private static string Changed(string change)
    {
        var (sample, make) = Sound[change];
        var json = JsonNode.Parse(sample())!.AsObject();
        make(json);
        return json.ToJsonString();
    }

    private static string Everything() => IrJsonWriter.Write(IrSamples.Everything);

    private static string Combined() => IrJsonWriter.Write(IrSamples.Combined);

    private static string Derived() => IrJsonWriter.Write(IrSamples.Derived);

    private static string Binary() => IrJsonWriter.Write(IrSamples.Binary);

    private static string Declared() => IrJsonWriter.Write(IrSamples.Declared);

    private static string Stamped() => IrJsonWriter.Write(IrSamples.Stamped);

    private static string Built() => IrJsonWriter.Write(IrSamples.Built);

    private static string Folders() => IrJsonWriter.Write(IrSamples.Folders);

    private static string Described() => IrJsonWriter.Write(IrSamples.Described);

    private static string Xml() => IrJsonWriter.Write(IrSamples.Xml);

    private static string Endpoints() => IrJsonWriter.Write(IrSamples.Endpoints);

    private static string Parameters() => IrJsonWriter.Write(IrSamples.Parameters);

    private static string Unnamed() => IrJsonWriter.Write(IrSamples.Unnamed);

    private static string NullDefault() => IrJsonWriter.Write(IrSamples.NullDefault);

    private static string UserTypes() => IrJsonWriter.Write(IrSamples.UserTypes);

    private static string Inferred() => IrJsonWriter.Write(IrSamples.Inferred);

    /// <summary>A whole number's facet, from a declaration.</summary>
    private static JsonObject Whole() => new() { ["from"] = new JsonObject { ["declared"] = "sales.get_order.@order_id" } };

    /// <summary>A step's facet, from a declaration.</summary>
    private static JsonObject Step(string value) => new() { ["value"] = JsonNode.Parse(value), ["from"] = new JsonObject { ["declared"] = "sales.get_order.@order_id" } };

    /// <summary>Every number in a file, as its type node, in the order of the file.</summary>
    private static IEnumerable<JsonObject> Numbers(JsonNode node) => node switch
    {
        JsonObject obj when (string?)obj["kind"] == "number" => [obj],
        JsonObject obj => obj.Select(p => p.Value).OfType<JsonNode>().SelectMany(Numbers),
        JsonArray array => array.OfType<JsonNode>().SelectMany(Numbers),
        _ => [],
    };

    /// <summary>A parameter of the 0.49 sample's <c>sales.get_order</c>, by name.</summary>
    private static JsonObject InferredParameter(JsonNode json, string name) => UserTypeParameter(json, name);

    /// <summary>A parameter of the 0.48 sample's <c>sales.get_order</c>, by name.</summary>
    private static JsonObject UserTypeParameter(JsonNode json, string name) =>
        json["objects"]!.AsArray().Single(o => (string?)o!["id"] == "sales.get_order")!["parameters"]!.AsArray().Single(p => (string?)p!["name"] == name)!.AsObject();

    /// <summary>The sample's one parameter whose default is a NULL it refuses.</summary>
    private static JsonObject DefaultRefusedParameter(JsonObject json) =>
        json["objects"]!.AsArray().SelectMany(o => o!["parameters"]!.AsArray()).Single(p => p!["defaultRefused"] is not null)!.AsObject();

    /// <summary>The sample's OUTPUT parameter, which has a default.</summary>
    private static JsonObject OutputParameter(JsonObject json) =>
        json["objects"]!.AsArray().SelectMany(o => o!["parameters"]!.AsArray()).Single(p => p!["output"]!.GetValue<bool>())!.AsObject();

    /// <summary>The sample's table-valued parameter, which has a default.</summary>
    private static JsonObject TableValuedParameter(JsonObject json) =>
        json["objects"]!.AsArray().SelectMany(o => o!["parameters"]!.AsArray()).Single(p => p!["tableType"] is not null)!.AsObject();

    /// <summary><paramref name="parameter"/> refused NULL by the refused parameter's errors, and its NULL default too where asked.</summary>
    private static void Refused(JsonObject parameter, JsonObject json, bool defaultRefused)
    {
        parameter["refusesNull"] = true;
        parameter["refusedBy"] = DefaultRefusedParameter(json)["refusedBy"]!.DeepClone();
        if (defaultRefused)
            parameter["defaultRefused"] = true;
    }

    /// <summary><paramref name="parameter"/> given the accepting parameter's reasons NULL is accepted.</summary>
    private static void Accepted(JsonObject parameter, JsonObject json) =>
        parameter["acceptedBecause"] = AcceptingParameter(json)["acceptedBecause"]!.DeepClone();

    /// <summary>The sample's first parameter that accepts NULL with a reason, which has a default given for the case.</summary>
    private static JsonObject AcceptingParameter(JsonObject json)
    {
        var parameter = json["objects"]!.AsArray().SelectMany(o => o!["parameters"]!.AsArray()).First(p => p!["acceptedBecause"] is not null)!.AsObject();
        parameter["hasDefault"] = true;
        return parameter;
    }

    /// <summary>The sample's one column without a name, in the query's row.</summary>
    private static JsonObject UnnamedField(JsonObject json) => json["types"]!["FindOrdersRow"]!["fields"]!.AsArray().Single(f => f!["unnamed"] is not null)!.AsObject();

    /// <summary>The type of the XML sample's field <c>spec</c>, an <c>xml(sales.spec_schema)</c>.</summary>
    private static JsonObject Spec(JsonObject json) => json["types"]!["FindOrdersRow"]!["fields"]!.AsArray().Single(f => (string?)f!["name"] == "spec")!["type"]!.AsObject();

    /// <summary>The inferred sample's array whose items may be null, in the content of <c>@items</c>.</summary>
    private static JsonObject InferredItems(JsonObject json) => InferredParameter(json, "@items")["inferredContent"]!["variants"]![1]!.AsObject();

    /// <summary>One of the three reads of the inferred sample's first key: a <c>WITH</c> column, <c>JSON_VALUE</c> and the object around it.</summary>
    private static JsonObject KeyRead(JsonObject json, int i) => Field(json, "GetOrderItemsJson", 0)["reads"]![i]!.AsObject();

    private static void ItemsNeverNull(JsonObject array)
    {
        array.Remove("itemsNullable");
        array.Remove("itemsNullableBecause");
    }

    /// <summary>The inferred sample's one endpoint that is an operation of a service's document.</summary>
    private static JsonObject Operation(JsonObject json) =>
        json["declarations"]!["endpoints"]!.AsArray().Single(e => e!["document"] is not null)!.AsObject();

    /// <summary>The endpoint sample with each endpoint's method made <paramref name="method"/>, and each claim on one naming it so.</summary>
    private static void Methods(JsonObject json, string method)
    {
        foreach (var endpoint in json["declarations"]!["endpoints"]!.AsArray())
            endpoint!["method"] = method;
        foreach (var claim in json["overrides"]!.AsArray().Where(o => (string?)o!["setting"] == "endpoint-json"))
            claim!["via"] = method + " " + ((string)claim["via"]!).Split(' ')[1];
    }

    private static JsonNode FirstFile(JsonNode files) => files.AsObject().First().Value!;

    private static JsonObject Sides() => new() { ["candidate"] = new JsonObject { ["presence"] = "always", ["nullable"] = false } };

    private static JsonObject FirstField(JsonObject json) => Field(json, "OrderRow", 0);

    private static JsonObject Field(JsonObject json, string type, int i) => json["types"]![type]!["fields"]![i]!.AsObject();

    private static JsonObject Result(JsonObject json) => json["objects"]![0]!["results"]![0]!.AsObject();

    /// <summary>The first result whose encoding is <c>rowset</c>.</summary>
    private static JsonObject Rowset(JsonObject json) =>
        json["objects"]!.AsArray().SelectMany(o => o!["results"]!.AsArray()).First(r => (string?)r!["encoding"] == "rowset")!.AsObject();

    private static JsonObject Signature(JsonObject json) =>
        json["types"]!["OrderRow"]!["fields"]!.AsArray().Single(f => (string?)f!["name"] == "signature")!["type"]!.AsObject();

    [Fact]
    public void The_sample_holds_every_key_the_schema_lists()
    {
        using var schema = JsonDocument.Parse(IrJsonSchema.Write());
        var listed = PropertyNames(schema.RootElement).ToHashSet(StringComparer.Ordinal);
        var written = Objects(JsonNode.Parse(File)!, "")
            .Where(o => !o.Location.EndsWith("/types", StringComparison.Ordinal))
            .SelectMany(o => o.Node.AsObject().Select(p => p.Key))
            .ToHashSet(StringComparer.Ordinal);

        Assert.Empty(listed.Except(written).Order(StringComparer.Ordinal));
    }

    /// <summary>The names under every <c>properties</c> in the schema: every key an object of the format can have.</summary>
    private static IEnumerable<string> PropertyNames(JsonElement schema) =>
        schema.ValueKind != JsonValueKind.Object
            ? schema.ValueKind == JsonValueKind.Array ? schema.EnumerateArray().SelectMany(PropertyNames) : []
            : schema.EnumerateObject().SelectMany(p => p.Name == "properties" && p.Value.ValueKind == JsonValueKind.Object
                ? p.Value.EnumerateObject().Where(k => k.Value.ValueKind == JsonValueKind.Object).Select(k => k.Name).Concat(p.Value.EnumerateObject().SelectMany(k => PropertyNames(k.Value)))
                : PropertyNames(p.Value));

    /// <summary>
    /// The path the reader names when <paramref name="key"/> is removed from the object at <paramref name="path"/>. Usually the
    /// key's own. An identity without its owner, or a fact source without its one key, names itself; a reference without its <c>ref</c> lacks a kind; and an array
    /// without <c>itemsNullable</c>, the one flag the writer leaves out when false, reads as never null and so names its reasons.
    /// </summary>
    private static string ExpectedPathAfterRemoving(JsonObject without, string path, string key) =>
        key switch
        {
            _ when IrWireNames.TryParse(key, out IrTypeOwner _) && without.ContainsKey("path") => path,
            _ when IrWireNames.TryParse(key, out IrFactSourceKind _) && without.Count == 0 => path,
            "ref" => path + IrPath.Key("kind"),
            "itemsNullable" => path + IrPath.Key("itemsNullableBecause"),
            _ => path + IrPath.Key(key),
        };

    /// <summary>An identity (its owner's kind as a key, beside <c>path</c>) or a fact source (one key, its kind).</summary>
    private static bool IsKeyedByKind(JsonObject node) =>
        (node.Count == 1 && node.Any(p => IrWireNames.TryParse(p.Key, out IrFactSourceKind _) && p.Value is System.Text.Json.Nodes.JsonValue))
        || (node.ContainsKey("path") && node.Any(p => IrWireNames.TryParse(p.Key, out IrTypeOwner _)));

    private static List<string> SchemaErrors(string text) => Schemas.SchemaErrors.Of(HaruspexSchema.Ir, text);

    private static IrFormatException? Refusal(string text)
    {
        try
        {
            IrJsonReader.Read(text);
            return null;
        }
        catch (IrFormatException e)
        {
            return e;
        }
    }

    /// <summary>Every object in the tree, with its JSON Location.</summary>
    private static IEnumerable<(string Location, JsonNode Node)> Objects(JsonNode node, string location) => node switch
    {
        JsonObject obj => [(location, obj), .. obj.SelectMany(p => p.Value is null ? [] : Objects(p.Value, location + "/" + Escape(p.Key)))],
        JsonArray array => array.SelectMany((item, i) => item is null ? [] : Objects(item, location + "/" + i.ToString(CultureInfo.InvariantCulture))),
        _ => [],
    };

    private static JsonNode At(JsonNode root, string location) =>
        location.Length == 0
            ? root
            : location[1..].Split('/').Select(Unescape).Aggregate(root, (node, part) => node is JsonArray array ? array[int.Parse(part, CultureInfo.InvariantCulture)]! : node[part]!);

    /// <summary>The reader's JSONPath for a JSON Location: <c>/objects/0/results</c> is <c>$.objects[0].results</c>.</summary>
    private static string ReaderPath(string location) =>
        "$" + string.Concat(location.Length == 0 ? [] : location[1..].Split('/').Select(Unescape)
            .Select(part => part.Length > 0 && part.All(char.IsAsciiDigit) ? "[" + part + "]" : IrPath.Key(part)));

    private static string Escape(string key) => key.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);

    private static string Unescape(string part) => part.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
}
