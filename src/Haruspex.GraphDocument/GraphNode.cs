using Haruspex.Collections;

namespace Haruspex.GraphDocument;

/// <summary>An object: of the database, of another one that it names, or of the system.</summary>
/// <param name="Id">Its id: the set of names it is in, a colon and its name, as the first definition spells it (<c>object:apiary.hive</c>).</param>
/// <param name="Name">Its name, without the set's.</param>
public sealed record GraphNode(string Id, string Name)
{
    /// <summary>What kind of object it is, such as <c>table</c>; null where the source doesn't say, as of one in another database.</summary>
    public string? Kind { get; init; }

    /// <summary>
    /// Where it comes from: <c>source</c>, <c>reference</c> for one that only another project or package of the same database defines, <c>system</c>, or <c>statement</c> for one
    /// that only a statement in a body makes. Null for one of another database.
    /// </summary>
    public string? Origin { get; init; }

    /// <summary>Whether it is a module <c>WITH SCHEMABINDING</c>: the server refuses to drop what it names, or to change it in a way the module would notice.</summary>
    public bool IsSchemaBound { get; init; }

    /// <summary>The database a name gives; null for an object of the one that was read.</summary>
    public string? Database { get; init; }

    /// <summary>The linked server a name gives; null where it gives none.</summary>
    public string? Server { get; init; }

    /// <summary>
    /// Where it is defined, then each place where another statement declares something more of it, such as an index or a key. So more than one place doesn't mean that it is defined twice: an
    /// entry says that (<c>defined-twice</c>). Empty for one the source doesn't define.
    /// </summary>
    public EquatableArray<GraphPlace> Definitions { get; init; } = [];
}
