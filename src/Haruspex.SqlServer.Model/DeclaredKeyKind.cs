namespace Haruspex.SqlServer.Model;

/// <summary>What a <see cref="DeclaredKey"/> is.</summary>
public enum DeclaredKeyKind
{
    /// <summary>The primary key.</summary>
    PrimaryKey,

    /// <summary>A unique constraint.</summary>
    UniqueConstraint,

    /// <summary>An index (<c>INDEX … (…)</c>).</summary>
    Index,
}
