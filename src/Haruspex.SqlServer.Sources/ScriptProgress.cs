using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// What may keep a script's own statement from running, from standing, or from running in the same database as one before it, met in the order
/// the script is written: so that a check it validates is trusted again only where the server certainly has it so (<see cref="Enforcement.CertainSince"/>;
/// observed: Dynamic_sql_disables_and_validates_a_check_as_the_same_statement_does).
/// </summary>
/// <param name="into">What the source declares, whose <see cref="SchemaDeclarations.Enforcement"/> gives the order.</param>
/// <param name="batches">Where each batch starts, in order; none for a text of one.</param>
/// <param name="own">The batches' own statements, which certainly run unless something stops them.</param>
/// <param name="outside">Every statement that isn't in a module's body, in the order written.</param>
/// <param name="caller">The script whose own statement runs this one as a string, in the same session; null for a script itself.</param>
/// <param name="counted">The batches whose <c>GO</c> gives a count other than 1.</param>
internal sealed class ScriptProgress(SchemaDeclarations into, IReadOnlyList<int> batches, IReadOnlySet<object> own, IReadOnlyList<TSqlStatement> outside, ScriptProgress? caller, IReadOnlyList<CountedBatch> counted)
{
    /// <summary>The options that change neither whether a later statement runs nor when it is committed. Any other counts as one that does.</summary>
    private const SetOptions Harmless = SetOptions.QuotedIdentifier | SetOptions.ConcatNullYieldsNull | SetOptions.CursorCloseOnCommit | SetOptions.ArithAbort | SetOptions.ArithIgnore
        | SetOptions.NoCount | SetOptions.NumericRoundAbort | SetOptions.AnsiNullDfltOff | SetOptions.AnsiNullDfltOn | SetOptions.AnsiNulls | SetOptions.AnsiPadding
        | SetOptions.AnsiWarnings | SetOptions.ForcePlan | SetOptions.RemoteProcTransactions | SetOptions.XactAbort;

    /// <summary>The options that stop every statement after them from running, but the <c>SET</c> that turns one off. <c>PARSEONLY</c> is another, which works by the batch.</summary>
    private const SetOptions Stopping = SetOptions.NoExec | SetOptions.FmtOnly | SetOptions.ShowPlanAll | SetOptions.ShowPlanText | SetOptions.ShowPlanXml;

    private readonly int first = into.Enforcement.Count;

    // Where each part of the script that may run more than once starts and ends.
    private readonly IReadOnlyList<(int Start, int End)> repeated = Repeated(outside);

    // Whether a pass may turn implicit transactions on for the next, whose validations then begin one, though they are written before the SET.
    private readonly bool repeatsImplicit = outside.Any(s => BeginsImplicitly(s) && IsIn(s, Repeated(outside)));

    // The script's TRY blocks, which keep an error from its caller; and what the statements that may run more than once run.
    private readonly IReadOnlyList<(int Start, int End)> tried = [.. outside.OfType<TryCatchStatement>().Select(t => (t.StartOffset, t.CatchStatements is { StartOffset: >= 0 } caught ? caught.StartOffset : t.StartOffset + t.FragmentLength))];
    private ModuleRuns? runsRepeated;
    private ModuleRuns runs;

    // What is validated in a transaction still open: its order, and the order it would run since were the transaction committed.
    private readonly List<(int Order, int Since)> uncommitted = [];
    private int batch;
    private bool isRepeated;
    private int openBeforeBatch;

    // How many of the counted batches are over, and the one the statement is in, if it is in one.
    private int passed;
    private CountedBatch? count;
    private int sinceExit;
    private int sinceStop;
    private int sinceTransaction;
    private int open;

    // Whether a transaction may be open that no COMMIT is known to end.
    private bool mayStayOpen;

    // Whether the batch may have ended since a transaction began, so that a COMMIT after that may not run.
    private bool mayHaveLeftOpen;

