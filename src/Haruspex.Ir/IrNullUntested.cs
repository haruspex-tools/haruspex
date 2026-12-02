namespace Haruspex.Ir;

/// <summary>
/// The body never tests the parameter for NULL, or nothing was kept of why a NULL is accepted: a caller may send NULL, and the IR
/// says no more. Every OUTPUT and table-valued parameter is untested, as is one of a procedure whose body wasn't read.
/// </summary>
public sealed record IrNullUntested : IrNullArgument;
