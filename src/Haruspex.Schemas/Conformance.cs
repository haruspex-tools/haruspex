namespace Haruspex.Schemas;

/// <summary>
/// Whether a document conforms to one of haruspex's schemas (<see cref="HaruspexSchema.Check(string)"/>): it does
/// (<see cref="Conformant"/>), it breaks a rule at a place (<see cref="RuleBroken"/>), or the check couldn't finish
/// (<see cref="CheckUnfinished"/>). Only <see cref="Conformant"/> lets a file be written: a check that couldn't finish is never
/// taken for one that passed.
/// </summary>
/// <remarks>A closed hierarchy: its three cases are those named above, and its constructor keeps any other assembly from adding one.</remarks>
public abstract record Conformance
{
    private protected Conformance()
    {
    }
}
