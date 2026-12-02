using Haruspex.Collections;

namespace Haruspex.Ir;

/// <summary>
/// The rules a list of reasons may hold, checked as the record that holds it is built, by its constructor or by <c>with</c>, so that a
/// record the IR's schema refuses can't be made at all: a result absent for a reason other than no rows, say. Each list's rules are
/// the ones the schema names for it (<see cref="IrJsonSchema"/>).
/// </summary>
internal static class IrReasonRules
{
    /// <summary><paramref name="reasons"/>, when each is of one of <paramref name="rules"/>; otherwise an exception naming the list and the rule.</summary>
    /// <param name="reasons">The list being set.</param>
    /// <param name="list">The record and the list, as the message names them: <c>IrResult.AbsentBecause</c>.</param>
    /// <param name="rules">The rules its reasons may be of.</param>
    public static EquatableArray<IrNullReason> Only(EquatableArray<IrNullReason> reasons, string list, params IrNullRule[] rules)
    {
        foreach (var reason in reasons)
        {
            if (!rules.Contains(reason.Rule))
                throw new ArgumentException($"{list} can't hold a reason of the rule {IrWireNames.Of(reason.Rule)} (at {reason.At}): its reasons are of the rule{(rules.Length == 1 ? "" : "s")} {string.Join(", ", rules.Select(r => IrWireNames.Of(r)))} only, as the IR's schema says.", nameof(reasons));
        }

        return reasons;
    }
}
