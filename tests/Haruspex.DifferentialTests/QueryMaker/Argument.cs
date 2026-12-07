namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>An argument of a call: as SqlClient sends it, and as an <c>EXEC</c> in a shrunk case writes it.</summary>
internal sealed record Argument(string Name, RunArgument Run, string Sql);