    // What an exit, or a SET that stops what follows, says of a key; and the transactions open for one, which a certain ROLLBACK ends too.
    private readonly IReadOnlyList<(int Start, int End)> onlyParsed = OnlyParsed(batches, outside);
    private bool mayHaveExited;
    private SetOptions stopping;

    // Where the last SET under an IF or in a CATCH is that would stop what follows, and which options such SETs turned on. The keys pass it over, as a guard that runs after an error.
    // And where the last USE is, after which a CREATE may go into another database.
    private readonly IReadOnlyList<(int Start, int End)> guards = Guards(outside);
    private SetOptions guarded;
    private int guardedAt = -1;
    private int usedAt = -1;
    private int openForKeys;

    // Which statements surely run, or surely don't, where the script raises no error; whether one that raises an error surely ran, after which that says nothing; and
    // whether a transaction was taken to have ended because @@ERROR was 0.
    private readonly TransactionGuards guarding = new(Batched(batches, own), Repeated(outside));
    private bool hasRaised;
    private bool restsOnError;

    // The keys that stand, by the statement that adds each, with what the script may have run around it; and those in a transaction still open.
    private readonly Dictionary<TSqlStatement, KeyRuns> keys = new(ReferenceEqualityComparer.Instance);
    private readonly List<TSqlStatement> uncommittedKeys = [];

    // The same of each definition that is in a transaction, or after what may leave one open; and the statement that may have begun the one that is open, or that may leave one so.
    private readonly Dictionary<TSqlStatement, DefinitionRuns> definitions = new(ReferenceEqualityComparer.Instance);
    private readonly List<TSqlStatement> uncommittedDefinitions = [];
    private TSqlStatement? passing;
    private TSqlStatement? began;
    private TSqlStatement? ranFirst;

    /// <summary>
    /// The statements that add a key the script surely leaves, once every statement has been passed, each with what may undo it: not one after an exit in its batch, in a
    /// transaction that no statement of a batch's own commits, or while the script is stopped (observed: <c>SkippedKeyObservationTests</c>).
    /// </summary>
    public IReadOnlyDictionary<TSqlStatement, KeyRuns> Keys => keys;

    /// <summary>
    /// The statements that define or drop an object in a transaction, or after something that may leave one open, once every statement has been passed. One that isn't here is
    /// committed by itself. Whether the statement runs is the README's assumption (decision 0264).
    /// </summary>
    public IReadOnlyDictionary<TSqlStatement, DefinitionRuns> Definitions => definitions;

    private int Now => into.Enforcement.Count;

    private int Since => Math.Max(sinceExit, sinceStop);

    /// <summary>Goes past a statement that isn't in a module's body.</summary>
    /// <param name="statement">The statement, the next in the order written, at any depth.</param>
    public void Pass(TSqlStatement statement)
    {
        while (batch + 1 < batches.Count && batches[batch + 1] <= statement.StartOffset)
        {
            // A batch run again begins again each transaction it leaves open, and one COMMIT ends one of them (observed: A_batch_run_twice_leaves_the_transactions_it_begins_open).
            mayStayOpen |= count is { MayRepeat: true } && open > openBeforeBatch;
            (batch, sinceExit, mayHaveLeftOpen, openBeforeBatch, mayHaveExited) = (batch + 1, 0, false, open, false);
        }

        while (passed < counted.Count && counted[passed].End <= statement.StartOffset)
            passed++;
        count = passed < counted.Count && counted[passed].Holds(statement.StartOffset) ? counted[passed] : null;

        passing = statement;
        var ran = RunsOf(statement);
        if (ran.HasFlag(ModuleRuns.Procedure))
            ranFirst ??= statement;
        Ran(ran);
        PassForKeys(statement);

        // A USE or a SET that is repeated may run after everything written after it too. An exit needs no such rule: what jumps back past a NOCHECK is one itself.
        isRepeated = IsIn(statement, repeated);
        var after = isRepeated ? int.MaxValue : Now;
        switch (statement)
        {
            case ReturnStatement or GoToStatement or ThrowStatement:
                sinceExit = Now;
                mayHaveLeftOpen |= open > 0;
                break;
            case UseStatement:
                sinceStop = after;
                break;
            case PredicateSetStatement set when (set.Options & ~Harmless) != 0:
                sinceStop = after;
                if (BeginsImplicitly(set))
                    StayOpen();
                break;
            case BeginTransactionStatement:
                (open, sinceTransaction) = (open + 1, Now);
                mayStayOpen |= isRepeated;
                break;
            case CommitTransactionStatement:
                if (own.Contains(statement) && count is not { MayNotRun: true } && !mayHaveLeftOpen && open > 0 && --open == 0)
                    Commit();
                break;
            case RollbackTransactionStatement:
                RollBack(IsSkipped(statement));
                break;
        }
    }

