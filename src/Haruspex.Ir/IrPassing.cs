namespace Haruspex.Ir;

/// <summary>
/// How a parameter is passed, and so what a NULL argument for it can say: an input parameter (<see cref="IrPassedIn"/>), whose
/// NULL argument the body may test; an <c>OUTPUT</c> one (<see cref="IrPassedOut"/>); or a table-valued one
/// (<see cref="IrPassedTable"/>). Only an input parameter holds a NULL argument, so an <c>OUTPUT</c> or table-valued one that
/// refuses NULL, or says why NULL is accepted, can't be built; nor can an <c>OUTPUT</c> table-valued one, which SQL Server can't
/// declare (error 352, or a syntax error with <c>READONLY</c>). Why:
/// docs/decisions/0165-types-that-hold-only-what-a-schema-allows-are-written-by-hand.md.
/// </summary>
public abstract record IrPassing
{
    /// <summary>Only this assembly derives a case, so the set is closed (docs/decisions/0031-the-model-is-closed-hierarchies-of-records.md).</summary>
    private protected IrPassing()
    {
    }
}
