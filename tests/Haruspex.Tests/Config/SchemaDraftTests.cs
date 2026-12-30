using System.Text;
using Haruspex.Cli;
using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Ir;

namespace Haruspex.Tests.Config;

/// <summary>
/// The draft of JSON Schema a schema file names in <c>$schema</c>, which each of its schemas is read by: a keyword the draft doesn't
/// have isn't read, and a declaration that reaches a schema in a dialect haruspex doesn't read isn't used. Why:
/// docs/decisions/0289-a-schema-is-read-by-the-draft-it-names.md.
/// </summary>
public class SchemaDraftTests
{
    private const string Draft3 = "http://json-schema.org/draft-03/schema#";
    private const string Draft4 = "http://json-schema.org/draft-04/schema#";
    private const string Draft6 = "http://json-schema.org/draft-06/schema#";
    private const string Draft7 = "http://json-schema.org/draft-07/schema#";
    private const string Draft201909 = "https://json-schema.org/draft/2019-09/schema";
    private const string Draft202012 = "https://json-schema.org/draft/2020-12/schema";
    private const string Own = "https://vocabulary.example/plan";

    private const string Sql = """
        CREATE SCHEMA shop;
        GO
        CREATE TABLE shop.plans (id int NOT NULL PRIMARY KEY, body nvarchar(max) NOT NULL);
        GO
        CREATE FUNCTION shop.get_plan(@id int) RETURNS nvarchar(max) AS EXTERNAL NAME PlanTools.[Plans].Get;
        GO
        CREATE PROCEDURE shop.apply_plan AS EXTERNAL NAME PlanTools.[Plans].Apply;
        GO
        """;

    private const string Read = "SELECT JSON_QUERY(p.body) AS body FROM shop.plans AS p FOR JSON PATH;";
    private const string Column = """ "columns": { "shop.plans.body": { "jsonSchema": "plan.json" } } """;

    /// <summary><c>shop.p</c>, whose body is <paramref name="body"/>, inferred with the config file's <paramref name="config"/> and the files beside it.</summary>
    private static (IrDocument Document, string[] Problems) Infer(string config, string body, params (string Name, string Text)[] files)
    {
        using var dir = new TempDirectory();
        dir.File("db/objects.sql", Sql);
        dir.File("db/p.sql", $"CREATE PROCEDURE shop.p @plan nvarchar(max) = NULL AS\n{body}");
        foreach (var (name, text) in files)
            dir.File(name, text);
        var project = SqlProject.Load(Path.Combine(dir.Path, "db"));
        var read = ConfigReader.Read(Encoding.UTF8.GetBytes($"{{ {config} }}"), Path.Combine(dir.Path, "haruspex.json"), dir.Path);
        var inferred = project.Infer(project.Procedures, read.Expected());

        // HAR4204 is the CLR procedure's, whose results nothing declares.
        return (inferred.Expected(), [.. read.Diagnostics.Concat(inferred.Diagnostics).Where(d => !d.ToString().Contains("HAR4204", StringComparison.Ordinal)).Select(d => d.ToString().Replace(DiagnosticFormatter.PathAsShown(dir.Path) + "/", "", StringComparison.Ordinal))]);
    }

    /// <summary>The type of the key <c>a</c> of the column's JSON, or of its JSON where it isn't an object, with the problems.</summary>
    private static (IrType Type, string[] Problems) A(string schema, params (string Name, string Text)[] files)
    {
        var (document, problems) = Infer(Column, Read, [("plan.json", schema), .. files]);
        return (Key(document, "a"), problems);
    }

    private static IrType Key(IrDocument document, string key)
    {
        var rows = Assert.IsType<IrArray>(document.Objects.Single(o => o.Id == "shop.p").Results![0].Type);
        var body = document.Types[Assert.IsType<IrRef>(rows.Items).Name].Fields.Single(f => f.Name == "body").Type;
        return body is IrRef named && document.Types[named.Name].Fields.FirstOrDefault(f => f.Name == key) is { } field ? field.Type : body;
    }

    /// <summary>An object schema of the draft <paramref name="draft"/> whose required key <c>a</c> has the schema <paramref name="a"/>.</summary>
    private static string Of(string draft, string a) =>
        $$"""{ "$schema": "{{draft}}", "type": "object", "required": ["a"], "properties": { "a": {{a}} } }""";

