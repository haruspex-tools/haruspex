using Haruspex.Collections;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// An <c>AI_GENERATE_CHUNKS</c> call in FROM, <c>AI_GENERATE_CHUNKS(SOURCE = d.body, CHUNK_TYPE = FIXED, CHUNK_SIZE = 100) AS c</c>:
/// <c>chunk</c>, <c>chunk_order</c>, <c>chunk_offset</c> and <c>chunk_length</c>.
/// </summary>
/// <param name="Syntax">The call.</param>
/// <param name="Arguments">The scope its arguments are read in.</param>
/// <param name="Columns">Its columns (see <see cref="ColumnsOf"/>); null when they aren't known.</param>
public sealed record ChunksCall(AIGenerateFixedChunksTableReference Syntax, QueryScope Arguments, EquatableArray<string>? Columns)
    : RelationSymbol(Syntax?.Alias?.Value ?? "AI_GENERATE_CHUNKS", Columns)
{
    /// <summary>
    /// The columns a call gives (observed: Ai_generate_chunks_gives_chunks_of_its_sources_type_never_null_and_no_rows_for_a_null_or_empty_source):
    /// <c>chunk_set_id</c> too with <c>ENABLE_CHUNK_SET_ID = 1</c>, which ScriptDom 180.140 doesn't parse, so a script that asks
    /// for it doesn't parse either. Should a later ScriptDom read it, a call that names it is left unknown until it is observed
    /// through that parser.
    /// </summary>
    public static EquatableArray<string>? ColumnsOf(AIGenerateFixedChunksTableReference call)
    {
        ArgumentNullException.ThrowIfNull(call);
        return call.EnableChunkSetId is null ? ["chunk", "chunk_order", "chunk_offset", "chunk_length"] : null;
    }

    /// <summary>The expressions its rows are read from: the source, the chunk size and the overlap.</summary>
    public IReadOnlyList<ScalarExpression> Read => [.. new[] { Syntax.Source, Syntax.ChunkSize, Syntax.Overlap }.OfType<ScalarExpression>()];
}
