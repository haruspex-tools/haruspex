using System.Text;
using Haruspex.Cli;
using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Ir;

namespace Haruspex.Tests.Config;

/// <summary>
/// A declaration whose schema is in an OpenAPI document, or that refers into one: read by that document's own rules, as a service's
/// schemas are. Why: docs/decisions/0291-a-pointer-starts-at-the-nearest-schema-with-an-address.md.
/// </summary>
public class DeclaredOpenApiTests
{
    private const string Draft4 = "http://json-schema.org/draft-04/schema#";
    private const string Draft7 = "http://json-schema.org/draft-07/schema#";
    private const string Own = "https://plans.example/dialect";
    private const string Column = """ "columns": { "shop.plans.body": { "jsonSchema": "plan.json" } } """;

    /// <summary>An OpenAPI document whose schema <c>B</c> is <paramref name="b"/>, beside a string <c>S</c>.</summary>
    private static string Api(string version, string b, string root = "") =>
        $$"""{ {{version}}, {{root}} "components": { "schemas": { "B": {{b}}, "S": { "type": "string" } } } }""";

    private const string OpenApi30 = "\"openapi\": \"3.0.3\"";
    private const string OpenApi31 = "\"openapi\": \"3.1.0\"";
    private const string Swagger = "\"swagger\": \"2.0\"";

    private static (IrDocument? Document, string[] Problems) Infer(string config, params (string Name, string Text)[] files)
    {
        using var dir = new TempDirectory();
        dir.File("db/objects.sql", """
            CREATE SCHEMA shop;
            GO
            CREATE TABLE shop.plans (id int NOT NULL PRIMARY KEY, body nvarchar(max) NOT NULL);
            GO
            CREATE PROCEDURE shop.apply_plan AS EXTERNAL NAME PlanTools.[Plans].Apply;
            GO
            CREATE PROCEDURE shop.p @plan nvarchar(max) = NULL AS SELECT JSON_QUERY(p.body) AS body FROM shop.plans AS p FOR JSON PATH;
            """);
        foreach (var (name, text) in files)
            dir.File(name, text);
        var project = SqlProject.Load(Path.Combine(dir.Path, "db"));
        var read = ConfigReader.Read(Encoding.UTF8.GetBytes($"{{ {config} }}"), Path.Combine(dir.Path, "haruspex.json"), dir.Path);
        string[] problems = [.. read.Diagnostics.Select(d => d.ToString().Replace(DiagnosticFormatter.PathAsShown(dir.Path) + "/", "", StringComparison.Ordinal))];
        return (read.Diagnostics.Any(d => d.IsError) ? null : project.Infer(project.Procedures, read.Expected()).Expected(), problems);
    }

    /// <summary>The field <c>a</c> of a column's JSON, which refers to <c>B</c> in <paramref name="api"/>, null where the JSON isn't known; and the problems.</summary>
    private static (IrField? A, string[] Problems) B(string api, params (string Name, string Text)[] files)
    {
        var (document, problems) = Infer(Column, [("plan.json", """{ "type": "object", "required": ["a"], "properties": { "a": { "$ref": "api.json#/components/schemas/B" } } }"""), ("api.json", api), .. files]);
        return (document?.Types.Values.SelectMany(t => t.Fields).SingleOrDefault(f => f.Name == "a"), problems);
    }

    private static bool Null(IrField? field) => field?.NullableBecause.Count > 0;

    // ---- OpenAPI 3.0's nullable ----------------------------------------------------------------------------------

    [Theory]
    [InlineData("""{ "type": "string", "nullable": true }""", true)]
    [InlineData("""{ "type": "string", "nullable": false }""", false)]
    [InlineData("""{ "type": "string" }""", false)]
    [InlineData("""{ "$ref": "#/components/schemas/S", "nullable": true }""", true)]
    [InlineData("""{ "type": "string", "enum": ["x"], "nullable": true }""", true)]
    [InlineData("""{ "type": "string", "enum": ["x", null], "nullable": true }""", true)]
    [InlineData("""{ "anyOf": [{ "type": "string" }, { "type": "number" }], "nullable": true }""", true)]
    [InlineData("""{ "anyOf": [{ "type": "string", "nullable": true }, { "type": "number" }] }""", true)]
    [InlineData("""{ "$ref": "part.json" }""", true)]
    public void Nullable_allows_null_in_openapi_3_0(string b, bool nullable)
    {
        var (a, problems) = B(Api(OpenApi30, b), ("part.json", """{ "type": "string", "nullable": true }"""));

        Assert.NotNull(a);
        Assert.Equal(nullable, Null(a));
        Assert.Empty(problems);
    }

