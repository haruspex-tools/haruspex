namespace Haruspex.Ir;

/// <summary>
/// An <c>OUTPUT</c> parameter. Its NULL argument is untested: inference never walks one, since the body reads its caller's value
/// only where it reads the parameter, so nothing here says what a NULL does.
/// </summary>
public sealed record IrPassedOut : IrPassing;