    /// <summary>Goes past a string that the script runs and that doesn't parse.</summary>
    /// <param name="effects">What it may do to the script's transaction, by its words.</param>
    public void PassUnread(TransactionEffects effects)
    {
        if ((effects & (TransactionEffects.Begins | TransactionEffects.SetsImplicit)) != 0)
            StayOpen();
        if (effects.HasFlag(TransactionEffects.RollsBack))
            RollBack();
    }

    /// <summary>Tells the script that runs this one, once every statement has been passed, of a transaction that may be left open, which takes its keys away.</summary>
    public void End()
    {
        if (mayStayOpen || open > 0)
            caller?.StayOpen();
        LoseUncommittedKeys();
    }

    /// <summary>What a statement does to the keys around it. An exit counts at any depth; anything else that ends a doubt, only where the statement certainly runs.</summary>
    private void PassForKeys(TSqlStatement statement)
    {
        var isRunning = stopping == SetOptions.None && !IsIn(statement, onlyParsed);
        var isCertain = own.Contains(statement) && count is not { MayNotRun: true } && !mayHaveExited;
        var place = guarding.Of(statement);
        var isSure = place.IsSure && count is not { MayNotRun: true } && !mayHaveExited && isRunning;
        restsOnError |= place.RestsOnError && (isSure ? statement is CommitTransactionStatement : IsSkipped(statement) && statement is RollbackTransactionStatement);
        RestOnError();
        switch (statement)
        {
            // The transaction may be rolled back by it, and a COMMIT after it may not run.
            case ThrowStatement or RaiseErrorStatement when isSure && !(statement is RaiseErrorStatement raise && TransactionGuards.IsMessage(raise)):
                hasRaised = true;
                mayHaveExited |= statement is ThrowStatement;
                LoseUncommittedKeys();
                break;
            case ReturnStatement or GoToStatement or ThrowStatement:
                mayHaveExited = true;
                break;
            case UseStatement:
                usedAt = Math.Max(usedAt, LastRunOf(statement));
                break;
            case PredicateSetStatement { IsOn: true } set when (set.Options & Stopping) != 0:
                if (IsIn(statement, guards))
                    (guarded, guardedAt) = (guarded | (set.Options & Stopping), Math.Max(guardedAt, LastRunOf(statement)));
                else
                    stopping |= set.Options & Stopping;
                break;

            // One turned off leaves another on, which is then taken to last until one SET turns both off. A batch that is only parsed turns none off.
            case PredicateSetStatement { IsOn: false } set when isCertain && !IsIn(statement, onlyParsed):
                if ((stopping & ~set.Options) == SetOptions.None)
                    stopping = SetOptions.None;
                if ((guarded & ~set.Options) == SetOptions.None)
                    (guarded, guardedAt) = (SetOptions.None, -1);
                break;

            // It counts where the script is stopped too, since that isn't sure.
            case BeginTransactionStatement:
                began ??= statement;
                openForKeys++;
                break;
            case CommitTransactionStatement when isSure && !hasRaised && openForKeys > 0 && (openForKeys = place.EndsAll ? 0 : openForKeys - 1) == 0:
                if (mayStayOpen)
                    LoseUncommittedKeys();
                foreach (var key in uncommittedKeys)
                    keys[key] = keys[key] with { Until = statement.StartOffset };
                uncommittedKeys.Clear();
                foreach (var definition in uncommittedDefinitions)
                    definitions[definition] = definitions[definition] with { IsCommitted = true };
                uncommittedDefinitions.Clear();
                Ended();
                break;
            case RollbackTransactionStatement { Name: null } when isSure:
                openForKeys = 0;
                Ended();
                break;
        }
    }

