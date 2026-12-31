using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Haruspex.Diagnostics;
using Haruspex.Ir;

namespace Haruspex.Tests.Config;

/// <summary>
/// A service named with its OpenAPI document (<c>services[]</c>), read from the config file into the endpoints its operations
/// declare: the URL the service's followed by the path, the union of what the listed statuses hold, and unknown, saying why, where
/// the document doesn't say what every reply holds or says it in a way haruspex can't read exactly. What the inference does with
/// them is in the Inference tests' <c>RestEndpointTests</c>. Why:
/// docs/decisions/0156-a-rest-response-may-be-typed-from-the-service-s-openapi-document.md.
/// </summary>
public class OpenApiServiceTests
{
    /// <summary>An OpenAPI 3.0 document of a plan service: <c>GET /plans/{id}</c> answering 200 with a plan and default with an error.</summary>
    private const string Billing = """
        { "openapi": "3.0.3", "info": { "title": "Billing", "version": "1" },
          "servers": [{ "url": "https://elsewhere.example/v9" }],
          "paths": {
            "/plans/{id}": { "get": { "responses": {
              "200": { "description": "A plan", "content": { "application/json": { "schema": { "$ref": "#/components/schemas/Plan" } } } },
              "default": { "description": "An error", "content": { "application/problem+json": { "schema": { "$ref": "#/components/schemas/Error" } } } } } } } },
          "components": { "schemas": {
            "Plan": { "type": "object", "required": ["id", "name"], "properties": {
              "id": { "type": "integer", "format": "int32" }, "name": { "type": "string", "nullable": true } } },
            "Error": { "type": "object", "required": ["message"], "properties": { "message": { "type": "string" } } } } } }
        """;

    /// <summary><see cref="Billing"/> with a default described in words only: no content, so nothing said of its body.</summary>
    private static readonly string WordsOnlyDefault = Billing.Replace(
        "\"default\": { \"description\": \"An error\", \"content\": { \"application/problem+json\": { \"schema\": { \"$ref\": \"#/components/schemas/Error\" } } } }",
        "\"default\": { \"description\": \"Unexpected error\" }",
        StringComparison.Ordinal);

    private static Outcome<HaruspexConfig> Read(TempDirectory dir, string config) =>
        ConfigReader.Read(Encoding.UTF8.GetBytes(config), Path.Combine(dir.Path, "haruspex.json"), dir.Path);

    private static Outcome<HaruspexConfig> Service(TempDirectory dir, string document, string extra = "", string url = "https://billing.example/api")
    {
        dir.File("openapi/billing.json", document);
        return Read(dir, $$"""{ "services": [{ "url": "{{url}}", "openapi": "openapi/billing.json"{{extra}} }] }""");
    }

    /// <summary>The one operation a document of one operation declares, the config read without an error.</summary>
    private static EndpointDeclaration Operation(TempDirectory dir, string document, string extra = "")
    {
        var read = Service(dir, document, extra);
        Assert.DoesNotContain(read.Diagnostics, d => d.IsError);
        return Assert.Single(read.Expected().Endpoints);
    }

    /// <summary>A 3.0 or 3.1 document whose one operation, <c>GET /plans/{id}</c>, answers 200 and default with <paramref name="schema"/>.</summary>
    private static string Answering(string schema, string version = "3.0.3", string components = "{}") => $$"""
        { "openapi": "{{version}}", "info": { "title": "t", "version": "1" }, "paths": { "/plans/{id}": { "get": { "responses": {
          "200": { "description": "", "content": { "application/json": { "schema": {{schema}} } } },
          "default": { "description": "", "content": { "application/json": { "schema": {{schema}} } } } } } } }, "components": { "schemas": {{components}} } }
        """;

    private static IrObjectType Object(EndpointDeclaration declared) =>
        declared.Types[Assert.IsType<IrRef>(declared.Content).Name];

    private static IrField Key(EndpointDeclaration declared, string name) =>
        Assert.Single(Object(declared).Fields, f => f.Name == name);

