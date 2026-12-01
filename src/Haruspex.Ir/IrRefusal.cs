namespace Haruspex.Ir;

/// <summary>
/// A statement that ends a path a NULL argument takes with an error the caller is handed (0.43): one of what refuses a parameter
/// NULL (<see cref="IrParameter.RefusedBy"/>). For people, as a reason is: <see cref="IrComparison"/> compares only whether the
/// parameter is refused. Why: docs/decisions/0158-a-parameter-a-guard-refuses-null-is-required.md.
/// </summary>
/// <param name="At">Where the statement is, as a reason's location is written.</param>
/// <param name="Error">
/// The statement and its error in words taken from the SQL, never a value of a run: <c>THROW 50001</c> for a literal number,
/// <c>THROW</c> for any other, <c>RAISERROR severity 16</c>, or <c>an error the IF's condition may raise</c> for an <c>IF</c> whose
/// condition may fail, which takes the ELSE arm and goes on.
/// </param>
public sealed record IrRefusal(string At, string Error);
