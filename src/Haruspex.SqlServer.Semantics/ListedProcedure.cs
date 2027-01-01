using Haruspex.Collections;

namespace Haruspex.SqlServer.Semantics;

/// <summary>A procedure of the server's whose arguments are read (<see cref="SystemProcedureNames"/>).</summary>
/// <param name="Arguments">What they name.</param>
/// <param name="Parameters">Its parameters, in order; none for one that names nothing.</param>
internal sealed record ListedProcedure(ArgumentNames Arguments, EquatableArray<string> Parameters)
{
    /// <summary>Whether it raises a DDL event, or isn't known not to.</summary>
    public bool RaisesEvent { get; init; } = true;
}
