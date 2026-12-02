namespace Haruspex.Ir;

/// <summary>
/// Of a field of a document combining two databases (0.25), the field each gives, so that <c>haruspex explain</c> can show each
/// database's derivation and how the two were combined: the baseline's alone (<see cref="IrBaselineOnly"/>), the candidate's alone
/// (<see cref="IrCandidateOnly"/>), each where the other database doesn't return the key, or both (<see cref="IrBothSides"/>).
/// A combined field comes from at least one of the two, so there is no case for neither, which the IR's schema refuses
/// (docs/decisions/0165-types-that-hold-only-what-a-schema-allows-are-written-by-hand.md).
/// </summary>
public abstract record IrFieldSides
{
    /// <summary>Only this assembly derives a case, so the set is closed (docs/decisions/0031-the-model-is-closed-hierarchies-of-records.md).</summary>
    private protected IrFieldSides()
    {
    }
}
