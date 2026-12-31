using Haruspex.Collections;
using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// The call names a function without a schema, and which function runs isn't known: more than one schema has an object of that name, and the caller decides; or the name is a built-in rowset function's
/// too, and the compatibility level decides (<see cref="OwnRowsetFunctions"/>).
/// </summary>
/// <param name="Name">The name as written, without a schema.</param>
/// <param name="Candidates">The objects of that name, of any kind, in order of their full names; none where the level decides.</param>
public sealed record AmbiguousCallee(string Name, EquatableArray<SchemaObject> Candidates) : Callee
{
    /// <summary>Why, where it isn't the caller's default schema but the collation (<see cref="UnsureObjects"/>) or the compatibility level; null otherwise.</summary>
    public string? Why { get; init; }
}
