namespace Haruspex.SqlServer.Sources;

/// <summary>A batch of a script whose <c>GO</c> gives a count other than 1 (<see cref="BatchSeparators"/>).</summary>
/// <param name="Start">Where its text starts in the script, an offset from 0.</param>
/// <param name="End">Where its text ends: the offset of its <c>GO</c>.</param>
/// <param name="MayRepeat">Whether it may run more than once.</param>
/// <param name="MayNotRun">Whether it may not run at all, as <c>GO 0</c> has it in a deployment script.</param>
internal readonly record struct CountedBatch(int Start, int End, bool MayRepeat, bool MayNotRun)
{
    /// <summary>Whether what starts at <paramref name="offset"/> is in the batch.</summary>
    /// <param name="offset">An offset in the script.</param>
    public bool Holds(int offset) => Start <= offset && offset < End;
}
