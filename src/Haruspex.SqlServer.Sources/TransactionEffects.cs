namespace Haruspex.SqlServer.Sources;

/// <summary>What a module's text may do to a transaction.</summary>
[Flags]
internal enum TransactionEffects
{
    /// <summary>Nothing.</summary>
    None = 0,

    /// <summary>Turns <c>IMPLICIT_TRANSACTIONS</c> or <c>ANSI_DEFAULTS</c> on: the next statement that reads a table begins a transaction, and the procedure returns with it open and no error.</summary>
    SetsImplicit = 1,

    /// <summary>Begins one.</summary>
    Begins = 2,

    /// <summary>Rolls one back, whole or to a savepoint.</summary>
    RollsBack = 4,

    /// <summary>Runs a procedure, which may do any of these.</summary>
    RunsProcedure = 8,

    /// <summary>Leaves <c>@@ERROR</c> set where it may raise no error: by <c>RAISERROR … WITH SETERROR</c>, or by leaving a <c>CATCH</c> at once (<see cref="TransactionGuards"/>).</summary>
    SetsError = 16,

    /// <summary>All of them, for a module whose text isn't known.</summary>
    Any = SetsImplicit | Begins | RollsBack | RunsProcedure | SetsError,
}
