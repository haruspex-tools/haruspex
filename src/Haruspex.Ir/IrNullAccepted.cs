using Haruspex.Collections;

namespace Haruspex.Ir;

/// <summary>
/// The body tests the parameter for NULL, and a NULL argument may still not fail a call: why. It explains, and claims nothing
/// <see cref="IrNullUntested"/> doesn't: either way a caller may send NULL.
/// </summary>
public sealed record IrNullAccepted : IrNullArgument
{
    /// <param name="because">Why: at least one reason, each of the rule <see cref="IrNullRule.NullAccepted"/>.</param>
    public IrNullAccepted(EquatableArray<IrNullReason> because)
    {
        Because = because;
    }

    /// <summary>
    /// Why a NULL may not fail a call: at least one reason, each of the rule <see cref="IrNullRule.NullAccepted"/>, as the schema
    /// requires. None, or one of any other rule, throws: a parameter accepted for no reason given is <see cref="IrNullUntested"/>.
    /// </summary>
    public EquatableArray<IrNullReason> Because
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value.Count > 0
                ? IrReasonRules.Only(value, "IrNullAccepted.Because", IrNullRule.NullAccepted)
                : throw new ArgumentException("IrNullAccepted.Because can't be empty: a parameter accepted for no reason given is IrNullUntested.", nameof(value));
        }
    }
}