    [Fact]
    public void Nullable_that_is_neither_true_nor_false_allows_null_with_a_warning()
    {
        var (a, problems) = B(Api(OpenApi30, """{ "type": "string", "nullable": "yes" }"""));

        Assert.True(Null(a));
        Assert.Contains("warning HAR3151", Assert.Single(problems), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(OpenApi31)]
    [InlineData(Swagger)]
    public void Nullable_is_no_keyword_elsewhere(string version)
    {
        var (a, problems) = B(Api(version, """{ "type": "string", "nullable": true }"""));

        Assert.False(Null(a));
        Assert.Contains("warning HAR3151", Assert.Single(problems), StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_with_no_schema_is_read_as_the_document_that_led_to_it_in_one_run()
    {
        const string Part = """{ "type": "string", "nullable": true, "const": "x" }""";
        var (document, _) = Infer(
            Column,
            ("plan.json", """{ "type": "object", "required": ["a", "b"], "properties": { "a": { "$ref": "api.json#/components/schemas/B" }, "b": { "$ref": "part.json" } } }"""),
            ("api.json", Api(OpenApi30, """{ "$ref": "part.json" }""")),
            ("part.json", Part));

        var fields = document!.Types.Values.SelectMany(t => t.Fields).ToList();
        var (a, b) = (fields.Single(f => f.Name == "a"), fields.Single(f => f.Name == "b"));
        Assert.True(Null(a));
        Assert.Equal(new IrScalar(IrScalarKind.String, null, null), a.Type);
        Assert.False(Null(b));
        Assert.NotNull(Assert.IsType<IrScalar>(b.Type).Facets?.Values);
    }

    // ---- where null is an error ----------------------------------------------------------------------------------

    private const string Results = """ "procedures": { "shop.apply_plan": { "results": { "json": { "$ref": "api.json#/components/schemas/B" } }, "why": "a CLR procedure" } } """;
    private const string Body = """ "columns": { "shop.plans.body": { "jsonSchema": "api.json#/components/schemas/B" } } """;
    private const string InKey = """ "procedures": { "shop.apply_plan": { "results": { "json": { "type": "object", "properties": { "b": { "$ref": "api.json#/components/schemas/B" } } } }, "why": "a CLR procedure" } } """;
    private const string Object = "\"type\": \"object\", \"properties\": { \"a\": { \"type\": \"string\" } }";

    [Theory]
    [InlineData(""" "columns": { "shop.plans.body": { "jsonSchema": "api.json#/components/schemas/B" } } """, "HAR3115")]
    [InlineData(""" "parameters": { "shop.p.@plan": { "jsonSchema": "api.json#/components/schemas/B" } } """, "HAR3115")]
    [InlineData(""" "procedures": { "shop.apply_plan": { "results": { "json": { "$ref": "api.json#/components/schemas/B" } }, "why": "a CLR procedure" } } """, "HAR3104")]
    [InlineData(""" "procedures": { "shop.apply_plan": { "results": { "json": { "type": "object", "properties": { "b": { "$ref": "api.json#/components/schemas/B" } } } }, "why": "a CLR procedure" } } """, "HAR3110")]
    public void Null_the_text_allows_is_an_error_where_null_is_one_and_null_it_does_not_is_ignored(string config, string code)
    {
        var (_, allowed) = Infer(config, ("api.json", Api(OpenApi30, $$"""{ {{Object}}, "nullable": true }""")));
        Assert.Contains("error " + code, Assert.Single(allowed), StringComparison.Ordinal);

        var (beside, ignored) = Infer(config, ("api.json", Api(OpenApi30, """{ "$ref": "#/components/schemas/O", "nullable": true }""").Replace("\"S\":", $"\"O\": {{ {Object} }}, \"S\":", StringComparison.Ordinal)));
        Assert.NotNull(beside);
        Assert.Contains("warning HAR3152: components.schemas.B.nullable", Assert.Single(ignored), StringComparison.Ordinal);

        var (untyped, unchecked_) = Infer(config, ("api.json", Api(OpenApi30, $$"""{ "anyOf": [{ {{Object}} }, { "type": "array", "items": { "type": "string" } }], "nullable": true }""")));
        Assert.NotNull(untyped);
        Assert.Contains("warning HAR3151: components.schemas.B.nullable", Assert.Single(unchecked_), StringComparison.Ordinal);
    }

    /// <summary>A keyword around <c>nullable</c> may refuse the null it allows, so the null isn't an error: in the first three the schema <c>O</c> refuses it.</summary>
    [Theory]
    [InlineData("""{ "type": "object", "nullable": true, "allOf": [{ "$ref": "#/components/schemas/O" }] }""")]
    [InlineData("""{ "type": "object", "nullable": true, "anyOf": [{ "$ref": "#/components/schemas/O" }] }""")]
    [InlineData("""{ "type": "object", "nullable": true, "oneOf": [{ "$ref": "#/components/schemas/O" }] }""")]
    [InlineData("""{ "type": "object", "nullable": true, "not": { "enum": [null] } }""")]
    [InlineData("""{ "type": "object", "anyOf": [{ "type": "object", "nullable": true }] }""")]
    [InlineData("""{ "oneOf": [{ "type": "object", "nullable": true }, { "type": "array", "items": { "type": "string" }, "nullable": true }] }""")]
    public void Null_a_keyword_beside_nullable_may_refuse_is_no_error(string b)
    {
        foreach (var config in (string[])[Body, Results, InKey])
        {
            var (document, problems) = Infer(config, ("api.json", Api(OpenApi30, b).Replace("\"S\":", $"\"O\": {{ {Object} }}, \"S\":", StringComparison.Ordinal)));

            Assert.NotNull(document);
            Assert.Contains(problems, p => p.Contains(".nullable: allows null only beside a \"type\"", StringComparison.Ordinal));
            Assert.All(problems, p => Assert.Contains("warning ", p, StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("""{ "anyOf": [{ "type": "object", "nullable": true }, { "type": "array", "items": { "type": "string" } }] }""")]
    [InlineData("""{ "$ref": "#/components/schemas/N" }""")]
    public void Null_a_branch_or_a_reference_allows_by_the_text_is_an_error(string b)
    {
        foreach (var config in (string[])[Body, Results, InKey])
        {
            var (_, problems) = Infer(config, ("api.json", Api(OpenApi30, b).Replace("\"S\":", "\"N\": { \"type\": \"object\", \"nullable\": true }, \"S\":", StringComparison.Ordinal)));

            Assert.Contains("error HAR3", Assert.Single(problems), StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Null_a_keyword_beside_a_reference_may_refuse_is_no_error()
    {
        var (document, problems) = Infer(Column, ("plan.json", """{ "$ref": "api.json#/components/schemas/B", "type": "object" }"""), ("api.json", Api(OpenApi30, """{ "type": "object", "nullable": true }""")));

        Assert.NotNull(document);
        Assert.All(problems, p => Assert.Contains("warning ", p, StringComparison.Ordinal));
    }

    [Fact]
    public void A_nullable_row_is_a_row_and_its_nullable_column_may_be_null()
    {
        var (document, problems) = Infer(
            """ "procedures": { "shop.apply_plan": { "results": { "rowset": { "$ref": "api.json#/components/schemas/B" } }, "why": "a CLR procedure" } } """,
            ("api.json", Api(OpenApi30, """{ "type": "object", "nullable": true, "properties": { "a": { "type": "string", "nullable": true } } }""")));

        Assert.Empty(problems);
        Assert.True(Null(document!.Types.Values.SelectMany(t => t.Fields).Single(f => f.Name == "a")));
    }

    // ---- keywords and dialects -----------------------------------------------------------------------------------

    [Theory]
    [InlineData(OpenApi30, "", """{ "const": "x" }""", false)]
    [InlineData(OpenApi30, "", """{ "$schema": "http://json-schema.org/draft-07/schema#", "const": "x" }""", false)]
    [InlineData(Swagger, "", """{ "const": "x" }""", false)]
    [InlineData(Swagger, "", """{ "anyOf": [{ "enum": ["x"] }] }""", false)]
    [InlineData(Swagger, "", """{ "oneOf": [{ "enum": ["x"] }] }""", false)]
    [InlineData(Swagger, "", """{ "enum": ["x"] }""", true)]
    [InlineData(OpenApi31, "", """{ "const": "x" }""", true)]
    [InlineData(OpenApi31, "\"jsonSchemaDialect\": \"https://spec.openapis.org/oas/3.1/dialect/base\",", """{ "const": "x" }""", true)]
    [InlineData(OpenApi31, "\"jsonSchemaDialect\": \"http://json-schema.org/draft-07/schema#\",", """{ "const": "x" }""", true)]
    [InlineData(OpenApi31, "\"jsonSchemaDialect\": \"http://json-schema.org/draft-04/schema#\",", """{ "const": "x" }""", false)]
    [InlineData(OpenApi31, "\"jsonSchemaDialect\": \"http://json-schema.org/draft-04/schema#\",", """{ "$schema": "http://json-schema.org/draft-07/schema#", "const": "x" }""", true)]
    [InlineData(OpenApi31, "\"jsonSchemaDialect\": \"https://plans.example/dialect\",", """{ "$schema": "http://json-schema.org/draft-07/schema#", "const": "x" }""", true)]
    [InlineData(OpenApi31, "\"jsonSchemaDialect\": \"http://json-schema.org/draft-04/schema#\",", """{ "$ref": "part.json" }""", true)]
    [InlineData(OpenApi30, "", """{ "$ref": "part7.json" }""", true)]
    public void A_keyword_is_read_where_the_document_has_it(string version, string root, string b, bool read)
    {
        var (a, problems) = B(Api(version, b, root), ("part.json", """{ "const": "x" }"""), ("part7.json", $$"""{ "$schema": "{{Draft7}}", "const": "x" }"""));

        Assert.NotNull(a);
        Assert.Equal(read, a.Type is IrScalar { Facets.Values: not null });
        Assert.Equal(read ? 0 : 1, problems.Length);
        Assert.All(problems, p => Assert.Contains("is no keyword of", p, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(OpenApi31, "\"jsonSchemaDialect\": \"https://plans.example/dialect\",", "jsonSchemaDialect", Own)]
    [InlineData(OpenApi31, "\"jsonSchemaDialect\": 7,", "jsonSchemaDialect", "7")]
    [InlineData("\"openapi\": \"3.2.0\"", "", "openapi", "3.2.0")]
    [InlineData("\"openapi\": 3.0", "", "openapi", "3.0")]
    [InlineData("\"swagger\": \"1.2\"", "", "swagger", "1.2")]
    public void A_document_in_a_dialect_or_a_version_not_read_leaves_the_declaration_unused(string version, string root, string at, string named)
    {
        var (a, problems) = B(Api(version, """{ "type": "string" }""", root));

        Assert.Null(a);
        var problem = Assert.Single(problems);
        Assert.Contains($"warning HAR3153: {at}: names {named}", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_schema_s_own_dialect_does_not_make_an_unread_version_known() =>
        Assert.Null(B(Api("\"openapi\": \"3.2.0\"", $$"""{ "$schema": "{{Draft4}}", "type": "string" }""")).A);

    [Theory]
    [InlineData(OpenApi30)]
    [InlineData(OpenApi31)]
    [InlineData(Swagger)]
    public void Openapi_s_own_annotations_are_no_news(string version) =>
        Assert.Empty(B(Api(version, """{ "type": "string", "example": "x", "externalDocs": { "url": "https://plans.example" }, "xml": { "name": "b" }, "x-order": 1 }""")).Problems);

    [Fact]
    public void They_are_keywords_not_checked_in_a_plain_schema() =>
        Assert.Contains("HAR3151", Assert.Single(Infer(Column, ("plan.json", """{ "type": "object", "example": {}, "properties": {} }""")).Problems), StringComparison.Ordinal);

    // ---- a required key that may be left out ----------------------------------------------------------------------

    private const string Endpoint = """ "endpoints": [{ "url": "https://billing.example/plans", "method": "GET", "response": "api.json#/components/schemas/B" }] """;
    private const string Parameter = """ "parameters": { "shop.p.@plan": { "jsonSchema": "api.json#/components/schemas/B" } } """;

    /// <summary>Whether the key <c>a</c> is always there in what <paramref name="config"/> declares, as the config file is read.</summary>
    private static bool Always(string config, params (string Name, string Text)[] files)
    {
        using var dir = new TempDirectory();
        foreach (var (name, text) in files)
            dir.File(name, text);
        var read = ConfigReader.Read(Encoding.UTF8.GetBytes($"{{ {config} }}"), Path.Combine(dir.Path, "haruspex.json"), dir.Path).Expected();
        var fields = read.Columns.SelectMany(c => c.Types.Values).Concat(read.Parameters.SelectMany(p => p.Types.Values)).Concat(read.Endpoints.SelectMany(e => e.Types.Values))
            .SelectMany(t => t.Fields).Concat(read.Procedures.OfType<DeclaredResultsOverride>().SelectMany(p => p.Results.Types.Values).SelectMany(t => t.Fields));
        return Assert.Single(fields, f => f.Name == "a").Presence == IrPresence.Always;
    }

    private static string Marked(string mark) => $$"""{ "type": "object", "required": ["a"], "properties": { "a": { "type": "string", "{{mark}}": true } } }""";

    [Theory]
    [InlineData(OpenApi30, Endpoint, "writeOnly", false)]
    [InlineData(OpenApi30, Endpoint, "readOnly", true)]
    [InlineData(OpenApi30, Results, "writeOnly", false)]
    [InlineData(OpenApi30, Results, "readOnly", false)]
    [InlineData(OpenApi30, Parameter, "writeOnly", false)]
    [InlineData(OpenApi30, Parameter, "readOnly", false)]
    [InlineData(OpenApi30, Body, "writeOnly", false)]
    [InlineData(OpenApi30, Body, "readOnly", false)]
    [InlineData(OpenApi30, Body, "deprecated", true)]
    [InlineData(OpenApi31, Endpoint, "writeOnly", false)]
    [InlineData(OpenApi31, Endpoint, "readOnly", true)]
    [InlineData(OpenApi31, Body, "writeOnly", true)]
    [InlineData(OpenApi31, Body, "readOnly", true)]
    [InlineData(Swagger, Endpoint, "readOnly", true)]
    [InlineData(Swagger, Body, "readOnly", false)]
    [InlineData(Swagger, Body, "writeOnly", true)]
    public void A_required_key_only_read_or_only_written_may_be_left_out_where_the_document_says_so(string version, string config, string mark, bool always) =>
        Assert.Equal(always, Always(config, ("api.json", Api(version, Marked(mark)))));

    [Theory]
    [InlineData("""{ "type": "object", "required": ["a"], "properties": { "a": { "$ref": "#/components/schemas/W" } } }""", false)]
    [InlineData("""{ "type": "object", "required": ["a"], "properties": { "a": { "$ref": "#/components/schemas/S", "writeOnly": true } } }""", false)]
    [InlineData("""{ "type": "object", "required": ["a"], "properties": { "a": { "$ref": "part.json" } } }""", false)]
    [InlineData("""{ "type": "object", "required": ["a"], "properties": { "a": { "type": "string", "allOf": [{ "$ref": "part.json" }] } } }""", false)]
    [InlineData("""{ "type": "object", "required": ["a"], "properties": { "a": { "type": "string", "allOf": [{ "$ref": "missing.json" }] } } }""", false)]
    [InlineData("""{ "type": "object", "required": ["a"], "properties": { "a": { "anyOf": [{ "type": "string" }, { "type": "number", "writeOnly": true }] } } }""", false)]
    [InlineData("""{ "type": "object", "required": ["a"], "properties": { "a": { "type": "string" } }, "allOf": [{ "properties": { "a": { "writeOnly": true } } }] }""", false)]
    [InlineData("""{ "type": "object", "required": ["a"], "properties": { "a": { "type": "string" } }, "allOf": [{ "additionalProperties": { "writeOnly": true } }] }""", false)]
    [InlineData("""{ "type": "object", "required": ["a"], "properties": { "a": { "type": "string" } }, "patternProperties": { "^b": { "writeOnly": true } } }""", false)]
    [InlineData("""{ "type": "object", "required": ["a"], "properties": { "a": { "type": "string" }, "b": { "type": "string", "writeOnly": true } } }""", true)]
    [InlineData("""{ "type": "object", "required": ["a"], "properties": { "a": { "type": "string" } }, "additionalProperties": { "writeOnly": true } }""", true)]
    [InlineData("""{ "type": "object", "required": ["a"], "properties": { "a": { "type": "string", "writeOnly": false } } }""", true)]
    [InlineData("""{ "type": "object", "required": ["a"], "properties": { "a": { "type": "object", "properties": { "b": { "type": "string", "writeOnly": true } } } } }""", true)]
    [InlineData("""{ "properties": { "a": { "writeOnly": true } }, "anyOf": [{ "type": "object", "required": ["a"], "properties": { "a": { "type": "string" } } }] }""", false)]
    [InlineData("""{ "type": "object", "properties": { "o": { "type": "object", "required": ["a"], "properties": { "a": { "type": "string" } } } }, "allOf": [{ "properties": { "o": { "properties": { "a": { "writeOnly": true } } } } }] }""", false)]
    [InlineData("""{ "type": "array", "items": { "type": "object", "required": ["a"], "properties": { "a": { "type": "string" } } }, "allOf": [{ "items": { "properties": { "a": { "writeOnly": true } } } }] }""", false)]
    [InlineData("""{ "type": "object", "additionalProperties": { "type": "object", "required": ["a"], "properties": { "a": { "type": "string" } } }, "allOf": [{ "additionalProperties": { "properties": { "a": { "writeOnly": true } } } }] }""", false)]
    [InlineData("""{ "$ref": "#/components/schemas/B2" }""", false)]
    public void Any_schema_that_may_apply_to_the_key_may_say_so(string b, bool always)
    {
        var api = Api(OpenApi30, b).Replace("\"S\":", "\"W\": { \"type\": \"string\", \"writeOnly\": true }, \"B2\": { \"type\": \"object\", \"required\": [\"a\"], \"properties\": { \"a\": { \"$ref\": \"#/components/schemas/W\" } } }, \"S\":", StringComparison.Ordinal);

        Assert.Equal(always, Always(Endpoint, ("api.json", api), ("part.json", """{ "type": "string", "writeOnly": true }""")));
    }

    /// <summary>The keywords older drafts give a schema for some items or beside a key, read in a file that names the draft and in the document itself.</summary>
    [Theory]
    [InlineData("\"dependencies\": { \"a\": { \"properties\": { \"a\": { \"writeOnly\": true } } } }", false)]
    [InlineData("\"dependencies\": { \"a\": [\"b\"] }", true)]
    [InlineData("\"dependentSchemas\": { \"a\": { \"properties\": { \"a\": { \"writeOnly\": true } } } }", false)]
    public void A_schema_an_older_draft_s_keyword_applies_may_say_so(string beside, bool always)
    {
        const string Object = "\"type\": \"object\", \"required\": [\"a\"], \"properties\": { \"a\": { \"type\": \"string\" } }";
        Assert.Equal(always, Always(Endpoint, ("api.json", Api(OpenApi30, $$"""{ {{Object}}, "allOf": [{ "$ref": "part.json" }] }""")), ("part.json", $$"""{ "$schema": "{{Draft7}}", {{beside}} }""")));
        Assert.Equal(always, Always(Endpoint, ("api.json", Api(OpenApi31, $$"""{ {{Object}}, {{beside}} }""", $"\"jsonSchemaDialect\": \"{Draft7}\","))));
    }

    [Theory]
    [InlineData("\"items\": [{ \"properties\": { \"a\": { \"writeOnly\": true } } }]", false)]
    [InlineData("\"items\": [{}], \"additionalItems\": { \"properties\": { \"a\": { \"writeOnly\": true } } }", false)]
    [InlineData("\"items\": [{ \"properties\": { \"b\": { \"writeOnly\": true } } }], \"additionalItems\": false", true)]
    public void A_schema_an_older_draft_gives_some_items_may_say_so(string beside, bool always)
    {
        const string Array = "\"type\": \"array\", \"items\": { \"type\": \"object\", \"required\": [\"a\"], \"properties\": { \"a\": { \"type\": \"string\" } } }";
        Assert.Equal(always, Always(Endpoint, ("api.json", Api(OpenApi30, $$"""{ {{Array}}, "allOf": [{ "$ref": "part.json" }] }""")), ("part.json", $$"""{ "$schema": "{{Draft7}}", {{beside}} }""")));
        Assert.Equal(always, Always(Endpoint, ("api.json", Api(OpenApi31, $$"""{ {{Array}}, "allOf": [{ {{beside}} }] }""", $"\"jsonSchemaDialect\": \"{Draft7}\","))));
    }

    /// <summary>A file of schemas, whose own <c>required</c> stands, may hold two references into an OpenAPI document, where one's mark counts for the other's.</summary>
    [Theory]
    [InlineData("""{ "type": "object", "properties": { "o": { "$ref": "api.json#/components/schemas/B" } }, "allOf": [{ "properties": { "o": { "$ref": "api.json#/components/schemas/V" } } }] }""", false)]
    [InlineData("""{ "type": "object", "properties": { "o": { "$ref": "api.json#/components/schemas/B" } }, "allOf": [{ "properties": { "o": { "properties": { "a": { "writeOnly": true } } } } }] }""", false)]
    [InlineData("""{ "properties": { "a": { "writeOnly": true } }, "anyOf": [{ "$ref": "api.json#/components/schemas/B" }] }""", false)]
    [InlineData("""{ "type": "array", "items": { "$ref": "api.json#/components/schemas/B" }, "allOf": [{ "items": { "$ref": "api.json#/components/schemas/V" } }] }""", false)]
    [InlineData("""{ "type": "object", "additionalProperties": { "$ref": "api.json#/components/schemas/B" }, "allOf": [{ "additionalProperties": { "$ref": "api.json#/components/schemas/V" } }] }""", false)]
    [InlineData("""{ "type": "object", "properties": { "o": { "$ref": "api.json#/components/schemas/B" } }, "allOf": [{ "properties": { "p": { "$ref": "api.json#/components/schemas/V" } } }] }""", true)]
    [InlineData("""{ "type": "object", "required": ["a"], "properties": { "a": { "type": "string" } }, "allOf": [{ "$ref": "api.json#/components/schemas/V" }] }""", true)]
    public void A_mark_reaches_a_schema_through_a_file_of_schemas(string plan, bool always)
    {
        var api = Api(OpenApi30, """{ "type": "object", "required": ["a"], "properties": { "a": { "type": "string" } } }""").Replace("\"S\":", "\"V\": { \"type\": \"object\", \"properties\": { \"a\": { \"writeOnly\": true } } }, \"S\":", StringComparison.Ordinal);

        Assert.Equal(always, Always(Column, ("plan.json", plan), ("api.json", api)));
    }

    [Fact]
    public void A_file_of_schemas_reads_no_file_only_to_ask()
    {
        using var dir = new TempDirectory();
        dir.File("plan.json", """{ "type": "object", "required": ["a"], "properties": { "a": { "type": "string" } }, "allOf": [{ "$ref": "part.json" }] }""");
        dir.File("part.json", """{ "properties": { "a": { "writeOnly": true } } }""");

        var read = ConfigReader.Read(Encoding.UTF8.GetBytes($"{{ {Column} }}"), Path.Combine(dir.Path, "haruspex.json"), dir.Path).Expected();

        Assert.Equal(["plan.json"], Assert.Single(read.Columns).Record.Files.Keys);
    }

    [Fact]
    public void A_file_asked_only_whether_a_key_is_written_is_recorded_as_read()
    {
        using var dir = new TempDirectory();
        dir.File("api.json", Api(OpenApi30, """{ "type": "object", "required": ["a"], "properties": { "a": { "type": "string", "allOf": [{ "$ref": "part.json" }] } } }"""));
        dir.File("part.json", """{ "description": "a part" }""");

        var read = ConfigReader.Read(Encoding.UTF8.GetBytes($"{{ {Body} }}"), Path.Combine(dir.Path, "haruspex.json"), dir.Path).Expected();

        Assert.Equal(["api.json", "part.json"], Assert.Single(read.Columns).Record.Files.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_rowset_s_column_only_read_is_always_there()
    {
        var (document, problems) = Infer(
            """ "procedures": { "shop.apply_plan": { "results": { "rowset": { "$ref": "api.json#/components/schemas/B" } }, "why": "a CLR procedure" } } """,
            ("api.json", Api(OpenApi30, Marked("readOnly"))));

        Assert.Empty(problems);
        Assert.Equal(IrPresence.Always, document!.Types.Values.SelectMany(t => t.Fields).Single(f => f.Name == "a").Presence);
    }

    // ---- whether a schema allows a value -------------------------------------------------------------------------

    private static readonly string[] Names = ["plan.json", "api.json", "part.json"];

    private static bool? Allows(string schema, string value, string plan = """{ "$ref": "api.json#/components/schemas/B" }""")
    {
        using var dir = new TempDirectory();
        dir.File("plan.json", plan);
        dir.File("api.json", schema);
        dir.File("part.json", """{ "type": "string", "nullable": true }""");
        var files = new SchemaFiles(dir.Path, []);
        var documents = Names.Select(n => files.Load(dir.Path, n, new FileLocation(n), n, byUser: true) ?? throw new InvalidOperationException("The schema doesn't parse.")).ToList();
        return new DeclaredSchemaCheck(documents[0], documents[0].Root, "", documents.ToEquatableMap(d => d.File, d => d)).Allows(value);
    }

    [Theory]
    [InlineData(OpenApi30, """{ "type": "string", "nullable": true }""", "null", null)]
    [InlineData(OpenApi30, """{ "type": "string", "nullable": true }""", "\"x\"", true)]
    [InlineData(OpenApi30, """{ "type": "string", "nullable": true }""", "1", false)]
    [InlineData(OpenApi30, """{ "type": "string", "nullable": false }""", "null", false)]
    [InlineData(OpenApi30, """{ "$ref": "#/components/schemas/S", "nullable": true }""", "null", null)]
    [InlineData(OpenApi30, """{ "$ref": "#/components/schemas/S", "nullable": true }""", "1", false)]
    [InlineData(OpenApi30, """{ "not": { "type": "string", "nullable": true } }""", "null", null)]
    [InlineData(OpenApi30, """{ "$ref": "part.json" }""", "null", null)]
    [InlineData(OpenApi30, """{ "not": { "const": 1 } }""", "2", null)]
    [InlineData(OpenApi30, """{ "type": "integer" }""", "1.0", null)]
    [InlineData(OpenApi30, """{ "type": "string", "example": "y" }""", "\"x\"", true)]
    [InlineData(Swagger, """{ "anyOf": [{ "type": "string" }] }""", "1", null)]
    [InlineData(Swagger, """{ "not": { "type": "string" } }""", "\"x\"", null)]
    [InlineData(OpenApi31, """{ "type": "string", "nullable": true }""", "null", false)]
    [InlineData(OpenApi31, """{ "not": { "const": 1 } }""", "2", true)]
    [InlineData("\"openapi\": \"3.2.0\"", """{ "type": "string" }""", "\"x\"", null)]
    [InlineData(OpenApi30, """{ "type": "object", "required": ["a"], "properties": { "a": { "readOnly": true } } }""", "{}", null)]
    [InlineData(OpenApi30, """{ "type": "object", "required": ["a"], "properties": { "a": { "readOnly": true } } }""", """{ "a": 1 }""", true)]
    [InlineData(OpenApi30, """{ "not": { "type": "object", "required": ["a"], "properties": { "a": { "writeOnly": true } } } }""", "{}", null)]
    [InlineData(OpenApi30, """{ "type": "object", "required": ["a"], "properties": { "a": { "$ref": "#/components/schemas/S" } } }""", "{}", false)]
    [InlineData(OpenApi31, """{ "type": "object", "required": ["a"], "properties": { "a": { "readOnly": true } } }""", "{}", false)]
    public void Whether_a_schema_allows_a_value_is_answered_by_the_document_s_rules(string version, string b, string value, bool? expected) =>
        Assert.Equal(expected, Allows(Api(version, b), value));

    [Theory]
    [InlineData("""{ "properties": { "o": { "$ref": "api.json#/components/schemas/B" } }, "allOf": [{ "properties": { "o": { "properties": { "a": { "writeOnly": true } } } } }] }""", """{ "o": {} }""", null)]
    [InlineData("""{ "properties": { "a": { "writeOnly": true } }, "allOf": [{ "$ref": "api.json#/components/schemas/B" }] }""", "{}", null)]
    [InlineData("""{ "properties": { "b": { "writeOnly": true } }, "allOf": [{ "$ref": "api.json#/components/schemas/B" }] }""", "{}", false)]
    [InlineData("""{ "required": ["a"], "properties": { "a": { "writeOnly": true } }, "anyOf": [{ "$ref": "api.json#/components/schemas/S" }, {}] }""", "{}", false)]
    public void A_mark_in_a_file_of_schemas_counts_for_a_schema_it_refers_to(string plan, string value, bool? expected) =>
        Assert.Equal(expected, Allows(Api(OpenApi30, """{ "type": "object", "required": ["a"], "properties": { "a": { "type": "string" } } }"""), value, plan));
}
