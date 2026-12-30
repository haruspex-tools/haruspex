namespace Haruspex.SqlServer.Semantics;

/// <summary>What a write does.</summary>
[Flags]
public enum WriteOperations
{
    /// <summary>Nothing: the use isn't a write.</summary>
    None = 0,

    /// <summary>Adds rows.</summary>
    Insert = 1,

    /// <summary>Changes rows.</summary>
    Update = 2,

    /// <summary>Takes rows away, one by one.</summary>
    Delete = 4,

    /// <summary>Takes every row away at once, which fires no trigger.</summary>
    Truncate = 8,

    /// <summary>Makes the table from a query's rows: <c>SELECT … INTO</c>.</summary>
    Create = 16,

    /// <summary>Changes its definition: makes, alters, moves or drops it.</summary>
    Define = 32,
}
