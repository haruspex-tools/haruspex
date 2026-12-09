namespace Haruspex.Ir;

/// <summary>
/// That every value of a number is a whole number, of any size: zero fractional part, as JSON Schema's <c>integer</c> says (0.49).
/// Unlike a format such as <see cref="IrFormat.Int64"/>, it states no range. Why:
/// docs/decisions/0190-a-declared-integer-is-checked-whole-before-it-is-sent.md.
/// </summary>
/// <param name="From">Where it came from.</param>
public sealed record IrWhole(IrFactSource From);
