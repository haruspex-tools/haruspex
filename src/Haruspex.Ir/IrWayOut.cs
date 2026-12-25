namespace Haruspex.Ir;

/// <summary>One thing a team can do about a value that is unknown or may be null (<see cref="IrWaysOut"/>).</summary>
/// <param name="Text">What to do, in lower case and without a full stop, for "to change it: …".</param>
/// <param name="Entry">The config file's entry that does it, for a way out that is one; null for a change to the SQL.</param>
public sealed record IrWayOut(string Text, IrConfigEntry? Entry = null);
