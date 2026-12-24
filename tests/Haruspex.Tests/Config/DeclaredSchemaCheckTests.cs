using System.Text;
using Haruspex.Collections;
using Haruspex.Diagnostics;

namespace Haruspex.Tests.Config;

/// <summary>
/// Whether a parameter's declared JSON Schema, as written, allows a value: yes only where every keyword met is one checked exactly
/// as draft 2020-12 does, no where one keyword refuses it, and can't say otherwise. The IR the schema is translated into is wider
/// than the schema (<c>integer</c> is any number there), so a value the IR allows may be one the declaration refuses; this asks the
/// schema itself.
/// </summary>
public class DeclaredSchemaCheckTests
{
    /// <summary>The declaration of <c>shop.place_lines.@lines</c> to hold JSON of <paramref name="schema"/>, read in <paramref name="dir"/>.</summary>
    private static ParameterDeclaration Declared(TempDirectory dir, string schema)
    {
        dir.File("schemas/lines.schema.json", schema);
        var read = ConfigReader.Read(
            Encoding.UTF8.GetBytes("""{ "parameters": { "shop.place_lines.@lines": { "jsonSchema": "schemas/lines.schema.json" } } }"""),
            Path.Combine(dir.Path, "haruspex.json"),
            dir.Path);
        Assert.DoesNotContain(read.Diagnostics, d => d.IsError);
        return Assert.Single(read.Expected().Parameters);
    }

    /// <summary>
    /// Whether <paramref name="schema"/> allows <paramref name="value"/>, asked of the schema directly: some schemas here, such as
    /// one that refers to itself, are ones the translation into the IR refuses, which says nothing of what they allow.
    /// </summary>
    private static bool? Allows(string schema, string value)
    {
        using var dir = new TempDirectory();
        dir.File("schemas/lines.schema.json", schema);
        var file = Path.GetFullPath(Path.Combine(dir.Path, "schemas", "lines.schema.json"));
        var files = new SchemaFiles(dir.Path, []);
        var document = files.Load(dir.Path, "schemas/lines.schema.json", new FileLocation(file), "lines.schema.json", byUser: true) ?? throw new InvalidOperationException("The schema doesn't parse.");
        return new DeclaredSchemaCheck(document, document.Root, "", new Dictionary<string, SchemaDocument> { [file] = document }.ToEquatableMap(d => d.Key, d => d.Value)).Allows(value);
    }

    [Theory]
    [InlineData("""{ "type": "object" }""", """{ "sku": 1 }""", true)]
    [InlineData("""{ "type": "object" }""", "[]", false)]
    [InlineData("""{ "type": ["object", "array"] }""", "[]", true)]
    [InlineData("true", "3", true)]
    [InlineData("{}", "3", true)]
    [InlineData("""{ "type": "integer" }""", "3", true)]
    [InlineData("""{ "type": "integer" }""", "3.0", true)]
    [InlineData("""{ "type": "integer" }""", "0.5", false)]
    [InlineData("""{ "type": "number" }""", "0.5", true)]
    [InlineData("""{ "type": "string" }""", "true", false)]
    [InlineData("""{ "type": "boolean" }""", "true", true)]
    [InlineData("""{ "type": ["string", "null"] }""", "null", true)]
    public void Type_decides_by_the_value_s_json_type_and_integer_by_its_value(string schema, string value, bool expected) =>
        Assert.Equal(expected, Allows(schema, value));

    [Theory]
    [InlineData("""{ "type": "object", "properties": { "sku": { "type": "string" } } }""", """{ "qty": true }""", true)]
    [InlineData("""{ "type": "object", "properties": { "sku": { "type": "string" } }, "required": ["sku"] }""", """{ "qty": 1 }""", false)]
    [InlineData("""{ "type": "object", "properties": { "sku": { "type": "string" } }, "additionalProperties": false }""", """{ "qty": 1 }""", false)]
    [InlineData("""{ "type": "object", "properties": { "sku": { "type": "string" } }, "additionalProperties": false }""", """{ "sku": "a" }""", true)]
    [InlineData("""{ "type": "object", "additionalProperties": { "type": "integer" } }""", """{ "a": 1, "b": 2 }""", true)]
    [InlineData("""{ "type": "object", "additionalProperties": { "type": "integer" } }""", """{ "a": "x" }""", false)]
    [InlineData("""{ "type": "object", "minProperties": 1 }""", "{}", false)]
    [InlineData("""{ "type": "object", "dependentRequired": { "qty": ["sku"] } }""", """{ "qty": 1 }""", false)]
    public void An_object_is_open_unless_its_schema_closes_it_and_checks_its_keys(string schema, string value, bool expected) =>
        Assert.Equal(expected, Allows(schema, value));

