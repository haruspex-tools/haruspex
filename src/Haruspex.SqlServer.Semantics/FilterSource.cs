namespace Haruspex.SqlServer.Semantics;

/// <summary>A filter of the query that reads the value, by the condition's location (decision 0153).</summary>
/// <param name="At">Where the condition is.</param>
public sealed record FilterSource(string At) : FactSource;
