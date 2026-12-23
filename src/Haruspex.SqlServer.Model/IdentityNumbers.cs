namespace Haruspex.SqlServer.Model;

/// <summary>The numbers an identity column starts at and goes up by, 1 and 1 where it doesn't say.</summary>
/// <param name="Seed">Where it starts.</param>
/// <param name="Increment">What it goes up by.</param>
public sealed record IdentityNumbers(decimal Seed, decimal Increment);
