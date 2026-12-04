namespace Haruspex.Ir;

/// <summary>
/// The body never tests the parameter for NULL, or nothing was kept of why a NULL is accepted: a caller may send NULL, and the IR
/// says no more. Every OUTPUT and table-valued parameter is untested, since inference never walks one: such a parameter holds no
/// NULL argument (<see cref="IrPassing"/>), and reads as this one. So is one of a procedure whose body wasn't read.
/// </summary>
public sealed record IrNullUntested : IrNullArgument;
