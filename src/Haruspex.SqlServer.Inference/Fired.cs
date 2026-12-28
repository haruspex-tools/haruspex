using Haruspex.Collections;
using Haruspex.Diagnostics;

namespace Haruspex.SqlServer.Inference;

/// <summary>What the triggers a statement may fire can do to the body that runs it, followed at any depth.</summary>
/// <param name="Why">Why one may return result sets, which stops the walk; null when none does.</param>
/// <param name="Reached">Every trigger it may fire; empty when one may return result sets.</param>
/// <param name="RollsBack">
/// A <c>ROLLBACK</c> one of them may run, itself, in a procedure it calls or in a trigger it fires; null when none has one.
/// </param>
/// <param name="EndsTransaction">
/// Whether one of them has a <c>ROLLBACK</c> or a <c>COMMIT</c>, so that fewer transactions may be open after it than before.
/// </param>
internal sealed record Fired(UnknownShape? Why, EquatableArray<FiredTrigger> Reached, SourceLocation? RollsBack, bool EndsTransaction)
{
    /// <summary>No trigger is fired.</summary>
    public static Fired None { get; } = new(null, [], null, false);

    /// <summary>Whether it may write a table or view that the source doesn't have, whose triggers can't be seen.</summary>
    public bool Unseen { get; init; }

    /// <summary>
    /// Why the project's trigger whose body runs <see cref="RollsBack"/> may not exist as written (<see cref="FiredTrigger.Refused"/>);
    /// null otherwise.
    /// </summary>
    public TriggerRefusal? RollbackRefused { get; init; }
}
