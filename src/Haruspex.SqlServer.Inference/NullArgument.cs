using Haruspex.Collections;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// What a NULL argument for one input parameter does to a call of its procedure (<see cref="Walker.NullArguments"/>): it is
/// refused when every path the NULL takes ends in an error before any statement with an effect outside the procedure, so a client
/// that refuses the NULL itself changes nothing the procedure would have done. Otherwise it is accepted, with the first reason the
/// walk met. Why: docs/decisions/0158-a-parameter-a-guard-refuses-null-is-required.md.
/// </summary>
/// <param name="RefusedBy">When refused, each statement that ends a path the NULL takes, in the order of the body.</param>
/// <param name="Accepted">When accepted, why; null when refused.</param>
/// <param name="Tested">
/// Whether the body tests the parameter with a condition TRUE when it is NULL (<c>@x IS NULL</c>, <c>ISNULL(@x, '') = ''</c>): a
/// test that looks like a guard. Only then is a reason for accepting the NULL worth recording.
/// </param>
internal sealed record NullArgument(EquatableArray<NullError> RefusedBy, NullAccepted? Accepted, bool Tested)
{
    /// <summary>Whether a NULL argument fails every call: no path it takes succeeds, and at least one error ends one.</summary>
    public bool Refused => Accepted is null && RefusedBy.Count > 0;
}