    /// <summary>Whether a statement surely doesn't run, in a script that raises no error. A string's own condition is asked of the script that runs it, which isn't known here.</summary>
    private bool IsSkipped(TSqlStatement statement) => caller is null && !hasRaised && guarding.Of(statement).IsSkipped;

    /// <summary>Says of each key not yet committed that it rests on <c>@@ERROR</c>, where the script's transactions do.</summary>
    private void RestOnError()
    {
        if (!restsOnError)
            return;
        foreach (var key in uncommittedKeys)
            keys[key] = keys[key] with { RestsOnError = true };
        foreach (var definition in uncommittedDefinitions)
            definitions[definition] = definitions[definition] with { Runs = definitions[definition].Runs with { RestsOnError = true } };
    }

    /// <summary>A transaction may be open from here that no COMMIT is known to end.</summary>
    private void StayOpen()
    {
        mayStayOpen = true;
        began ??= passing;
    }

    /// <summary>No transaction is open that the script surely begins.</summary>
    private void Ended() => began = mayStayOpen ? began : null;

    private static IEnumerable<IEnumerable<TSqlStatement>> Batched(IReadOnlyList<int> batches, IReadOnlySet<object> own) =>
        own.OfType<TSqlStatement>().OrderBy(s => s.StartOffset).GroupBy(s => batches.Count(b => b <= s.StartOffset));

    /// <summary>Whether the statement gone past last surely runs, where it is the first of its batch, as a module's <c>CREATE</c> is.</summary>
    public bool IsRunning => stopping == SetOptions.None && count is not { MayNotRun: true } && !onlyParsed.Any(p => p.Start <= batches[batch] && batches[batch] < p.End);

    /// <summary>
    /// Where the last thing is that may keep a <c>CREATE</c>, the statement gone past last, from running in this database: a guard that may have stopped the script, or a <c>USE</c>;
    /// -1 where there is none (observed: <c>A_script_run_again_with_a_module_that_was_there_already</c>).
    /// </summary>
    public int DivertedAt => Math.Max(guardedAt, usedAt);

    /// <summary>Where a statement may run for the last time, by what is written there: the end of the last part it may run again in.</summary>
    private int LastRunOf(TSqlStatement statement)
    {
        var at = repeated.Where(p => p.Start <= statement.StartOffset && statement.StartOffset < p.End).Select(p => p.End).DefaultIfEmpty(statement.StartOffset).Max();
        return count is { MayRepeat: true } again ? Math.Max(at, again.End) : at;
    }

    /// <summary>Records a key that a statement of a batch's own adds, once <see cref="Pass"/> has gone past the statement.</summary>
    /// <param name="statement">The statement.</param>
    public void AddKey(TSqlStatement statement)
    {
        if (mayHaveExited || stopping != SetOptions.None || IsIn(statement, onlyParsed) || count is { MayNotRun: true } || mayStayOpen)
            return;
        keys.Add(statement, new KeyRuns(ModuleRuns.Validation | runs, openForKeys == 0 ? ModuleRuns.None : ModuleRuns.Validation, statement.StartOffset, statement.StartOffset, restsOnError));
        if (openForKeys > 0)
            uncommittedKeys.Add(statement);
    }

