namespace Haruspex.SqlServer.Model;

/// <summary>What may have SQL Server scan a table for a key (<see cref="KeyScanCause"/>).</summary>
public enum KeyScanKind
{
    /// <summary>A columnstore index of the table, clustered or not, on any column, filtered or not.</summary>
    Columnstore,

    /// <summary>A view with an index, whose text names the table.</summary>
    IndexedView,

    /// <summary>An indexed view, or what may be one, whose text the source doesn't hold, so that it may read any table; or an index that may be of such a view, since a package doesn't say what it is of.</summary>
    UnreadIndexedView,
}