    private static bool HasValues(IrType type) => type is IrScalar { Facets.Values: not null };

    // ---- a keyword the draft doesn't have ------------------------------------------------------------------------

    [Theory]
    [InlineData(Draft4, false)]
    [InlineData(Draft6, true)]
    [InlineData(Draft7, true)]
    [InlineData(Draft201909, true)]
    [InlineData(Draft202012, true)]
    [InlineData("https://spec.openapis.org/oas/3.1/dialect/base", true)]
    public void Const_is_read_from_draft_6_on(string draft, bool read)
    {
        var (type, problems) = A(Of(draft, """{ "const": "x" }"""));

        Assert.Equal(read, HasValues(type));
        if (read)
            Assert.Empty(problems);
        else
            Assert.Equal((new IrAnyJson(), true), (type, Assert.Single(problems).Contains("warning HAR3151: properties.a.const: is no keyword of draft 4", StringComparison.Ordinal)));
    }

    [Fact]
    public void A_type_beside_a_const_draft_4_does_not_have_is_still_read()
    {
        Assert.Equal(new IrScalar(IrScalarKind.String, null, null), A(Of(Draft4, """{ "type": "string", "const": "x" }""")).Type);
        Assert.True(HasValues(A(Of(Draft4, """{ "enum": ["x"], "const": "y" }""")).Type));
    }

    [Theory]
    [InlineData(Draft4, """{ "type": "array", "items": false }""", false)]
    [InlineData(Draft6, """{ "type": "array", "items": false }""", true)]
    [InlineData(Draft7, """{ "type": "array", "items": false }""", true)]
    public void Items_false_allows_no_item_from_draft_6_on(string draft, string a, bool empty)
    {
        var (type, problems) = A(Of(draft, a));

        Assert.Equal(new IrArray(new IrAnyJson()) { MaxItems = empty ? 0 : null }, type);
        Assert.Equal(empty ? 0 : 1, problems.Length);
    }

    [Theory]
    [InlineData("true")]
    [InlineData("false")]
    [InlineData("""{ "anyOf": [{ "type": "string" }, true] }""")]
    public void True_or_false_as_a_schema_in_draft_4_is_any_json(string a)
    {
        var (type, problems) = A(Of(Draft4, a));

        Assert.Equal(new IrAnyJson(), type);
        Assert.Contains("draft 4", Assert.Single(problems), StringComparison.Ordinal);
    }

    [Fact]
    public void Draft_4_closes_an_object_with_additional_properties_false()
    {
        var (document, problems) = Infer(Column, Read, ("plan.json", $$"""{ "$schema": "{{Draft4}}", "type": "object", "properties": { "a": { "type": "string" } }, "additionalProperties": false }"""));

        Assert.Empty(problems);
        Assert.DoesNotContain(document.Types.Values, t => t.Open);
    }

    [Theory]
    [InlineData(Draft4, false)]
    [InlineData(Draft6, true)]
    [InlineData(Draft7, true)]
    public void A_number_as_an_exclusive_bound_is_read_from_draft_6_on(string draft, bool read)
    {
        var (document, problems) = Infer(
            """ "parameters": { "shop.p.@plan": { "jsonSchema": "plan.json" } } """,
            "SELECT 1 AS one;",
            ("plan.json", Of(draft, """{ "type": "number", "exclusiveMinimum": 0 }""")));

        Assert.Equal(read, document.Types.Values.SelectMany(t => t.Fields).Single(f => f.Name == "a").Type is IrScalar { Facets.Min: not null });
        Assert.Equal(read ? 0 : 1, problems.Length);
    }

    // ---- which $schema counts ------------------------------------------------------------------------------------

    [Theory]
    [InlineData("http://json-schema.org/draft-04/schema#")]
    [InlineData("http://json-schema.org/draft-04/schema")]
    [InlineData("https://json-schema.org/draft-04/schema#")]
    [InlineData("https://json-schema.org/draft-04/schema")]
    public void A_draft_is_named_with_http_or_https_and_with_or_without_a_hash(string draft) =>
        Assert.Equal(new IrAnyJson(), A(Of(draft, """{ "const": "x" }""")).Type);

