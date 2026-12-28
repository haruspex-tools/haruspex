using Haruspex.Collections;
using Haruspex.Diagnostics;

namespace Haruspex.SqlServer.Model;

/// <summary>A foreign key a <c>CREATE TABLE</c> declares, on the table or on a column.</summary>
/// <param name="Name">Its name, or null when SQL Server is left to generate one.</param>
/// <param name="Columns">Its own table's columns, in the order written.</param>
/// <param name="Referenced">The table it references.</param>
/// <param name="ReferencedColumns">That table's columns, each beside its own; empty when none are written, for the primary key's.</param>
public sealed record ForeignKey(string? Name, EquatableArray<string> Columns, ObjectName Referenced, EquatableArray<string> ReferencedColumns)
{
    /// <summary>
    /// Whether <see cref="Referenced"/> is written with its schema. Without one, SQL Server looks in the creator's default schema and
    /// then in <c>dbo</c>, and the name here is <c>dbo</c>'s.
    /// </summary>
    public bool IsQualified { get; init; }

    /// <summary>What deleting a referenced row does to this table's.</summary>
    public ForeignKeyAction OnDelete { get; init; }

    /// <summary>What changing a referenced row's key does to this table's.</summary>
    public ForeignKeyAction OnUpdate { get; init; }

    /// <summary>Where it is written; null in a package, which doesn't say.</summary>
    public SourceLocation? At { get; init; }
}
