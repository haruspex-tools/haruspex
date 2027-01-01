using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Graph;

/// <summary>A <see cref="Declaration"/> with the names in it.</summary>
/// <param name="What">The declaration.</param>
/// <param name="Id">The id of the object it is about, or may be about.</param>
/// <param name="Name">That object's name.</param>
/// <param name="Stands">Whether what it says surely is so: it runs, and nothing takes a part of the object away or changes the object otherwise.</param>
internal sealed record ReadDeclaration(Declaration What, string Id, ObjectName Name, bool Stands)
{
    /// <summary>Where the names are of a part that some statement turns off: a constraint, the link to a history table, or a policy's predicate.</summary>
    public EquatableArray<SourceLocation> Off { get; init; } = [];

    /// <summary>Whether what it says by a name surely is so.</summary>
    /// <param name="name">The name.</param>
    public bool StandsAt(WrittenName name) => Stands && !Off.Contains(name.At);

    /// <summary>Where its names are given, and looked for: in the schema of whoever runs the script, which isn't known.</summary>
    public NamePlace Place => new(What.From.Span, SchemaSearch.Caller) { IsDynamic = What.IsDynamic };
}
