using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Sources;

/// <summary>What the script that adds a key may have run around it, which may undo the key without an error (<see cref="ModuleTransactions.MayUndo(AddedKey, NameComparison)"/>).</summary>
/// <param name="Before">What it may have run before the key, itself included.</param>
/// <param name="Uncommitted">What it may have run since, itself included, while it wasn't committed.</param>
/// <param name="Added">Where the statement that adds the key is.</param>
/// <param name="Until">Where the key is committed: at its own statement, or at the <c>COMMIT</c> of its transaction.</param>
/// <param name="RestsOnError">Whether it is committed only where <c>@@ERROR</c> was 0 (<see cref="TransactionGuards"/>).</param>
internal readonly record struct KeyRuns(ModuleRuns Before, ModuleRuns Uncommitted, int Added, int Until, bool RestsOnError);