    /// <summary>Records a statement that defines or drops an object, once <see cref="Pass"/> has gone past the statement.</summary>
    /// <param name="statement">The statement.</param>
    /// <param name="at">Where a statement of the script is.</param>
    public void AddDefinition(TSqlStatement statement, Func<TSqlFragment, SourceLocation> at)
    {
        // A transaction that a pass of a repeated part leaves open, or that implicit ones begin, is met here too.
        var isOpen = openForKeys > 0 || mayStayOpen;

        // What ran before may have left one open too. Only a procedure that turns implicit transactions on is taken to: a trigger, or a procedure in a TRY, that has a BEGIN
        // TRAN nearly always commits it, and would cost every definition after an INSERT.
        var before = runs & ModuleRuns.Procedure;
        if ((isOpen ? began : restsOnError || before != ModuleRuns.None ? ranFirst ?? statement : null) is not { } from)
            return;

        definitions.Add(statement, new DefinitionRuns(at(from), !isOpen, new KeyRuns(before, isOpen ? ModuleRuns.Validation : ModuleRuns.None, statement.StartOffset, statement.StartOffset, restsOnError)));
        if (isOpen)
            uncommittedDefinitions.Add(statement);
    }

    /// <summary>
    /// The parts of a script that a guard runs after an error: what is under an <c>IF</c>, but for one that has such a <c>SET</c> in both its arms, and each <c>CATCH</c>.
    /// </summary>
    private static List<(int Start, int End)> Guards(IReadOnlyList<TSqlStatement> outside)
    {
        var sets = outside.OfType<PredicateSetStatement>().Where(s => s.IsOn && (s.Options & Stopping) != 0).ToList();
        if (sets.Count == 0)
            return [];
        return
        [
            .. outside.OfType<IfStatement>().Where(i => i.ElseStatement is not { } other || !sets.Any(s => Holds(i.ThenStatement, s)) || !sets.Any(s => Holds(other, s))).Select(Part),
            .. outside.OfType<TryCatchStatement>().Select(t => Part(t.CatchStatements)),
        ];

        static bool Holds(TSqlFragment around, TSqlStatement statement) => Part(around) is var (start, end) && start <= statement.StartOffset && statement.StartOffset < end;
        static (int Start, int End) Part(TSqlFragment fragment) => (fragment.StartOffset, fragment.StartOffset + fragment.FragmentLength);
    }

    /// <summary>
    /// The batches that the server only parses. A <c>SET PARSEONLY</c> works when its batch is parsed, not when it is reached, so the last one written in a batch, under an
    /// <c>IF</c> or not, says whether that whole batch runs, and those after it (observed: <c>Where_a_set_that_stops_the_script_begins_and_ends</c>).
    /// </summary>
    private static List<(int Start, int End)> OnlyParsed(IReadOnlyList<int> batches, IReadOnlyList<TSqlStatement> outside)
    {
        List<PredicateSetStatement> sets = [.. outside.OfType<PredicateSetStatement>().Where(s => (s.Options & SetOptions.ParseOnly) != 0)];
        List<(int Start, int End)> parts = [];
        var isOn = false;
        for (var i = 0; sets.Count > 0 && i < batches.Count; i++)
        {
            var part = (Start: batches[i], End: i + 1 < batches.Count ? batches[i + 1] : int.MaxValue);
            isOn = sets.LastOrDefault(s => part.Start <= s.StartOffset && s.StartOffset < part.End)?.IsOn ?? isOn;
            if (isOn)
                parts.Add(part);
        }

        return parts;
    }

    private void LoseUncommittedKeys()
    {
        foreach (var statement in uncommittedKeys)
            keys.Remove(statement);
        uncommittedKeys.Clear();
        uncommittedDefinitions.Clear();
    }

    /// <summary>What a statement may run, which counts for each validation after it and for each not yet committed.</summary>
    private void Ran(ModuleRuns ran)
    {
        runs |= ran;
        foreach (var key in uncommittedKeys)
            keys[key] = keys[key] with { Uncommitted = keys[key].Uncommitted | ran };
        foreach (var definition in uncommittedDefinitions)
        {
            if (definitions[definition] is var known && (known.Runs.Uncommitted | ran) != known.Runs.Uncommitted)
                definitions[definition] = known with { Runs = known.Runs with { Uncommitted = known.Runs.Uncommitted | ran } };
        }

        foreach (var (order, _) in uncommitted.Where(u => (into.Enforcement[u.Order].Uncommitted | ran) != into.Enforcement[u.Order].Uncommitted))
            into.Enforcement[order] = into.Enforcement[order] with { Uncommitted = into.Enforcement[order].Uncommitted | ran };
    }