    [Theory]
    [InlineData("""{ "type": "array", "items": { "type": "object" } }""", """[{}, {}]""", true)]
    [InlineData("""{ "type": "array", "items": { "type": "object" } }""", """[{}, 3]""", false)]
    [InlineData("""{ "type": "array", "minItems": 1 }""", "[]", false)]
    [InlineData("""{ "type": "array", "maxItems": 1 }""", "[1, 2]", false)]
    [InlineData("""{ "type": "array", "uniqueItems": true }""", "[1, 1.0]", false)]
    [InlineData("""{ "type": "array", "prefixItems": [{ "type": "string" }], "items": { "type": "integer" } }""", """["a", 1]""", true)]
    [InlineData("""{ "type": "array", "prefixItems": [{ "type": "string" }], "items": { "type": "integer" } }""", """[1, 1]""", false)]
    public void An_array_s_items_and_its_length_are_checked(string schema, string value, bool expected) =>
        Assert.Equal(expected, Allows(schema, value));

    [Theory]
    [InlineData("""{ "type": "string", "minLength": 2 }""", "\"x\"", false)]
    [InlineData("""{ "type": "string", "minLength": 2 }""", "\"xx\"", true)]
    [InlineData("""{ "type": "string", "maxLength": 1 }""", "\"\\ud83d\\ude00\"", true)]
    [InlineData("""{ "type": "number", "minimum": 1 }""", "0.5", false)]
    [InlineData("""{ "type": "number", "exclusiveMaximum": 1 }""", "1", false)]
    [InlineData("""{ "enum": ["a", 1] }""", "1.0", true)]
    [InlineData("""{ "enum": ["a", 1] }""", "\"b\"", false)]
    [InlineData("""{ "const": { "a": [1] } }""", """{ "a": [1.0] }""", true)]
    [InlineData("""{ "type": "string", "format": "date" }""", "\"2024-01-31\"", true)]
    [InlineData("""{ "type": "string", "format": "uuid" }""", "\"00000000-0000-0000-0000-000000000000\"", true)]
    public void Strings_numbers_and_listed_values_are_checked_as_draft_2020_12_says(string schema, string value, bool expected) =>
        Assert.Equal(expected, Allows(schema, value));

    /// <summary>
    /// A number is compared as the exact value its text writes, whatever its size or exponent: never rounded to a <c>decimal</c>,
    /// which turns <c>1e-30</c> into 0 (so <c>maximum: 0</c> would allow it) and can't hold <c>1e29</c> at all.
    /// </summary>
    [Theory]
    [InlineData("""{ "type": "number", "maximum": 0 }""", "1e-30", false)]
    [InlineData("""{ "type": "number", "minimum": 0 }""", "-1e-30", false)]
    [InlineData("""{ "type": "number", "exclusiveMinimum": 0 }""", "1e-30", true)]
    [InlineData("""{ "type": "number", "exclusiveMaximum": 0 }""", "-0.0", false)]
    [InlineData("""{ "type": "number", "exclusiveMinimum": 0 }""", "-0", false)]
    [InlineData("""{ "type": "number", "minimum": 0 }""", "1e29", true)]
    [InlineData("""{ "type": "number", "maximum": 1e300 }""", "1E+301", false)]
    [InlineData("""{ "type": "number", "maximum": 1e300 }""", "10e299", true)]
    [InlineData("""{ "type": "number", "minimum": 0.1 }""", "0.09999999999999999999999999999999", false)]
    [InlineData("""{ "type": "number", "maximum": 999999999999999868928 }""", "999999999999999900000", false)]
    [InlineData("""{ "type": "number", "maximum": 1e-2147483649 }""", "1e-2147483650", true)]
    [InlineData("""{ "type": "number", "minimum": 1e2147483648 }""", "1e2147483647", false)]
    [InlineData("""{ "const": 0 }""", "1e-30", false)]
    [InlineData("""{ "const": 0 }""", "-0e5", true)]
    [InlineData("""{ "enum": [1e400] }""", "10E399", true)]
    [InlineData("""{ "type": "integer" }""", "1e300", true)]
    [InlineData("""{ "type": "integer" }""", "1e-30", false)]
    [InlineData("""{ "type": "integer" }""", "12.5e1", true)]
    [InlineData("""{ "type": "array", "uniqueItems": true }""", "[0, 1e-30]", true)]
    public void A_number_is_compared_exactly_whatever_its_size_or_exponent(string schema, string value, bool expected) =>
        Assert.Equal(expected, Allows(schema, value));

