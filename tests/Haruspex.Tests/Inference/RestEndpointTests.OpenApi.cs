using System.Text;
using Haruspex.Cli;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using static Haruspex.TestSupport.IrNavigation;

namespace Haruspex.Tests.Inference;

// A service named with its OpenAPI document (services in the config file): which calls take an operation's response, past the
// service's URL (a gateway's prefix included) and never at the document's servers, and which stay unknown, saying why; and how
// the IR records the operations read. Why: docs/decisions/0156-a-rest-response-may-be-typed-from-the-service-s-openapi-document.md.
public partial class RestEndpointTests
{
    /// <summary>
    /// An OpenAPI 3.0 document: <c>GET /plans/{id}</c> answers 200 with a plan and default with an error; <c>GET /plans</c> answers
    /// 200 with a list of plans and 404 with an error, and no default; <c>GET /plans/current</c> overlaps the first.
    /// </summary>
    private const string Document = """
        { "openapi": "3.0.3", "info": { "title": "Billing", "version": "1" },
          "servers": [{ "url": "https://servers.example/v2" }],
          "paths": {
            "/plans/{id}": { "get": { "responses": {
              "200": { "description": "", "content": { "application/json": { "schema": { "$ref": "#/components/schemas/Plan" } } } },
              "default": { "description": "", "content": { "application/json": { "schema": { "$ref": "#/components/schemas/Error" } } } } } } },
            "/plans": { "get": { "responses": {
              "200": { "description": "", "content": { "application/json": { "schema": { "type": "array", "items": { "$ref": "#/components/schemas/Plan" } } } } },
              "404": { "description": "", "content": { "application/json": { "schema": { "$ref": "#/components/schemas/Error" } } } } } } },
            "/tiers/{tier}/plans/{id}": { "get": { "responses": { "default": { "description": "", "content": { "application/json": { "schema": { "$ref": "#/components/schemas/Plan" } } } } } } },
            "/tiers/basic/plans/{id}": { "get": { "responses": { "default": { "description": "", "content": { "application/json": { "schema": { "$ref": "#/components/schemas/Plan" } } } } } } } },
          "components": { "schemas": {
            "Plan": { "type": "object", "required": ["id", "name"], "properties": { "id": { "type": "integer", "format": "int32" }, "name": { "type": "string", "nullable": true } } },
            "Error": { "type": "object", "required": ["message"], "properties": { "message": { "type": "string" } } } } } }
        """;

    private const string Services = """
        "services": [{ "url": "https://gateway.example/billing", "openapi": "openapi/billing.json" }]
        """;

    /// <summary>Infers <paramref name="procedures"/> with the service <paramref name="services"/> declares, its document <see cref="Document"/>.</summary>
    private static Outcome<IrDocument> Documented(string procedures, string services = Services, string document = Document)
    {
        using var dir = new TempDirectory();
        dir.File("db/procedures.sql", procedures);
        dir.File("openapi/billing.json", document);
        dir.File("schemas/plan.json", Plan);
        var project = SqlProject.Load(Path.Combine(dir.Path, "db"));
        Assert.Empty(project.Diagnostics);
        var read = ConfigReader.Read(Encoding.UTF8.GetBytes($"{{ {services} }}"), Path.Combine(dir.Path, "haruspex.json"), dir.Path);
        Assert.DoesNotContain(read.Diagnostics, d => d.IsError);
        return project.Infer(project.Procedures, read.Expected());
    }

    /// <summary>A procedure that calls <c>GET</c> the URL <paramref name="url"/> builds, and reads the body whole and its name.</summary>
    private static IrDocument Calling(string url, string services = Services, string document = Document) => Documented($"""
        CREATE PROCEDURE dbo.p @plan_id int AS
        DECLARE @response nvarchar(max), @id int = ISNULL(@plan_id, 0);
        DECLARE @url nvarchar(200) = {url};
        EXEC sys.sp_invoke_external_rest_endpoint @url = @url, @method = N'GET', @response = @response OUTPUT;
        SELECT JSON_QUERY(@response, '$.result') AS plan_body, JSON_VALUE(@response, '$.result.name') AS name;
        """, services, document).Expected();

