namespace Haruspex.GraphDocument;

/// <summary>What a write does.</summary>
public enum GraphOperation
{
    /// <summary>Adds rows.</summary>
    Insert,

    /// <summary>Changes rows.</summary>
    Update,

    /// <summary>Takes rows away.</summary>
    Delete,

    /// <summary>Takes every row away at once.</summary>
    Truncate,

    /// <summary>Makes the table from a query's rows.</summary>
    Create,

    /// <summary>Makes, changes, moves or drops the definition.</summary>
    Define,
}
