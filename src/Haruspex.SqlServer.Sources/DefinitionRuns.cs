using Haruspex.Diagnostics;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// What a script says of the transaction that one of its statements may be in, so that a definition it makes counts only where it is surely committed: a transaction still open
/// when the connection ends is rolled back, and what stood before it stands (observed: <c>UncommittedDefinitionObservationTests</c>; decision 0264).
/// </summary>
/// <param name="Began">Where the transaction may begin: a <c>BEGIN TRANSACTION</c>, or what may leave one open.</param>
/// <param name="IsCommitted">Whether the script surely commits it, unless something it runs undoes that.</param>
/// <param name="Runs">What it may have run around the statement (<see cref="ModuleTransactions.MayUndo(KeyRuns)"/>).</param>
internal sealed record DefinitionRuns(SourceLocation Began, bool IsCommitted, KeyRuns Runs);
