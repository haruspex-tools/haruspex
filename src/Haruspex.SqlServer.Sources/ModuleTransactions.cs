using Haruspex.SqlServer.Model;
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
/// <para>
/// <b>A module that a script creates after a key</b> doesn't count against that key: a plain <c>CREATE</c> fails where the module was there before, and a script that is run again
/// then adds no key, since the older one stands. That fails where something takes the older key away first, so no module is left out where any script of the project may drop,
/// rename or move the key's table, or drop a constraint or an index of it, nor one that any of them may drop, rename or move, which the script may run
/// before the <c>CREATE</c> (<see cref="RemovedNames"/>; observed:
/// <c>A_script_run_again_with_a_module_it_creates_after_the_key</c>).
/// </para>
/// </remarks>
internal sealed class ModuleTransactions
{
    // What the modules do, by where a script surely creates each; those of no such place under null.
    private readonly List<(ModulePlace? Place, ModuleKind Kind, TransactionEffects Effects)> modules = [];

    // What a script that can't be read may create: by all its words for a validation, and without those of its comments for a key.
    private readonly List<(ModulePlace? Place, ModuleKind Kind, TransactionEffects Effects)> unreadModules = [];
    private readonly List<(ModulePlace? Place, ModuleKind Kind, TransactionEffects Effects)> unreadWithoutComments = [];
    private readonly HashSet<(string? File, RemovedName What)> removed = [];
    private readonly HashSet<string> unread = new(StringComparer.Ordinal);

    /// <summary>Records what a module's text does.</summary>
    /// <param name="kind">The module's kind.</param>
    /// <param name="effects">What it does.</param>
    /// <param name="place">Where a script surely creates it by a plain <c>CREATE</c>; null for any other.</param>
    public void Add(ModuleKind kind, TransactionEffects effects, ModulePlace? place = null)
    {
        AddOwn(effects);
        if (modules.Count > 0 && modules[^1] is var last && last.Place == place && last.Kind == kind)
            modules[^1] = last with { Effects = last.Effects | effects };
        else
            modules.Add((place, kind, effects));
    }

    /// <summary>Records what a statement does wherever it is, in a script's own batches too.</summary>
    /// <param name="effects">What it does, of which only <see cref="TransactionEffects.SetsError"/> is asked of more than the script itself.</param>
    public void AddOwn(TransactionEffects effects) => MaySetError |= effects.HasFlag(TransactionEffects.SetsError);

    /// <summary>Whether anything of the project may set <c>@@ERROR</c> without an error, so that a transaction whose end rests on it may not have been committed.</summary>
    private bool MaySetError { get; set; }

    /// <summary>Records what a script takes away, wherever it does: the table of a key that a script added before, or a module of its own.</summary>
    /// <param name="names">The names, as <see cref="RemovedNames"/> gives them.</param>
    /// <param name="file">The script; null for one that can't be read, which may be any.</param>
    public void AddRemoved(IEnumerable<RemovedName> names, string? file) => removed.UnionWith(names.Select(n => (file, n)));

    /// <summary>Records each module that a script that can't be read may create, as doing what the script has the words for.</summary>
    /// <param name="text">The script; null when not even its text is known.</param>
    /// <param name="runner">The script that runs it as a string, which may then do anything to its own modules; null for a script of its own.</param>
    public void AddUnread(string? text, string? runner = null)
    {
        var run = text is null ? null : LiteralDynamicSql.WithoutComments(text);
        AddOwn(Said(text is null ? null : run));
        unreadModules.AddRange(Created(text));
        unreadWithoutComments.AddRange(Created(run));
        AddRemoved(RemovedNames.InUnread(run), runner);
        if (runner is not null)
            unread.Add(runner);
    }

    private static IEnumerable<(ModulePlace? Place, ModuleKind Kind, TransactionEffects Effects)> Created(string? text)
    {
        var effects = Said(text);
        if (May(text, "PROC"))
            yield return (null, ModuleKind.Procedure, effects);
        if (May(text, "TRIGGER"))
        {
            yield return (null, ModuleKind.TableTrigger, effects);
            yield return (null, ModuleKind.DatabaseTrigger, effects);
        }
    }

    /// <summary>What a text that doesn't parse may do, by the words it has, whatever they are part of.</summary>
    /// <param name="text">The text; null when it isn't known, so that it may do anything.</param>
    public static TransactionEffects Said(string? text) =>
        (May(text, "IMPLICIT_TRANSACTIONS") || May(text, "ANSI_DEFAULTS") ? TransactionEffects.SetsImplicit : TransactionEffects.None)
        | (May(text, "TRAN") ? TransactionEffects.Begins : TransactionEffects.None)
        | (May(text, "ROLLBACK") ? TransactionEffects.RollsBack : TransactionEffects.None)
        | (May(text, "EXEC") ? TransactionEffects.RunsProcedure : TransactionEffects.None)
        | (May(text, "SETERROR") || (May(text, "CATCH") && (May(text, "RETURN") || May(text, "GOTO") || May(text, "BREAK"))) ? TransactionEffects.SetsError : TransactionEffects.None);

