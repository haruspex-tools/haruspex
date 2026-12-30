namespace Haruspex.SqlServer.Semantics;

/// <summary>A name that would satisfy one that finds nothing.</summary>
/// <param name="Set">The set of names it is in.</param>
/// <param name="Schema">Its schema; null where it may be any, or the set has none.</param>
/// <param name="Name">Its name; null where it may be any.</param>
public sealed record WantedName(WantedSet Set, string? Schema, string? Name);
