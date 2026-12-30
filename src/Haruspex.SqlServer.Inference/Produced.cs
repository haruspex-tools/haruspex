using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Ir;

namespace Haruspex.SqlServer.Inference;

/// <summary>A result set one path returns at a position, from the statement at <paramref name="At"/>.</summary>
internal sealed record Produced(ResultShape Result, SourceLocation At)
{
    /// <summary>
    /// Whether a <c>TRY</c> round the statement that sends it, here or in a procedure above, may take an error the statement raises and go on
    /// (<c>Walker.Taken</c>). The error a <c>WITH RESULT SETS</c> further out raises of the set is raised there.
    /// </summary>
    public bool ErrorMayBeTaken { get; init; }

    /// <summary>
    /// Why SQL Server may refuse the set under a <c>WITH RESULT SETS</c>, the call going on all the same: then it doesn't arrive, but it keeps its place
    /// among the sets a declaration further out is held to. Empty where it arrives.
    /// </summary>
    public EquatableArray<IrNullReason> RefusedBecause { get; init; } = [];

    /// <summary>Whether it is surely refused, and so never arrives: one past those declared (11535).</summary>
    public bool NeverArrives { get; init; }

    /// <summary>The statement's place alone: it tells nearly every two apart, and the shape's hash would read all of it for each path that joins.</summary>
    public override int GetHashCode() => At.GetHashCode();
}