    /// <summary>
    /// A multiple is checked as draft 2020-12 defines it, the value divided by the step being an integer, on the exact values the
    /// texts write. A validator that divides doubles finds 0.07 no multiple of 0.01 (7.000000000000001) and 0.3 none of 0.1
    /// (2.9999999999999996); this doesn't. A step that isn't above 0 isn't a schema, so it is can't say.
    /// </summary>
    [Theory]
    [InlineData("0.01", "0.07", true)]
    [InlineData("0.01", "-0.07", true)]
    [InlineData("0.1", "0.3", true)]
    [InlineData("0.1", "0.30000000000000004", false)]
    [InlineData("0.01", "1.005", false)]
    [InlineData("0.01", "1.01", true)]
    [InlineData("0.01", "1e-7", false)]
    [InlineData("0.01", "1e+21", true)]
    [InlineData("0.01", "0", true)]
    [InlineData("0.01", "-0.0", true)]
    [InlineData("0.0001", "1.00005", false)]
    [InlineData("0.0001", "123.4567", true)]
    [InlineData("1", "2.5", false)]
    [InlineData("1", "12.5e1", true)]
    [InlineData("0.5", "1", true)]
    [InlineData("2.5", "12.5e1", true)]
    [InlineData("3", "9", true)]
    [InlineData("3", "7", false)]
    [InlineData("3e2", "0.9e3", true)]
    [InlineData("1e-400", "3e-400", true)]
    [InlineData("1e-400", "3e-401", false)]
    [InlineData("0", "1", null)]
    [InlineData("-0.01", "1", null)]
    [InlineData("1e-9999", "1", null)]
    public void A_multiple_is_checked_exactly_on_the_values_its_texts_write(string step, string value, bool? expected) =>
        Assert.Equal(expected, Allows($$"""{ "type": "number", "multipleOf": {{step}} }""", value));

    [Theory]
    [InlineData("""{ "anyOf": [{ "type": "string" }, { "type": "integer" }] }""", "1", true)]
    [InlineData("""{ "anyOf": [{ "type": "string" }, { "type": "integer" }] }""", "true", false)]
    [InlineData("""{ "oneOf": [{ "type": "number" }, { "type": "integer" }] }""", "1", false)]
    [InlineData("""{ "oneOf": [{ "type": "number" }, { "type": "integer" }] }""", "0.5", true)]
    [InlineData("""{ "allOf": [{ "type": "number" }, { "minimum": 2 }] }""", "1", false)]
    [InlineData("""{ "not": { "type": "string" } }""", "1", true)]
    [InlineData("""{ "if": { "type": "string" }, "then": { "minLength": 2 }, "else": { "type": "integer" } }""", "0.5", false)]
    [InlineData("""{ "if": { "type": "string" }, "then": { "minLength": 2 }, "else": { "type": "integer" } }""", "\"ab\"", true)]
    public void Combinations_are_checked_branch_by_branch(string schema, string value, bool expected) =>
        Assert.Equal(expected, Allows(schema, value));

