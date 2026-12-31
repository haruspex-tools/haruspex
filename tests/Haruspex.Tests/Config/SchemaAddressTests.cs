using System.Text;
using Haruspex.Cli;
using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Ir;

namespace Haruspex.Tests.Config;

/// <summary>
/// The address a schema gives itself in <c>$id</c> (<c>id</c> in draft 4): a pointer under it starts there and not at the file's root,
/// and a reference haruspex can't be sure of leaves the declaration unused. Why:
/// docs/decisions/0291-a-pointer-starts-at-the-nearest-schema-with-an-address.md.
/// </summary>
public class SchemaAddressTests
{
    private const string Draft4 = "http://json-schema.org/draft-04/schema#";
    private const string Draft6 = "http://json-schema.org/draft-06/schema#";
    private const string Draft7 = "http://json-schema.org/draft-07/schema#";
    private const string Draft201909 = "https://json-schema.org/draft/2019-09/schema";
    private const string Draft202012 = "https://json-schema.org/draft/2020-12/schema";

    /// <summary>The scalar <c>a</c> of the column's JSON has, null where the column's JSON isn't known, with the problems found.</summary>
    private static (IrScalarKind? A, string[] Problems) A(string schema, params (string Name, string Text)[] files) => At("plan.json", schema, files);

    private static (IrScalarKind? A, string[] Problems) At(string reference, string schema, params (string Name, string Text)[] files)
    {
        using var dir = new TempDirectory();
        dir.File("db/objects.sql", """
            CREATE SCHEMA shop;
            GO
            CREATE TABLE shop.plans (id int NOT NULL PRIMARY KEY, body nvarchar(max) NOT NULL);
            GO
            CREATE PROCEDURE shop.p AS SELECT JSON_QUERY(p.body) AS body FROM shop.plans AS p FOR JSON PATH;
            """);
        dir.File("plan.json", schema);
        foreach (var (name, text) in files)
            dir.File(name, text);
        var project = SqlProject.Load(Path.Combine(dir.Path, "db"));
        var read = ConfigReader.Read(Encoding.UTF8.GetBytes($$"""{ "columns": { "shop.plans.body": { "jsonSchema": "{{reference}}" } } }"""), Path.Combine(dir.Path, "haruspex.json"), dir.Path);
        string[] problems = [.. read.Diagnostics.Select(d => d.ToString().Replace(DiagnosticFormatter.PathAsShown(dir.Path) + "/", "", StringComparison.Ordinal))];
        if (read.Diagnostics.Any(d => d.IsError))
            return (null, problems);
        var document = project.Infer(project.Procedures, read.Expected()).Expected();
        var rows = Assert.IsType<IrArray>(document.Objects.Single(o => o.Id == "shop.p").Results![0].Type);
        var body = document.Types[Assert.IsType<IrRef>(rows.Items).Name].Fields.Single(f => f.Name == "body").Type;
        if (body is not IrRef named)
            return (null, problems);
        return (Assert.IsType<IrScalar>(document.Types[named.Name].Fields.Single(f => f.Name == "a").Type).Kind, problems);
    }

    /// <summary>A file whose root holds a string <c>s</c>, and <c>in</c>, whose own <c>s</c> is a number and whose key <c>a</c> refers to <c>#/definitions/s</c>.</summary>
    private static string Two(string draft, string address) =>
        $$"""
        { "$schema": "{{draft}}", "definitions": {
            "s": { "type": "string" },
            "in": { {{address}}, "type": "object", "required": ["a"], "properties": { "a": { "$ref": "#/definitions/s" } }, "definitions": { "s": { "type": "number" } } } },
          "$ref": "#/definitions/in" }
        """;

    private static void Unread((IrScalarKind? A, string[] Problems) read, string why)
    {
        Assert.Null(read.A);
        var problem = Assert.Single(read.Problems);
        Assert.Contains("warning HAR3153", problem, StringComparison.Ordinal);
        Assert.Contains(why, problem, StringComparison.Ordinal);
    }

    // ---- where a pointer starts ----------------------------------------------------------------------------------

    [Theory]
    [InlineData(Draft4, "\"id\": \"in.json\"", IrScalarKind.Number)]
    [InlineData(Draft4, "\"id\": \"in.json#item\"", IrScalarKind.Number)]
    [InlineData(Draft4, "\"id\": \"#item\"", IrScalarKind.String)]
    [InlineData(Draft4, "\"$id\": \"in.json\"", IrScalarKind.String)]
    [InlineData(Draft6, "\"$id\": \"in.json\"", IrScalarKind.Number)]
    [InlineData(Draft6, "\"$id\": \"#item\"", IrScalarKind.String)]
    [InlineData(Draft7, "\"$id\": \"in.json\"", IrScalarKind.Number)]
    [InlineData(Draft7, "\"$id\": \"https://plans.example/in.json\"", IrScalarKind.Number)]
    [InlineData(Draft7, "\"$id\": \"urn:example:in\"", IrScalarKind.Number)]
    [InlineData(Draft7, "\"$id\": \"#item\"", IrScalarKind.String)]
    [InlineData(Draft7, "\"id\": \"in.json\"", IrScalarKind.String)]
    [InlineData(Draft201909, "\"$id\": \"in.json\"", IrScalarKind.Number)]
    [InlineData(Draft201909, "\"$id\": \"in.json#\"", IrScalarKind.Number)]
    [InlineData(Draft202012, "\"$id\": \"in.json\"", IrScalarKind.Number)]
    [InlineData(Draft202012, "\"$comment\": \"in.json\"", IrScalarKind.String)]
    public void A_pointer_starts_at_the_nearest_schema_with_an_address(string draft, string address, IrScalarKind kind)
    {
        var (a, problems) = A(Two(draft, address));

        Assert.Equal(kind, a);

        // Only draft 4 has "id", so elsewhere it is a keyword haruspex doesn't check.
        Assert.Equal(draft != Draft4 && address.StartsWith("\"id\"", StringComparison.Ordinal) ? 1 : 0, problems.Length);
    }

