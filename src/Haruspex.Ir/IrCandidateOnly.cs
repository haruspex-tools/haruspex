namespace Haruspex.Ir;

/// <summary>A combined field only the candidate, the document's own source, returns: the baseline doesn't return the key.</summary>
public sealed record IrCandidateOnly : IrFieldSides
{
    /// <param name="candidate">The field as the candidate gives it.</param>
    public IrCandidateOnly(IrFieldSide candidate)
    {
        Candidate = candidate;
    }

    /// <summary>The field as the candidate gives it; null throws.</summary>
    public IrFieldSide Candidate
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    }
}
