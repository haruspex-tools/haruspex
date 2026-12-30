namespace Haruspex.SqlServer.Semantics;

/// <summary>What a statement does to what a name means.</summary>
public enum NameUse
{
    /// <summary>Reads its rows.</summary>
    Reads,

    /// <summary>Changes its rows or its definition (<see cref="WriteOperations"/>).</summary>
    Writes,

    /// <summary>Runs it.</summary>
    Executes,

    /// <summary>Names it, and neither reads, changes nor runs it.</summary>
    References,
}