    [Theory]
    [InlineData(Draft7, IrScalarKind.String)]
    [InlineData(Draft201909, IrScalarKind.Number)]
    [InlineData(Draft202012, IrScalarKind.Number)]
    public void An_address_beside_a_reference_counts_from_2019_09_on(string draft, IrScalarKind kind) =>
        Assert.Equal((kind, 0), Counted(A($$"""
            { "$schema": "{{draft}}", "definitions": { "s": { "type": "string" } }, "type": "object", "required": ["a"],
              "properties": { "a": { "$id": "in.json", "definitions": { "s": { "type": "number" } }, "$ref": "#/definitions/s" } } }
            """)));

    [Theory]
    [InlineData("""{ "$ref": "#/$defs/in/$defs/w" }""", IrScalarKind.Number)]
    [InlineData("""{ "$ref": "#/$defs/in/$defs/s" }""", IrScalarKind.Number)]
    [InlineData("""{ "$ref": "#/$defs/s" }""", IrScalarKind.String)]
    [InlineData("""{ "$ref": "#/$defs/in/$defs/deep/$defs/w" }""", IrScalarKind.Boolean)]
    [InlineData("""{ "$ref": "#/$defs/in/$defs/%64eep/$defs/w" }""", IrScalarKind.Boolean)]
    public void A_pointer_that_crosses_an_address_names_the_schema_there_and_what_is_there_is_read_from_the_nearest(string a, IrScalarKind kind) =>
        Assert.Equal((kind, 0), Counted(A($$"""
            { "$defs": { "s": { "type": "string" }, "in": { "$id": "in.json", "$defs": {
                "s": { "type": "number" }, "w": { "$ref": "#/$defs/s" },
                "deep": { "$id": "deep.json", "$defs": { "s": { "type": "boolean" }, "w": { "$ref": "#/$defs/s" } } } } } },
              "type": "object", "required": ["a"], "properties": { "a": {{a}} } }
            """)));

    [Fact]
    public void A_declaration_s_own_pointer_crosses_an_address_too() =>
        Assert.Equal((IrScalarKind.Number, 0), Counted(At("plan.json#/$defs/in/$defs/o", """
            { "$defs": { "s": { "type": "string" }, "in": { "$id": "in.json", "$defs": { "s": { "type": "number" },
              "o": { "type": "object", "required": ["a"], "properties": { "a": { "$ref": "#/$defs/s" } } } } } } }
            """)));

    [Fact]
    public void After_a_schema_with_an_address_the_file_s_root_is_the_start_again() =>
        Assert.Equal((IrScalarKind.String, 0), Counted(A("""
            { "$defs": { "s": { "type": "string" } }, "type": "object", "required": ["a"], "properties": {
                "0": { "$id": "in.json", "$defs": { "s": { "type": "number" } }, "$ref": "#/$defs/s" }, "a": { "$ref": "#/$defs/s" } } }
            """)));

