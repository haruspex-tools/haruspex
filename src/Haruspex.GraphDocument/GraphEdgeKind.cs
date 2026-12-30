namespace Haruspex.GraphDocument;

/// <summary>What one object does to another. The kinds are closed: a new one raises the format's version.</summary>
public enum GraphEdgeKind
{
    /// <summary>Reads its rows.</summary>
    Reads,

    /// <summary>Changes its rows or its definition.</summary>
    Writes,

    /// <summary>Runs it.</summary>
    Executes,

    /// <summary>Sets it off: a write to a table sets off its triggers.</summary>
    Fires,

    /// <summary>Names it, and does none of the others.</summary>
    References,
}
