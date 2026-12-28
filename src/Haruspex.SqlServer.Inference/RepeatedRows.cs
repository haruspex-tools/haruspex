using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// The note <see cref="InferenceCodes.RepeatedRow"/>: that a result is claimed as any number of rows only because a scan may return its row twice
/// (docs/decisions/0242-a-scan-can-repeat-or-miss-a-row.md), and what the SQL can say to have one. It is given where the rows reach a client, at the first
/// source or scalar subquery whose lookup may be a scan (<see cref="Cardinality.RepeatedBy"/>).
/// </summary>
internal static class RepeatedRows
{
    /// <summary>The note for a query whose rows <paramref name="by"/> may repeat; null when nothing found does.</summary>
    /// <param name="by">The source, with what has it scanned where that is an index of the table or a view, or the subquery.</param>
    /// <param name="at">Where a piece of the query is.</param>
    public static Diagnostic? Note((BoundSource? Source, KeyScanCause? Because, TSqlFragment? Subquery) by, Func<TSqlFragment, SourceLocation> at) => by switch
    {
        ({ } source, var cause, _) => InferenceCodes.RepeatedRow.At(at(source.Syntax), Message(Read(source) + Because(cause))),
        (_, _, FunctionCall call) => InferenceCodes.RepeatedRow.At(at(call), Message($"the row that {FunctionSummaries.CalleeAnywhere(call)} reads may be looked up by a scan")),
        (_, _, { } subquery) => InferenceCodes.RepeatedRow.At(at(subquery), Message("this subquery's row may be looked up by a scan")),
        _ => null,
    };

    private static string Read(BoundSource source)
    {
        var name = source.Target switch
        {
            TableTarget { Table: var table } => table.Name.ToString(),
            RelationTarget { Relation: ViewRelation { View: var view } } => view.Name.ToString(),
            _ => source.WrittenName ?? "this source",
        };
        return source.Scan is null ? $"{name} may be read by a scan here" : $"a hint has {name} read by a scan";
    }

    private static string Because(KeyScanCause? cause) => cause switch
    {
        null => "",
        { Kind: KeyScanKind.Columnstore } => $" (it has a columnstore index, {cause.Name})",
        { Kind: KeyScanKind.IndexedView } => $" (an indexed view, {cause.Name}, reads it)",
        _ => $" ({cause.Name} may be an indexed view that reads it)",
    };

    private static string Message(string why) =>
        $"The query looks up one row by its key and may return two: {why}, which finds a second when another session moves the row or gives its key to another. So it is typed as returning any number of rows. "
        + "SELECT TOP (1) returns one at most. So does WITH (HOLDLOCK) on the table looked up, which keeps other sessions from changing any row the scan read until the transaction ends.";
}
