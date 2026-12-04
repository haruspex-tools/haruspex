namespace Haruspex.Ir;

/// <summary>An input parameter that isn't table-valued: the one kind of parameter whose NULL argument the body may test.</summary>
public sealed record IrPassedIn : IrPassing
{
    /// <summary>An input parameter whose NULL argument is untested.</summary>
    public IrPassedIn()
    {
    }

    /// <param name="null">What a NULL argument does.</param>
    public IrPassedIn(IrNullArgument @null)
    {
        Null = @null;
    }

    /// <summary>
    /// What a NULL argument does (0.43): untested, accepted with why, or refused with what refuses it
    /// (<see cref="IrNullArgument"/>). Untested unless a walk of the body said otherwise.
    /// </summary>
    public IrNullArgument Null
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    } = new IrNullUntested();
}
