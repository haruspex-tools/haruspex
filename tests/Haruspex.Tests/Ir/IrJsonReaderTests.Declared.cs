using System.Text.Json.Nodes;
using Haruspex.Collections;
using Haruspex.Ir;

namespace Haruspex.Tests.Ir;

/// <summary>
/// What the reader reads and refuses of a column declared to hold JSON of a schema (0.28): the declarations and the claims that
/// rest on them, and any JSON. Why: docs/decisions/0093-a-column-s-json-is-part-of-its-type-completed-by-the-config.md
/// and docs/decisions/0094-any-json-is-a-type-of-its-own.md.
/// </summary>
public partial class IrJsonReaderTests
{
    /// <summary>The declared sample's JSON with <paramref name="change"/> made to it, read: the refusal the reader gives.</summary>
    private static IrFormatException RefusedDeclared(Action<JsonObject> change)
    {
        var json = JsonNode.Parse(IrJsonWriter.Write(IrSamples.Declared))!.AsObject();
        change(json);
        return Assert.Throws<IrFormatException>(() => IrJsonReader.Read(json.ToJsonString()));
    }

    private static JsonNode Field(JsonObject json, string name) =>
        json["types"]!["OrderRow"]!["fields"]!.AsArray().Single(f => (string?)f!["name"] == name)!;

    [Fact]
    public void A_document_that_declares_a_column_reads_back_equal()
    {
        var json = IrJsonWriter.Write(IrSamples.Declared);
        Assert.Equal(IrSamples.Declared, IrJsonReader.Read(json));
        Assert.Equal(json, IrJsonWriter.Write(IrJsonReader.Read(json)));
    }

    /// <summary>
    /// A map keyed by data may have keys the format uses elsewhere for its own objects: a schema file named <c>ref</c>, beside files named
    /// <c>match</c> and <c>fold</c>, and a script named <c>ref</c>, are files like any other, so the document reads back.
    /// </summary>
    [Fact]
    public void Files_named_ref_match_and_fold_read_back_as_files()
    {
        var hash = new string('c', 64);
        var document = IrSamples.Declared with
        {
            Source = IrSamples.Declared.Source with { Files = new Dictionary<string, string> { ["ref"] = hash }.ToEquatableMap(f => f.Key, f => f.Value) },
            Declarations = IrSamples.Declared.Declarations with
            {
                Columns =
                [
                    new IrColumnDeclaration(
                        "sales.orders.settings",
                        "ref",
                        null,
                        new Dictionary<string, string> { ["ref"] = hash, ["match"] = hash, ["fold"] = hash }.ToEquatableMap(f => f.Key, f => f.Value)),
                ],
            },
        };
        var json = IrJsonWriter.Write(document);

        Assert.Equal(document, IrJsonReader.Read(json));
        Assert.Equal(json, IrJsonWriter.Write(IrJsonReader.Read(json)));
    }

    [Fact]
    public void A_declaration_is_written_with_its_pointer_and_the_hash_of_every_file_it_read()
    {
        var json = JsonNode.Parse(IrJsonWriter.Write(IrSamples.Declared))!.AsObject();

        Assert.Equal(
            $$$"""[{"column":"sales.orders.settings","schema":"schemas/order-settings.schema.json","pointer":"/$defs/settings","files":{"schemas/common.schema.json":"{{{new string('b', 64)}}}","schemas/order-settings.schema.json":"{{{new string('a', 64)}}}"}}]""",
            json["declarations"]!["columns"]!.ToJsonString());
    }

    [Fact]
    public void Any_json_is_written_as_its_own_kind_narrowed_to_an_object_or_array_only_when_it_is()
    {
        var json = JsonNode.Parse(IrJsonWriter.Write(IrSamples.Declared))!.AsObject();

        Assert.Equal("""{"kind":"json-text","content":{"kind":"any-json"}}""", Field(json, "extras")["type"]!.ToJsonString());
        Assert.Equal("""{"kind":"any-json","objectOrArray":true}""", Field(json, "live")["type"]!.ToJsonString());
    }

    [Fact]
    public void A_claim_on_a_declared_column_the_document_does_not_declare_is_refused()
    {
        var e = RefusedDeclared(json => json["overrides"]!.AsArray().Single(o => (string?)o!["setting"] == "column-json")!["via"] = "sales.orders.notes");

        Assert.Equal("$.overrides[0].via", e.Path);
    }

    [Fact]
    public void A_column_declared_twice_is_refused()
    {
        var e = RefusedDeclared(json => json["declarations"]!["columns"]!.AsArray().Add(json["declarations"]!["columns"]![0]!.DeepClone()));

        Assert.Equal("$.declarations.columns[1].column", e.Path);
    }

    [Fact]
    public void A_declaration_without_the_hash_of_its_own_schema_file_is_refused()
    {
        var e = RefusedDeclared(json => json["declarations"]!["columns"]![0]!["files"]!.AsObject().Remove("schemas/order-settings.schema.json"));

        Assert.Equal("$.declarations.columns[0].files", e.Path);
    }

    [Fact]
    public void An_empty_object_of_declarations_is_refused()
    {
        var e = RefusedDeclared(json => json["declarations"] = new JsonObject());

        Assert.Equal("$.declarations is empty: a document that declares nothing leaves it out.", e.Message);
    }

    [Fact]
    public void An_empty_list_of_declarations_is_refused()
    {
        var e = RefusedDeclared(json => json["declarations"]!["columns"] = new JsonArray());

        Assert.Equal("$.declarations.columns", e.Path);
    }

    [Fact]
    public void A_key_left_out_whatever_its_value_is_read_in_a_document_of_one_database_that_declares_a_column()
    {
        var oneDatabase = IrSamples.Everything with
        {
            Types = IrSamples.Everything.Types.ToDictionary(t => t.Key, t => t.Key != "FindOrdersRow" ? t.Value : t.Value with
            {
                Fields = [new IrField("note", new IrAnyJson(), IrPresence.Optional, [])],
            }),
            Declarations = IrSamples.Everything.Declarations with
            {
                Columns = IrSamples.Declared.Declarations.Columns,
            },
        };
        Assert.Equal(oneDatabase, IrJsonReader.Read(IrJsonWriter.Write(oneDatabase)));
    }
}
