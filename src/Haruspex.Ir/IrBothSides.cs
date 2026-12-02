namespace Haruspex.Ir;

/// <summary>A combined field both databases return.</summary>
public sealed record IrBothSides : IrFieldSides
{
    /// <param name="baseline">The field as the baseline gives it.</param>
    /// <param name="candidate">The field as the candidate, the document's own source, gives it.</param>
    public IrBothSides(IrFieldSide baseline, IrFieldSide candidate)
    {
        Baseline = baseline;
        Candidate = candidate;
    }

    /// <summary>The field as the baseline gives it; null throws.</summary>
    public IrFieldSide Baseline
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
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
