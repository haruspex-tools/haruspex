using Haruspex.Collections;
using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Inference;

/// <summary>What walking a procedure's body found.</summary>
/// <param name="End">The state at its end, joined over the paths that return successfully; null when none does.</param>
/// <param name="Escapes">The states an error may leave it from, when asked for (<see cref="CallContext.Escapes"/>).</param>
/// <param name="Blocker">The statement that makes its results impossible to list, if any; then nothing else is known.</param>
/// <param name="Declared">The procedures whose declared results it took, at any depth of calls.</param>
internal sealed record Walked(FlowState? End, EquatableArray<FlowState> Escapes, UnknownShape? Blocker, EquatableArray<ObjectName> Declared)
{
    /// <summary>
    /// Under <c>INSERT … EXEC</c> (<see cref="CallContext.Inserting"/>), why some rows the body sends into the table are not known:
    /// a call in it, at any depth, that is not followed, whose result sets go into the table too. Null when every row it may send is
    /// in <see cref="End"/>'s results.
    /// </summary>
    public UnknownShape? Unread { get; init; }

    /// <summary>
    /// Under <c>INSERT … EXEC</c>, what ends every path of the body, at any depth of calls, where nothing else ends one; then the <c>INSERT</c> always fails. None otherwise.
    /// </summary>
    public InsertingRefusals RefusedInserting { get; init; }

    /// <summary>
    /// Why SQL Server refuses to create the body, found from the types it declares, reached or not: a variable set beside a column
    /// it can't hold (<c>Walker.NotCreated</c>). Null when nothing found so. The caller applies it after the walk, with a repeated
    /// CTE name (<c>ProcedureCalls.NotCreated</c>), so that one place says why a body is not created.
    /// </summary>
    public UnknownShape? NotCreated { get; init; }

    /// <summary>
    /// The procedures of <paramref name="declared"/> and <paramref name="more"/>, each once, in the order of their names as
    /// written (ordinal), so that a document lists the claims they rest on in a stable order.
    /// </summary>
    public static EquatableArray<ObjectName> Union(EquatableArray<ObjectName> declared, IEnumerable<ObjectName> more) =>
        [.. declared.Concat(more).Distinct().OrderBy(name => name.ToString(), StringComparer.Ordinal)];
}
