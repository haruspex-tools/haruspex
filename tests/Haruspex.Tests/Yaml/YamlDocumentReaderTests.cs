using System.Text;
using System.Text.Json;
using Haruspex.Yaml;

namespace Haruspex.Tests.Yaml;

/// <summary>
/// A YAML document read into JSON text (<see cref="YamlDocumentReader"/>): plain scalars typed by YAML 1.2's core schema, and
/// everything JSON can't say, or that would be read two ways, refused, saying what and where. Why:
/// docs/decisions/0156-a-rest-response-may-be-typed-from-the-service-s-openapi-document.md.
/// </summary>
public class YamlDocumentReaderTests
{
    private static string Json(string yaml)
    {
        var reading = YamlDocumentReader.Read(Encoding.UTF8.GetBytes(yaml));
        Assert.Null(reading.Problem);
        return reading.Json!;
    }

    private static string Problem(string yaml)
    {
        var reading = YamlDocumentReader.Read(Encoding.UTF8.GetBytes(yaml));
        Assert.Null(reading.Json);
        return reading.Problem!;
    }

    [Theory]
    [InlineData("null", "null")]
    [InlineData("Null", "null")]
    [InlineData("NULL", "null")]
    [InlineData("~", "null")]
    [InlineData("", "null")]
    [InlineData("true", "true")]
    [InlineData("True", "true")]
    [InlineData("FALSE", "false")]
    [InlineData("42", "42")]
    [InlineData("-7", "-7")]
    [InlineData("+7", "7")]
    [InlineData("0", "0")]
    [InlineData("0123", "123")]
    [InlineData("-007", "-7")]
    [InlineData("01.5", "1.5")]
    [InlineData("0o17", "15")]
    [InlineData("0x1F", "31")]
    [InlineData("1.5", "1.5")]
    [InlineData(".5", "0.5")]
    [InlineData("1.", "1.0")]
    [InlineData("-1e3", "-1e3")]
    [InlineData("2.5E-2", "2.5E-2")]
    public void A_plain_scalar_is_typed_by_the_core_schema(string scalar, string json) => Assert.Equal($$"""{"v":{{json}}}""", Json($"v: {scalar}\n"));

    [Theory]
    [InlineData("yes")]
    [InlineData("no")]
    [InlineData("on")]
    [InlineData("off")]
    [InlineData("Yes")]
    [InlineData("y")]
    [InlineData("1_000")]
    [InlineData("0b101")]
    [InlineData("2026-11-29")]
    [InlineData("12:30")]
    [InlineData("application/json")]
    public void A_plain_scalar_YAML_1_1_read_otherwise_is_a_string(string scalar) =>
        // yes, on and no were booleans in YAML 1.1; the core schema reads them as strings.
        Assert.Equal($$"""{"v":"{{scalar}}"}""", Json($"v: {scalar}\n"));

    [Theory]
    [InlineData("'true'", "true")]
    [InlineData("\"42\"", "42")]
    [InlineData("!!str 42", "42")]
    [InlineData("! 42", "42")]
    public void A_quoted_or_tagged_string_is_a_string(string scalar, string text) => Assert.Equal($$"""{"v":"{{text}}"}""", Json($"v: {scalar}\n"));

    [Fact]
    public void A_block_scalar_is_a_string() => Assert.Equal("""{"v":"a\nb\n"}""", Json("v: |\n  a\n  b\n"));

    [Fact]
    public void A_key_is_its_text_whatever_it_would_be_as_a_value() =>
        // An OpenAPI document's statuses are plain keys: 200, not the number 200.
        Assert.Equal("""{"200":{"description":"ok"},"default":null,"true":1}""", Json("200:\n  description: ok\ndefault:\ntrue: 1\n"));

