using Haruspex.Collections;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Sources;

/// <summary>A script as the server parses each of its batches, with what its separators say of how often each runs.</summary>
/// <param name="Script">The batches.</param>
/// <param name="Counted">Those whose <c>GO</c> gives a count other than 1, in order.</param>
internal sealed record ParsedScript(TSqlScript Script, EquatableArray<CountedBatch> Counted);
