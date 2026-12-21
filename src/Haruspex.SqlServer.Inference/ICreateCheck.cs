using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// One of the checks SQL Server makes of a module's expressions when it creates it, given each node of the text in turn by
/// <see cref="ExpressionsAtCreate"/>. It answers from the node and its scope alone, never from whether another module is refused, so
/// what it finds is the same whichever module is asked about first.
/// </summary>
internal interface ICreateCheck
{
    /// <summary>
    /// Adds to <paramref name="found"/> what the server surely refuses <paramref name="node"/> for, each in its place in the server's
    /// order (<see cref="PlacedRefusal"/>). A node is given before the nodes inside it.
    /// </summary>
    /// <param name="node">An expression, a predicate, a clause or a statement.</param>
    /// <param name="scope">Where it stands.</param>
    /// <param name="found">What is found so far.</param>
    void Check(TSqlFragment node, CreateScope scope, List<PlacedRefusal> found);
}
