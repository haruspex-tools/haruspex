namespace Haruspex.SqlServer.Model;

/// <summary>What a <c>CREATE SEQUENCE</c> says of its numbers, which decides whether SQL Server creates it.</summary>
/// <param name="Start">Where it starts; null when it doesn't say.</param>
/// <param name="Increment">What it goes up by; null when it doesn't say.</param>
/// <param name="Least">Its <c>MINVALUE</c>; null when it has none.</param>
/// <param name="Greatest">Its <c>MAXVALUE</c>; null when it has none.</param>
public sealed record SequenceCreation(decimal? Start, decimal? Increment, decimal? Least, decimal? Greatest)
{
    /// <summary>The first clause haruspex doesn't read, as T-SQL spells it; null when every clause is read (<see cref="TableCreation.NotRead"/>).</summary>
    public string? NotRead { get; init; }
}