    [Theory]
    [InlineData("N'https://gateway.example/billing/plans/' + CAST(@id AS nvarchar(11))")]
    [InlineData("N'HTTPS://Gateway.Example/billing/plans/7'")]
    [InlineData("N'https://gateway.example/billing/plans/7?expand=lines'")]
    public void A_call_past_the_service_s_url_takes_the_union_of_the_operation_s_responses(string sent)
    {
        var doc = Calling(sent);

        AssertDeclared(doc, "GET https://gateway.example/billing/plans/{id}");
        var body = Assert.IsType<IrUnion>(Assert.IsType<IrJsonText>(Field(doc, "plan_body").Type).Content);
        Assert.Equal(["id,name", "message"], body.Variants.Select(v => string.Join(",", Fields(doc, v).Select(f => f.Name))).Order(StringComparer.Ordinal));

        // name is a plan's, which 3.0's nullable allows to be null, and absent from an error's body.
        Assert.True(Field(doc, "name").Nullable);
    }

    [Theory]
    [InlineData("N'https://gateway.example/plans/7'", "no endpoint declared in the config file matches")]
    [InlineData("N'https://servers.example/v2/plans/7'", "no endpoint declared in the config file matches")]
    [InlineData("N'https://gateway.example/billing/v2/plans/7'", "no endpoint declared in the config file matches")]
    [InlineData("N'https://gateway.example/billing/plans/7/lines'", "no endpoint declared in the config file matches")]
    [InlineData("N'https://gateway.example/billing/plans/7#top'", "no endpoint declared in the config file matches")]
    public void A_call_outside_the_service_s_url_and_paths_is_unknown(string sent, string why)
    {
        // Never matched at the document's servers, nor with the gateway's prefix left out: the URL is the one the SQL calls.
        var doc = Calling(sent);

        Assert.Contains(why, Unknown(doc), StringComparison.Ordinal);
        Assert.DoesNotContain(doc.Overrides, o => o.Setting == IrOverrideSetting.EndpointJson);
    }

    [Fact]
    public void A_call_two_paths_match_is_unknown_and_neither_is_preferred()
    {
        // OpenAPI prefers a path without names, but the service routes the call, so a match that isn't one is no match.
        var doc = Calling("N'https://gateway.example/billing/tiers/basic/plans/7'");

        Assert.Contains("GET https://gateway.example/billing/tiers/{tier}/plans/{id} and GET https://gateway.example/billing/tiers/basic/plans/{id} all match", Unknown(doc), StringComparison.Ordinal);
    }

    [Fact]
    public void An_operation_whose_document_does_not_list_every_status_is_unknown_saying_why()
    {
        var doc = Calling("N'https://gateway.example/billing/plans'");

        var why = Unknown(doc);
        Assert.Contains("GET https://gateway.example/billing/plans, an operation of openapi/billing.json", why, StringComparison.Ordinal);
        Assert.Contains("lists responses for 200, 404 only and no default", why, StringComparison.Ordinal);
        Assert.DoesNotContain(doc.Overrides, o => o.Setting == IrOverrideSetting.EndpointJson);
    }

    [Fact]
    public void The_ir_records_only_the_operations_a_call_reads_with_the_document_s_hash()
    {
        var doc = Calling("N'https://gateway.example/billing/plans/7'");

        var read = Assert.Single(doc.Declarations.Endpoints);
        Assert.Equal(("GET", "https://gateway.example/billing/plans/{id}", "openapi/billing.json", "/paths/~1plans~1{id}/get/responses"), (read.Method, read.Address, read.Schema, read.Pointer));
        Assert.Equal(["openapi/billing.json"], read.Files.Keys);
    }

    [Fact]
    public void A_changed_document_is_a_change_check_reports()
    {
        var before = Calling("N'https://gateway.example/billing/plans/7'");
        var after = Calling("N'https://gateway.example/billing/plans/7'", document: Document.Replace("\"title\": \"Billing\"", "\"title\": \"Billing, again\"", StringComparison.Ordinal));

        var change = Assert.Single(IrComparison.Compare(before, after));
        Assert.Equal(IrChangeKind.EndpointDeclarationChanged, change.Kind);
        Assert.Equal("endpoints[\"GET https://gateway.example/billing/plans/{id}\"]", change.Path);
    }

    [Fact]
    public void An_endpoint_the_config_declares_takes_the_operation_s_place()
    {
        const string Both = """
            "services": [{ "url": "https://gateway.example/billing", "openapi": "openapi/billing.json" }],
            "endpoints": [{ "url": "https://gateway.example/billing/plans/{plan}", "method": "GET", "response": "schemas/plan.json" }]
            """;

        var doc = Calling("N'https://gateway.example/billing/plans/7'", Both);

        AssertDeclared(doc, "GET https://gateway.example/billing/plans/{plan}");
        Assert.Equal("schemas/plan.json", Assert.Single(doc.Declarations.Endpoints).Schema);
    }
}
