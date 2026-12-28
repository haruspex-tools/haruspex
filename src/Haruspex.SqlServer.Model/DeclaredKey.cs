using Haruspex.Collections;
using Haruspex.Diagnostics;

namespace Haruspex.SqlServer.Model;

/// <summary>A primary key, unique constraint or index a <c>CREATE TABLE</c> declares, unique or not.</summary>
/// <param name="Name">Its name, or null when SQL Server is left to generate one.</param>
/// <param name="Columns">Its key columns' names, in key order.</param>
/// <param name="Kind">What it is.</param>
/// <param name="IsUnique">Whether no two rows share its columns' values.</param>
/// <param name="Clustered">What it says of being clustered; null when it says neither.</param>
public sealed record DeclaredKey(string? Name, EquatableArray<string> Columns, DeclaredKeyKind Kind, bool IsUnique, bool? Clustered)
{
    /// <summary>The columns an index includes without their being part of its key (<c>INCLUDE</c>).</summary>
    public EquatableArray<string> Included { get; init; } = [];

    /// <summary>Where it is written; null in a package, which doesn't say.</summary>
    public SourceLocation? At { get; init; }
}
