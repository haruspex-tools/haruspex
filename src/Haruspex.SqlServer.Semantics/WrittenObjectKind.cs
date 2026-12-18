namespace Haruspex.SqlServer.Semantics;

/// <summary>What a table's or function's name a statement writes means here (<see cref="WrittenObject"/>).</summary>
public enum WrittenObjectKind
{
    /// <summary>A local temporary table, there only once something creates it.</summary>
    Temporary,

    /// <summary>An object of another database or a linked server, which the project doesn't show.</summary>
    Elsewhere,

    /// <summary>A name the project has no object of, or no function of where a function is called.</summary>
    Missing,

    /// <summary>An object of the project: <see cref="WrittenObject.Found"/>.</summary>
    Found,
}
