namespace Haruspex.Ir;

/// <summary>What a finding of combining two documents (<see cref="IrCombination"/>) says.</summary>
public enum IrCombinationKind
{
    /// <summary>
    /// A change no one function bridges, so the object is left out: a new required parameter, one removed that the baseline
    /// requires, types with nothing in common, a result read another way.
    /// </summary>
    Unbridgeable,

    /// <summary>A key went and another appeared in the same object type: perhaps a rename, which the combined type allows neither of.</summary>
    PossibleRename,

    /// <summary>A procedure only the candidate has, which the old database can't run, so it is left out.</summary>
    OnlyInCandidate,

    /// <summary>A procedure only the baseline has, which the new database can't run, so it is left out.</summary>
    OnlyInBaseline,

    /// <summary>
    /// Claims declared of the candidate's results (its declared results, or a field's not-null, type or exact values) that the
    /// combined document can't keep, since only the baseline's results can't be listed: the combined function hands over whatever
    /// arrives. Said once for the object, naming each, so that no declaration is dropped silently.
    /// </summary>
    ClaimsOutOfEffect,

    /// <summary>
    /// Claims declared of a place in results both list (a field's not-null, type or exact values) that the combined value no
    /// longer rests on, since the baseline's value there is wider: read from an IR file written before the claim, or from a source
    /// whose procedure couldn't take it. Said once for the object, naming each, so that no claim is dropped silently.
    /// </summary>
    ClaimsWidened,

    /// <summary>
    /// Results the candidate lists that the combined object can't, since only the baseline's can't be listed, where no claim
    /// declared of them is out of effect to say so (<see cref="ClaimsOutOfEffect"/>): the combined function hands over whatever
    /// arrives. Said once for the object, with the baseline's reason, so that results that can't be listed are never silent.
    /// </summary>
    ResultsUnlisted,

    /// <summary>
    /// Parameters whose types only the baseline leaves unknown, since a script of its own changes the procedure after its <c>CREATE</c>: the combined
    /// ones are unknown too. Said once for the procedure, naming each.
    /// </summary>
    ParametersChangedInBaseline,

    /// <summary>As <see cref="ParametersChangedInBaseline"/>, where the candidate's script changes the procedure and not the baseline's.</summary>
    ParametersChangedInCandidate,
}
