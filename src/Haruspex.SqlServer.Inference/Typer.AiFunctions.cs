using Haruspex.Ir;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// SQL Server 2025's AI functions: AI_GENERATE_CHUNKS, a rowset, and AI_GENERATE_EMBEDDINGS, a scalar. The observations are in
// the differential tests' VectorObservationTests, and why the chunks' columns are claimed never null, though the server
// describes them as nullable, in docs/decisions/0184-a-vector-is-json-text-holding-its-dimensions-reals.md.
internal sealed partial class Typer
{
    /// <summary>The least compatibility level that parses <c>AI_GENERATE_CHUNKS</c>.</summary>
    private const int ChunksLevel = 170;

    /// <summary>
    /// <c>AI_GENERATE_CHUNKS</c> in FROM: <c>chunk</c>, the source's string type made varying, of its declared length, max staying
    /// max; <c>chunk_order</c> and <c>chunk_offset</c> bigint, <c>chunk_length</c> int. None is ever NULL, though the server describes each as nullable: a NULL or empty source gives no rows, and a
    /// source of spaces, one shorter than a chunk, and every overlap give a value in each row (observed:
    /// Ai_generate_chunks_gives_chunks_of_its_sources_type_never_null_and_no_rows_for_a_null_or_empty_source). A source that isn't
    /// <c>char</c>, <c>varchar</c>, <c>nchar</c> or <c>nvarchar</c> is refused, and is not modelled
    /// (Ai_generate_chunks_refuses_a_source_that_is_not_a_string); nor is the NULL literal, which gives no rows, and a chunk of no
    /// type this reads. Below compatibility level 170 SQL Server doesn't parse it
    /// (Ai_generate_chunks_needs_compatibility_level_170), so it is unknown in a project known to be below; at a level not known it
    /// is typed, since wherever it runs it gives these columns
    /// (<c>docs/decisions/0067-a-function-a-compatibility-level-lacks-is-unknown-only-at-a-level-known-to-lack-it.md</c>).
    /// </summary>
    private LocalRelationValues Chunks(ChunksCall symbol, ReadScope scope)
    {
        var reference = symbol.Syntax;
        var at = At(reference);
        if (model.Settings?.CompatibilityLevel is < ChunksLevel and var level)
        {
            return LocalRelationValues.Unknown(Unsupported(
                IrUnknownReason.UnsupportedSource,
                $"AI_GENERATE_CHUNKS needs compatibility level {ChunksLevel}; at the project's, {level}, SQL Server doesn't parse it (102).",
                at));
        }

        if (symbol.Columns is not { } columns)
            return LocalRelationValues.Unknown(Unsupported(IrUnknownReason.UnsupportedSource, $"{Text(reference)}: AI_GENERATE_CHUNKS with ENABLE_CHUNK_SET_ID is not modelled.", at));
        if (Strip(reference.Source) is NullLiteral)
            return LocalRelationValues.Unknown(Unsupported(IrUnknownReason.UnsupportedSource, $"{Text(reference)}: AI_GENERATE_CHUNKS of the NULL literal is not modelled.", at));

        var (values, unknown) = Arguments([reference.Source], scope);
        if (unknown is not null)
            return LocalRelationValues.Unknown((UnknownShape)unknown.Shape);
        if (values[0].IsLiveJson || values[0].Shape is JsonTextShape || StringOf(values[0]) is not { } text || text.Type.IsAnyOf(BuiltInType.Text, BuiltInType.NText))
            return LocalRelationValues.Unknown(Unsupported(IrUnknownReason.UnsupportedSource, $"{Text(reference)}: SQL Server refuses a source that is not char, varchar, nchar or nvarchar.", at));

        return new LocalRelationValues(
            columns,
            [
                Typed(ScalarType.CharacterString(text.IsNational, varying: true, text.IsMax ? -1 : text.Length), [], reference),
                Typed(ScalarType.Of(BuiltInType.BigInt), [], reference),
                Typed(ScalarType.Of(BuiltInType.BigInt), [], reference),
                Typed(ScalarType.Of(BuiltInType.Int), [], reference),
            ],
            null);
    }

    /// <summary>
    /// <c>AI_GENERATE_EMBEDDINGS(input USE MODEL m [PARAMETERS p])</c>: <c>json</c>, as the server stores it, which a client that
    /// doesn't negotiate the type receives as text and <c>FOR JSON</c> nests as JSON. What it holds is the model's answer, which
    /// no schema here says, so its content is unknown; and it may be NULL (<c>function-result</c>), since the model, reached over
    /// the network when the query runs, decides what comes back. It compiles, given an external model, with
    /// <c>PREVIEW_FEATURES</c> off and the server's <c>external rest endpoint enabled</c> off (observed:
    /// Ai_generate_embeddings_is_json_and_compiles_without_calling_its_model, which never calls a model).
    /// </summary>
    private Value Embeddings(AIGenerateEmbeddingsFunctionCall call, ReadScope scope)
    {
        var (_, unknown) = Arguments(new[] { call.Input, call.OptionalParameters }.OfType<ScalarExpression>(), scope);
        if (unknown is not null)
            return unknown;
        return new Value(
            Unsupported(IrUnknownReason.JsonShapeUnknown, $"{Text(call)}: what AI_GENERATE_EMBEDDINGS holds is its model's answer, which no schema here says.", At(call)),
            [new IrNullReason(IrNullRule.FunctionResult, At(call).ToString())],
            IsLiveJson: true);
    }
}