    [Fact]
    public void An_operation_is_declared_at_the_service_s_url_and_its_path_never_at_the_document_s_servers()
    {
        using var dir = new TempDirectory();

        var declared = Operation(dir, Billing);

        Assert.Null(declared.Unknown);
        Assert.True(declared.Operation);
        Assert.Equal(("GET", "https://billing.example/api/plans/{id}"), (declared.Record.Method, declared.Record.Address));
        Assert.Equal(("openapi/billing.json", "/paths/~1plans~1{id}/get/responses"), (declared.Record.Schema, declared.Record.Pointer));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Billing))), Assert.Single(declared.Record.Files).Value);
    }

    [Fact]
    public void A_service_s_url_ending_in_a_slash_is_the_same_url()
    {
        using var dir = new TempDirectory();

        var read = Service(dir, Billing, url: "https://billing.example/api/");

        Assert.Equal("https://billing.example/api/plans/{id}", Assert.Single(read.Expected().Endpoints).Record.Address);
    }

    [Fact]
    public void The_response_is_the_union_of_what_every_listed_status_holds_as_json()
    {
        using var dir = new TempDirectory();

        var declared = Operation(dir, Billing);

        var union = Assert.IsType<IrUnion>(declared.Content);
        Assert.Equal(2, union.Variants.Count);
        var keys = union.Variants.Select(v => string.Join(",", declared.Types[Assert.IsType<IrRef>(v).Name].Fields.Select(f => f.Name))).Order(StringComparer.Ordinal);
        Assert.Equal(["id,name", "message"], keys);
    }

    [Fact]
    public void A_status_the_document_does_not_list_without_a_default_leaves_the_response_unknown()
    {
        // A gateway's 401 or 429, or a platform's 500, may carry any body: the document says nothing of it.
        using var dir = new TempDirectory();
        var document = Billing.Replace("\"default\"", "\"404\"", StringComparison.Ordinal);

        var declared = Operation(dir, document);

        Assert.Contains("lists responses for 200, 404 only and no default", declared.Unknown, StringComparison.Ordinal);
        Assert.Contains("\"unlisted\"", declared.Unknown, StringComparison.Ordinal);
    }

    [Fact]
    public void Unlisted_declares_what_a_status_the_document_does_not_list_holds()
    {
        using var dir = new TempDirectory();
        dir.File("schemas/gateway.json", """{ "type": "object", "required": ["statusCode"], "properties": { "statusCode": { "type": "integer" } } }""");
        var document = Billing.Replace("\"default\"", "\"404\"", StringComparison.Ordinal);

        var declared = Operation(dir, document, ", \"unlisted\": \"schemas/gateway.json\"");

        Assert.Null(declared.Unknown);
        Assert.Equal(3, Assert.IsType<IrUnion>(declared.Content).Variants.Count);
        Assert.Contains("schemas/gateway.json", declared.Record.Files.Keys);
    }

    private const string Draft4 = "http://json-schema.org/draft-04/schema#";
    private const string Draft7 = "http://json-schema.org/draft-07/schema#";
    private const string Draft201909 = "https://json-schema.org/draft/2019-09/schema";
    private const string Draft202012 = "https://json-schema.org/draft/2020-12/schema";

    /// <summary>The operation whose unlisted statuses the schema file <paramref name="schema"/> declares.</summary>
    private static EndpointDeclaration Unlisted(string schema, params (string Name, string Text)[] files)
    {
        using var dir = new TempDirectory();
        dir.File("schemas/gateway.json", schema);
        foreach (var (name, text) in files)
            dir.File($"schemas/{name}", text);
        return Operation(dir, Billing.Replace("\"default\"", "\"404\"", StringComparison.Ordinal), ", \"unlisted\": \"schemas/gateway.json\"");
    }

    /// <summary>The field of the object only the unlisted statuses give, named <c>code</c>.</summary>
    private static IrField Code(EndpointDeclaration declared) => declared.Types.Values.SelectMany(t => t.Fields).Single(f => f.Name == "code");

    [Theory]
    [InlineData(Draft4, IrPresence.Optional)]
    [InlineData(Draft7, IrPresence.Optional)]
    [InlineData(Draft201909, IrPresence.Always)]
    [InlineData(Draft202012, IrPresence.Always)]
    public void What_stands_beside_a_reference_in_unlisted_applies_from_2019_09_on(string draft, IrPresence presence)
    {
        var declared = Unlisted($$"""
            { "$schema": "{{draft}}", "$ref": "#/definitions/error", "required": ["code"],
              "definitions": { "error": { "type": "object", "properties": { "code": { "type": "string" } } } } }
            """);

        Assert.Null(declared.Unknown);
        Assert.Equal(presence, Code(declared).Presence);
    }

    [Theory]
    [InlineData(Draft4)]
    [InlineData(Draft7)]
    [InlineData(Draft202012)]
    public void Write_only_beside_a_reference_in_unlisted_counts_in_every_draft(string draft)
    {
        var declared = Unlisted($$"""
            { "$schema": "{{draft}}", "type": "object", "required": ["code"], "properties": { "code": { "$ref": "#/definitions/text", "writeOnly": true } },
              "definitions": { "text": { "type": "string" } } }
            """);

        Assert.Equal(IrPresence.Optional, Code(declared).Presence);
    }

    /// <summary>The keywords draft 7 has and later drafts don't may apply a schema that says a key is only written.</summary>
    [Theory]
    [InlineData("""{ "type": "object", "required": ["code"], "properties": { "code": { "type": "string" } }, "then": { "dependencies": { "code": SAYS } } }""", IrPresence.Optional)]
    [InlineData("""{ "type": "object", "required": ["code"], "properties": { "code": { "type": "string" } }, "then": { "dependencies": { "code": ["name"] } } }""", IrPresence.Always)]
    [InlineData("""{ "type": "object", "properties": { "in": { "type": "array", "items": INNER } }, "then": { "properties": { "in": { "items": [SAYS] } } } }""", IrPresence.Optional)]
    [InlineData("""{ "type": "object", "properties": { "in": { "type": "array", "items": INNER } }, "then": { "properties": { "in": { "items": [{}], "additionalItems": SAYS } } } }""", IrPresence.Optional)]
    public void A_schema_an_older_draft_s_keyword_applies_in_unlisted_may_say_a_key_is_only_written(string schema, IrPresence presence)
    {
        var declared = Unlisted(schema
            .Replace("INNER", """{ "type": "object", "required": ["code"], "properties": { "code": { "type": "string" } } }""", StringComparison.Ordinal)
            .Replace("SAYS", """{ "properties": { "code": { "writeOnly": true } } }""", StringComparison.Ordinal)
            .Replace("{ \"type\": \"object\"", $"{{ \"$schema\": \"{Draft7}\", \"type\": \"object\"", StringComparison.Ordinal));

        Assert.Null(declared.Unknown);
        Assert.Equal(presence, Code(declared).Presence);
    }

    /// <summary>A service's schema that names one its file holds by a URL stays unknown, and nothing is fetched to say so: no such host exists.</summary>
    [Fact]
    public void An_unlisted_schema_that_names_one_it_holds_by_a_url_is_unknown_and_nothing_is_fetched() =>
        Assert.Contains(
            "is the address of a schema in the same file too, and haruspex doesn't choose",
            Unlisted("""{ "$defs": { "x": { "$id": "https://plans.invalid/x.json", "type": "string" } }, "$ref": "https://plans.invalid/x.json" }""").Unknown,
            StringComparison.Ordinal);

    [Theory]
    [InlineData("""{ "$defs": { "x": { "$id": "g.json" } }, "$ref": "h.json" }""", "{ \"$ref\": \"g.json\" }", "gateway.json")]
    [InlineData("""{ "$id": "https://plans.example/gateway.json", "$ref": "h.json" }""", """{ "$defs": { "x": { "$id": "https://plans.example/g.json" } }, "$ref": "g.json" }""", "the same file")]
    public void An_unlisted_schema_that_reaches_a_file_named_by_the_address_of_one_on_the_way_is_unknown(string schema, string h, string where) =>
        Assert.Contains($"{where} too, and haruspex doesn't choose", Unlisted(schema, ("h.json", h), ("g.json", """{ "type": "string" }""")).Unknown, StringComparison.Ordinal);

    /// <summary>
    /// A reference haruspex doesn't follow may apply a schema that says a key is only written: here 2019-09's <c>$recursiveRef</c> applies the root to
    /// <c>code</c>, and the root says so, so that a reply leaves the key out.
    /// </summary>
    [Theory]
    [InlineData("\"patternProperties\": { \"^c\": { \"KEYWORD\": \"#\" } }")]
    [InlineData("\"if\": true, \"then\": { \"properties\": { \"code\": { \"KEYWORD\": \"#\" } } }")]
    [InlineData("\"allOf\": [{ \"if\": { \"properties\": { \"code\": { \"KEYWORD\": \"#\" } } } }]")]
    public void A_reference_not_followed_in_unlisted_that_may_say_a_key_is_only_written_leaves_it_unknown(string applies)
    {
        string Schema(string keyword) => $$"""
            { "$schema": "{{Draft201909}}", "writeOnly": true, "anyOf": [{ "type": "string" }, { "type": "object", "required": ["in"], "properties": {
                "in": { "type": "object", "required": ["code"], "properties": { "code": { "type": "string" } }, {{applies.Replace("KEYWORD", keyword, StringComparison.Ordinal)}} } } }] }
            """;

        Assert.Contains("\"$recursiveRef\"", Unlisted(Schema("$recursiveRef")).Unknown, StringComparison.Ordinal);
        Assert.Contains("\"$dynamicRef\"", Unlisted(Schema("$dynamicRef")).Unknown, StringComparison.Ordinal);
        if (!applies.StartsWith("\"allOf\"", StringComparison.Ordinal))
            Assert.Equal(IrPresence.Optional, Code(Unlisted(Schema("$ref"))).Presence);
    }

    [Theory]
    [InlineData("""{ "$schema": "http://json-schema.org/draft-04/schema#", "type": "object", "properties": { "code": { "const": "x" } } }""", "\"const\" at schemas/gateway.json#/properties/code is no keyword of draft 4")]
    [InlineData("""{ "$schema": "http://json-schema.org/draft-04/schema#", "type": "object", "properties": { "code": true } }""", "schemas/gateway.json#/properties/code is true, which draft 4 has")]
    [InlineData("""{ "$schema": "https://vocabulary.example/error", "type": "object" }""", "names https://vocabulary.example/error, a dialect")]
    [InlineData("""{ "$schema": "http://json-schema.org/draft-03/schema#", "type": "object" }""", "names http://json-schema.org/draft-03/schema#, a dialect")]
    [InlineData("""{ "type": "object", "properties": { "code": { "$schema": 7, "type": "string" } } }""", "\"$schema\" at schemas/gateway.json#/properties/code names 7, a dialect")]
    [InlineData("""{ "$ref": "error.json" }""", "\"const\" at schemas/error.json#/properties/code is no keyword of draft 4")]
    [InlineData("""{ "$ref": "error.json#/properties/plain%20code" }""", "\"const\" at schemas/error.json#/properties/plain code is no keyword of draft 4")]
    public void Unlisted_in_a_draft_that_does_not_have_its_keyword_or_in_a_dialect_not_read_is_unknown(string schema, string why)
    {
        var declared = Unlisted(schema, ("error.json", $$"""{ "$schema": "{{Draft4}}", "type": "object", "properties": { "code": { "const": "x" }, "plain code": { "const": "y" } } }"""));

        Assert.Contains(why, declared.Unknown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "$schema": "http://json-schema.org/draft-06/schema#", "type": "object", "properties": { "code": { "const": "x" } } }""")]
    [InlineData("""{ "$schema": "http://json-schema.org/draft-04/schema#", "type": "object", "properties": { "code": { "$schema": "http://json-schema.org/draft-07/schema#", "const": "x" } } }""")]
    [InlineData("""{ "type": "object", "properties": { "$schema": { "type": "string" }, "x": { "const": "x" }, "code": { "$ref": "#/properties/x" } } }""")]
    [InlineData("""{ "$defs": { "unused": { "$schema": "https://vocabulary.example/error" } }, "type": "object", "properties": { "code": { "const": "x" } } }""")]
    [InlineData("""{ "$ref": "error.json" }""")]
    public void Unlisted_is_read_by_the_nearest_schema_that_names_a_draft(string schema)
    {
        var declared = Unlisted(schema, ("error.json", """{ "type": "object", "properties": { "code": { "const": "x" } } }"""));

        Assert.Null(declared.Unknown);
        Assert.NotNull(Assert.IsType<IrScalar>(Code(declared).Type).Facets?.Values);
    }

    [Theory]
    [InlineData("""{ "$defs": { "x": { "$id": "error.json", "type": "object" } }, "$ref": "error.json" }""", "the address of a schema in the same file too")]
    [InlineData("""{ "$id": "https://plans.example/gateway.json", "$defs": { "x": { "$id": "https://plans.example/error.json" } }, "$ref": "error.json" }""", "the address of a schema in the same file too")]
    [InlineData("""{ "$schema": "http://json-schema.org/draft-04/schema#", "definitions": { "x": { "id": "error.json" } }, "$ref": "error.json" }""", "the address of a schema in the same file too")]
    [InlineData("""{ "$schema": "http://json-schema.org/draft-04/schema#", "definitions": { "s": { "type": "string" }, "in": { "id": "in.json", "definitions": { "s": { "type": "number" }, "w": { "$ref": "#/definitions/s" } } } }, "$ref": "#/definitions/in/definitions/w" }""", "\"id\"")]
    [InlineData("""{ "$schema": "http://json-schema.org/draft-04/schema#", "type": "object", "properties": { "code": { "id": "in.json", "type": "string" } } }""", "\"id\"")]
    public void Unlisted_that_a_schema_s_own_address_makes_unsure_is_unknown(string schema, string why)
    {
        var declared = Unlisted(schema, ("error.json", """{ "type": "object", "properties": { "code": { "type": "string" } } }"""));

        Assert.Contains(why, declared.Unknown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "$schema": "http://json-schema.org/draft-04/schema#", "id": "https://plans.example/gateway.json", "type": "object", "properties": { "code": { "type": "string" } } }""")]
    [InlineData("""{ "$schema": "http://json-schema.org/draft-04/schema#", "definitions": { "s": { "type": "string" } }, "type": "object", "properties": { "code": { "id": "in.json", "$ref": "#/definitions/s" } } }""")]
    [InlineData("""{ "$schema": "http://json-schema.org/draft-04/schema#", "definitions": { "s": { "type": "string" } }, "type": "object", "properties": { "code": { "$id": "in.json", "type": "string" } } }""")]
    [InlineData("""{ "$id": "https://plans.example/gateway.json", "$ref": "error.json" }""")]
    public void Unlisted_whose_addresses_leave_no_doubt_is_read(string schema)
    {
        var declared = Unlisted(schema, ("error.json", """{ "type": "object", "properties": { "code": { "type": "string" } } }"""));

        Assert.Null(declared.Unknown);
        Assert.Equal(IrScalarKind.String, Assert.IsType<IrScalar>(Code(declared).Type).Kind);
    }

    [Theory]
    [InlineData("3.1.0", true)]
    [InlineData("3.0.3", false)]
    public void A_file_named_by_the_address_of_a_schema_the_document_holds_is_not_read_in_3_1(string version, bool unknown)
    {
        using var dir = new TempDirectory();
        dir.File("openapi/plan.json", """{ "type": "object" }""");

        var declared = Operation(dir, Answering("""{ "$ref": "plan.json" }""", version, """{ "Held": { "$id": "plan.json", "type": "string" } }"""));

        Assert.Equal(unknown, declared.Unknown?.Contains("the address of a schema in the same file too", StringComparison.Ordinal) ?? false);
    }

    [Theory]
    [InlineData("204")]
    [InlineData("205")]
    [InlineData("304")]
    [InlineData("102")]
    public void A_status_http_gives_no_body_needs_no_content(string status)
    {
        using var dir = new TempDirectory();
        var document = Billing.Replace("\"default\": {", $"\"{status}\": {{ \"description\": \"\" }}, \"default\": {{", StringComparison.Ordinal);

        Assert.Equal(2, Assert.IsType<IrUnion>(Operation(dir, document).Content).Variants.Count);
    }

    [Theory]
    [InlineData("201")]
    [InlineData("404")]
    [InlineData("5XX")]
    public void A_listed_status_without_content_says_nothing_of_its_body_and_is_unknown(string status)
    {
        // A missing content is not a promise of no body: only HTTP's 1xx, 204, 205 and 304 have none.
        using var dir = new TempDirectory();
        var document = Billing.Replace("\"default\": {", $"\"{status}\": {{ \"description\": \"\" }}, \"default\": {{", StringComparison.Ordinal);

        Assert.Contains($"gives no content for {status}", Operation(dir, document).Unknown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_default_without_content_says_nothing_of_any_other_status_s_body()
    {
        // "Unexpected error", described in words only: the body of a reply of any status not listed is not said.
        using var dir = new TempDirectory();

        Assert.Contains("gives no content for default", Operation(dir, WordsOnlyDefault).Unknown, StringComparison.Ordinal);
    }

    [Fact]
    public void Unlisted_speaks_for_a_status_listed_without_content()
    {
        using var dir = new TempDirectory();
        dir.File("schemas/gateway.json", """{ "type": "object", "required": ["statusCode"], "properties": { "statusCode": { "type": "integer" } } }""");

        var declared = Operation(dir, WordsOnlyDefault, ", \"unlisted\": \"schemas/gateway.json\"");

        Assert.Null(declared.Unknown);
        Assert.Equal(2, Assert.IsType<IrUnion>(declared.Content).Variants.Count);
    }

    [Theory]
    [InlineData("text/json")]
    [InlineData("application/xml")]
    [InlineData("text/plain")]
    public void Every_media_type_s_schema_joins_the_union(string media)
    {
        // The server parses a JSON object or array whatever the reply's Content-Type, so a schema under any media type may be the
        // body's; the inference keeps only what may be an object or an array.
        using var dir = new TempDirectory();
        var document = Billing.Replace("\"default\": {", $$$"""
            "404": { "description": "", "content": { "{{{media}}}": { "schema": { "type": "object", "required": ["gone"], "properties": { "gone": { "type": "boolean" } } } } } }, "default": {
            """, StringComparison.Ordinal);

        Assert.Equal(3, Assert.IsType<IrUnion>(Operation(dir, document).Content).Variants.Count);
    }

    [Fact]
    public void A_media_type_without_a_schema_may_hold_any_json()
    {
        using var dir = new TempDirectory();
        var document = Billing.Replace("\"default\": {", "\"404\": { \"description\": \"\", \"content\": { \"text/html\": {} } }, \"default\": {", StringComparison.Ordinal);

        Assert.IsType<IrAnyJson>(Operation(dir, document).Content);
    }

    [Fact]
    public void A_key_one_branch_of_all_of_says_is_only_written_may_be_left_out_whichever_requires_it()
    {
        using var dir = new TempDirectory();

        var declared = Operation(dir, Answering("""{ "allOf": [{ "type": "object", "properties": { "secret": { "type": "string", "writeOnly": true }, "name": { "type": "string" } } }, { "required": ["secret", "name"] }] }"""));

        Assert.Equal(IrPresence.Optional, Key(declared, "secret").Presence);
        Assert.Equal(IrPresence.Always, Key(declared, "name").Presence);
    }

    private const string Name = """{ "type": "object", "required": ["name"], "properties": { "name": { "type": "string" } } }""";

    [Theory]
    [InlineData("3.1.0", "\"https://json-schema.org/draft/2020-12/schema\"", true)]
    [InlineData("3.1.0", "\"https://spec.openapis.org/oas/3.1/dialect/base\"", true)]
    [InlineData("3.1.0", "\"https://json-schema.org/draft/2020-12/schema#\"", true)]
    [InlineData("3.1.0", "\"http://json-schema.org/draft-07/schema#\"", false)]
    [InlineData("3.1.0", "1", false)]
    [InlineData("3.0.3", "\"http://json-schema.org/draft-07/schema#\"", true)]
    public void A_3_1_document_s_schemas_are_read_only_in_a_dialect_haruspex_knows(string version, string dialect, bool read)
    {
        // 3.0 has no jsonSchemaDialect: its schemas are its own.
        using var dir = new TempDirectory();

        var unknown = Operation(dir, Answering(Name, version).Replace("\"info\"", $"\"jsonSchemaDialect\": {dialect}, \"info\"", StringComparison.Ordinal)).Unknown;

        if (read)
            Assert.Null(unknown);
        else
            Assert.Contains("\"jsonSchemaDialect\" at openapi/billing.json names a dialect haruspex doesn't read: it reads https://json-schema.org/draft/2020-12/schema and https://spec.openapis.org/oas/3.1/dialect/base", unknown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "$schema": "https://json-schema.org/draft/2020-12/schema", "type": "object" }""", "{}", null)]
    [InlineData("""{ "$schema": "http://json-schema.org/draft-07/schema#", "type": "object" }""", "{}", "\"$schema\"")]
    [InlineData("""{ "$ref": "#/components/schemas/Old" }""", """{ "Old": { "$schema": "http://json-schema.org/draft-07/schema#", "type": "object" } }""", "\"$schema\"")]
    [InlineData("""{ "$ref": "#/components/schemas/Old/$defs/In" }""", """{ "Old": { "$schema": "http://json-schema.org/draft-07/schema#", "$defs": { "In": { "type": "object" } } } }""", "\"$schema\"")]
    [InlineData("""{ "$ref": "#/components/schemas/Old%2F$defs%2FIn" }""", """{ "Old": { "$schema": "http://json-schema.org/draft-07/schema#", "$defs": { "In": { "type": "object" } } } }""", "\"$schema\"")]
    [InlineData("""{ "type": "object", "then": { "$schema": "http://json-schema.org/draft-07/schema#" } }""", "{}", "\"$schema\"")]
    [InlineData("""{ "$ref": "#/components/schemas/Own/$defs/In" }""", """{ "Own": { "$id": "https://billing.example/own", "$defs": { "In": { "$ref": "#/$defs/Other" }, "Other": { "type": "object" } } }, "Other": { "type": "array" } }""", "\"$id\"")]
    [InlineData("""{ "type": "object", "then": { "$id": "https://billing.example/own", "$ref": "#/components/schemas/Other" } }""", """{ "Other": { "type": "object" } }""", "\"$id\"")]
    [InlineData("""{ "$ref": "#/components/schemas/Map/properties/$schema" }""", """{ "Map": { "properties": { "$schema": { "type": "object" }, "$id": { "type": "string" } } } }""", null)]
    public void A_schema_in_a_dialect_or_with_an_address_of_its_own_is_unknown_and_so_is_what_is_inside_it(string schema, string components, string? why)
    {
        using var dir = new TempDirectory();

        var unknown = Operation(dir, Answering(schema, "3.1.0", components)).Unknown;

        if (why is null)
            Assert.Null(unknown);
        else
            Assert.Contains(why, unknown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "$schema": "http://json-schema.org/draft-07/schema#", "Plan": PLAN }""", false)]
    [InlineData("""{ "$schema": "https://json-schema.org/draft/2020-12/schema", "Plan": PLAN }""", true)]
    [InlineData("""{ "Plan": PLAN }""", true)]
    [InlineData("""{ "openapi": "3.1.0", "jsonSchemaDialect": "http://json-schema.org/draft-07/schema#", "Plan": PLAN }""", false)]
    [InlineData("""{ "openapi": "3.1.0", "$schema": "https://spec.openapis.org/oas/3.1/schema/2022-10-07", "Plan": PLAN }""", true)]
    public void Another_document_s_schemas_are_read_only_in_a_dialect_haruspex_knows(string shared, bool read)
    {
        // An OpenAPI document's own $schema is an editor's, naming the schema of the document and not its schemas' dialect.
        using var dir = new TempDirectory();
        dir.File("openapi/shared.json", shared.Replace("PLAN", Name, StringComparison.Ordinal));

        var unknown = Operation(dir, Answering("""{ "$ref": "shared.json#/Plan" }""", "3.1.0")).Unknown;

        Assert.Equal(read, unknown is null);
        if (!read)
            Assert.Contains("at openapi/shared.json names a dialect haruspex doesn't read", unknown, StringComparison.Ordinal);
    }

    [Fact]
    public void An_id_inside_a_document_is_unknown_since_it_changes_how_references_resolve()
    {
        using var dir = new TempDirectory();

        var declared = Operation(dir, Answering(
            """{ "$ref": "#/components/schemas/Plan" }""",
            version: "3.1.0",
            components: """{ "Plan": { "$id": "https://billing.example/plan", "type": "object", "properties": { "name": { "$ref": "#/$defs/name" } }, "$defs": { "name": { "type": "string" } } } }"""));

        Assert.Contains("\"$id\"", declared.Unknown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_path_item_or_response_in_another_file_is_recorded_with_its_hash()
    {
        using var dir = new TempDirectory();
        dir.File("openapi/paths.json", """{ "plan": { "get": { "responses": { "200": { "$ref": "responses.json#/plan" }, "default": { "$ref": "responses.json#/plan" } } } } }""");
        dir.File("openapi/responses.json", """{ "plan": { "description": "", "content": { "application/json": { "schema": { "type": "object" } } } } }""");

        var declared = Operation(dir, """{ "openapi": "3.1.0", "info": { "title": "t", "version": "1" }, "paths": { "/plans/{id}": { "$ref": "paths.json#/plan" } } }""");

        Assert.Null(declared.Unknown);
        Assert.Equal(["openapi/billing.json", "openapi/paths.json", "openapi/responses.json"], declared.Record.Files.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_reference_to_http_from_a_document_not_on_this_machine_is_unknown()
    {
        // http is fetched only where the config file names it: a document can't send haruspex to a port of this machine.
        using var dir = new TempDirectory();
        using var server = new LocalServer(_ => (200, """{ "Plan": { "type": "object" } }"""));

        var declared = Operation(dir, Answering($$"""{ "$ref": "{{server.Url}}shared.json#/Plan" }"""));

        Assert.Contains("over http, which haruspex fetches only where the config file names it", declared.Unknown, StringComparison.Ordinal);
        Assert.Empty(server.Paths);
    }

    [Fact]
    public void Nullable_in_openapi_3_0_allows_null()
    {
        using var dir = new TempDirectory();

        var declared = Operation(dir, Answering("""{ "type": "object", "required": ["name"], "properties": { "name": { "type": "string", "nullable": true }, "id": { "type": "string" } } }"""));

        Assert.True(Key(declared, "name").Nullable);
        Assert.False(Key(declared, "id").Nullable);
    }

    [Fact]
    public void Nullable_beside_a_reference_allows_null_which_is_wider_than_3_0_says()
    {
        using var dir = new TempDirectory();

        var declared = Operation(dir, Answering(
            """{ "type": "object", "required": ["tier"], "properties": { "tier": { "$ref": "#/components/schemas/Tier", "nullable": true } } }""",
            components: """{ "Tier": { "type": "string", "enum": ["basic", "plus"] } }"""));

        Assert.True(Key(declared, "tier").Nullable);
    }

    [Fact]
    public void Nullable_in_openapi_3_1_is_no_keyword_and_leaves_the_response_unknown()
    {
        // 3.1 writes null in type; a nullable left in may mean null is sent, so it is never ignored.
        using var dir = new TempDirectory();

        var declared = Operation(dir, Answering("""{ "type": "string", "nullable": true }""", version: "3.1.0"));

        Assert.Contains("\"nullable\"", declared.Unknown, StringComparison.Ordinal);
    }

    [Fact]
    public void Type_with_null_in_openapi_3_1_allows_null()
    {
        using var dir = new TempDirectory();

        var declared = Operation(dir, Answering("""{ "type": "object", "required": ["name"], "properties": { "name": { "type": ["string", "null"] } } }""", version: "3.1.0"));

        Assert.True(Key(declared, "name").Nullable);
    }

    [Theory]
    [InlineData("""{ "type": "string", "allowsNull": true }""", "\"allowsNull\"")]
    [InlineData("""{ "type": "string", "x-nullable": true, "isNullable": true }""", "\"isNullable\"")]
    [InlineData("""{ "type": ["string", "null"] }""", "one type's name")]
    [InlineData("""{ "type": "array", "items": [{ "type": "string" }] }""", "list of schemas")]
    [InlineData("""{ "type": "string", "const": "a" }""", "\"const\"")]
    public void A_keyword_haruspex_does_not_read_that_may_allow_a_value_leaves_the_response_unknown(string schema, string why)
    {
        using var dir = new TempDirectory();

        var declared = Operation(dir, Answering(schema));

        Assert.Contains(why, declared.Unknown, StringComparison.Ordinal);
    }

    [Fact]
    public void An_assertion_that_only_refuses_values_is_not_checked_and_warned_of_once_for_the_document()
    {
        // Wider than the document, never narrower: the generated type accepts every value it allows.
        using var dir = new TempDirectory();
        var read = Service(dir, Answering("""{ "type": "object", "required": ["a", "b"], "properties": { "a": { "type": "integer", "minimum": 1 }, "b": { "type": "integer", "minimum": 0 } } }"""));

        var declared = Assert.Single(read.Expected().Endpoints);
        Assert.Null(declared.Unknown);
        var warning = Assert.Single(read.Diagnostics);
        Assert.Equal("HAR3151", warning.Code.ToString());
        Assert.Contains("\"minimum\"", warning.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "type": "object", "discriminator": { "propertyName": "kind" }, "example": {}, "x-internal": 1, "readOnly": true, "properties": {} }""")]
    [InlineData("""{ "type": "object", "externalDocs": { "url": "https://docs.example" }, "xml": { "name": "plan" }, "deprecated": true, "properties": {} }""")]
    public void Annotations_change_nothing(string schema)
    {
        using var dir = new TempDirectory();

        Assert.Null(Operation(dir, Answering(schema)).Unknown);
    }

    [Fact]
    public void A_key_only_written_may_be_left_out_of_a_reply()
    {
        using var dir = new TempDirectory();

        var declared = Operation(dir, Answering("""{ "type": "object", "required": ["password", "name"], "properties": { "password": { "type": "string", "writeOnly": true }, "name": { "type": "string" } } }"""));

        Assert.Equal(IrPresence.Optional, Key(declared, "password").Presence);
        Assert.Equal(IrPresence.Always, Key(declared, "name").Presence);
    }

    [Theory]
    [InlineData("""{ "type": "object", "required": ["secret", "name"], "properties": { "secret": { "$ref": "#/components/schemas/Two" }, "name": { "type": "string" } } }""", """{ "W": { "type": "string", "writeOnly": true }, "Two": { "$ref": "#/components/schemas/W" }, "Says": { "properties": { "secret": { "writeOnly": true } } } }""")]
    [InlineData("""{ "type": "object", "required": ["secret", "name"], "properties": { "secret": { "allOf": [{ "type": "string" }, { "writeOnly": true }] }, "name": { "type": "string" } } }""", """{}""")]
    [InlineData("""{ "type": "object", "required": ["secret", "name"], "properties": { "secret": { "allOf": [{ "$ref": "#/components/schemas/W" }] }, "name": { "type": "string" } } }""", """{ "W": { "type": "string", "writeOnly": true }, "Two": { "$ref": "#/components/schemas/W" }, "Says": { "properties": { "secret": { "writeOnly": true } } } }""")]
    [InlineData("""{ "type": "object", "required": ["secret", "name"], "properties": { "secret": { "anyOf": [{ "type": "string", "writeOnly": true }, { "type": "integer" }] }, "name": { "type": "string" } } }""", """{}""")]
    [InlineData("""{ "type": "object", "required": ["secret", "name"], "properties": { "secret": { "oneOf": [{ "type": "string" }, { "type": "integer", "writeOnly": true }] }, "name": { "type": "string" } } }""", """{}""")]
    [InlineData("""{ "type": "object", "required": ["secret", "name"], "properties": { "secret": { "type": "string", "if": { "minLength": 1 }, "then": { "writeOnly": true } }, "name": { "type": "string" } } }""", """{}""")]
    [InlineData("""{ "type": "object", "required": ["secret", "name"], "properties": { "secret": { "type": "string", "else": { "writeOnly": true } }, "name": { "type": "string" } } }""", """{}""")]
    [InlineData("""{ "type": "object", "required": ["secret", "name"], "properties": { "secret": { "type": "string", "if": { "writeOnly": true } }, "name": { "type": "string" } } }""", """{}""")]
    [InlineData("""{ "type": "object", "required": ["secret", "name"], "properties": { "secret": { "type": "string" }, "name": { "type": "string" } }, "patternProperties": { "^s": { "writeOnly": true } } }""", """{}""")]
    [InlineData("""{ "type": "object", "required": ["secret", "name"], "properties": { "secret": { "type": "string" }, "name": { "type": "string" } }, "then": { "properties": { "secret": { "writeOnly": true } } } }""", """{}""")]
    [InlineData("""{ "type": "object", "required": ["secret", "name"], "properties": { "secret": { "type": "string" }, "name": { "type": "string" } }, "else": { "properties": { "secret": { "writeOnly": true } } } }""", """{}""")]
    [InlineData("""{ "type": "object", "required": ["secret", "name"], "properties": { "secret": { "type": "string" }, "name": { "type": "string" } }, "if": { "properties": { "secret": { "writeOnly": true } } } }""", """{}""")]
    [InlineData("""{ "type": "object", "required": ["secret", "name"], "properties": { "secret": { "type": "string" }, "name": { "type": "string" } }, "dependentSchemas": { "name": { "properties": { "secret": { "writeOnly": true } } } } }""", """{}""")]
    [InlineData("""{ "type": "object", "required": ["secret", "name"], "properties": { "secret": { "type": "string" }, "name": { "type": "string" } }, "then": { "$ref": "#/components/schemas/Says" } }""", """{ "W": { "type": "string", "writeOnly": true }, "Two": { "$ref": "#/components/schemas/W" }, "Says": { "properties": { "secret": { "writeOnly": true } } } }""")]
    [InlineData("""{ "type": "object", "required": ["secret", "name"], "properties": { "secret": { "type": "string" }, "name": { "type": "string" } }, "dependentSchemas": { "name": { "allOf": [{ "properties": { "secret": { "writeOnly": true } } }] } } }""", """{}""")]
    [InlineData("""{ "$ref": "#/components/schemas/Plan", "properties": { "secret": { "type": "string", "writeOnly": true } } }""", """{ "Plan": { "type": "object", "required": ["secret", "name"], "properties": { "secret": { "type": "string" }, "name": { "type": "string" } } } }""")]
    [InlineData("""{ "properties": { "secret": { "writeOnly": true } }, "anyOf": [{ "type": "object", "required": ["secret", "name"], "properties": { "secret": { "type": "string" }, "name": { "type": "string" } } }] }""", """{}""")]
    [InlineData("""{ "patternProperties": { "x": { "writeOnly": true } }, "oneOf": [{ "type": "object", "required": ["secret", "name"], "properties": { "secret": { "type": "string" }, "name": { "type": "string" } } }] }""", """{}""")]
    [InlineData("""{ "additionalProperties": { "writeOnly": true }, "anyOf": [{ "type": "object", "required": ["secret", "name"], "properties": { "secret": { "type": "string" }, "name": { "type": "string" } } }] }""", """{}""")]
    [InlineData("""{ "unevaluatedProperties": { "writeOnly": true }, "anyOf": [{ "type": "object", "required": ["secret", "name"], "properties": { "secret": { "type": "string" }, "name": { "type": "string" } } }] }""", """{}""")]
    public void A_key_any_schema_that_applies_to_it_says_is_only_written_may_be_left_out(string schema, string components)
    {
        using var dir = new TempDirectory();

        var declared = Operation(dir, Answering(schema, "3.1.0", components));

        Assert.Null(declared.Unknown);
        Assert.Equal(IrPresence.Optional, Key(declared, "secret").Presence);
    }

    [Theory]
    [InlineData("""{ "type": "object", "required": ["name"], "properties": { "name": { "type": "string", "not": { "writeOnly": true } } } }""")]
    [InlineData("""{ "type": "object", "required": ["name"], "properties": { "name": { "type": "string" } }, "not": { "properties": { "name": { "writeOnly": true } } } }""")]
    [InlineData("""{ "type": "object", "required": ["name"], "properties": { "name": { "type": "string" } }, "additionalProperties": { "writeOnly": true } }""")]
    [InlineData("""{ "type": "object", "required": ["name"], "properties": { "name": { "type": "string" }, "secret": { "writeOnly": true } } }""")]
    [InlineData("""{ "type": "object", "required": ["name"], "properties": { "name": { "type": "string", "writeOnly": false } }, "then": { "properties": { "secret": { "writeOnly": true } } } }""")]
    public void A_key_no_schema_that_applies_to_it_says_is_only_written_is_always_there(string schema)
    {
        using var dir = new TempDirectory();

        Assert.Equal(IrPresence.Always, Key(Operation(dir, Answering(schema, "3.1.0")), "name").Presence);
    }

    [Fact]
    public void One_branch_of_a_union_says_nothing_of_a_key_of_another()
    {
        using var dir = new TempDirectory();

        var declared = Operation(dir, Answering("""
            { "oneOf": [
              { "type": "object", "required": ["name", "a"], "properties": { "name": { "type": "string" }, "a": { "type": "string" } } },
              { "type": "object", "required": ["name", "b"], "properties": { "name": { "type": "string", "writeOnly": true }, "b": { "type": "string" } } }] }
            """, "3.1.0"));

        var presences = Assert.IsType<IrUnion>(declared.Content).Variants.Select(v => declared.Types[Assert.IsType<IrRef>(v).Name].Fields.Single(f => f.Name == "name").Presence);
        Assert.Equal([IrPresence.Always, IrPresence.Optional], presences);
    }

    [Theory]
    [InlineData("""{ "type": "object", "required": ["in"], "properties": { "in": INNER }, "then": { "properties": { "in": SAYS } } }""")]
    [InlineData("""{ "type": "object", "required": ["in"], "properties": { "in": { "type": "array", "items": INNER } }, "then": { "properties": { "in": { "items": SAYS } } } }""")]
    [InlineData("""{ "type": "object", "required": ["in"], "properties": { "in": { "type": "array", "items": INNER } }, "then": { "properties": { "in": { "prefixItems": [SAYS] } } } }""")]
    [InlineData("""{ "type": "object", "required": ["in"], "properties": { "in": { "type": "object", "additionalProperties": INNER } }, "then": { "properties": { "in": { "properties": { "k": SAYS } } } } }""")]
    [InlineData("""{ "type": "object", "required": ["in"], "properties": { "in": { "$ref": "#/components/schemas/Inner" } }, "patternProperties": { "": SAYS } }""")]
    public void A_schema_that_applies_to_a_value_inside_speaks_for_its_keys_too(string schema)
    {
        const string Inner = """{ "type": "object", "required": ["secret"], "properties": { "secret": { "type": "string" } } }""";
        const string Says = """{ "properties": { "secret": { "writeOnly": true } } }""";
        using var dir = new TempDirectory();

        var declared = Operation(dir, Answering(schema.Replace("INNER", Inner, StringComparison.Ordinal).Replace("SAYS", Says, StringComparison.Ordinal), "3.1.0", $$"""{ "Inner": {{Inner}} }"""));

        Assert.Null(declared.Unknown);
        Assert.Equal(IrPresence.Optional, Assert.Single(declared.Types.Values.SelectMany(t => t.Fields), f => f.Name == "secret").Presence);
    }

    [Theory]
    [InlineData("""{ "$ref": "#/components/schemas/Gone" }""", "names nothing")]
    [InlineData("""{ "$ref": 1 }""", "names a schema haruspex can't find")]
    [InlineData("""{ "$dynamicRef": "#plan" }""", "names a schema haruspex can't find")]
    public void A_schema_under_a_condition_that_can_t_be_found_leaves_the_response_unknown(string then, string why)
    {
        using var dir = new TempDirectory();

        var declared = Operation(dir, Answering($$"""{ "type": "object", "required": ["name"], "properties": { "name": { "type": "string" } }, "then": {{then}} }""", "3.1.0"));

        Assert.Contains(why, declared.Unknown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_schema_under_a_condition_may_refer_to_itself()
    {
        using var dir = new TempDirectory();

        var declared = Operation(dir, Answering("""{ "$ref": "#/components/schemas/Plan" }""", "3.1.0",
            """{ "Plan": { "type": "object", "required": ["name"], "properties": { "name": { "type": "string" } }, "then": { "$ref": "#/components/schemas/Plan" } } }"""));

        Assert.Equal(IrPresence.Always, Key(declared, "name").Presence);
    }

    [Fact]
    public void All_of_objects_is_one_object_of_their_keys()
    {
        using var dir = new TempDirectory();

        var declared = Operation(dir, Answering(
            """{ "allOf": [{ "$ref": "#/components/schemas/Base" }, { "type": "object", "required": ["name"], "properties": { "name": { "type": "string" } } }] }""",
            components: """{ "Base": { "type": "object", "required": ["id"], "properties": { "id": { "type": "integer" } } } }"""));

        Assert.Equal(["id", "name"], Object(declared).Fields.Select(f => f.Name));
        Assert.All(Object(declared).Fields, f => Assert.Equal(IrPresence.Always, f.Presence));
    }

    [Theory]
    [InlineData("""{ "allOf": [{ "type": "object", "properties": { "id": { "type": "integer" } } }, { "type": "object", "properties": { "id": { "type": "string" } } }] }""", "two schemas")]
    [InlineData("""{ "allOf": [{ "type": "object", "properties": {} }, { "type": "object", "additionalProperties": false }] }""", "additionalProperties")]
    [InlineData("""{ "allOf": [{ "type": "object", "properties": {} }, { "anyOf": [{ "type": "object" }, { "type": "array" }] }] }""", "anyOf")]
    public void All_of_that_can_t_be_merged_exactly_leaves_the_response_unknown(string schema, string why)
    {
        using var dir = new TempDirectory();

        Assert.Contains(why, Operation(dir, Answering(schema)).Unknown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_recursive_schema_leaves_the_response_unknown_rather_than_failing_the_config()
    {
        using var dir = new TempDirectory();

        var declared = Operation(dir, Answering(
            """{ "$ref": "#/components/schemas/Node" }""",
            components: """{ "Node": { "type": "object", "properties": { "next": { "$ref": "#/components/schemas/Node" } } } }"""));

        Assert.Contains("refers to itself", declared.Unknown, StringComparison.Ordinal);
    }

    [Fact]
    public void A_reference_to_another_file_is_followed_in_its_version_and_its_hash_recorded()
    {
        // A file that declares no version is read in the version of the document that refers to it: here 3.0, whose nullable it uses.
        using var dir = new TempDirectory();
        const string Shared = """{ "Plan": { "type": "object", "required": ["name"], "properties": { "name": { "type": "string", "nullable": true } } } }""";
        dir.File("openapi/shared.json", Shared);

        var declared = Operation(dir, Answering("""{ "$ref": "shared.json#/Plan" }"""));

        Assert.True(Key(declared, "name").Nullable);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Shared))), declared.Record.Files["openapi/shared.json"]);
    }

    [Theory]
    [InlineData("//server/share/shared.json")]
    [InlineData(@"\\\\server\\share\\shared.json")]
    [InlineData("%2F%2F10.0.0.1/share/shared.json")]
    [InlineData(@"\\??\\UNC\\server\\share\\shared.json")]
    public void A_reference_to_a_share_is_unknown_and_never_looked_for(string location)
    {
        // Looking for a file on a share contacts its server on Windows, and whoever wrote the document wrote the reference.
        using var dir = new TempDirectory();

        var declared = Operation(dir, Answering($$"""{ "$ref": "{{location}}#/Plan" }"""));

        Assert.Contains("names a share or a device", declared.Unknown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("servers")]
    public void An_operation_or_path_that_names_servers_of_its_own_is_unknown(string keyword)
    {
        using var dir = new TempDirectory();
        var onPath = Billing.Replace("\"/plans/{id}\": { \"get\"", $"\"/plans/{{id}}\": {{ \"{keyword}\": [{{ \"url\": \"https://other.example\" }}], \"get\"", StringComparison.Ordinal);
        var onOperation = Billing.Replace("\"get\": { \"responses\"", $"\"get\": {{ \"{keyword}\": [{{ \"url\": \"https://other.example\" }}], \"responses\"", StringComparison.Ordinal);

        Assert.Contains("servers of its own", Operation(dir, onPath).Unknown, StringComparison.Ordinal);
        Assert.Contains("servers of its own", Operation(dir, onOperation).Unknown, StringComparison.Ordinal);
    }

    /// <summary>A 3.1 document of one path whose item is <paramref name="item"/>, in which <c>OP</c> is an operation, and the path items <paramref name="items"/> to refer to.</summary>
    private static string Item(string item, string items = "") => $$"""
        { "openapi": "3.1.0", "info": { "title": "t", "version": "1" }, "paths": { "/plans": {{item}} }, "components": { "pathItems": { {{items}} } } }
        """.Replace("OP", """{ "responses": { "default": { "description": "", "content": { "application/json": { "schema": { "type": "object" } } } } } }""", StringComparison.Ordinal);

    [Theory]
    [InlineData("""{ "$ref": "#/components/pathItems/P", "get": OP }""", """ "P": { "post": OP } """, "GET POST")]
    [InlineData("""{ "$ref": "#/components/pathItems/P" }""", """ "P": { "$ref": "#/components/pathItems/Q", "put": OP }, "Q": { "get": OP } """, "GET PUT")]
    [InlineData("""{ "options": OP }""", "", "")]
    public void The_operations_beside_a_path_item_s_ref_and_in_what_it_names_are_all_read(string item, string items, string methods)
    {
        using var dir = new TempDirectory();

        var endpoints = Service(dir, Item(item, items)).Expected().Endpoints;

        Assert.All(endpoints, e => Assert.Null(e.Unknown));
        Assert.Equal(methods, string.Join(' ', endpoints.Select(e => e.Record.Method).Order(StringComparer.Ordinal)));
    }

    [Theory]
    [InlineData("""{ "$ref": "#/components/pathItems/P", "get": OP }""", """ "P": { "get": OP } """, "gives get beside its $ref and in what that names")]
    [InlineData("""{ "$ref": "#/components/pathItems/P", "servers": [] }""", """ "P": { "get": OP } """, "names servers of its own")]
    [InlineData("""{ "$ref": "#/components/pathItems/P", "get": OP }""", """ "P": { "servers": [] } """, "names servers of its own")]
    [InlineData("""{ "get": 1 }""", "", "gives get a value that is no operation")]
    [InlineData("""{ "GET": OP, "options": OP }""", "", "gives GET, which OpenAPI writes get")]
    [InlineData("""{ "GET": OP, "get": OP }""", "", "gives GET, which OpenAPI writes get")]
    public void An_operation_the_path_item_leaves_open_is_unknown(string item, string items, string why)
    {
        using var dir = new TempDirectory();

        Assert.Contains(why, Assert.Single(Service(dir, Item(item, items)).Expected().Endpoints).Unknown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("null", "has an item that is not an object")]
    [InlineData("{}", "gives no operation")]
    [InlineData("""{ "$ref": [] }""", "has a $ref that is not a reference")]
    [InlineData("""{ "$ref": "#/components/pathItems/Gone", "get": OP }""", "names nothing")]
    [InlineData("""{ "$ref": "#/paths/~1plans" }""", "refers to an item that refers to itself")]
    public void A_path_item_that_can_t_be_read_may_have_any_operation(string item, string why)
    {
        using var dir = new TempDirectory();

        var endpoints = Service(dir, Item(item)).Expected().Endpoints;

        Assert.Equal(["DELETE", "GET", "PATCH", "POST", "PUT"], endpoints.Select(e => e.Record.Method).Order(StringComparer.Ordinal));
        Assert.All(endpoints, e => Assert.Contains(why, e.Unknown, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("$ref", "\"paths.json\"", "have a $ref, which OpenAPI doesn't give them")]
    [InlineData("$ref", "{ \"get\": OP }", "have a $ref, which OpenAPI doesn't give them")]
    [InlineData("https://gateway.example/billing/plans", "{}", "is a whole URL")]
    [InlineData("/old/../plans", "{}", "holds a . or .. segment")]
    public void A_path_that_leaves_open_which_it_is_may_be_any_with_any_operation(string path, string item, string why)
    {
        using var dir = new TempDirectory();

        var endpoints = Service(dir, Item(item).Replace("\"/plans\"", $"\"{path}\"", StringComparison.Ordinal)).Expected().Endpoints;

        Assert.Equal(["DELETE", "GET", "PATCH", "POST", "PUT"], endpoints.Select(e => e.Record.Method).Order(StringComparer.Ordinal));
        Assert.All(endpoints, e => Assert.Contains(why, e.Unknown, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("""{ "$ref": "#/components/responses/One" }""", """ "One": { "$ref": "#/components/responses/Two" }, "Two": { "description": "", "content": { "application/json": { "schema": { "type": "array" } } } } """, null)]
    [InlineData("""{ "$ref": "#/components/responses/One" }""", """ "One": { "$ref": "#/components/responses/One" } """, "refers to one that refers to itself")]
    [InlineData("""{ "$ref": 1 }""", "", "has a $ref that is not a reference")]
    [InlineData("""{ "description": "", "content": [] }""", "", "has a content that is not an object")]
    [InlineData("""{ "description": "", "content": null }""", "", "has a content that is not an object")]
    public void A_response_is_followed_to_the_end_of_its_references_and_never_left_to_unlisted(string response, string responses, string? why)
    {
        using var dir = new TempDirectory();
        dir.File("unlisted.json", """{ "type": "object" }""");

        var declared = Operation(dir, $$"""
            { "openapi": "3.1.0", "info": { "title": "t", "version": "1" }, "paths": { "/plans": { "get": { "responses": { "default": {{response}} } } } }, "components": { "responses": { {{responses}} } } }
            """, """, "unlisted": "unlisted.json" """);

        if (why is null)
            Assert.IsType<IrArray>(declared.Content);
        else
            Assert.Contains(why, declared.Unknown, StringComparison.Ordinal);
    }

    [Fact]
    public void Every_method_an_endpoint_may_be_declared_for_is_read_and_no_other()
    {
        using var dir = new TempDirectory();
        const string Response = """{ "responses": { "default": { "description": "", "content": { "application/json": {} } } } }""";
        var document = $$"""
            { "openapi": "3.1.0", "info": { "title": "t", "version": "1" }, "paths": { "/plans": {
              "get": {{Response}}, "post": {{Response}}, "put": {{Response}}, "patch": {{Response}}, "delete": {{Response}},
              "head": {{Response}}, "options": {{Response}}, "trace": {{Response}} } } }
            """;

        var read = Service(dir, document);

        Assert.Equal(["DELETE", "GET", "PATCH", "POST", "PUT"], read.Expected().Endpoints.Select(e => e.Record.Method).Order(StringComparer.Ordinal));
        Assert.All(read.Expected().Endpoints, e => Assert.IsType<IrAnyJson>(e.Content));
    }

    [Fact]
    public void An_endpoint_the_config_declares_takes_the_place_of_the_operation_of_its_method_and_url()
    {
        // A gateway that changes what the service sends is declared in endpoints; the names in the URL needn't be the document's.
        using var dir = new TempDirectory();
        dir.File("openapi/billing.json", Billing);
        dir.File("schemas/plan.json", """{ "type": "object" }""");

        var read = Read(dir, """
            { "services": [{ "url": "https://billing.example/api", "openapi": "openapi/billing.json" }],
              "endpoints": [{ "url": "https://billing.example/api/plans/{plan}", "method": "GET", "response": "schemas/plan.json" }] }
            """);

        var declared = Assert.Single(read.Expected().Endpoints);
        Assert.False(declared.Operation);
        Assert.Equal("schemas/plan.json", declared.Record.Schema);
    }

    [Theory]
    [InlineData("""{ "swagger": "2.0", "info": { "title": "t", "version": "1" }, "paths": {} }""", "HAR3116", "Swagger 2.0")]
    [InlineData("""{ "openapi": "4.0.0", "paths": {} }""", "HAR3116", "3.0.x or 3.1.x")]
    [InlineData("openapi: 3.1.0\npaths: {}\n", "HAR3002", "read as YAML when its name ends in .yaml or .yml")]
    public void A_document_that_isn_t_openapi_3_in_json_is_refused(string document, string code, string why)
    {
        using var dir = new TempDirectory();

        var problem = Assert.Single(Service(dir, document).Diagnostics, d => d.IsError);

        Assert.Equal(code, problem.Code.ToString());
        Assert.Contains(why, problem.Message, StringComparison.Ordinal);
    }

    /// <summary><see cref="Billing"/> as YAML: the same content, so the same operation, response and types.</summary>
    private const string BillingYaml = """
        openapi: 3.0.3
        info: { title: Billing, version: "1" }
        servers:
          - url: https://elsewhere.example/v9
        paths:
          /plans/{id}:
            get:
              responses:
                200:
                  description: A plan
                  content:
                    application/json:
                      schema: { $ref: "#/components/schemas/Plan" }
                default:
                  description: An error
                  content:
                    application/problem+json:
                      schema: { $ref: "#/components/schemas/Error" }
        components:
          schemas:
            Plan:
              type: object
              required: [id, name]
              properties:
                id: { type: integer, format: int32 }
                name: { type: string, nullable: true }
            Error:
              type: object
              required: [message]
              properties:
                message: { type: string }
        """;

    [Theory]
    [InlineData("openapi/billing.yaml")]
    [InlineData("openapi/billing.YML")]
    public void An_openapi_document_named_yaml_is_read_as_yaml_and_hashed_as_written(string name)
    {
        using var dir = new TempDirectory();
        dir.File(name, BillingYaml);
        dir.File("openapi/billing.json", Billing);

        var yaml = Assert.Single(Read(dir, $$"""{ "services": [{ "url": "https://billing.example/api", "openapi": "{{name}}" }] }""").Expected().Endpoints);
        using var other = new TempDirectory();
        var json = Operation(other, Billing);

        Assert.Null(yaml.Unknown);
        Assert.Equal(json.Content, yaml.Content);
        Assert.Equal(json.Types, yaml.Types);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(BillingYaml))), yaml.Record.Files[name]);
    }

    [Fact]
    public void A_document_served_as_yaml_is_read_as_yaml()
    {
        using var dir = new TempDirectory();
        using var server = new LocalServer(_ => (200, BillingYaml), "application/yaml");

        var read = Read(dir, $$"""{ "services": [{ "url": "https://billing.example/api", "openapi": "{{server.Url}}openapi" }] }""");

        Assert.Null(Assert.Single(read.Expected().Endpoints).Unknown);
    }

    [Fact]
    public void A_document_an_openapi_document_in_yaml_refers_to_may_be_yaml_too()
    {
        using var dir = new TempDirectory();
        dir.File("openapi/shared.yaml", "Plan:\n  type: object\n  required: [name]\n  properties:\n    name: { type: string, nullable: true }\n");

        var declared = Operation(dir, Answering("""{ "$ref": "shared.yaml#/Plan" }"""));

        Assert.True(Key(declared, "name").Nullable);
    }

    [Fact]
    public void Unlisted_is_json_only()
    {
        // YAML is accepted for an OpenAPI document and nothing else: every other input stays JSON.
        using var dir = new TempDirectory();
        dir.File("schemas/gateway.yaml", "type: object\n");
        dir.File("openapi/billing.json", Billing.Replace("\"default\"", "\"404\"", StringComparison.Ordinal));

        var read = Read(dir, """{ "services": [{ "url": "https://billing.example/api", "openapi": "openapi/billing.json", "unlisted": "schemas/gateway.yaml" }] }""");

        Assert.Contains(read.Diagnostics, d => d.Code.ToString() == "HAR3002" && d.Message.Contains("the schema schemas/gateway.yaml is not JSON", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("\\ude00\\ud83d", "line 2, column 4: This string escapes half of a UTF-16 surrogate pair alone")]
    [InlineData("caf\u00e9", "line 2, column 4: This string has bytes that are not UTF-8: save the file as UTF-8.")]
    public void A_document_s_string_that_is_not_text_is_said_where_it_is(string written, string why)
    {
        using var dir = new TempDirectory();
        dir.File("openapi/billing.json", "");
        File.WriteAllBytes(Path.Combine(dir.Path, "openapi", "billing.json"), Encoding.Latin1.GetBytes($"{{ \"openapi\":\n   \"{written}\" }}"));

        var problem = Assert.Single(Read(dir, """{ "services": [{ "url": "https://billing.example/api", "openapi": "openapi/billing.json" }] }""").Diagnostics);

        Assert.Equal("HAR3002", problem.Code.ToString());
        Assert.Contains($"the OpenAPI document openapi/billing.json is not JSON ({why}", problem.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("a: 1\na: 2\n", "the key \"a\" is given twice")]
    [InlineData("openapi: 3.0.3\n---\nopenapi: 3.1.0\n", "more than one document")]
    [InlineData("@openapi: 3.1.0\n", "line 1, column 1: While scanning for the next token, found character that cannot start any token.")]
    public void Yaml_that_can_t_be_read_is_refused_naming_the_document(string yaml, string why)
    {
        using var dir = new TempDirectory();
        dir.File("openapi/billing.yaml", yaml);

        var problem = Assert.Single(Read(dir, """{ "services": [{ "url": "https://billing.example/api", "openapi": "openapi/billing.yaml" }] }""").Diagnostics);

        Assert.Equal("HAR3117", problem.Code.ToString());
        Assert.Contains("the OpenAPI document openapi/billing.yaml is YAML haruspex can't read", problem.Message, StringComparison.Ordinal);
        Assert.Contains(why, problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("..", problem.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "url": "http://billing.example/api", "openapi": "a.json" }""", "HAR3006", "not an https URL")]
    [InlineData("""{ "url": "https://billing.example/{tenant}", "openapi": "a.json" }""", "HAR3006", "a query or a fragment")]
    [InlineData("""{ "url": "https://billing.example/api?v=1", "openapi": "a.json" }""", "HAR3006", "a query or a fragment")]
    [InlineData("""{ "url": "https://billing.example/api" }""", "HAR3012", "a service needs \"openapi\"")]
    [InlineData("""{ "url": "https://billing.example/api", "openapi": "a.json", "servers": [] }""", "HAR3004", "services[0].servers")]
    [InlineData("""{ "url": "https://billing.example/api", "openapi": "missing.json" }""", "HAR3001", "cannot read the OpenAPI document missing.json")]
    [InlineData("""{ "url": "https://billing.example/api", "openapi": "a.json" }, { "url": "https://Billing.example/api/", "openapi": "a.json" }""", "HAR3003", "again")]
    public void A_service_that_is_not_one_is_refused(string services, string code, string problem)
    {
        using var dir = new TempDirectory();
        dir.File("a.json", Billing);

        var found = Read(dir, $$"""{ "services": [{{services}}] }""").Diagnostics;

        Assert.Contains(found, d => d.Code.ToString() == code && d.ToString().Contains(problem, StringComparison.Ordinal));
    }

    [Fact]
    public void A_document_at_a_url_is_fetched_with_no_credentials_and_hashed()
    {
        using var dir = new TempDirectory();
        using var server = new LocalServer(_ => (200, Billing));

        var read = Read(dir, $$"""{ "services": [{ "url": "https://billing.example/api", "openapi": "{{server.Url}}openapi.json" }] }""");

        Assert.DoesNotContain(read.Diagnostics, d => d.IsError);
        var declared = Assert.Single(read.Expected().Endpoints);
        Assert.Equal($"{server.Url}openapi.json", declared.Record.Schema);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Billing))), declared.Record.Files[$"{server.Url}openapi.json"]);
        Assert.Equal(["/openapi.json"], server.Paths);
        Assert.False(server.SawCredentials);
    }

    [Fact]
    public void A_reference_from_a_fetched_document_is_fetched_relative_to_it()
    {
        using var dir = new TempDirectory();
        const string Shared = """{ "Plan": { "type": "object" } }""";
        using var server = new LocalServer(path => path == "/v1/shared.json" ? (200, Shared) : (200, Answering("""{ "$ref": "shared.json#/Plan" }""")));

        var read = Read(dir, $$"""{ "services": [{ "url": "https://billing.example/api", "openapi": "{{server.Url}}v1/openapi.json" }] }""");

        var declared = Assert.Single(read.Expected().Endpoints);
        Assert.Null(declared.Unknown);
        Assert.Contains($"{server.Url}v1/shared.json", declared.Record.Files.Keys);
    }

    [Fact]
    public void A_fetch_answered_with_another_status_fails_naming_the_url()
    {
        using var dir = new TempDirectory();
        using var server = new LocalServer(_ => (404, "{}"));

        var problem = Assert.Single(Read(dir, $$"""{ "services": [{ "url": "https://billing.example/api", "openapi": "{{server.Url}}openapi.json" }] }""").Diagnostics);

        Assert.Equal("HAR3001", problem.Code.ToString());
        Assert.Contains($"{server.Url}openapi.json: it answered 404", problem.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_redirect_is_not_followed_and_fails_naming_where_it_points()
    {
        // The IR names a document by the URL written, so one served from elsewhere is named there instead.
        using var dir = new TempDirectory();
        using var server = new LocalServer(path => path == "/moved.json" ? (200, Billing) : (302, "/moved.json"));

        var problem = Assert.Single(Read(dir, $$"""{ "services": [{ "url": "https://billing.example/api", "openapi": "{{server.Url}}openapi.json" }] }""").Diagnostics);

        Assert.Equal("HAR3001", problem.Code.ToString());
        Assert.Contains($"it answered 302 Found, pointing to {server.Url}moved.json", problem.Message, StringComparison.Ordinal);
        Assert.Equal(["/openapi.json"], server.Paths);
    }

    [Fact]
    public void A_fetch_that_gets_no_answer_fails_naming_the_url_and_is_never_unknown()
    {
        // A port nothing listens on can't be kept free: on Linux a socket bound without listening doesn't stop another process
        // listening on its port. So the server listens and hangs up on each request, which fails it with an exception, as a refused
        // connection does, and reaches the same path in OpenApiDocuments.Fetch: the one whose message ends by naming the network,
        // which no answered status gives.
        using var dir = new TempDirectory();
        using var server = LocalServer.HangingUp();
        var url = $"{server.Url}openapi.json";

        var read = Read(dir, $$"""{ "services": [{ "url": "https://billing.example/api", "openapi": "{{url}}" }] }""");

        var problem = Assert.Single(read.Diagnostics);
        Assert.True(problem.IsError);
        Assert.StartsWith($"cannot fetch the OpenAPI document {url}: ", problem.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("it answered", problem.Message, StringComparison.Ordinal);
        Assert.EndsWith("keep a copy beside the config file and name that to work without the network.", problem.Message, StringComparison.Ordinal);
        Assert.IsType<Failed<HaruspexConfig>>(read);
    }

    [Fact]
    public void A_server_that_resets_the_connection_fails_the_fetch_naming_the_url_and_never_throws()
    {
        // A firewall or a service that crashes resets the connection. The reset races the client's connect: when it arrives before the
        // client asks the socket for its remote end, HttpClient.Send throws a bare SocketException, not wrapped in an
        // HttpRequestException; otherwise it throws an HttpRequestException. Which comes first depends on the machine, from about one
        // fetch in two to one in a thousand, so the test makes many fetches at once, and each of them must fail the same way.
        const int Fetches = 200;
        using var dir = new TempDirectory();
        using var server = LocalServer.Resetting();
        var url = $"{server.Url}openapi.json";

        var reads = new Outcome<HaruspexConfig>[Fetches];
        Parallel.For(0, Fetches, new ParallelOptions { MaxDegreeOfParallelism = 20 }, i =>
            reads[i] = Read(dir, $$"""{ "services": [{ "url": "https://billing.example/api", "openapi": "{{url}}" }] }"""));

        Assert.All(reads, read =>
        {
            var problem = Assert.Single(read.Diagnostics);
            Assert.Equal("HAR3001", problem.Code.ToString());
            Assert.StartsWith($"cannot fetch the OpenAPI document {url}: ", problem.Message, StringComparison.Ordinal);
            Assert.EndsWith(". A run never falls back to an earlier copy: keep a copy beside the config file and name that to work without the network.", problem.Message, StringComparison.Ordinal);
            Assert.IsType<Failed<HaruspexConfig>>(read);
        });
    }

    [Theory]
    [InlineData("HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: 100\r\nConnection: close\r\n\r\n{ \"openapi\"", "ended prematurely")]
    [InlineData("HTTP/1.1 200 OK\r\nTransfer-Encoding: chunked\r\nConnection: close\r\n\r\nzz\r\n", "chunk")]
    [InlineData("not an answer\r\n\r\n", "invalid status line")]
    public void A_reply_that_isn_t_http_or_ends_early_fails_the_fetch_naming_the_url_and_what_went_wrong(string reply, string why)
    {
        // HttpClient reports each as an HttpRequestException whose own message is general ("Error while copying content to a stream.");
        // what went wrong is in the innermost exception, which the message names after it.
        using var dir = new TempDirectory();
        using var server = LocalServer.Replying(reply);
        var url = $"{server.Url}openapi.json";

        var read = Read(dir, $$"""{ "services": [{ "url": "https://billing.example/api", "openapi": "{{url}}" }] }""");

        var problem = Assert.Single(read.Diagnostics);
        Assert.Equal("HAR3001", problem.Code.ToString());
        Assert.StartsWith($"cannot fetch the OpenAPI document {url}: ", problem.Message, StringComparison.Ordinal);
        Assert.Contains(why, problem.Message, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(". A run never falls back to an earlier copy: keep a copy beside the config file and name that to work without the network.", problem.Message, StringComparison.Ordinal);
        Assert.IsType<Failed<HaruspexConfig>>(read);
    }

    [Fact]
    public void A_fetch_s_message_names_the_cause_after_a_general_one()
    {
        var failed = new HttpRequestException("An error occurred while sending the request.", new IOException("Unable to read data.", new IOException("Connection reset by peer")));

        Assert.Equal("An error occurred while sending the request: Connection reset by peer.", OpenApiDocuments.WhatWentWrong(failed));
    }

    [Fact]
    public void A_fetch_s_message_does_not_name_the_cause_twice()
    {
        // HttpClient writes a refused connection's or an unknown host's cause into its own message, with the host and port after it.
        var refused = new SocketException((int)SocketError.ConnectionRefused);
        var failed = new HttpRequestException($"{refused.Message} (127.0.0.1:9)", refused);

        Assert.Equal($"{refused.Message} (127.0.0.1:9).", OpenApiDocuments.WhatWentWrong(failed));
    }

    [Fact]
    public void A_content_type_that_can_t_be_parsed_is_no_media_type_and_the_document_is_read_as_json()
    {
        using var dir = new TempDirectory();
        using var server = new LocalServer(_ => (200, Billing), ";;;/\"");

        var read = Read(dir, $$"""{ "services": [{ "url": "https://billing.example/api", "openapi": "{{server.Url}}openapi.json" }] }""");

        Assert.DoesNotContain(read.Diagnostics, d => d.IsError);
        Assert.Single(read.Expected().Endpoints);
    }

    [Theory]
    [InlineData("http://billing.example/openapi.json")]
    [InlineData("ftp://billing.example/openapi.json")]
    public void A_document_is_fetched_only_over_https_or_from_this_machine(string location)
    {
        using var dir = new TempDirectory();

        var problem = Assert.Single(Read(dir, $$"""{ "services": [{ "url": "https://billing.example/api", "openapi": "{{location}}" }] }""").Diagnostics);

        Assert.Contains("not an https URL", problem.Message, StringComparison.Ordinal);
    }
}