    [Fact]
    public void A_schema_that_names_no_draft_is_read_as_2020_12()
    {
        var (type, problems) = A("""{ "type": "object", "properties": { "a": { "const": "x" } } }""");

        Assert.True(HasValues(type));
        Assert.Empty(problems);
    }

    [Theory]
    [InlineData(Draft4, Draft7, true)]
    [InlineData(Draft7, Draft4, false)]
    public void The_nearest_schema_that_names_a_draft_decides(string outer, string inner, bool read) =>
        Assert.Equal(read, HasValues(A(Of(outer, $$"""{ "$schema": "{{inner}}", "const": "x" }""")).Type));

    [Fact]
    public void A_schema_after_one_that_names_a_draft_of_its_own_is_read_by_the_outer_one()
    {
        var schema = $$"""{ "$schema": "{{Draft7}}", "type": "object", "properties": { "first": { "$schema": "{{Draft4}}", "type": "string" }, "a": { "const": "x" } } }""";

        Assert.True(HasValues(A(schema).Type));
    }

    [Fact]
    public void A_pointer_finds_the_draft_of_the_schemas_it_passes()
    {
        var (type, _) = A(
            """{ "type": "object", "properties": { "a": { "$ref": "parts.json#/definitions/part/properties/kind" } } }""",
            ("parts.json", $$"""{ "$schema": "{{Draft7}}", "definitions": { "part": { "$schema": "{{Draft4}}", "properties": { "kind": { "const": "x" } } } } }"""));

        Assert.Equal(new IrAnyJson(), type);
    }

    [Fact]
    public void A_file_a_reference_names_is_read_by_its_own_draft_and_not_the_referring_file_s()
    {
        Assert.Equal(new IrAnyJson(), A(Of(Draft7, """{ "$ref": "kind.json" }"""), ("kind.json", $$"""{ "$schema": "{{Draft4}}", "const": "x" }""")).Type);
        Assert.True(HasValues(A(Of(Draft4, """{ "$ref": "kind.json" }"""), ("kind.json", """{ "const": "x" }""")).Type));
    }

    [Theory]
    [InlineData(Draft4, false)]
    [InlineData(Draft7, true)]
    public void A_draft_beside_a_reference_at_the_root_counts(string draft, bool read) =>
        Assert.Equal(read, HasValues(A($$"""{ "$schema": "{{draft}}", "$ref": "#/definitions/plan", "definitions": { "plan": { "type": "object", "properties": { "a": { "const": "x" } } } } }""").Type));

    [Fact]
    public void A_property_named_schema_is_a_property()
    {
        var (type, problems) = A("""{ "type": "object", "properties": { "$schema": { "type": "string" }, "b": { "type": "string" }, "a": { "$ref": "#/properties/b" } } }""");

        Assert.Equal(new IrScalar(IrScalarKind.String, null, null), type);
        Assert.Empty(problems);
    }

    [Theory]
    [InlineData("""{ "$defs": { "$schema": { "type": "string" }, "b": { "type": "string" } } }""", "$defs/b")]
    [InlineData("""{ "parts": { "$schema": { "type": "string" }, "b": { "type": "string" } } }""", "parts/b")]
    [InlineData("""{ "default": { "$schema": "https://vocabulary.example/plan", "b": { "type": "string" } } }""", "default/b")]
    public void What_is_no_schema_names_no_draft(string parts, string place)
    {
        var (type, problems) = A("""{ "type": "object", "properties": { "a": { "$ref": "parts.json#/POINTER" } } }""".Replace("POINTER", place, StringComparison.Ordinal), ("parts.json", parts));

        Assert.Equal(new IrScalar(IrScalarKind.String, null, null), type);
        Assert.Empty(problems);
    }

    [Fact]
    public void A_string_counts_where_a_pointer_passes_what_may_be_a_schema() =>
        Assert.Equal(
            new IrAnyJson(),
            A("""{ "type": "object", "properties": { "a": { "$ref": "parts.json#/parts/one/kind" } } }""", ("parts.json", $$"""{ "parts": { "one": { "$schema": "{{Draft4}}", "kind": { "const": "x" } } } }""")).Type);