    /// <summary>Whether a text may say a word: a SQLCMD variable in it may stand for any.</summary>
    private static bool May(string? text, string word) =>
        text is null || text.Contains(word, StringComparison.OrdinalIgnoreCase) || SqlcmdVariableReference.IsIn(text) || text.Contains(SqlcmdVariableReference.Unset, StringComparison.OrdinalIgnoreCase);

    /// <summary>What one statement of a body does; a string it runs is read as statements of the body's own.</summary>
    /// <param name="statement">The statement.</param>
    public static TransactionEffects Of(TSqlStatement statement) => statement switch
    {
        BeginTransactionStatement => TransactionEffects.Begins,
        RollbackTransactionStatement => TransactionEffects.RollsBack,
        PredicateSetStatement set when ScriptProgress.BeginsImplicitly(set) => TransactionEffects.SetsImplicit,
        _ when TransactionGuards.SetsError(statement) || TransactionGuards.LeavesError(statement) => TransactionEffects.SetsError,
        _ when LiteralDynamicSql.Run(statement) is not null => TransactionEffects.RunsProcedure,
        _ => TransactionEffects.None,
    };

    /// <summary>
    /// Whether a statement runs a procedure or a string that may run the project's code. The procedures that write extended properties, which a schema comparison puts in the
    /// transaction with the definitions, run none of it but a trigger on the database, which every definition may fire anyway. SQL Server runs its own procedure of such a
    /// name, whatever the project has.
    /// </summary>
    /// <param name="statement">The statement.</param>
    public static bool RunsProjectCode(TSqlStatement statement) =>
        LiteralDynamicSql.Run(statement) is { } run
        && run is not ExecutableProcedureReference
        {
            ProcedureReference.ProcedureReference.Name: { ServerIdentifier: null, DatabaseIdentifier: null, SchemaIdentifier: null or { Value: "sys" }, BaseIdentifier.Value: "sp_addextendedproperty" or "sp_updateextendedproperty" or "sp_dropextendedproperty" },
        };

    /// <summary>What a statement of a script may run.</summary>
    /// <param name="statement">The statement; one that holds others answers for itself alone.</param>
    /// <param name="isTried">Whether it is inside the script's <c>TRY</c>.</param>
    public static ModuleRuns RunsOf(TSqlStatement statement, bool isTried) =>
        (!RunsProjectCode(statement) ? ModuleRuns.None : isTried ? ModuleRuns.Procedure | ModuleRuns.TriedProcedure : ModuleRuns.Procedure)
        | (statement is DataModificationStatement or BulkInsertBase ? ModuleRuns.Write : ModuleRuns.None);

    /// <summary>Whether a procedure or a trigger of the project may undo a validation without an error.</summary>
    /// <param name="before">What the script may have run before it, itself included.</param>
    /// <param name="uncommitted">What the script may have run since, itself included, while it wasn't committed.</param>
    public bool MayUndo(ModuleRuns before, ModuleRuns uncommitted) => MayUndo(before, uncommitted, [.. modules, .. unreadModules]);

    /// <summary>
    /// Whether a procedure or a trigger of the project may undo a definition that a script makes in a transaction, or after something that may leave one open, without an error.
    /// Nothing the script creates is left out, as it is for a key: an <c>ALTER</c> finds the module it creates there when it is run again.
    /// </summary>
    /// <param name="runs">What the script may have run around the definition.</param>
    public bool MayUndo(KeyRuns runs) => (runs.RestsOnError && MaySetError) || MayUndo(runs.Before, runs.Uncommitted);

    /// <summary>Whether a procedure or a trigger of the project may undo a key without an error, which one that its script creates afterwards can't.</summary>
    /// <param name="key">The key.</param>
    /// <param name="names">How the database compares names.</param>
    public bool MayUndo(AddedKey key, NameComparison names)
    {
        var (before, uncommitted, added, until, restsOnError) = key.Runs;
        if (restsOnError && MaySetError)
            return true;
        if (!MayUndo(before, uncommitted))
            return false;
        var file = key.Key.At.File;
        return unread.Contains(file) || removed.Any(r => r.What.MayBeTable && IsOf(r.What.Name, key.Table)) || MayUndo(before, uncommitted, [.. modules.Where(m => m.Place is not { } place || place.File != file || place.Offset < until || place.DivertedAt > added || IsRemoved(place)), .. unreadWithoutComments]);

        bool IsOf(ObjectName written, ObjectName name) => WrittenName.MayBe(written.Name, name.Name, names) && WrittenName.MayBe(written.Schema, name.Schema, names);
        bool IsRemoved(ModulePlace place) =>
            removed.Any(r => (r.File == file || !r.What.IsBegun) && (IsOf(r.What.Name, place.Name) || (place.Parent is { } parent && IsOf(r.What.Name, parent))));
    }

    private static bool MayUndo(ModuleRuns before, ModuleRuns uncommitted, IReadOnlyList<(ModulePlace? Place, ModuleKind Kind, TransactionEffects Effects)> counted)
    {
        var hasDatabaseTrigger = counted.Any(m => m.Kind is ModuleKind.DatabaseTrigger);
        var procedures = counted.Where(m => m.Kind is ModuleKind.Procedure).Aggregate(TransactionEffects.None, (all, m) => all | m.Effects);
        var triggers = counted.Where(m => m.Kind is not ModuleKind.Procedure).Aggregate(TransactionEffects.None, (all, m) => all | m.Effects);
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
