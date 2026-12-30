using Haruspex.Collections;
using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Semantics;

/// <summary>What a name means, as far as the project can say.</summary>
/// <param name="Kind">What kind of thing it is.</param>
public sealed record NameMeaning(MeaningKind Kind)
{
    /// <summary>The objects of the project it means, or may mean: each it may be, where <see cref="IsSure"/> is false.</summary>
    public EquatableArray<SchemaObject> Objects { get; init; } = [];

    /// <summary>The assemblies or DDL triggers it means, or may mean, by their names, which have one part: each it may be, where <see cref="IsSure"/> is false. Empty for any other.</summary>
    public EquatableArray<WantedName> OneParts { get; init; } = [];

    /// <summary>
    /// Whether it surely means <see cref="Objects"/> or <see cref="OneParts"/>. It doesn't where there are several, a statement may change what the name means, the collation may take one
    /// name for another, a SQLCMD variable is part of it, or it names another database that may be this one.
    /// </summary>
    public bool IsSure { get; init; }

    /// <summary>The names that would satisfy it, where it finds nothing, or finds something that a statement may change.</summary>
    public EquatableArray<WantedName> Wanted { get; init; } = [];

    /// <summary>Whether it may be any object at all, since a statement may give the name to one that it doesn't write as a literal.</summary>
    public bool MayBeAny { get; init; }

    /// <summary>
    /// The schemas looked in for a name without one that finds an object, in order: an object added to one before the last would be found in its place. A null one
    /// is any schema, since the caller's isn't known. Null for a name that gives its schema, and one that finds nothing.
    /// </summary>
    public EquatableArray<string?>? Searched { get; init; }

    /// <summary>The database the name gives; null for one that gives none.</summary>
    public string? Database { get; init; }

    /// <summary>The linked server the name gives; null for one that gives none.</summary>
    public string? Server { get; init; }

    /// <summary>
    /// For a temporary table or a cursor, whether the fragment surely made it before this use, so that it can't be its caller's: false where anything between may
    /// have taken it away, a call, a trigger or a rollback included.
    /// </summary>
    public bool IsOwn { get; init; }

    /// <summary>For a cursor, whether the statement says <c>LOCAL</c>, <c>GLOBAL</c> or neither, which the database's default then decides.</summary>
    public CursorScope Cursor { get; init; }
}
