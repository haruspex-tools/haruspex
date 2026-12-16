using Haruspex.Collections;
using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// In a module's definition, its schema has an object whose name the collation may or may not take for the one written, and
/// <c>dbo</c> has one too: which is read depends on rules of the collation haruspex doesn't model (<see cref="NameComparison"/>).
/// </summary>
/// <param name="Candidates">The module's schema's objects and then <c>dbo</c>'s, for a message to list.</param>
/// <param name="Collation">The collation, in words for a reason.</param>
public sealed record UnsureObjects(EquatableArray<SchemaObject> Candidates, string Collation) : SchemaNameResolution
{
    /// <summary>Why the name means no one object, in a sentence naming the name and each candidate.</summary>
    /// <param name="name">The name as written.</param>
    public string Why(string name) =>
        $"{name} may be {Candidates[0].Name} or {string.Join(" or ", Candidates.Skip(1).Select(c => c.Name))}: which depends on how {Collation} compares names, which haruspex doesn't model.";
}
