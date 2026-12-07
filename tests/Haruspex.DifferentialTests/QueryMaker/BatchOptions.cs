namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>A batch's bounds.</summary>
/// <param name="Procedures">How many procedures it generates.</param>
/// <param name="Budget">How long it may run before it stops calling procedures, shrinking included.</param>
/// <param name="Shrinks">How many distinct failures it shrinks; the rest are listed unshrunk.</param>
/// <param name="ShrinkTries">How many candidates the shrinker may run for one failure.</param>
internal sealed record BatchOptions(int Procedures = 200, TimeSpan? Budget = null, int Shrinks = 5, int ShrinkTries = 300)
{
    public TimeSpan Limit => Budget ?? TimeSpan.FromMinutes(15);
}
