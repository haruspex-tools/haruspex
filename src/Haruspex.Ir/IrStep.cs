namespace Haruspex.Ir;

/// <summary>
/// That every value of a number is a multiple of <paramref name="Value"/>: the value divided by it is a whole number, exactly, as
/// JSON Schema's <c>multipleOf</c> says (0.49). Why: docs/decisions/0194-a-declared-step-is-checked-before-it-is-sent.md.
/// </summary>
/// <param name="Value">The step as exact decimal text above zero, such as <c>0.01</c>; never rounded to a double.</param>
/// <param name="From">Where it came from.</param>
public sealed record IrStep(string Value, IrFactSource From);
