using System.Text.RegularExpressions;
using Haruspex.Emit.Valibot;

namespace Haruspex.Tests.Emit.Valibot;

/// <summary>
/// A table type's json or vector column in its row's Valibot schema: checked and sent as a parameter of its type is, as the Zod
/// module's is, so a column and a parameter read the same. Why:
/// docs/decisions/0196-a-table-type-s-json-or-vector-column-is-json-text-as-its-parameter-is.md.
/// </summary>
public class ValibotJsonColumnTests
{
    private const string Probes = "CREATE TYPE shop.probes AS TABLE (v vector(3) NULL, w vector(3) NOT NULL, j json NULL);";

    private const string SendProbes = "CREATE PROCEDURE shop.send_probes @v vector(3), @j json, @rows shop.probes READONLY AS SELECT 1 AS one;";

    /// <summary>The check of JSON text a caller writes for the <c>json</c> type (docs/decisions/0203-a-json-value-s-text-is-checked-for-what-the-server-was-seen-to-refuse.md).</summary>
    private const string CheckedText = "v.pipe(v.string(), v.check((text) => jsonTypeRefuses(text) === undefined, (issue) => jsonTypeRefuses(issue.input) ?? ''))";

    /// <summary>What each line <c>  name: …,</c> of the emitted module gives <paramref name="name"/>, in order.</summary>
    private static string[] Schemas(string ts, string name) =>
        [.. Regex.Matches(ts, $@"^  {name}: (.*),$", RegexOptions.Multiline, TimeSpan.FromSeconds(1)).Select(m => m.Groups[1].Value)];

    [Fact]
    public void A_vector_or_json_column_is_checked_and_sent_as_a_parameter_of_its_type_is()
    {
        var ts = ValibotEmitter.Emit(InferProcedure.Infer("shop.*", ("type.sql", Probes), ("procedures.sql", SendProbes))).Expected();

        // The row's column first, then the parameter: a nullable column reads as the parameter, which is nullable, does.
        var vectors = Schemas(ts, "v");
        Assert.Equal(2, vectors.Length);
        Assert.Equal(vectors[1], vectors[0]);
        Assert.StartsWith("v.nullable(v.pipe(v.pipe(v.array(v.pipe(v.number(), v.finite(), ", vectors[0], StringComparison.Ordinal);
        Assert.EndsWith(", v.minLength(3), v.maxLength(3)), v.rawTransform(({ dataset, addIssue }) => sentJson(dataset.value, (message) => { addIssue({ message }) })), v.string()))", vectors[0], StringComparison.Ordinal);
        Assert.Equal([vectors[0]["v.nullable(".Length..^1]], Schemas(ts, "w"));

        // A json column's text is checked as a json parameter's is.
        Assert.Equal([$"v.nullable({CheckedText})", $"v.nullable({CheckedText})"], Schemas(ts, "j"));

        // The row's type is the array a caller gives, not the text the schema gives.
        Assert.Contains("export type ProbesRow = v.InferInput<typeof ProbesRowSchema>", ts, StringComparison.Ordinal);
        Assert.Contains("export type SendProbesParams = v.InferInput<typeof SendProbesParamsSchema>", ts, StringComparison.Ordinal);
    }

    [Fact]
    public void Parameters_whose_only_vector_is_a_table_valued_parameter_s_column_are_the_type_the_schema_takes()
    {
        // No parameter of its own is a vector, so only the row's vector column makes the parameters' type the array a caller gives.
        var ts = ValibotEmitter.Emit(InferProcedure.Infer("shop.*", ("type.sql", Probes), ("procedures.sql", "CREATE PROCEDURE shop.send_rows @rows shop.probes READONLY AS SELECT 1 AS one;"))).Expected();

        Assert.Contains("export type SendRowsParams = v.InferInput<typeof SendRowsParamsSchema>", ts, StringComparison.Ordinal);
    }

    [Fact]
    public void A_row_of_json_columns_alone_is_the_type_its_schema_gives()
    {
        var ts = ValibotEmitter.Emit(
            InferProcedure.Infer("shop.*", ("type.sql", "CREATE TYPE shop.notes AS TABLE (j json NOT NULL);"), ("procedures.sql", "CREATE PROCEDURE shop.send_notes @rows shop.notes READONLY AS SELECT 1 AS one;"))).Expected();

        Assert.Contains("export type NotesRow = v.InferOutput<typeof NotesRowSchema>", ts, StringComparison.Ordinal);
        Assert.Contains("export type SendNotesParams = v.InferOutput<typeof SendNotesParamsSchema>", ts, StringComparison.Ordinal);
        Assert.Equal([CheckedText], Schemas(ts, "j"));

        // The helper that reads JSON text back is for results; a module whose only JSON text is sent has none.
        Assert.DoesNotContain("jsonText", ts, StringComparison.Ordinal);
    }
}