    private ModuleRuns RunsOf(TSqlStatement statement) => ModuleTransactions.RunsOf(statement, IsIn(statement, tried));

    /// <summary>Whether it turns implicit transactions on: each statement after a commit then begins one again (<c>ANSI_DEFAULTS</c> turns them on too).</summary>
    public static bool BeginsImplicitly(TSqlStatement statement) =>
        statement is PredicateSetStatement { IsOn: true } set && (set.Options & (SetOptions.ImplicitTransactions | SetOptions.AnsiDefaults)) != 0;

    private static bool IsIn(TSqlStatement statement, IReadOnlyList<(int Start, int End)> parts) =>
        parts.Any(p => p.Start <= statement.StartOffset && statement.StartOffset < p.End);

    /// <summary>The parts of a script that may run more than once: each <c>WHILE</c>, and what is between a label and a <c>GOTO</c> back to it.</summary>
    private static List<(int Start, int End)> Repeated(IReadOnlyList<TSqlStatement> statements)
    {
        List<(int Start, int End)> parts = [.. statements.OfType<WhileStatement>().Select(w => (w.StartOffset, w.StartOffset + w.FragmentLength))];
        var labels = statements.OfType<LabelStatement>().ToList();
        foreach (var jump in statements.OfType<GoToStatement>())
        {
            // A label after the jump gives a part with nothing in it.
            parts.AddRange(labels
                .Where(l => NameComparison.Server.May(l.Value.TrimEnd(':'), jump.LabelName.Value))
                .Select(l => (l.StartOffset, jump.StartOffset)));
        }

        return parts;
    }

    /// <summary>Records the enforcement a statement validates by, once <see cref="Pass"/> has gone past the statement.</summary>
    /// <param name="validation">The enforcement.</param>
    public void Validate(Enforcement validation)
    {
        var mayBegin = mayStayOpen || (isRepeated && repeatsImplicit);
        if (open > 0 && !mayBegin)
            uncommitted.Add((Now, Since));

        // In a part that may run again, what is written after it may run before it too.
        var ran = ModuleRuns.Validation | runs | (!isRepeated ? ModuleRuns.None : runsRepeated ??= outside.Where(s => IsIn(s, repeated)).Aggregate(ModuleRuns.None, (all, s) => all | RunsOf(s)));
        into.Enforcement.Add(validation with
        {
            // In a batch that may run again, or not at all, it never counts: a transaction the first pass leaves open holds the second's, and an error in the second ends it before this.
            TopLevel = validation.TopLevel && count is null,
            CertainSince = mayBegin ? int.MaxValue : open > 0 ? Math.Max(Since, sinceTransaction) : Since,
            Before = ran,
            Uncommitted = open == 0 ? ModuleRuns.None : isRepeated ? ran : ModuleRuns.Validation,
        });
    }

    /// <summary>What was validated in the transaction stands, where nothing after it may have kept the commit from running.</summary>
    private void Commit()
    {
        foreach (var (order, since) in uncommitted.Where(u => !mayStayOpen && Since <= u.Order))
            into.Enforcement[order] = into.Enforcement[order] with { CertainSince = since };
        uncommitted.Clear();
    }

    /// <summary>What the script, and any that runs it, validated before a <c>ROLLBACK</c>, which may undo it, restores nothing.</summary>
    /// <param name="isSkipped">Whether it doesn't run in a script that raises no error, which is asked for the keys alone.</param>
    private void RollBack(bool isSkipped = false)
    {
        caller?.RollBack();
        if (!isSkipped)
            LoseUncommittedKeys();
        for (var i = first; i < into.Enforcement.Count; i++)
        {
            if (into.Enforcement[i].Validates)
                into.Enforcement[i] = into.Enforcement[i] with { TopLevel = false };
        }
    }
}
