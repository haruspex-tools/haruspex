using System.Globalization;
using System.Net;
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
    [InlineData("servers")]
    public void An_operation_or_path_that_names_servers_of_its_own_is_unknown(string keyword)
    {
        using var dir = new TempDirectory();
        var onPath = Billing.Replace("\"/plans/{id}\": { \"get\"", $"\"/plans/{{id}}\": {{ \"{keyword}\": [{{ \"url\": \"https://other.example\" }}], \"get\"", StringComparison.Ordinal);
        var onOperation = Billing.Replace("\"get\": { \"responses\"", $"\"get\": {{ \"{keyword}\": [{{ \"url\": \"https://other.example\" }}], \"responses\"", StringComparison.Ordinal);

        Assert.Contains("servers of its own", Operation(dir, onPath).Unknown, StringComparison.Ordinal);
        Assert.Contains("servers of its own", Operation(dir, onOperation).Unknown, StringComparison.Ordinal);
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

    /// <summary>
    /// A server on this machine that answers each request with what <c>answer</c> gives for its path, or misbehaves as a test needs
    /// (<see cref="HangingUp"/>, <see cref="Resetting"/>, <see cref="Replying"/>); no test reaches the network.
    /// </summary>
    /// <remarks>
    /// It listens on port 0, so the system gives it a free port and it keeps that port from the start. Choosing a free port first
    /// and binding to it afterwards (as an <see cref="HttpListener"/> must, since it can't bind port 0) left a gap in which another
    /// process could take the port, and the test failed with "Address already in use". It speaks only as much HTTP/1.1 as the
    /// fetcher needs: one GET per connection, answered with a status, a content type, a <c>Location</c> for a redirect and a body,
    /// and the connection closed. Every read and write has a timeout, so a client that stops can't hang the run, and disposing the
    /// server ends its wait for the next connection.
    /// </remarks>
    private sealed class LocalServer : IDisposable
    {
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

        private readonly TcpListener listener = new(IPAddress.Loopback, 0);

        /// <summary>The whole reply, status line to body, for a request's path; null to hang up without one.</summary>
        private readonly Func<string, string>? reply;

        /// <summary>Whether each connection is reset as soon as it is accepted, before the request is read.</summary>
        private readonly bool resets;

        private readonly Thread thread;

        public LocalServer(Func<string, (int Status, string Body)> answer, string contentType = "application/json")
            : this(path => Reply(answer(path), contentType), resets: false)
        {
        }

        private LocalServer(Func<string, string>? reply, bool resets)
        {
            this.reply = reply;
            this.resets = resets;
            thread = Start();
        }

        /// <summary>
        /// A server that reads each request and closes the connection without answering, so a request to it gets no answer at all.
        /// It reads the request first because closing with unread bytes would reset the connection rather than close it.
        /// </summary>
        public static LocalServer HangingUp() => new(null, resets: false);

        /// <summary>
        /// A server that resets each connection as soon as it accepts it, as a firewall or a crashing service may: it closes the socket
        /// with a linger of zero, which sends a reset rather than closing in order.
        /// </summary>
        public static LocalServer Resetting() => new(null, resets: true);

        /// <summary>A server that reads each request and writes <paramref name="text"/> as the reply, whether or not it is HTTP.</summary>
        public static LocalServer Replying(string text) => new(_ => text, resets: false);

        public string Url => $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/";

        public List<string> Paths { get; } = [];

        public bool SawCredentials { get; private set; }

        public void Dispose()
        {
            listener.Dispose();
            thread.Join(Patience);
        }

        private Thread Start()
        {
            listener.Start();
            var serving = new Thread(Serve) { IsBackground = true };
            serving.Start();
            return serving;
        }

        private void Serve()
        {
            while (true)
            {
                Socket socket;
                try
                {
                    socket = listener.AcceptSocket();
                }
                catch (Exception e) when (e is SocketException or ObjectDisposedException or InvalidOperationException)
                {
                    return;
                }

                using (socket)
                {
                    if (resets)
                    {
                        socket.LingerState = new LingerOption(enable: true, seconds: 0);
                        continue;
                    }

                    try
                    {
                        Answer(socket);
                    }
                    catch (Exception e) when (e is IOException or SocketException)
                    {
                        // The client went away or stopped sending: the next connection is served as usual.
                    }
                }
            }
        }

        private void Answer(Socket socket)
        {
            socket.ReceiveTimeout = socket.SendTimeout = (int)Patience.TotalMilliseconds;
            using var stream = new NetworkStream(socket);
            using var reader = new StreamReader(stream, Encoding.ASCII, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            var line = (reader.ReadLine() ?? throw new IOException("The connection closed before a request.")).Split(' ');
            if (line.Length != 3)
                throw new IOException("The request line is not a method, a target and a version.");
            var path = line[1].Split('?')[0];
            for (var header = reader.ReadLine(); !string.IsNullOrEmpty(header); header = reader.ReadLine())
            {
                var name = header[..Math.Max(header.IndexOf(':', StringComparison.Ordinal), 0)];
                SawCredentials |= name.StartsWith("Auth", StringComparison.OrdinalIgnoreCase) || name.Equals("Cookie", StringComparison.OrdinalIgnoreCase);
            }

            lock (Paths)
                Paths.Add(path);
            if (reply is not null)
                stream.Write(Encoding.UTF8.GetBytes(reply(path)));
        }

        /// <summary>
        /// An HTTP/1.1 reply of <paramref name="answer"/>'s status and body, served as <paramref name="contentType"/>; for a redirect, the
        /// body is where it points, sent as <c>Location</c>, and the reply has no body.
        /// </summary>
        private static string Reply((int Status, string Body) answer, string contentType)
        {
            var (status, body) = answer;
            var redirect = status is >= 300 and < 400;
            var content = redirect ? "" : body;
            return new StringBuilder()
                .Append(CultureInfo.InvariantCulture, $"HTTP/1.1 {status} {Reason(status)}\r\n")
                .Append(CultureInfo.InvariantCulture, $"Content-Type: {contentType}\r\n")
                .Append(CultureInfo.InvariantCulture, $"Content-Length: {Encoding.UTF8.GetByteCount(content)}\r\n")
                .Append(redirect ? $"Location: {body}\r\n" : "")
                .Append("Connection: close\r\n\r\n")
                .Append(content)
                .ToString();
        }

        /// <summary>
        /// The reason phrase for a status, which the fetcher's messages name. Any other status gets a phrase of its own rather than an
        /// exception, since an exception on the server's thread would end the whole test run.
        /// </summary>
        private static string Reason(int status) => status switch
        {
            200 => "OK",
            302 => "Found",
            404 => "Not Found",
            _ => "Other",
        };
    }
}
