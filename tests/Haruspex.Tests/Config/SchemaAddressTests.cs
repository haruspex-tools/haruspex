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

    [Theory]
    [InlineData("""{ "$defs": { "x": { "$id": "other.json", "type": "number" } }, "$ref": "other.json" }""")]
    [InlineData("""{ "$defs": { "x": { "$id": "other.json", "type": "number" } }, "$ref": "./other.json#/$defs/s" }""")]
    [InlineData("""{ "$defs": { "x": { "$id": "missing.json", "type": "number" } }, "$ref": "missing.json" }""")]
    [InlineData("""{ "$id": "https://plans.example/plan.json", "$defs": { "x": { "$id": "https://plans.example/other.json" } }, "$ref": "other.json" }""")]
    [InlineData("""{ "$id": "https://plans.example/other.json", "type": "object", "properties": { "a": { "$ref": "other.json#/$defs/s" } }, "$defs": { "s": { "type": "number" } } }""")]
    [InlineData("""{ "$defs": { "o": { "$id": "sub/o.json", "$defs": { "x": { "$id": "../other.json" } } } }, "$ref": "other.json" }""")]
    [InlineData("""{ "$schema": "http://json-schema.org/draft-04/schema#", "definitions": { "x": { "id": "other.json" } }, "$ref": "other.json" }""")]
    [InlineData("""{ "$defs": { "y": { "x-parts": { "$id": "other.json" } } }, "$ref": "other.json" }""")]
    public void A_file_named_by_the_address_of_a_schema_the_same_file_holds_is_not_read(string schema) =>
        Unread(A(schema, ("other.json", Other)), "the address of a schema in the same file too");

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
    [InlineData("""{ "$defs": { "x": { "$id": "other.json", "type": "number" } }, "items": { "$ref": "other.json" } }""", null)]
    [InlineData("""{ "items": { "$id": "sub/in.json", "$ref": "other.json" } }""", null)]
    [InlineData("""{ "$defs": { "x": { "$id": "other.json" } }, "items": { "$ref": "h.json" } }""", null)]
    [InlineData("""{ "items": { "$ref": "h.json" } }""", true)]
    [InlineData("""{ "items": { "$ref": "other.json" } }""", true)]
    public void A_value_is_not_asked_about_by_a_file_that_may_be_another_schema(string schema, bool? expected) =>
        Assert.Equal(expected, Allows(schema, "[\"x\"]"));
}
