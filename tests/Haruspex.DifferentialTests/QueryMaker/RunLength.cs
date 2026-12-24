namespace Haruspex.DifferentialTests.QueryMaker;

/// <summary>How long a run of the query maker goes on: a number of batches, a time, or whichever of the two ends first.</summary>
internal sealed record RunLength(int Batches, TimeSpan? Time)
{
    /// <summary>The longest one batch may take, whatever the run has left.</summary>
    public static readonly TimeSpan MostForABatch = TimeSpan.FromMinutes(15);

    /// <summary>One batch when neither is given, and as many as fit when only a time is.</summary>
    public static RunLength From(int? batches, int? minutes) =>
        new(batches ?? (minutes is null ? 1 : int.MaxValue), minutes is { } m ? TimeSpan.FromMinutes(m) : null);

    /// <summary>Whether another batch starts after <paramref name="done"/> of them and <paramref name="elapsed"/>.</summary>
    public bool Another(int done, TimeSpan elapsed) => done < Batches && !(elapsed >= Time);

    /// <summary>How long the next batch may take, shrinking included.</summary>
    public TimeSpan Left(TimeSpan elapsed)
    {
        if (Time is not { } time)
            return MostForABatch;
        var left = time - elapsed;
        return left < TimeSpan.Zero ? TimeSpan.Zero : left < MostForABatch ? left : MostForABatch;
    }
}
