using Haruspex.Collections;
using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Semantics;

/// <summary>The call names a function without a schema, and more than one schema has an object of that name: which runs depends on the caller.</summary>
/// <param name="Name">The name as written, without a schema.</param>
/// <param name="Candidates">The objects of that name, of any kind, in order of their full names.</param>
public sealed record AmbiguousCallee(string Name, EquatableArray<SchemaObject> Candidates) : Callee
{
    /// <summary>Why, where it isn't the caller's default schema but the collation (<see cref="UnsureObjects"/>); null otherwise.</summary>
    public string? Why { get; init; }
}
