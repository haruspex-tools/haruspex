using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Inference;

/// <summary>A trigger a statement may fire, of either kind, as the walk reads it: what it runs, and where that is.</summary>
/// <param name="Name">Its name, as a message gives it.</param>
/// <param name="Span">Where its definition is.</param>
/// <param name="Body">What it runs.</param>
internal sealed record FiredTrigger(string Name, SourceSpan Span, ModuleBody Body)
{
    /// <summary>Why it may not exist as written, when its body names a CTE twice (<see cref="TriggerRefusal"/>); null otherwise.</summary>
    public TriggerRefusal? Refused { get; init; }
}