    [Fact]
    public void Sequences_mappings_anchors_and_aliases_are_read()
    {
        var json = Json("""
            components:
              schemas:
                Plan: &plan
                  type: object
                  required: [id]
                Also: *plan
            """);

        Assert.Equal("""{"components":{"schemas":{"Plan":{"type":"object","required":["id"]},"Also":{"type":"object","required":["id"]}}}}""", json);
    }

    [Theory]
    [InlineData("a: 1\na: 2\n", "the key \"a\" is given twice")]
    [InlineData("a: !custom 1\n", "the tag !custom is not one of YAML's core schema")]
    [InlineData("a: !!binary aGk=\n", "the tag tag:yaml.org,2002:binary is not one of")]
    [InlineData("a: !!int 1.5\n", "is not a value of its tag !!int")]
    [InlineData("a: !!map [1]\n", "the tag tag:yaml.org,2002:map is not one")]
    [InlineData("a: 1\n---\nb: 2\n", "more than one document")]
    [InlineData("", "no document")]
    [InlineData("a: &x\n  b: *x\n", "inside the node its anchor names")]
    [InlineData("a: *nowhere\n", "names no anchor")]
    [InlineData("a: .inf\n", ".inf is a number JSON can't write")]
    [InlineData("a: .NaN\n", "JSON can't write")]
    [InlineData("? [a, b]\n: 1\n", "a key is a mapping or a sequence")]
    [InlineData("a: [1, 2\n", "line")]
    public void What_json_can_t_say_or_would_read_two_ways_is_refused(string yaml, string why) => Assert.Contains(why, Problem(yaml), StringComparison.Ordinal);

    /// <summary>
    /// A double-quoted scalar may escape half of a UTF-16 surrogate pair alone, which no text holds. YamlDotNet refuses a half with no
    /// other after it, and fails outside its own exceptions on a half followed by another that doesn't complete it.
    /// </summary>
    [Theory]
    [InlineData("\\ud83d")]
    [InlineData("\\ude00")]
    [InlineData("\\ude00\\ud83d")]
    [InlineData("\\ud83d\\ud83d")]
    [InlineData("\\ud83d\\ud83d\\ude00")]
    [InlineData("\\ud83d\\u0041")]
    [InlineData("\\ud83d\ud83d\ude00")]
    public void Half_a_surrogate_pair_is_refused_naming_its_line(string written)
    {
        Assert.Matches("^line 2, column [0-9]+: ", Problem($"a: 1\nb: \"{written}\"\n"));
        Assert.Matches("^line 2, column [0-9]+: ", Problem($"a: 1\n\"{written}\": 2\n"));
    }

    [Fact]
    public void Bytes_that_are_not_utf8_are_refused()
    {
        // é in Latin-1.
        var reading = YamlDocumentReader.Read(Encoding.Latin1.GetBytes("name: caf\u00e9\n"));

        Assert.Null(reading.Json);
        Assert.Equal("it is not UTF-8 text", reading.Problem);
    }

    /// <summary>
    /// YamlDotNet marks an error at the start of the text with Mark.Empty, line 1, column 1, though its scanner has gone past it
    /// (observed, YamlDotNet 18.1.0: to index 1 for the first three, 2 for the quotes, 3 for the alias and 7 for the tag); the reader's own
    /// errors there have the same mark.
    /// </summary>
    [Theory]
    [InlineData("]")]
    [InlineData("}")]
    [InlineData("@x")]
    [InlineData("\"x")]
    [InlineData("'x")]
    [InlineData("*a")]
    [InlineData("!<x> 1")]
    [InlineData("`a")]
    [InlineData("\"\\uD800\"")]
    [InlineData("!!int x")]
    [InlineData("[a]: 1\n")]
    public void An_error_at_the_very_start_names_line_1_column_1(string yaml) => Assert.StartsWith("line 1, column 1: ", Problem(yaml), StringComparison.Ordinal);

