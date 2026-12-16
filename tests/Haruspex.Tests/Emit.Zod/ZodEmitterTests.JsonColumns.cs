using System.Text.RegularExpressions;
using Haruspex.Emit.Zod;

namespace Haruspex.Tests.Emit.Zod;

/// <summary>
/// A table type's json or vector column in its row's schema: checked and sent as a parameter of its type is, so a column and a
/// parameter read the same. Why: docs/decisions/0196-a-table-type-s-json-or-vector-column-is-json-text-as-its-parameter-is.md.
/// </summary>
public partial class ZodEmitterTests
{
    private const string Probes = "CREATE TYPE shop.probes AS TABLE (v vector(3) NULL, w vector(3) NOT NULL, j json NULL);";

    private const string SendProbes = "CREATE PROCEDURE shop.send_probes @v vector(3), @j json, @rows shop.probes READONLY AS SELECT 1 AS one;";

    /// <summary>The check of JSON text a caller writes for the <c>json</c> type (docs/decisions/0203-a-json-value-s-text-is-checked-for-what-the-server-was-seen-to-refuse.md).</summary>
    private const string CheckedText = "z.string().refine((text) => jsonTypeRefuses(text) === undefined, { error: (issue) => jsonTypeRefuses(String(issue.input)) })";

    /// <summary>What each line <c>  name: …,</c> of the emitted module gives <paramref name="name"/>, in order.</summary>
    private static string[] Schemas(string ts, string name) =>
        [.. Regex.Matches(ts, $@"^  {name}: (.*),$", RegexOptions.Multiline, TimeSpan.FromSeconds(1)).Select(m => m.Groups[1].Value)];

    [Fact]
    public void A_vector_or_json_column_is_checked_and_sent_as_a_parameter_of_its_type_is()
    {
        var ts = ZodEmitter.Emit(InferProcedure.Infer("shop.*", ("type.sql", Probes), ("procedures.sql", SendProbes)), new ZodOptions()).Expected();

        // The row's column first, then the parameter: a nullable column reads as the parameter, which is nullable, does.
        var vectors = Schemas(ts, "v");
        Assert.Equal(2, vectors.Length);
        Assert.Equal(vectors[1], vectors[0]);
        Assert.EndsWith(".transform((value, ctx) => sentJson(value, (message) => ctx.issues.push({ code: 'custom', message, input: value }))).pipe(z.string()).nullable()", vectors[0], StringComparison.Ordinal);
        Assert.Equal([vectors[0][..^".nullable()".Length]], Schemas(ts, "w"));

        // A json column's text is checked as a json parameter's is.
        Assert.Equal([CheckedText + ".nullable()", CheckedText + ".nullable()"], Schemas(ts, "j"));

        // The row's type is the array a caller gives, not the text the schema gives.
        Assert.Contains("export type ProbesRow = z.input<typeof ProbesRowSchema>", ts, StringComparison.Ordinal);
        Assert.Contains("export type SendProbesParams = z.input<typeof SendProbesParamsSchema>", ts, StringComparison.Ordinal);
    }

    [Fact]
    public void Parameters_whose_only_vector_is_a_table_valued_parameter_s_column_are_the_type_the_schema_takes()
    {
        // No parameter of its own is a vector, so only the row's vector column makes the parameters' type the array a caller gives.
        var ts = ZodEmitter.Emit(InferProcedure.Infer("shop.*", ("type.sql", Probes), ("procedures.sql", "CREATE PROCEDURE shop.send_rows @rows shop.probes READONLY AS SELECT 1 AS one;")), new ZodOptions()).Expected();

        Assert.Contains("export type SendRowsParams = z.input<typeof SendRowsParamsSchema>", ts, StringComparison.Ordinal);
    }

    [Fact]
    public void A_row_of_json_columns_alone_is_the_type_its_schema_gives()
    {
        var ts = ZodEmitter.Emit(
            InferProcedure.Infer("shop.*", ("type.sql", "CREATE TYPE shop.notes AS TABLE (j json NOT NULL);"), ("procedures.sql", "CREATE PROCEDURE shop.send_notes @rows shop.notes READONLY AS SELECT 1 AS one;")),
            new ZodOptions()).Expected();

        Assert.Contains("export type NotesRow = z.infer<typeof NotesRowSchema>", ts, StringComparison.Ordinal);
        Assert.Equal([CheckedText], Schemas(ts, "j"));

        // The helper that reads JSON text back is for results; a module whose only JSON text is sent has none, as a linter reports one.
        Assert.DoesNotContain("jsonText", ts, StringComparison.Ordinal);
    }
}
