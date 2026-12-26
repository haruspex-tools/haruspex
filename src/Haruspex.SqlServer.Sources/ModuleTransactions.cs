using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// What the project's procedures and triggers may do to the transaction of a script that runs them, so that a check the script validates
/// (<see cref="Enforcement"/>) isn't claimed where one may undo that without an error (observed: A_procedure_or_a_trigger_can_undo_what_a_script_validated;
/// decision 0217).
/// </summary>
/// <remarks>
/// <para>
/// <b>Asked of the whole project.</b> No call is followed: a procedure may be run through a synonym or a variable, and a trigger fired by a cascade, a view or another
/// trigger, and one missed would be a wrong claim. So what a script runs says only that some procedure may run, or some trigger fire, and what may follow is asked of all of
/// them. A trigger of one kind may fire the other, so what a trigger may do is asked of both kinds.
/// </para>
/// <para>
/// <b>What raises an error doesn't count,</b> since every script is assumed to deploy without one. A procedure that returns with more transactions than it was called
/// with raises error 266, unless an implicit one is what it leaves; so its <c>BEGIN TRAN</c> counts only where the script runs it inside <c>TRY</c>. A trigger that leaves one open raises nothing.
/// </para>
/// </remarks>
internal sealed class ModuleTransactions
{
    private TransactionEffects procedures;
    private TransactionEffects triggers;
    private bool hasDatabaseTrigger;

    /// <summary>Records what a module's text does.</summary>
    /// <param name="kind">The module's kind.</param>
    /// <param name="effects">What it does.</param>
    public void Add(ModuleKind kind, TransactionEffects effects)
    {
        hasDatabaseTrigger |= kind is ModuleKind.DatabaseTrigger;
        if (kind is ModuleKind.Procedure)
            procedures |= effects;
        else
            triggers |= effects;
    }

    /// <summary>Records each module that a script that can't be read may create, as doing what the script has the words for.</summary>
    /// <param name="text">The script; null when not even its text is known.</param>
    public void AddUnread(string? text)
    {
        var effects = Said(text);
        if (May(text, "PROC"))
            Add(ModuleKind.Procedure, effects);
        if (May(text, "TRIGGER"))
        {
            Add(ModuleKind.TableTrigger, effects);
            Add(ModuleKind.DatabaseTrigger, effects);
        }
    }

    /// <summary>What a text that doesn't parse may do, by the words it has, whatever they are part of.</summary>
    /// <param name="text">The text; null when it isn't known, so that it may do anything.</param>
    public static TransactionEffects Said(string? text) =>
        (May(text, "IMPLICIT_TRANSACTIONS") || May(text, "ANSI_DEFAULTS") ? TransactionEffects.SetsImplicit : TransactionEffects.None)
        | (May(text, "TRAN") ? TransactionEffects.Begins : TransactionEffects.None)
        | (May(text, "ROLLBACK") ? TransactionEffects.RollsBack : TransactionEffects.None)
        | (May(text, "EXEC") ? TransactionEffects.RunsProcedure : TransactionEffects.None);

    /// <summary>Whether a text may say a word: a SQLCMD variable in it may stand for any.</summary>
    private static bool May(string? text, string word) =>
        text is null || text.Contains(word, StringComparison.OrdinalIgnoreCase) || SqlcmdVariableReference.IsIn(text) || text.Contains(DeploymentScripts.Unset, StringComparison.OrdinalIgnoreCase);

    /// <summary>What one statement of a body does; a string it runs is read as statements of the body's own.</summary>
    /// <param name="statement">The statement.</param>
    public static TransactionEffects Of(TSqlStatement statement) => statement switch
    {
        BeginTransactionStatement => TransactionEffects.Begins,
        RollbackTransactionStatement => TransactionEffects.RollsBack,
        PredicateSetStatement set when ScriptProgress.BeginsImplicitly(set) => TransactionEffects.SetsImplicit,
        _ when LiteralDynamicSql.Run(statement) is not null => TransactionEffects.RunsProcedure,
        _ => TransactionEffects.None,
    };

    /// <summary>What a statement of a script may run.</summary>
    /// <param name="statement">The statement; one that holds others answers for itself alone.</param>
    /// <param name="isTried">Whether it is inside the script's <c>TRY</c>.</param>
    public static ModuleRuns RunsOf(TSqlStatement statement, bool isTried) =>
        (LiteralDynamicSql.Run(statement) is null ? ModuleRuns.None : isTried ? ModuleRuns.Procedure | ModuleRuns.TriedProcedure : ModuleRuns.Procedure)
        | (statement is DataModificationStatement or BulkInsertBase ? ModuleRuns.Write : ModuleRuns.None);

    /// <summary>Whether a procedure or a trigger of the project may undo a validation without an error.</summary>
    /// <param name="before">What the script may have run before it, itself included.</param>
    /// <param name="uncommitted">What the script may have run since, itself included, while it wasn't committed.</param>
    public bool MayUndo(ModuleRuns before, ModuleRuns uncommitted)
    {
        var fired = triggers.HasFlag(TransactionEffects.RunsProcedure) ? triggers | procedures : triggers;
        return MayRun(before | uncommitted, TransactionEffects.SetsImplicit, TransactionEffects.Begins) || MayRun(uncommitted, TransactionEffects.RollsBack, TransactionEffects.None);

        // Whether what ran may run a module that does the effect; or, inside TRY or in a trigger, the one that otherwise raises an error.
        // That a table has a trigger needn't be asked of a write: where none has, every trigger is on the database, which the validation asks about anyway.
        bool MayRun(ModuleRuns runs, TransactionEffects effect, TransactionEffects silenced) =>
            (runs.HasFlag(ModuleRuns.Procedure) && ((procedures | triggers) & effect) != 0)
            || (runs.HasFlag(ModuleRuns.TriedProcedure) && ((procedures | triggers) & silenced) != 0)
            || ((runs.HasFlag(ModuleRuns.Write) || (runs.HasFlag(ModuleRuns.Validation) && hasDatabaseTrigger)) && (fired & (effect | silenced)) != 0);
    }
}