    /// <summary>A caller puts the problem in a sentence of its own, so none ends in a full stop, YamlDotNet's own included.</summary>
    [Theory]
    [InlineData("@x")]
    [InlineData(" @x")]
    [InlineData("a: b\n]")]
    [InlineData("a: [1, 2\n")]
    [InlineData("a: 1\na: 2\n")]
    [InlineData("")]
    public void No_problem_ends_in_a_full_stop(string yaml) => Assert.DoesNotMatch(@"\.$", Problem(yaml));

    [Fact]
    public void A_problem_names_the_line_and_column() => Assert.StartsWith("line 2, column ", Problem("a: 1\na: 2\n"), StringComparison.Ordinal);

    [Fact]
    public void Aliases_that_write_out_too_far_are_refused()
    {
        // Each level names the one before ten times, so seven levels write out ten million nodes.
        var yaml = new StringBuilder("a0: &a0 [x, x, x, x, x, x, x, x, x, x]\n");
        for (var i = 1; i <= 7; i++)
            yaml.Append(System.Globalization.CultureInfo.InvariantCulture, $"a{i}: &a{i} [{string.Join(", ", Enumerable.Repeat($"*a{i - 1}", 10))}]\n");

        // Found once the text is parsed, at no one place, so it names none.
        Assert.Equal("its aliases write out to more than 1000000 nodes", Problem(yaml.ToString()));
    }

    private static string Sequences(int deep) => new string('[', deep) + new string(']', deep);

    private static string Mappings(int deep) => string.Concat(Enumerable.Range(0, deep).Select(i => new string(' ', i) + "a:\n"));

    [Fact]
    public void Arrays_and_objects_are_read_as_deep_as_json_s_are()
    {
        Assert.Equal(Sequences(YamlDocumentReader.MostDeep), Json(Sequences(YamlDocumentReader.MostDeep)));
        using var parsed = JsonDocument.Parse(Json(Mappings(YamlDocumentReader.MostDeep)));
        Assert.Equal(JsonValueKind.Object, parsed.RootElement.ValueKind);
    }

    [Theory]
    [InlineData(65)]
    [InlineData(1_001)]
    [InlineData(200_000)]
    public void Deeper_arrays_are_refused_where_they_pass_the_limit(int deep) =>
        Assert.Equal("line 1, column 65: arrays and objects go more than 64 deep here, and haruspex reads no more", Problem(Sequences(deep)));

    [Theory]
    [InlineData(65)]
    [InlineData(1_001)]
    public void Deeper_objects_are_refused_where_they_pass_the_limit(int deep) =>
        Assert.Equal("line 65, column 65: arrays and objects go more than 64 deep here, and haruspex reads no more", Problem(Mappings(deep)));

    [Fact]
    public void Aliases_that_write_out_deeper_are_refused()
    {
        // Each is shallow where it is written, and the last is 40 or 80 deep written out.
        static string Chain(int count) => "a0: &a0 [1]\n" + string.Concat(Enumerable.Range(1, count).Select(i => $"a{i}: &a{i} [*a{i - 1}]\n"));
        const string Refused = "its aliases write out to arrays and objects more than 64 deep, and haruspex reads no more";

        Assert.Contains("\"a40\":[[[", Json(Chain(40)), StringComparison.Ordinal);
        Assert.Equal(Refused, Problem(Chain(80)));
        Assert.Equal(Refused, Problem($"a: &a {Sequences(40)}\nb: {new string('[', 40)}*a{new string(']', 40)}\n"));
    }

    [Fact]
    public void Its_json_parses_as_json()
    {
        var reading = YamlDocumentReader.Read(Encoding.UTF8.GetBytes("﻿openapi: 3.1.0\npaths: {}\nname: \"é\\u0041\"\n"));

        using var parsed = JsonDocument.Parse(reading.Json!);
        Assert.Equal("3.1.0", parsed.RootElement.GetProperty("openapi").GetString());
        Assert.Equal("éA", parsed.RootElement.GetProperty("name").GetString());
    }
}