    [Fact]
    public void The_draft_of_a_schema_with_an_address_is_the_one_its_pointers_are_read_by()
    {
        var (a, problems) = A($$"""
            { "$defs": { "in": { "$schema": "{{Draft4}}", "id": "in.json", "definitions": { "s": { "type": "number", "const": 1 } }, "properties": { "x": { "$ref": "#/definitions/s" } } } },
              "type": "object", "required": ["a"], "properties": { "a": { "$ref": "#/$defs/in/properties/x" } } }
            """);

        Assert.Equal(IrScalarKind.Number, a);
        Assert.Contains("const: is no keyword of draft 4", Assert.Single(problems), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "type": "object", "required": ["a"], "properties": { "$id": { "type": "string" }, "a": { "$ref": "#/$defs/s" } }, "$defs": { "s": { "type": "string" } } }""")]
    [InlineData("""{ "type": "object", "required": ["a"], "default": { "$id": "" }, "properties": { "a": { "$ref": "#/$defs/s" } }, "$defs": { "s": { "type": "string" } } }""")]
    [InlineData("""{ "$id": "https://plans.example/plan.json", "type": "object", "required": ["a"], "properties": { "a": { "$ref": "#/$defs/s" } }, "$defs": { "s": { "type": "string" } } }""")]
    [InlineData("""{ "$id": "https://plans.example/plan.json", "type": "object", "required": ["a"], "properties": { "a": { "$ref": "s.json" } } }""")]
    [InlineData("""{ "type": "object", "required": ["a"], "properties": { "a": { "$ref": "plan.json#/$defs/s" } }, "$defs": { "s": { "type": "string" } } }""")]
    public void A_key_or_a_value_named_id_and_a_file_s_own_address_move_no_pointer_and_no_file(string schema) =>
        Assert.Equal((IrScalarKind.String, 0), Counted(A(schema, ("s.json", """{ "type": "string" }"""))));

    private static (IrScalarKind? A, int Problems) Counted((IrScalarKind? A, string[] Problems) read) => (read.A, read.Problems.Length);

    // ---- what isn't read -----------------------------------------------------------------------------------------

    private const string Other = """{ "type": "object", "required": ["a"], "properties": { "a": { "type": "string" } }, "$defs": { "s": { "type": "string" } } }""";

    [Theory]
    [InlineData("""{ "$defs": { "in": { "$id": "sub/in.json", "$ref": "other.json" } }, "$ref": "#/$defs/in" }""")]
    [InlineData("""{ "$defs": { "in": { "$id": "in.json", "$ref": "other.json#/$defs/s" } }, "type": "object", "properties": { "a": { "$ref": "#/$defs/in" } } }""")]
    public void A_file_named_under_an_address_is_not_looked_for(string schema) =>
        Unread(A(schema, ("other.json", Other)), "from a schema with an address of its own");

    // ---- a schema the file holds under the address ----------------------------------------------------------------

    /// <summary>A schema of an object whose key <c>a</c> is a number, where <see cref="Other"/>'s is a string; the first part of it, to follow an address.</summary>
    private const string Number = """ "type": "object", "required": ["a"], "properties": { "a": { "type": "number" } } """;

    /// <summary>The schema held is read, whether or not a file of the name is beside it; where one is, a warning says it isn't read.</summary>
    [Theory]
    [InlineData(Draft4, "id", "https://plans.example/other.json", "https://plans.example/other.json", false)]
    [InlineData(Draft4, "id", "urn:example:other", "urn:example:other", false)]
    [InlineData(Draft6, "$id", "other.json", "other.json", true)]
    [InlineData(Draft6, "$id", "https://plans.example/other.json", "https://plans.example/other.json", false)]
    [InlineData(Draft7, "$id", "other.json", "other.json", true)]
    [InlineData(Draft7, "$id", "other.json#", "other.json", true)]
    [InlineData(Draft7, "$id", "urn:example:other", "urn:example:other#", false)]
    [InlineData(Draft201909, "$id", "other.json", "./other.json", true)]
    [InlineData(Draft201909, "$id", "https://plans.example/other.json", "https://plans.example/other.json", false)]
    [InlineData(Draft202012, "$id", "other.json", "other.json", true)]
    [InlineData(Draft202012, "$id", "x/../other.json", "./other.json", true)]
    [InlineData(Draft202012, "$id", "HTTPS://Plans.Example:443/other.json", "https://plans.example/other.json", false)]
    [InlineData(Draft202012, "$id", "%7E1.json", "~1.json", false)]
    [InlineData(Draft202012, "$id", "a%2fb.json", "a%2Fb.json", true)]
    [InlineData(Draft202012, "$id", "%c3%a9.json", "%C3%A9.json", false)]
    [InlineData(Draft202012, "$id", "\u00e9.json", "\u00e9.json", false)]
    [InlineData(Draft202012, "$id", "a\\\\b.json", "a\\\\b.json", null)]
    public void A_reference_by_the_address_of_a_schema_in_the_file_reads_that_schema(string draft, string keyword, string address, string reference, bool? beside)
    {
        var (a, problems) = A(
            $$"""{ "$schema": "{{draft}}", "definitions": { "x": { "{{keyword}}": "{{address}}", "type": "number" } }, "type": "object", "required": ["a"], "properties": { "a": { "$ref": "{{reference}}" } } }""",
            ("other.json", Other), ("a/b.json", Other));

        Assert.Equal(IrScalarKind.Number, a);

        // On Windows, and only there, "a\b.json" names a file in a folder.
        if (beside ?? OperatingSystem.IsWindows())
            Assert.Contains("warning HAR3154", Assert.Single(problems), StringComparison.Ordinal);
        else
            Assert.Empty(problems);
    }

    [Theory]
    [InlineData("""{ "$id": "https://plans.example/plan.json", "$defs": { "x": { "$id": "part.json", NUMBER } }, "$ref": "part.json" }""")]
    [InlineData("""{ "$id": "https://plans.example/plan.json", "$defs": { "x": { "$id": "part.json", NUMBER } }, "$ref": "https://plans.example/part.json" }""")]
    [InlineData("""{ "$id": "https://plans.example/plan.json", "$defs": { "x": { "$id": "/part.json", NUMBER } }, "$ref": "//plans.example/part.json" }""")]
    [InlineData("""{ "$defs": { "x": { "$id": "part.json", "$defs": { "o": { NUMBER } } } }, "$ref": "part.json#/$defs/o" }""")]
    [InlineData("""{ "$defs": { "o": { "$id": "sub/o.json", "$defs": { "x": { "$id": "../part.json", NUMBER } } } }, "$ref": "part.json" }""")]
    [InlineData("""{ "$defs": { "o": { "$id": "sub/o.json", "$ref": "../part.json" }, "x": { "$id": "part.json", NUMBER } }, "$ref": "sub/o.json" }""")]
    [InlineData("""{ "$defs": { "n": { NUMBER }, "o": { "$id": "sub/o.json", "$ref": "../plan.json#/$defs/n" } }, "$ref": "sub/o.json" }""")]
    [InlineData("""{ "$id": "https://plans.example/plan.json", "$defs": { "n": { NUMBER } }, "$ref": "https://plans.example/plan.json#/$defs/n" }""")]
    [InlineData("""{ "$id": "https://plans.example/part.json", "$defs": { "n": { NUMBER } }, "$ref": "part.json#/$defs/n" }""")]
    [InlineData("""{ "$id": "urn:example:plan", "$defs": { "n": { NUMBER } }, "$ref": "urn:example:plan#/$defs/n" }""")]
    [InlineData("""{ "$defs": { "x": { "$id": "part.json", "$defs": { "s": { "type": "number" } }, "type": "object", "required": ["a"], "properties": { "a": { "$ref": "#/$defs/s" } } }, "s": { "type": "string" } }, "$ref": "part.json" }""")]
    [InlineData("""{ "$schema": "https://vocabulary.example/book", "$defs": { "x": { "$schema": "http://json-schema.org/draft-07/schema#", "$id": "part.json", NUMBER } }, "$ref": "part.json" }""", false)]
    [InlineData("""{ "$defs": { "x": { "$schema": "http://json-schema.org/draft-04/schema#", "id": "part.json", NUMBER } }, "$ref": "part.json" }""")]
    public void A_schema_is_found_by_its_address_from_wherever_a_reference_is(string schema, bool read = true)
    {
        var (a, problems) = A(schema.Replace("NUMBER", Number, StringComparison.Ordinal));

        Assert.Equal(read ? IrScalarKind.Number : null, a);
        Assert.Equal(read ? 0 : 1, problems.Length);
    }

    [Fact]
    public void A_schema_in_an_openapi_3_1_document_s_components_is_found_by_its_address() =>
        Assert.Equal((IrScalarKind.Number, 0), Counted(At("api.json#/components/schemas/P", "{}", ("api.json", $$"""
            { "openapi": "3.1.0", "components": { "schemas": { "P": { "$ref": "https://plans.example/n.json" }, "N": { "$id": "https://plans.example/n.json", {{Number}} } } } }
            """))));

    [Theory]
    [InlineData("""{ "openapi": "3.1.0", "components": { "schemas": { "P": { "$ref": "other.json" } }, "responses": { "N": { "$id": "other.json" } } } }""")]
    [InlineData("""{ "openapi": "3.1.0", "components": { "schemas": { "P": { "$ref": "other.json" }, "N": { "example": { "$id": "other.json" } } } } }""")]
    public void An_address_elsewhere_in_an_openapi_3_1_document_is_not_sure(string document) =>
        Unread(At("api.json#/components/schemas/P", "{}", ("api.json", document), ("other.json", Other)), "the address of a schema in the same file too");

    [Fact]
    public void An_openapi_3_0_document_s_reference_is_to_the_file() =>
        Assert.Equal((IrScalarKind.String, 0), Counted(At("api.json#/components/schemas/P", "{}", ("other.json", Other), ("api.json", $$"""
            { "openapi": "3.0.3", "components": { "schemas": { "P": { "$ref": "other.json" }, "N": { "$id": "other.json", {{Number}} } } } }
            """))));

    /// <summary>Up to draft 7 what stands beside a <c>$ref</c> says nothing, so a schema there isn't sure to be one, at any depth.</summary>
    [Theory]
    [InlineData(Draft4, "id", false)]
    [InlineData(Draft6, "$id", false)]
    [InlineData(Draft7, "$id", false)]
    [InlineData(Draft201909, "$id", true)]
    [InlineData(Draft202012, "$id", true)]
    public void A_schema_held_beside_a_reference_is_sure_from_2019_09_on(string draft, string keyword, bool sure)
    {
        foreach (var address in new[] { "other.json", "https://plans.example/other.json" })
        {
            var held = $$"""{ "{{keyword}}": "{{address}}", "type": "number" }""";
            string[] schemas =
            [
                $$"""{ "$schema": "{{draft}}", "$ref": "#/definitions/a", "definitions": { "a": { "type": "object", "required": ["a"], "properties": { "a": { "$ref": "{{address}}" } } }, "x": {{held}} } }""",
                $$"""{ "$schema": "{{draft}}", "$ref": "#/definitions/a", "definitions": { "a": { "type": "object", "required": ["a"], "properties": { "a": { "$ref": "{{address}}" } } }, "y": { "definitions": { "x": {{held}} } } } }""",
                $$"""{ "$schema": "{{draft}}", "type": "object", "required": ["a"], "properties": { "a": { "$ref": "{{address}}" } }, "definitions": { "y": { "$ref": "#/definitions/n", "definitions": { "x": {{held}} } }, "n": {} } }""",
            ];
            foreach (var read in schemas.Select(s => A(s)))
            {
                if (sure)
                    Assert.Equal((IrScalarKind.Number, 0), Counted(read));
                else
                    Unread(read, "the address of a schema in the same file too");
            }
        }
    }

    [Theory]
    [InlineData("""{ "$schema": "http://json-schema.org/draft-04/schema#", "definitions": { "x": { "id": "other.json" } }, "$ref": "other.json" }""", "a schema in the same file too")]
    [InlineData("""{ "$schema": "http://json-schema.org/draft-04/schema#", "definitions": { "x": { "id": "missing.json" } }, "$ref": "missing.json" }""", "a schema in the same file too")]
    [InlineData("""{ "$schema": "http://json-schema.org/draft-04/schema#", "$defs": { "x": { "id": "urn:example:x" } }, "$ref": "urn:example:x" }""", "a schema in the same file too")]
    [InlineData("""{ "$defs": { "y": { "x-parts": { "$id": "other.json" } } }, "$ref": "other.json" }""", "a schema in the same file too")]
    [InlineData("""{ "$defs": { "y": { "x-parts": { "$id": "urn:example:x" } } }, "$ref": "urn:example:x" }""", "a schema in the same file too")]
    [InlineData("""{ "$defs": { "y": { "items": [{ "$id": "other.json" }] } }, "$ref": "other.json" }""", "a schema in the same file too")]
    [InlineData("""{ "$defs": { "x": { "$id": "other.json#item" } }, "$ref": "other.json" }""", "a schema in the same file too")]
    [InlineData("""{ "$defs": { "x": { "$id": "\u00e9.json" } }, "$ref": "%C3%A9.json" }""", "a schema in the same file too")]
    [InlineData("""{ "$defs": { "x": { "$id": "a\\b.json" } }, "$ref": "a/b.json" }""", "a schema in the same file too")]
    [InlineData("""{ "$defs": { "x": { "$id": " other.json" } }, "$ref": "other.json" }""", "a schema in the same file too")]
    [InlineData("""{ "$defs": { "y": { "$schema": "https://vocabulary.example/book", "$defs": { "x": { "$id": "other.json" } } } }, "$ref": "other.json" }""", "a schema in the same file too")]
    [InlineData("""{ "$defs": { "x": { "$id": "other.json" }, "y": { "$id": "other.json" } }, "$ref": "other.json" }""", "two schemas in the same file")]
    [InlineData("""{ "$id": "https://plans.example/other.json", "$defs": { "x": { "$id": "other.json" } }, "$ref": "other.json" }""", "two schemas in the same file")]
    [InlineData("""{ "$id": "https://plans.example/a.json", "$defs": { "x": { "$id": "plan.json" } }, "$ref": "plan.json" }""", "a schema in the same file, and of the file")]
    [InlineData("""{ "$defs": { "x": { "$id": "other.json", "$ref": "other.json" } }, "$ref": "#/$defs/x" }""", "the schema it is in")]
    [InlineData("""{ "$schema": "http://json-schema.org/draft-07/schema#", "definitions": { "x": { "$id": "urn:example:x", "$ref": "#/definitions/n" }, "n": {} }, "$ref": "urn:example:x" }""", "a schema in the same file too")]
    public void Where_the_schema_an_address_names_is_not_sure_the_declaration_is_not_used(string schema, string why) =>
        Unread(A(schema, ("other.json", Other), ("a/b.json", Other), ("\u00e9.json", Other)), "the address of " + why);

    /// <summary>What a schema holds as data, or a key of that name, is no address, so the file is read.</summary>
    [Theory]
    [InlineData("\"default\": { \"$id\": \"other.json\" }")]
    [InlineData("\"properties\": { \"$id\": { \"type\": \"string\" } }")]
    [InlineData("\"$defs\": { \"x\": { \"$id\": \"#other.json\" } }")]
    [InlineData("\"$defs\": { \"x\": { \"id\": \"other.json\" } }")]
    public void What_is_no_address_leaves_a_reference_to_the_file(string held) =>
        Assert.Equal(IrScalarKind.String, A($$"""{ "$defs": { "y": { {{held}} } }, "$ref": "other.json" }""", ("other.json", Other)).A);

    [Theory]
    [InlineData("""{ "$defs": { "x": { "$id": "part.json" } }, "$ref": "part.json#/$defs/none" }""", "HAR3113")]
    [InlineData("""{ "$defs": { "x": { "$id": "part.json", "type": "object", "properties": { "a": { "$ref": "part.json" } } } }, "$ref": "part.json" }""", "HAR3114")]
    [InlineData("""{ "$defs": { "x": { "$id": "part.json", "type": ["object", "null"] } }, "$ref": "part.json" }""", "HAR3115")]
    [InlineData("""{ "$defs": { "x": { "$id": "part.json" } }, "$ref": "https://plans.example/part.json" }""", "HAR3112")]
    public void A_schema_found_by_its_address_has_the_errors_of_any_other(string schema, string code) =>
        Assert.Contains("error " + code, Assert.Single(A(schema).Problems), StringComparison.Ordinal);

    [Fact]
    public void A_schema_not_found_by_a_url_is_told_it_may_be_put_in_the_file() =>
        Assert.EndsWith("so keep a copy beside this one and refer to it, or put it in this one with that \"$id\".", Assert.Single(A("""{ "$ref": "https://plans.example/part.json" }""").Problems), StringComparison.Ordinal);

    /// <summary>A copy of the schema held is no news; a file that can't be read isn't either, since it isn't needed.</summary>
    [Theory]
    [InlineData($$"""{ "$schema": "https://json-schema.org/draft/2020-12/schema", "$id": "https://plans.example/other.json", {{Number}} }""", 0)]
    [InlineData("not JSON", 0)]
    [InlineData(Other, 1)]
    public void A_file_beside_that_is_not_read_is_told_of_where_it_holds_another_schema(string other, int told)
    {
        var (a, problems) = A($$"""{ "$defs": { "x": { "$id": "other.json", {{Number}} } }, "$ref": "other.json" }""", ("other.json", other));

        Assert.Equal((IrScalarKind.Number, told), (a, problems.Length));
        Assert.All(problems, p => Assert.Contains("the address of the schema at $defs.x of the same file, so that is read, and other.json, which holds another, is not", p, StringComparison.Ordinal));
    }

    /// <summary>The same JSON may be another schema in another draft: <c>const</c> says nothing in draft 4.</summary>
    [Theory]
    [InlineData("http://json-schema.org/draft-04/schema#", "is read by draft 4 and not by draft 2020-12")]
    [InlineData("http://json-schema.org/draft-03/schema#", "is in a dialect of JSON Schema haruspex doesn't read")]
    public void A_copy_beside_that_another_draft_reads_is_told_of(string draft, string why)
    {
        var (a, problems) = A("""{ "$defs": { "x": { "$id": "other.json", "type": "number", "const": 3 } }, "type": "object", "required": ["a"], "properties": { "a": { "$ref": "other.json" } } }""",
            ("other.json", $$"""{ "$schema": "{{draft}}", "type": "number", "const": 3 }"""));

        Assert.NotNull(a);
        Assert.Contains($"so that is read, and other.json, which {why}, is not", Assert.Single(problems), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{ "$defs": { "s": { "type": "string" }, "in": { "$id": "in.json", "type": "object", "properties": { "a": { "$ref": "#/$defs/s" } } } }, "$ref": "#/$defs/in" }""", "names nothing there")]
    [InlineData("""{ "$defs": { "s": { "type": "string" }, "in": { "$id": "#item", "type": "object", "properties": { "a": { "$ref": "#/$defs/s" } } } }, "$ref": "#/$defs/in" }""", "\"$id\"")]
    [InlineData("""{ "$defs": { "s": { "type": "string" }, "in": { "$id": 7, "type": "object", "properties": { "a": { "$ref": "#/$defs/s" } } } }, "$ref": "#/$defs/in" }""", "\"$id\"")]
    [InlineData("""{ "$schema": "http://json-schema.org/draft-07/schema#", "definitions": { "s": { "type": "string" }, "in": { "$id": "in.json#item", "type": "object", "properties": { "a": { "$ref": "#/definitions/s" } } } }, "$ref": "#/definitions/in" }""", "\"$id\"")]
    [InlineData("""{ "$defs": { "s": { "type": "string" }, "in": { "$id": "", "type": "object", "properties": { "a": { "$ref": "#/$defs/s" } } } }, "$ref": "#/$defs/in" }""", "two schemas")]
    [InlineData("""{ "$defs": { "s": { "type": "string" }, "in": { "$id": "in.json", "type": "object", "properties": { "a": { "$ref": "#/$defs/s" } }, "$defs": { "s": {} } }, "too": { "$id": "in.json" } }, "$ref": "#/$defs/in" }""", "two schemas")]
    [InlineData("""{ "$defs": { "s": { "type": "string" }, "y": { "x-parts": { "$id": "in.json", "w": { "type": "object", "properties": { "a": { "$ref": "#/$defs/s" } } } } } }, "$ref": "#/$defs/y/x-parts/w" }""", "may be data")]
    public void A_pointer_whose_start_is_not_sure_leaves_the_declaration_unused(string schema, string why) => Unread(A(schema), why);

    [Theory]
    [InlineData(Draft4, "id", "#/definitions/s", "where a pointer starts")]
    [InlineData(Draft4, "id", "other.json", "which a file is found from")]
    [InlineData(Draft7, "$id", "#/definitions/s", "where a pointer starts")]
    [InlineData(Draft7, "$id", "other.json", "which a file is found from")]
    public void The_warning_names_the_keyword_of_the_schema_s_own_draft(string draft, string keyword, string reference, string why)
    {
        var schema = $$"""{ "$schema": "{{draft}}", "definitions": { "s": { "type": "string" } }, "type": "object", "properties": { "a": { "{{keyword}}": "/properties/a", "type": "object", "properties": { "b": { "$ref": "{{reference}}" } } } } }""";

        Unread(A(schema, ("other.json", Other)), $"an address of its own (\"{keyword}\"), {why}");
    }

    [Fact]
    public void An_address_no_reference_under_it_needs_changes_nothing() =>
        Assert.Equal((IrScalarKind.String, 0), Counted(A("""{ "type": "object", "required": ["a"], "properties": { "a": { "$id": 7, "type": "string" } } }""")));

    [Theory]
    [InlineData("""{ "$defs": { "in": { "$id": "in.json", "$ref": "#/$defs/none" } }, "$ref": "#/$defs/in" }""", "HAR3113")]
    [InlineData("""{ "$defs": { "in": { "$id": "in.json", "$ref": "https://plans.example/s.json" } }, "$ref": "#/$defs/in" }""", "HAR3112")]
    [InlineData("""{ "$defs": { "in": { "$id": "in.json", "type": "object", "properties": { "a": { "$ref": "#" } } } }, "$ref": "#/$defs/in" }""", "HAR3114")]
    public void What_was_an_error_still_is_one_under_an_address(string schema, string code) =>
        Assert.Contains("error " + code, Assert.Single(A(schema).Problems), StringComparison.Ordinal);

    [Fact]
    public void A_pointer_from_the_root_of_an_openapi_3_1_document_under_an_address_leaves_the_declaration_unused() =>
        Unread(
            At("api.json#/components/schemas/P", "{}", ("api.json", """
                { "openapi": "3.1.0", "components": { "schemas": { "S": { "type": "string" },
                  "P": { "$id": "P", "type": "object", "required": ["a"], "properties": { "a": { "$ref": "#/components/schemas/S" } } } } } }
                """)),
            "names nothing there");

    [Fact]
    public void An_openapi_3_0_document_has_no_address_in_it() =>
        Assert.Equal((IrScalarKind.String, 0), Counted(At("api.json#/components/schemas/P", "{}", ("api.json", """
            { "openapi": "3.0.3", "components": { "schemas": { "S": { "type": "string" },
              "P": { "$id": "P", "type": "object", "required": ["a"], "properties": { "a": { "$ref": "#/components/schemas/S" } } } } } }
            """))));

    // ---- across files --------------------------------------------------------------------------------------------

    private const string Held = """{ "$id": "other.json", "type": "object", "required": ["a"], "properties": { "a": { "type": "number" } } }""";

    private const string HeldInFull = """{ "$id": "https://plans.example/other.json", "type": "object", "required": ["a"], "properties": { "a": { "type": "number" } } }""";

    /// <summary>A reference in a second file names a schema that the first holds, or one of its own from the address the first gives it (RFC 3986, 5.1.3).</summary>
    [Theory]
    [InlineData($$"""{ "$defs": { "x": {{Held}} }, "$ref": "h.json" }""", """{ "$ref": "other.json" }""", "plan.json")]
    [InlineData($$"""{ "$id": "https://plans.example/plan.json", "$defs": { "x": {{Held}} }, "$ref": "h.json" }""", """{ "$ref": "other.json" }""", "plan.json")]
    [InlineData($$"""{ "$defs": { "x": {{Held}} }, "$ref": "h.json" }""", """{ "$ref": "i.json" }""", "plan.json")]
    [InlineData("""{ "$id": "https://plans.example/plan.json", "$ref": "h.json" }""", $$"""{ "$defs": { "x": {{HeldInFull}} }, "$ref": "other.json" }""", "the same file")]
    [InlineData("""{ "$id": "https://plans.example/other.json", "$defs": { "h": { "$ref": "h.json" } }, "$ref": "#/$defs/h" }""", """{ "$ref": "other.json" }""", "plan.json")]
    [InlineData("""{ "$schema": "http://json-schema.org/draft-07/schema#", "definitions": { "x": { "$id": "other.json", "$ref": "#/definitions/n" }, "n": {} }, "$ref": "h.json" }""", """{ "$ref": "other.json" }""", "plan.json")]
    [InlineData($$"""{ "$defs": { "x": {{Held}} }, "$ref": "h.json" }""", $$"""{ "$defs": { "x": {{Held}} }, "$ref": "other.json" }""", "plan.json")]
    [InlineData($$"""{ "$defs": { "x": {{HeldInFull}} }, "$ref": "h.json" }""", """{ "$ref": "https://plans.example/other.json" }""", "plan.json")]
    [InlineData("""{ "$schema": "http://json-schema.org/draft-07/schema#", "definitions": { "x": { "$id": "other.json", "$ref": "#/definitions/n" }, "n": {} }, "$ref": "other.json" }""", "{}", "the same file")]
    [InlineData("""{ "$schema": "http://json-schema.org/draft-04/schema#", "definitions": { "x": { "id": "other.json" } }, "$ref": "h.json" }""", """{ "$schema": "http://json-schema.org/draft-04/schema#", "$ref": "other.json" }""", "plan.json")]
    [InlineData("""{ "$defs": { "x": { "$schema": "http://json-schema.org/draft-03/schema#", "id": "other.json" } }, "$ref": "h.json" }""", """{ "$ref": "other.json" }""", "plan.json")]
    [InlineData("""{ "$defs": { "x": { "$schema": "http://json-schema.org/draft-03/schema#", "id": "other.json" } }, "$ref": "other.json" }""", "{}", "the same file")]
    [InlineData("""{ "$defs": { "x": { "$schema": "https://vocabulary.example/book", "extends": { "id": "other.json" } } }, "$ref": "other.json" }""", "{}", "the same file")]
    [InlineData("""{ "$defs": { "x": { "$schema": "https://vocabulary.example/book", "$id": "in.json", "id": "other.json" } }, "$ref": "other.json" }""", "{}", "the same file")]
    public void A_file_named_by_the_address_of_a_schema_in_a_file_on_the_way_is_not_read(string schema, string h, string where) =>
        Unread(A(schema, ("h.json", h), ("i.json", """{ "$ref": "other.json" }"""), ("other.json", Other)), $"the address of a schema in {where} too");

    /// <summary>A file that refers back to one on the way means it by its place and by its address alike.</summary>
    [Theory]
    [InlineData("", "")]
    [InlineData("\"$id\": \"https://plans.example/plan.json\",", "")]
    [InlineData("\"$id\": \"https://plans.example/plan.json\",", "\"$id\": \"https://plans.example/h.json\",")]
    public void A_file_may_refer_back_to_one_on_the_way(string plan, string h) =>
        Assert.Equal((IrScalarKind.String, 0), Counted(A(
            $$"""{ {{plan}} "$defs": { "s": { "type": "string" } }, "$ref": "h.json" }""",
            ("h.json", $$"""{ {{h}} "type": "object", "required": ["a"], "properties": { "a": { "$ref": "plan.json#/$defs/s" } } }"""))));

    /// <summary>A schema a second file holds is sure where each address that file may have gives it, and no file on the way has another.</summary>
    [Theory]
    [InlineData("", "other.json", "other.json", 1)]
    [InlineData("\"$id\": \"https://plans.example/plan.json\",", "other.json", "other.json", 1)]
    [InlineData("\"$id\": \"https://plans.example/plan.json\",", "https://plans.example/other.json", "https://plans.example/other.json", 0)]
    public void A_schema_held_in_a_second_file_is_read_there(string plan, string address, string reference, int told) =>
        Assert.Equal((IrScalarKind.Number, told), Counted(A(
            $$"""{ {{plan}} "$ref": "h.json" }""",
            ("h.json", $$"""{ "$defs": { "x": { "$id": "{{address}}", {{Number}} } }, "$ref": "{{reference}}" }"""),
            ("other.json", Other))));

    [Fact]
    public void A_file_referred_back_to_is_not_read_where_another_on_the_way_holds_its_address() =>
        Unread(
            A("""{ "$defs": { "s": { "type": "string" } }, "$ref": "h.json" }""",
                ("h.json", """{ "$defs": { "x": { "$id": "plan.json" } }, "$ref": "i.json" }"""),
                ("i.json", """{ "type": "object", "required": ["a"], "properties": { "a": { "$ref": "plan.json#/$defs/s" } } }""")),
            "the address of a schema in h.json too");

    /// <summary>One file reached two ways means what each way gives it, whichever is read first.</summary>
    [Theory]
    [InlineData("\"0\": { \"$ref\": \"h.json\" }, \"1\": { \"$ref\": \"i.json\" }")]
    [InlineData("\"0\": { \"$ref\": \"i.json\" }, \"1\": { \"$ref\": \"h.json\" }")]
    public void A_file_reached_two_ways_is_asked_about_by_each(string keys)
    {
        (string, string)[] files = [("h.json", """{ "$ref": "other.json" }"""), ("i.json", $$"""{ "$defs": { "x": {{Held}} }, "$ref": "h.json" }"""), ("other.json", Other)];

        Unread(A($$"""{ "type": "object", "properties": { {{keys}} } }""", files), "the address of a schema in i.json too");
        Assert.Equal((IrScalarKind.String, 0), Counted(A("""{ "$ref": "h.json" }""", files)));
    }

    [Fact]
    public void A_file_that_moves_its_own_address_each_time_it_is_reached_ends()
    {
        using var dir = new TempDirectory();
        dir.File("plan.json", """{ "$schema": "https://json-schema.org/draft/2020-12/schema", "$id": "a/plan.json", "if": { "$ref": "h.json" }, "then": { "$ref": "h.json" } }""");
        dir.File("h.json", """{ "$id": "b/h.json", "if": { "$ref": "plan.json" } }""");
        var files = new SchemaFiles(dir.Path, []);
        var start = files.Load(dir.Path, "plan.json", new FileLocation("plan.json"), "plan.json", byUser: true) ?? throw new InvalidOperationException("The schema doesn't parse.");
        var applied = SchemaPlace.Applied((_, file) => files.Load(dir.Path, file, new FileLocation(file), file, byUser: true), new SchemaAddressBook());

        var found = applied.Applying([new Applied<SchemaPlace>((JsonObjectValue)start.Root, new SchemaPlace(start, SchemaDraft.Draft202012, SchemaHome.Of(start)))]);

        Assert.Contains(found, a => ReferenceEquals(a.Schema, AppliedSchemas<SchemaPlace>.Unknown));
    }

    // ---- whether a schema allows a value -------------------------------------------------------------------------

    /// <summary>A schema found by its address says that a key is only read, wherever it applies.</summary>
    [Theory]
    [InlineData("urn:example:x", IrPresence.Optional)]
    [InlineData("urn:example:y", IrPresence.Always)]
    public void A_key_is_only_read_where_a_schema_found_by_its_address_says_so(string reference, IrPresence presence)
    {
        using var dir = new TempDirectory();
        dir.File("p.json", $$"""
            { "$defs": { "x": { "$id": "urn:example:x", "readOnly": true }, "y": { "$id": "urn:example:y" } }, "patternProperties": { "": { "$ref": "{{reference}}" } } }
            """);
        var files = new SchemaFiles(dir.Path, []);
        var start = files.Load(dir.Path, "p.json", new FileLocation("p.json"), "p.json", byUser: true) ?? throw new InvalidOperationException("The schema doesn't parse.");
        var applied = SchemaPlace.Applied((_, _) => null, new SchemaAddressBook());

        var keys = applied.OfKey(applied.Applying([new Applied<SchemaPlace>((JsonObjectValue)start.Root, new SchemaPlace(start, SchemaDraft.Draft202012, SchemaHome.Of(start)))]), "k");

        Assert.Equal(presence == IrPresence.Optional, applied.Marked(keys, KeyMarks.ReadOnly));
    }

    private static readonly string[] Names = ["plan.json", "other.json", "h.json"];

    private static bool? Allows(string schema, string value)
    {
        using var dir = new TempDirectory();
        dir.File("plan.json", schema);
        dir.File("other.json", """{ "type": "string" }""");
        dir.File("h.json", """{ "$ref": "other.json" }""");
        var files = new SchemaFiles(dir.Path, []);
        var documents = Names
            .Select(n => files.Load(dir.Path, n, new FileLocation(n), n, byUser: true) ?? throw new InvalidOperationException("The schema doesn't parse.")).ToList();
        return new DeclaredSchemaCheck(documents[0], documents[0].Root, "", documents.ToEquatableMap(d => d.File, d => d)).Allows(value);
    }

    [Theory]
    [InlineData("\"$id\": \"in.json\"", "1", true)]
    [InlineData("\"$id\": \"in.json\"", "\"x\"", false)]
    [InlineData("\"$comment\": \"in.json\"", "\"x\"", true)]
    [InlineData("\"$id\": 7", "\"x\"", null)]
    [InlineData("\"$id\": \"\"", "\"x\"", null)]
    public void A_value_is_asked_about_by_the_schema_a_pointer_starts_at(string address, string value, bool? expected) =>
        Assert.Equal(expected, Allows(Two(Draft202012, address), $$"""{ "a": {{value}} }"""));

    [Theory]
    [InlineData("1", false)]
    [InlineData("\"x\"", true)]
    public void A_value_is_asked_about_there_under_not_too(string value, bool expected) =>
        Assert.Equal(expected, Allows("""{ "$defs": { "s": { "type": "string" } }, "not": { "$id": "in.json", "$ref": "#/$defs/s", "$defs": { "s": { "type": "number" } } } }""", value));

    [Theory]
    [InlineData("""{ "$schema": "http://json-schema.org/draft-04/schema#", "id": "https://plans.example/plan.json", "items": { "$ref": "other.json" } }""", null)]
    [InlineData("""{ "$schema": "http://json-schema.org/draft-04/schema#", "definitions": { "x": { "id": "other.json", "type": "number" } }, "items": { "$ref": "other.json" } }""", null)]
    [InlineData("""{ "$defs": { "x": { "$id": "other.json", "type": "number" } }, "items": { "$ref": "other.json" } }""", false)]
    [InlineData("""{ "$defs": { "x": { "$id": "urn:example:x", "type": "number" } }, "not": { "items": { "$ref": "urn:example:x" } } }""", true)]
    [InlineData("""{ "$defs": { "x": { "$id": "urn:example:x", "type": "string" } }, "not": { "items": { "$ref": "urn:example:x" } } }""", false)]
    [InlineData("""{ "items": { "$id": "sub/in.json", "$ref": "other.json" } }""", null)]
    [InlineData("""{ "$defs": { "x": { "$id": "other.json" } }, "items": { "$ref": "h.json" } }""", null)]
    [InlineData("""{ "items": { "$ref": "h.json" } }""", true)]
    [InlineData("""{ "items": { "$ref": "other.json" } }""", true)]
    public void A_value_is_asked_about_by_the_schema_a_reference_surely_names(string schema, bool? expected) =>
        Assert.Equal(expected, Allows(schema, "[\"x\"]"));
}
