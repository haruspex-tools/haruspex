using Haruspex.Diagnostics;

namespace Haruspex.SqlServer.Model;

/// <summary>
/// An object of the schema with a name of its own: a table, a type, a synonym, or a module (a procedure, function, view or
/// trigger). Each knows its name and where it was read.
/// </summary>
/// <remarks>
/// <para>
/// A table a body declares for itself (<c>CREATE TABLE #t</c>, <c>DECLARE @t TABLE</c>) or a function returns is not one: it is
/// a <see cref="DeclaredTable"/>, which the schema's rules read as they read a <see cref="Table"/> (<see cref="ITable"/>).
/// </para>
/// <para>
/// A closed hierarchy: its constructor is not visible outside this assembly, so the kinds below are all there are, and a
/// reader can match on them knowing none is missing. Why the model uses closed hierarchies of records for what is one of
/// several, rather than a kind and fields that are null for the other kinds, is in decision 0031
/// (<c>docs/decisions/0031-the-model-is-closed-hierarchies-of-records.md</c>).
/// </para>
/// </remarks>
public abstract record SchemaObject
{
    /// <summary>Creates an object; only the kinds in this assembly can.</summary>
    /// <param name="name">Its name.</param>
    /// <param name="span">Where its definition is.</param>
    private protected SchemaObject(ObjectName name, SourceSpan span)
    {
        Name = name;
        Span = span ?? throw new ArgumentNullException(nameof(span));
    }

    /// <summary>The object's name.</summary>
    public ObjectName Name { get; }

    /// <summary>Where its definition is; every position inside it is in this span's file.</summary>
    public SourceSpan Span { get; }

    /// <summary>
    /// Why the statement that creates it may not run or may not leave it there, for what stands around it in its script (another
    /// statement of its batch, a transaction, a rename), in a few words; null where nothing there stops it. A procedure's or trigger's isn't
    /// looked for.
    /// </summary>
    public string? MayNotStand { get; init; }

    /// <summary>
    /// Where the batch starts that creates it with other tables, types or sequences: one the server refuses may keep the others from being
    /// made, before it or after it, so they stand only together. Null where it is alone in its batch.
    /// </summary>
    public SourceLocation? SharedBatch { get; init; }

    /// <summary>
    /// Whether its script may stop for good before it, by a <c>SET NOEXEC ON</c> under a condition, an install script's guard: what the same
    /// script defines isn't created then either, so only what another file defines may be created without it. As <see cref="MayNotStand"/>,
    /// a procedure's or trigger's isn't looked for.
    /// </summary>
    public bool IsGuarded { get; init; }

    /// <summary>
    /// Whether it is a table, type or sequence of a package, which was built or extracted from one that a server takes, so that a fault
    /// found in it would be of how the package is read.
    /// </summary>
    public bool IsPackaged { get; init; }

    /// <summary>The object's name.</summary>
    public sealed override string ToString() => Name.ToString();
}