    /// <summary>
    /// A keyword it doesn't check exactly is can't say for a value of the type it applies to, and nothing for another: a pattern's
    /// regular expression is ECMA 262's, and a format may or may not be asserted.
    /// </summary>
    [Theory]
    [InlineData("""{ "type": "string", "pattern": "^[a-z]+$" }""", "\"x\"", null)]
    [InlineData("""{ "pattern": "^[a-z]+$" }""", "1", true)]
    [InlineData("""{ "type": "string", "format": "date" }""", "\"x\"", null)]
    [InlineData("""{ "type": "string", "format": "email" }""", "\"a@b.example\"", null)]
    [InlineData("""{ "multipleOf": 0.5 }""", "\"x\"", true)]
    [InlineData("""{ "type": "object", "patternProperties": { "^q": { "type": "integer" } } }""", """{ "qty": true }""", null)]
    [InlineData("""{ "type": "object", "patternProperties": { "^q": { "type": "integer" } } }""", "{}", true)]
    [InlineData("""{ "type": "object", "x-widget": "lines" }""", "{}", null)]
    [InlineData("""{ "type": "array", "items": [{ "type": "string" }] }""", """["a"]""", null)]
    [InlineData("""{ "type": "number", "exclusiveMinimum": true }""", "1", null)]
    [InlineData("""{ "type": "object", "properties": { "a": { "$id": "a", "type": "string" } } }""", """{ "a": "x" }""", null)]
    public void A_keyword_it_does_not_check_is_can_t_say_only_for_the_values_it_applies_to(string schema, string value, bool? expected) =>
        Assert.Equal(expected, Allows(schema, value));

    /// <summary>A no from one keyword is a no whatever another can't say, since every keyword of a schema must hold.</summary>
    [Fact]
    public void A_keyword_that_refuses_a_value_refuses_it_beside_one_it_can_t_say_of()
    {
        Assert.False(Allows("""{ "type": "string", "pattern": "^[a-z]+$", "maxLength": 1 }""", "\"xx\""));
        Assert.Null(Allows("""{ "anyOf": [{ "type": "string", "pattern": "^x$" }, { "type": "integer" }] }""", "\"x\""));
        Assert.Null(Allows("""{ "oneOf": [{ "type": "string", "pattern": "^x$" }, { "type": "string" }] }""", "\"x\""));
    }

    [Fact]
    public void A_reference_is_followed_into_its_own_document_and_another_local_file()
    {
        using var dir = new TempDirectory();
        dir.File("schemas/line.schema.json", """{ "type": "object", "properties": { "sku": { "type": "string" } }, "required": ["sku"] }""");
        var declared = Declared(dir, """{ "type": "array", "items": { "$ref": "line.schema.json" }, "$defs": { "qty": { "type": "integer" } } }""");

        Assert.True(declared.Allows("""[{ "sku": "a" }]"""));
        Assert.False(declared.Allows("""[{ "qty": 1 }]"""));
        Assert.True(Allows("""{ "type": "object", "properties": { "qty": { "$ref": "#/$defs/qty" } }, "$defs": { "qty": { "type": "integer" } } }""", """{ "qty": 1 }"""));
        Assert.False(Allows("""{ "type": "object", "properties": { "qty": { "$ref": "#/$defs/qty" } }, "$defs": { "qty": { "type": "integer" } } }""", """{ "qty": 0.5 }"""));
    }

    /// <summary>Draft 2020-12 applies a reference's siblings; drafts before it ignore them. Which was meant isn't known.</summary>
    [Fact]
    public void A_reference_with_keywords_beside_it_is_can_t_say() =>
        Assert.Null(Allows("""{ "type": "object", "properties": { "qty": { "$ref": "#/$defs/qty", "minimum": 2 } }, "$defs": { "qty": { "type": "integer" } } }""", """{ "qty": 1 }"""));

    /// <summary>A schema that refers to itself is followed as deep as the value goes, and a reference that consumes nothing is can't say.</summary>
    [Fact]
    public void A_reference_that_returns_to_itself_ends()
    {
        Assert.True(Allows("""{ "$ref": "#/$defs/tree", "$defs": { "tree": { "type": "object", "properties": { "kids": { "type": "array", "items": { "$ref": "#/$defs/tree" } } } } } }""", """{ "kids": [{ "kids": [] }] }"""));
        Assert.Null(Allows("""{ "$defs": { "loop": { "$ref": "#/$defs/loop" } }, "type": "object", "properties": { "a": { "$ref": "#/$defs/loop" } } }""", """{ "a": 1 }"""));
    }

    /// <summary>The value asked about is JSON; text that isn't is no value, so nothing is said of it.</summary>
    [Fact]
    public void Text_that_is_not_json_is_can_t_say() => Assert.Null(Allows("true", "{"));
}
