namespace Haruspex.SqlServer.Inference;

/// <summary>
/// Why the project's trigger may not exist as written: its body names a CTE twice (239). Where the server surely refuses it
/// (<see cref="Semantics.Binder.Refusal(Model.Trigger)"/>), it never exists, so a write doesn't fire it. Where its body reads a name the
/// project lacks, the server may create it after all (deferred name resolution), and then it fails when it reaches that
/// <c>WITH</c>: either may be so (observed: <c>A_module_over_a_missing_object_is_refused_for_that_or_created</c>).
/// </summary>
/// <param name="Why">What is wrong, naming the trigger and the table, as a reason gives it.</param>
/// <param name="Sure">Whether the server surely refuses it.</param>
internal sealed record TriggerRefusal(string Why, bool Sure)
{
    /// <summary>What that means for <paramref name="subject"/>, the write or statement that would fire it, as a sentence's start.</summary>
    /// <param name="subject">Such as <c>the write</c>.</param>
    public string Fate(string subject) => Sure
        ? $"As written, that trigger never exists, so {subject} doesn't fire it"
        : $"As written, either that trigger never exists, or {subject} fires it and it may fail";

    /// <summary>The clause that ends a reason: why what its body does is left unknown all the same.</summary>
    public string Still => Sure
        ? "which it may still do once it is rewritten so that SQL Server creates it"
        : "which it may still do once it is rewritten so that it runs";
}
