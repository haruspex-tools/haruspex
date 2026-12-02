namespace Haruspex.Ir;

/// <summary>
/// The body never tests the parameter for NULL, or nothing was kept of why a NULL is accepted: a caller may send NULL, and the IR
/// says no more. Inference leaves every OUTPUT and table-valued parameter untested, since it never walks one, as it does one of a
/// procedure whose body wasn't read; the type doesn't hold that, and the reader refuses only a refused one.
/// </summary>
public sealed record IrNullUntested : IrNullArgument;
