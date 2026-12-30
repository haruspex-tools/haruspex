using Haruspex.Diagnostics;

namespace Haruspex.SqlServer.Inference;

/// <summary>A result set one path returns at a position, from the statement at <paramref name="At"/>.</summary>
internal sealed record Produced(ResultShape Result, SourceLocation At)
{
    /// <summary>The statement's place alone: it tells nearly every two apart, and the shape's hash would read all of it for each path that joins.</summary>
    public override int GetHashCode() => At.GetHashCode();
}
