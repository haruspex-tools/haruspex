namespace Haruspex.Ir;

/// <summary>A combined field only the baseline returns: the candidate's type it is doesn't return the key.</summary>
public sealed record IrBaselineOnly : IrFieldSides
{
    /// <param name="baseline">The field as the baseline gives it.</param>
    public IrBaselineOnly(IrFieldSide baseline)
    {
        Baseline = baseline;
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
}