    [Fact]
    public void An_openapi_document_s_own_schema_is_an_editor_s()
    {
        var (type, problems) = A(
            """{ "type": "object", "properties": { "a": { "$ref": "service.json#/components/schemas/Kind" } } }""",
            ("service.json", $$"""{ "$schema": "{{Own}}", "openapi": "3.1.0", "components": { "schemas": { "Kind": { "type": "string" } } } }"""));

        Assert.Equal(new IrScalar(IrScalarKind.String, null, null), type);
        Assert.Empty(problems);
    }

    // ---- a dialect haruspex doesn't read -------------------------------------------------------------------------

    [Theory]
    [InlineData("\"https://vocabulary.example/plan\"")]
    [InlineData("\"http://json-schema.org/draft-03/schema#\"")]
    [InlineData("\"http://json-schema.org/draft-05/schema#\"")]
    [InlineData("\"http://json-schema.org/schema#\"")]
    [InlineData("\"http://json-schema.org/draft-07/hyper-schema#\"")]
    [InlineData("7")]
    public void A_column_whose_schema_names_a_dialect_not_read_holds_unknown_json(string dialect)
    {
        var (document, problems) = Infer(Column, Read, ("plan.json", $$"""{ "$schema": {{dialect}}, "type": "object", "properties": { "a": { "type": "string" } } }"""));

        Assert.Equal(new IrUnknownType(IrUnknownReason.JsonShapeUnknown), Key(document, "a"));
        Assert.Contains($"plan.json names {dialect.Trim('"')} in $schema", Assert.Single(document.Unknowns, u => u.Object == "shop.p").Detail, StringComparison.Ordinal);
        Assert.StartsWith("plan.json:1:3: warning HAR3153: $schema: ", Assert.Single(problems), StringComparison.Ordinal);
        Assert.Empty(document.Declarations.Columns);
        Assert.Empty(document.Overrides);
    }

    [Fact]
    public void A_column_read_plainly_is_json_text_whose_content_is_not_said()
    {
        var (document, _) = Infer(Column, "SELECT p.body FROM shop.plans AS p;", ("plan.json", $$"""{ "$schema": "{{Own}}", "type": "object" }"""));

        var row = Assert.IsType<IrArray>(document.Objects.Single(o => o.Id == "shop.p").Results![0].Type);
        Assert.Equal(new IrJsonText(null), document.Types[Assert.IsType<IrRef>(row.Items).Name].Fields[0].Type);
    }

    [Theory]
    [InlineData("""{ "type": "object", "properties": { "a": { "$ref": "kind.json" }, "b": { "type": "string" } } }""")]
    [InlineData("""{ "type": "object", "properties": { "b": { "$ref": "kind.json#/properties/c" } } }""")]
    [InlineData("""{ "anyOf": [{ "type": "string" }, { "$schema": "https://vocabulary.example/plan", "type": "null" }, { "type": "object" }] }""")]
    [InlineData("""{ "$ref": "kind.json" }""")]
    public void A_dialect_not_read_anywhere_a_declaration_reaches_leaves_it_unused(string schema)
    {
        var (type, problems) = A(schema, ("kind.json", $$"""{ "$schema": "{{Own}}", "type": "string", "properties": { "c": { "type": "string" } } }"""));

        Assert.IsType<IrUnknownType>(type);
        Assert.Contains("HAR3153", Assert.Single(problems), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "type": "any" }""")]
    [InlineData("false")]
    [InlineData("""{ "type": "array", "items": [{ "type": "string" }] }""")]
    [InlineData("""{ "$ref": "#/definitions/none" }""")]
    [InlineData("""{ "type": "string", "pattern": "^a" }""")]
    public void A_pointer_into_a_dialect_not_read_reads_nothing_there(string a)
    {
        var plan = $$"""{ "$schema": "{{Draft3}}", "definitions": { "a": {{a}} } }""";

        var (column, ofColumn) = Infer(""" "columns": { "shop.plans.body": { "jsonSchema": "plan.json#/definitions/a" } } """, Read, ("plan.json", plan));
        var (_, ofParameter) = Infer(""" "parameters": { "shop.p.@plan": { "jsonSchema": "plan.json#/definitions/a" } } """, "SELECT 1 AS one;", ("plan.json", plan));

        Assert.IsType<IrUnknownType>(Key(column, "a"));
        Assert.StartsWith("plan.json:1:3: warning HAR3153", Assert.Single(ofColumn), StringComparison.Ordinal);
        Assert.StartsWith("plan.json:1:3: warning HAR3153", Assert.Single(ofParameter), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("first", "second")]
    [InlineData("second", "first")]
    public void An_error_beside_a_dialect_not_read_is_reported_in_either_order(string unread, string wrong)
    {
        using var dir = new TempDirectory();
        dir.File("kind.json", $$"""{ "$schema": "{{Own}}" }""");
        var keys = new SortedDictionary<string, string>(StringComparer.Ordinal) { [unread] = "kind.json", [wrong] = "wrong.json" };
        dir.File("wrong.json", """{ "type": "any" }""");
        dir.File("plan.json", $$"""{ "type": "object", "properties": { {{string.Join(", ", keys.Select(k => $"\"{k.Key}\": {{ \"$ref\": \"{k.Value}\" }}"))}} } }""");

        var read = ConfigReader.Read(Encoding.UTF8.GetBytes($"{{ {Column} }}"), Path.Combine(dir.Path, "haruspex.json"), dir.Path);

        Assert.Single(read.Diagnostics, d => d.IsError);
        Assert.Single(read.Diagnostics, d => !d.IsError);
    }

    [Fact]
    public void A_dialect_not_read_where_no_reference_leads_changes_nothing()
    {
        var (type, problems) = A($$"""{ "$defs": { "unused": { "$schema": "{{Own}}" } }, "type": "object", "properties": { "a": { "type": "string" } } }""");

        Assert.Equal(new IrScalar(IrScalarKind.String, null, null), type);
        Assert.Empty(problems);
    }

    [Fact]
    public void A_parameter_or_a_clr_function_whose_schema_names_a_dialect_not_read_is_as_if_not_declared()
    {
        const string Body = "SELECT shop.get_plan(1) AS body, JSON_QUERY(@plan) AS sent;";
        var plan = $$"""{ "$schema": "{{Own}}", "type": "object", "properties": { "a": { "type": "string" } } }""";

        var (declared, problems) = Infer(""" "parameters": { "shop.p.@plan": { "jsonSchema": "plan.json" } }, "functions": { "shop.get_plan": { "jsonSchema": "plan.json" } } """, Body, ("plan.json", plan));
        var (undeclared, _) = Infer("", Body);

        Assert.Equal(IrJsonWriter.Write(undeclared), IrJsonWriter.Write(declared));
        Assert.NotEmpty(problems);
        Assert.All(problems, p => Assert.Contains("HAR3153", p, StringComparison.Ordinal));
    }

    /// <summary>The problems of declaring results under <c>procedures</c> for one that isn't selected, where only <c>shop.p</c> is, and whether the run goes on.</summary>
    private static (bool Inferred, string[] Problems) Unselected(string procedure, string dialect, string beside = "")
    {
        using var dir = new TempDirectory();
        dir.File("db/objects.sql", Sql);
        dir.File("db/p.sql", $"CREATE PROCEDURE shop.p AS EXEC {procedure};");
        var project = SqlProject.Load(Path.Combine(dir.Path, "db"));
        var config = $$"""{ "procedures": { "{{procedure}}": { {{beside}} "why": "it sends one row", "results": { "rowset": { "$schema": "{{dialect}}", "type": "object", "properties": { "a": { "type": "integer" } } } } } } }""";
        var read = ConfigReader.Read(Encoding.UTF8.GetBytes(config), Path.Combine(dir.Path, "haruspex.json"), dir.Path);
        var inferred = project.Infer([.. project.Procedures.Where(p => p.ToString() == "shop.p")], read.Expected());
        return (inferred is Succeeded<IrDocument>, [.. read.Diagnostics.Concat(inferred.Diagnostics).Select(d => d.Code.ToString()).Where(c => c != "HAR4204")]);
    }

    [Theory]
    [InlineData("sys.sp_who")]
    [InlineData("shop.apply_plan")]
    public void Results_in_a_dialect_not_read_do_nothing_for_a_procedure_not_selected(string procedure)
    {
        var (inferred, problems) = Unselected(procedure, Own);

        Assert.True(inferred);
        Assert.Equal(["HAR3153"], problems);
        Assert.True(Unselected(procedure, "http://json-schema.org/draft-07/schema#").Inferred);
    }

    [Theory]
    [InlineData("sys.sp_who", "\"name\": \"Who\",", "HAR4101")]
    [InlineData("shop.apply_plan", "\"name\": \"Apply\",", "HAR4102")]
    [InlineData("shop.apply_plan", "\"sets\": [\"rows\"],", "HAR4102")]
    public void A_name_beside_them_is_refused_for_a_procedure_not_selected_as_beside_any_results(string procedure, string beside, string code)
    {
        Assert.Equal(["HAR3153", code], Unselected(procedure, Own, beside).Problems);
        Assert.Equal([code], Unselected(procedure, "http://json-schema.org/draft-07/schema#", beside).Problems);
    }

    [Theory]
    [InlineData(""" "results": { "json": "plan.json" }, "why": "a CLR procedure" """)]
    [InlineData(""" "results": { "rowset": "plan.json" }, "why": "a CLR procedure", "name": "ApplyPlan" """)]
    [InlineData(""" "results": { "rowset": { "$schema": "https://vocabulary.example/plan", "row": {} } }, "why": "a CLR procedure" """)]
    [InlineData(""" "results": { "json": { "$schema": "https://vocabulary.example/plan", "type": "object" } }, "why": "a CLR procedure" """)]
    public void Results_whose_schema_names_a_dialect_not_read_are_as_if_not_declared(string entry)
    {
        var (document, problems) = Infer($$""" "procedures": { "shop.apply_plan": { {{entry}} } } """, "EXEC shop.apply_plan;", ("plan.json", $$"""{ "$schema": "{{Own}}", "type": "object", "properties": { "a": { "type": "string" } } }"""));

        Assert.All(document.Objects, o => Assert.Null(o.Results));
        Assert.DoesNotContain(document.Overrides, o => o.Setting == IrOverrideSetting.Results);
        Assert.Contains(problems, p => p.Contains("HAR3153", StringComparison.Ordinal));
        if (entry.Contains("ApplyPlan", StringComparison.Ordinal))
            Assert.Contains(document.Objects, o => o.Name == "ApplyPlan");
    }

    [Fact]
    public void An_endpoint_whose_schema_names_a_dialect_not_read_has_an_unknown_response()
    {
        var (document, problems) = Infer(
            """ "endpoints": [{ "url": "https://billing.example/plans", "method": "GET", "response": "plan.json" }] """,
            """
            DECLARE @response nvarchar(max);
            EXEC sys.sp_invoke_external_rest_endpoint @url = N'https://billing.example/plans', @method = N'GET', @headers = N'{"Accept":"application/json"}', @response = @response OUTPUT;
            SELECT JSON_QUERY(@response, '$.result') AS body FOR JSON PATH;
            """,
            ("plan.json", $$"""{ "$schema": "{{Own}}", "type": "object" }"""));

        Assert.IsType<IrUnknownType>(Key(document, "a"));
        Assert.Contains($"plan.json names {Own} in $schema", Assert.Single(document.Unknowns, u => u.Object == "shop.p").Detail, StringComparison.Ordinal);
        Assert.Contains("HAR3153", Assert.Single(problems), StringComparison.Ordinal);
        Assert.Empty(document.Declarations.Endpoints);
    }

    [Fact]
    public void The_sql_s_own_declaration_is_read_by_the_draft_too()
    {
        const string Annotation = "EXEC sp_addextendedproperty N'haruspex.jsonSchema', N'plan.json', N'SCHEMA', N'shop', N'TABLE', N'plans', N'COLUMN', N'body';";

        var (document, problems) = Infer("", Read, ("db/annotation.sql", Annotation), ("plan.json", $$"""{ "$schema": "{{Own}}", "type": "object" }"""));

        Assert.IsType<IrUnknownType>(Key(document, "a"));
        Assert.Contains("HAR3153", Assert.Single(problems), StringComparison.Ordinal);
    }

    [Fact]
    public void Results_declared_in_the_sql_in_a_dialect_not_read_are_as_if_not_declared()
    {
        const string Annotation = "EXEC sp_addextendedproperty N'haruspex.results', N'results.json', N'SCHEMA', N'shop', N'PROCEDURE', N'apply_plan';";

        var (document, problems) = Infer("", "EXEC shop.apply_plan;", ("db/annotation.sql", Annotation), ("results.json", $$"""{ "results": { "json": { "$schema": "{{Own}}", "type": "object" } }, "why": "a CLR procedure" }"""));

        Assert.All(document.Objects, o => Assert.Null(o.Results));
        Assert.Contains(problems, p => p.Contains("HAR3153", StringComparison.Ordinal));
    }

    // ---- whether a schema allows a value -------------------------------------------------------------------------

    private static bool? Allows(string schema, string value)
    {
        using var dir = new TempDirectory();
        dir.File("plan.json", schema);
        var file = Path.GetFullPath(Path.Combine(dir.Path, "plan.json"));
        var document = new SchemaFiles(dir.Path, []).Load(dir.Path, "plan.json", new FileLocation(file), "plan.json", byUser: true) ?? throw new InvalidOperationException("The schema doesn't parse.");
        return new DeclaredSchemaCheck(document, document.Root, "", new Dictionary<string, SchemaDocument> { [file] = document }.ToEquatableMap(d => d.Key, d => d.Value)).Allows(value);
    }

    [Theory]
    [InlineData(Draft4, "\"type\": \"integer\"", "1", true)]
    [InlineData(Draft4, "\"type\": \"integer\"", "-12", true)]
    [InlineData(Draft4, "\"type\": \"integer\"", "1.0", null)]
    [InlineData(Draft4, "\"type\": \"integer\"", "1e2", null)]
    [InlineData(Draft4, "\"type\": \"integer\"", "1.5", false)]
    [InlineData(Draft6, "\"type\": \"integer\"", "1.0", true)]
    [InlineData(Draft4, "\"not\": { \"const\": 1 }", "2", null)]
    [InlineData(Draft6, "\"not\": { \"const\": 1 }", "2", true)]
    [InlineData(Draft4, "\"exclusiveMinimum\": 0", "1", null)]
    [InlineData(Draft6, "\"exclusiveMinimum\": 0", "1", true)]
    [InlineData(Draft4, "\"items\": false", "[1]", null)]
    [InlineData(Draft6, "\"items\": false", "[1]", false)]
    [InlineData(Draft4, "\"additionalProperties\": false", "{ \"a\": 1 }", false)]
    [InlineData(Draft6, "\"if\": { \"type\": \"number\" }, \"then\": false", "1", null)]
    [InlineData(Draft7, "\"if\": { \"type\": \"number\" }, \"then\": false", "1", false)]
    [InlineData(Draft7, "\"not\": { \"dependentRequired\": { \"a\": [\"b\"] } }", "{ \"a\": 1 }", null)]
    [InlineData(Draft201909, "\"not\": { \"dependentRequired\": { \"a\": [\"b\"] } }", "{ \"a\": 1 }", true)]
    [InlineData(Draft201909, "\"prefixItems\": [{ \"type\": \"string\" }], \"items\": { \"type\": \"number\" }", "[\"x\", 1]", null)]
    [InlineData(Draft202012, "\"prefixItems\": [{ \"type\": \"string\" }], \"items\": { \"type\": \"number\" }", "[\"x\", 1]", true)]
    [InlineData(Draft3, "\"type\": \"string\"", "\"x\"", null)]
    [InlineData(Draft7, "\"properties\": { \"a\": { \"$schema\": \"http://json-schema.org/draft-04/schema#\", \"const\": 1 } }", "{ \"a\": 1 }", null)]
    [InlineData(Draft4, "\"definitions\": { \"n\": { \"type\": \"integer\" } }, \"items\": { \"$ref\": \"#/definitions/n\" }", "[1.0]", null)]
    public void Whether_a_schema_allows_a_value_is_answered_by_its_draft(string draft, string keywords, string value, bool? expected) =>
        Assert.Equal(expected, Allows($$"""{ "$schema": "{{draft}}", {{keywords}} }""", value));
}
