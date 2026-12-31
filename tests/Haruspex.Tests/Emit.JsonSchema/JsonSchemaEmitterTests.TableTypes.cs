using System.Text.RegularExpressions;
using Haruspex.Emit.JsonSchema;

namespace Haruspex.Tests.Emit.JsonSchema;

/// <summary>A table type's row in the JSON Schema document: what a client sends, so strict whatever the objects are.</summary>
public partial class JsonSchemaEmitterTests
{
    [Fact]
    public void A_table_type_s_row_forbids_other_keys_and_requires_every_column()
    {
        var row = Definition(Emit(Ir.IrSamples.Whole, new JsonSchemaOptions { Objects = JsonSchemaObjects.Strip }), "LineListRow");

        Assert.False(row["additionalProperties"]!.GetValue<bool>());
        Assert.Equal(["sku", "note"], row["required"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.StartsWith("A row of the table type sales.line_list", row["description"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_table_type_s_row_describes_its_values_as_a_client_sends_them_not_as_for_json_writes_them()
    {
        var row = Definition(Emit(Fixture.Named("till").Ir), "ReadingListRow")["properties"]!;
        var takenAt = new Regex(row["taken_at"]!["pattern"]!.GetValue<string>(), RegexOptions.None, TimeSpan.FromSeconds(1));

        // A datetime2(0) in whole seconds: a fraction, which the server would round without an error, is refused.
        Assert.Matches(takenAt, "2026-11-19T10:20:30");
        Assert.DoesNotMatch(takenAt, "2026-11-19T10:20:30.7");

        // A bigint as a number or the string of its digits, as the parameters' Zod takes it.
        Assert.Equal(["integer", "string", "null"], row["total"]!["anyOf"]!.AsArray().Select(s => s!["type"]!.GetValue<string>()));

        // char(3) at most 3: a shorter value sent is padded, so no minimum.
        Assert.Null(row["code"]!["minLength"]);
        Assert.Equal(3, row["code"]!["maxLength"]!.GetValue<int>());
    }

    /// <summary>The column holds fewer of what maxLength counts than it lets through, and replaces what its code page lacks: both are said, as the Zod row says them.</summary>
    [Theory]
    [InlineData("nvarchar(10)", "nvarchar(10) holds at most 10 UTF-16 code units. maxLength counts code points", false)]
    [InlineData("nchar(10)", "nchar(10) holds at most 10 UTF-16 code units. maxLength counts code points", false)]
    [InlineData("varchar(10) COLLATE Latin1_General_CI_AS", null, true)]
    [InlineData("varchar(10) COLLATE Latin1_General_100_CI_AS_SC_UTF8", "varchar(10) holds at most 10 bytes of UTF-8. maxLength counts code points", false)]
    [InlineData("char(10) COLLATE Japanese_CI_AS", "char(10) holds at most 10 bytes of a double-byte code page. maxLength counts code points", true)]
    [InlineData("varchar(10)", "varchar(10) holds at most 10 bytes, and its collation isn't declared. maxLength counts code points", true)]
    [InlineData("varchar(max)", null, true)]
    public void A_sent_string_s_note_says_what_its_column_holds(string column, string? holds, bool replaces)
    {
        var document = InferProcedure.Infer(
            "shop.*",
            ("type.sql", $"CREATE TYPE shop.label_list AS TABLE (label {column} NOT NULL);"),
            ("procedures.sql", "CREATE PROCEDURE shop.send_labels @labels shop.label_list READONLY AS SELECT 1 AS one;"));
        var label = Definition(Emit(document), "LabelListRow")["properties"]!["label"]!;
        var said = label["description"]!.GetValue<string>();

        Assert.Equal(column.Contains("max", StringComparison.Ordinal) ? null : 10, label["maxLength"]?.GetValue<int>());
        Assert.Equal(column.StartsWith('n'), said.Contains("may still be too long, and the server refuses it (error 8037).", StringComparison.Ordinal));
        Assert.Equal(holds is not null && !column.StartsWith('n'), said.Contains("may still be too long. The server refuses it, or may cut it short without an error:", StringComparison.Ordinal));
        Assert.Contains(holds ?? "", said, StringComparison.Ordinal);
        Assert.Equal(replaces, said.Contains("replaces any other character without an error", StringComparison.Ordinal));
        Assert.DoesNotContain("so the length is", said, StringComparison.Ordinal);
    }

    [Fact]
    public void A_table_type_s_json_or_vector_column_is_the_string_a_client_sends_and_a_vector_s_says_what_it_holds()
    {
        // Why: docs/decisions/0196-a-table-type-s-json-or-vector-column-is-json-text-as-its-parameter-is.md.
        var document = InferProcedure.Infer(
            "shop.*",
            ("type.sql", "CREATE TYPE shop.probe_list AS TABLE (attributes json NULL, embedding vector(3) NOT NULL);"),
            ("procedures.sql", "CREATE PROCEDURE shop.send_probes @probes shop.probe_list READONLY AS SELECT 1 AS one;"));
        var row = Definition(Emit(document), "ProbeListRow")["properties"]!;

        Assert.Equal("application/json", row["attributes"]!["contentMediaType"]!.GetValue<string>());
        Assert.Null(row["attributes"]!["contentSchema"]);
        Assert.Equal(["string", "null"], row["attributes"]!["type"]!.AsArray().Select(t => t!.GetValue<string>()));

        var embedding = row["embedding"]!;
        Assert.Equal("string", embedding["type"]!.GetValue<string>());
        Assert.Equal("application/json", embedding["contentMediaType"]!.GetValue<string>());
        Assert.Equal("array", embedding["contentSchema"]!["type"]!.GetValue<string>());
        Assert.Equal((3, 3), (embedding["contentSchema"]!["minItems"]!.GetValue<int>(), embedding["contentSchema"]!["maxItems"]!.GetValue<int>()));
        Assert.Equal("number", embedding["contentSchema"]!["items"]!["type"]!.GetValue<string>());
    }
}
