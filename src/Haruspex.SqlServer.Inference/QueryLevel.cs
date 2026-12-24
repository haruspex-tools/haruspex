namespace Haruspex.SqlServer.Inference;

/// <summary>What a statement's hints say of the level it is optimised at (<see cref="QueryLevels"/>).</summary>
/// <param name="Level">The compatibility level; null where it isn't known.</param>
/// <param name="Why">Why the level is that, or isn't known, as a clause that ends a reason; null where it is the database's.</param>
/// <param name="NeverInlines">Whether a hint stops the server inlining a scalar function the statement calls.</param>
internal readonly record struct QueryLevel(int? Level, string? Why = null, bool NeverInlines = false);
