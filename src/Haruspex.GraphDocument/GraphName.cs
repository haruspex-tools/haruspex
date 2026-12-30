namespace Haruspex.GraphDocument;

/// <summary>A name that a doubt is about.</summary>
/// <param name="Set">The set of names it is in, as an id begins; null where it may be any.</param>
/// <param name="Schema">Its schema; null where it may be any, or the set has none.</param>
/// <param name="Name">Its name; null where it may be any.</param>
public sealed record GraphName(string? Set, string? Schema, string? Name);
