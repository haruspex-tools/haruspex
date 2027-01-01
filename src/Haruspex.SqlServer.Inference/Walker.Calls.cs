using System.Collections.Immutable;
using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using static Haruspex.SqlServer.Inference.Typer;

namespace Haruspex.SqlServer.Inference;

// EXEC and INSERT … EXEC. README.md in this folder ("Calls") gives the model, and the observations it rests on
// are ExecObservationTests in the differential tests.
internal sealed partial class Walker
{
    /// <summary>What each procedure called does, and what the triggers a write fires may return.</summary>
    private readonly Summaries summaries;

    /// <summary>Whether this is a procedure's walk, which follows the calls it makes and the triggers its writes fire; a function's follows neither.</summary>
    private readonly bool followsCalls;

    /// <summary>
    /// Whether the body is a module's, one of the project's definitions, rather than a query file's. Every definition is read, before
    /// any walk, for the statements in it that may make another untrue; a query file isn't.
    /// </summary>
    private readonly bool ofProject;

    /// <summary>What this procedure's walk starts from: its caller's temporary tables, and how it was called.</summary>
    private readonly CallContext context;

    /// <summary>Every state an error may leave this procedure from, when a caller's CATCH may catch it; null otherwise.</summary>
    private readonly List<FlowState>? escapes;

    /// <summary>The procedures whose declared results were taken, at any depth of calls.</summary>
    private EquatableArray<ObjectName> declaredUsed = [];

    /// <summary>Under <c>INSERT … EXEC</c>, why some rows this body sends into the table are not known (<see cref="Walked.Unread"/>).</summary>
    private UnknownShape? unread;

    /// <summary>What a call gave: the caller's state after it, before its result sets are placed, and those result sets.</summary>
    /// <param name="After">The caller's state once the callee has returned, its temporary tables as the callee left them; null when no call returns.</param>
    /// <param name="Received">The result sets the callee returned, in its order.</param>
    /// <param name="Unknowable">Why nothing is known of what the call did, when that is so; then the others are not set.</param>
    /// <param name="Unread">Under <c>INSERT … EXEC</c>, why some rows the callee sent into the table are not in <paramref name="Received"/>.</param>
    private sealed record Called(FlowState? After, ResultTrack Received, UnknownShape? Unknowable, UnknownShape? Unread = null)
    {
        /// <summary>What ends every path of the callee under <c>INSERT … EXEC</c> (<see cref="Walked.RefusedInserting"/>).</summary>
        public InsertingRefusals RefusedInserting { get; init; }

        /// <summary>The callee's variables as it left them, its <c>OUTPUT</c> parameters among them; empty where it wasn't followed to its end.</summary>
        public EquatableMap<LocalName, Value> Left { get; init; } = [];
    }

    /// <summary>
    /// <c>EXEC</c>: the callee's result sets arrive where it is called, in order (observed), and its writes to the caller's
    /// temporary tables stay. A call whose results cannot be known makes the procedure's unknown, unless its results are
    /// declared, by <c>WITH RESULT SETS</c> or the config file; under <c>INSERT … EXEC</c> its results go into the table instead,
    /// so only the tables become unknown.
    /// </summary>
    private Outcome Execute(ExecuteStatement execute, FlowState state)
    {
        var called = Call(execute.ExecuteSpecification, state, declared: DeclaredSets(execute));
        if (called.Unknowable is { } why)
        {
            if (!context.Inserting)
            {
                blocker ??= why;
                return Outcome.Ends;
            }

            // Its result sets go into the caller's table, which so receives rows not known here.
            unread ??= why;
            return Continue(Assigned(execute.ExecuteSpecification, Forgotten(state, why, At(execute)), called));
        }

        unread ??= called.Unread;

        if (called.After is not { } after)
            return called.RefusedInserting == InsertingRefusals.None ? Outcome.Ends : Refused(called.RefusedInserting);
        if (called.Received.Positions.Count > 0)
            appended++;
        return Continue(Assigned(execute.ExecuteSpecification, after.WithResults(Sent(after, called.Received)), called));
    }

    /// <summary>
    /// <c>INSERT … EXEC</c>: the rows of every result set the callee returns go into the table, and none reaches the client
    /// (observed). A result set of another width than the insert's columns fails the statement, even with no rows (213), and
    /// so does a FOR JSON query (13602), both observed, so a successful insert received neither and nothing of them is written.
    /// Into a permanent table it returns nothing either, unless a trigger it fires may, or it has an OUTPUT. Into a temporary
    /// table or a table variable, the rows are the callee's columns by position (<see cref="RowsReceived"/>): a column
    /// <c>SELECT … INTO</c> made joins with them, and a traced column holds the JSON they carry.
    /// </summary>
    private Outcome InsertExecute(InsertStatement insert, FlowState state)
    {
        var spec = insert.InsertSpecification;
        var execute = ((ExecuteInsertSource)spec.InsertSource).Execute;
        var at = At(insert);
        var written = DmlTarget.Of(spec.Target, null, insert.WithCtesAndXmlNamespaces, collation);
        if (written.Unmodelled is not null || (written.Direct is not null && (spec.OutputClause is not null || spec.OutputIntoClause is not null)))
            return Blocked(insert);

        // Into a permanent table: what its triggers may return (FiredTriggers), then the rows of its OUTPUT, if it has one.
        var fired = followsCalls ? summaries.Triggers.Check(written, binder, DmlEvents.Insert, at) : Fired.None with { Unseen = written.Objects.Count > 0 };
        if (fired.Why is not null)
        {
            blocker ??= fired.Why;
            return Outcome.Ends;
        }

        var called = Call(execute, state, inserting: true);
        Visited(at, called.RefusedInserting == InsertingRefusals.None ? null : Sends(Text(execute.ExecutableEntity), called.RefusedInserting), caught: true);
        if (called.Unknowable is { } why)
        {
            var forgotten = Assigned(execute, Forgotten(state, why, at), called);
            if (written.Direct is { IsVariable: true } variable)
                return Continue(TableVariableWritten(forgotten, variable, null, null, null, at, $"by a call whose result sets are not known: {why.Detail.TrimEnd('.')}"));
            return Continue(Output(insert, spec, null, null, insert.WithCtesAndXmlNamespaces, written, state, Triggered(forgotten, fired, at)));
        }

        if (called.After is not { } after)
            return Outcome.Ends;

        after = Assigned(execute, after, called);

        // Rows the callee sent from a call it doesn't follow are not known: the table holds what it doesn't read.
        if (called.Unread is { } unread && written.Direct is { } filled)
        {
            if (filled.IsVariable)
                return Continue(TableVariableWritten(after, filled, null, null, null, at, $"by a call whose result sets are not all known: {unread.Detail.TrimEnd('.')}"));
            if (filled.IsTemporary && after.Temp(filled) is KnownTable)
                return Continue(after.WithTemp(filled, Unknown(filled, unread)));
        }

        if (written.Direct is not { } target)
            return Continue(Output(insert, spec, null, null, insert.WithCtesAndXmlNamespaces, written, state, Triggered(after, fired, at)));

        // Into a table variable: what its traced columns hold as JSON is what the callee's columns hold, by position.
        if (target.IsVariable)
        {
            var into = TableVariableTargets(target, spec.Columns);
            return Continue(TableVariableWritten(after, target, into, into is null ? null : RowsReceived(called.Received, into.Count, target), null, at, received: true));
        }

        if (!target.IsTemporary)
            return Continue(Triggered(after, fired, at));
        if (after.Temp(target) is not KnownTable table)
            return Continue(after);

        // Without a column list the rows go into every column but an identity or computed column (observed, also of an identity
        // column SELECT … INTO copied); when a column may be an identity column, which columns they go into is not known.
        if (spec.Columns.Count == 0 && table.Columns.FirstOrDefault(c => c.Identity is null) is { } maybe)
        {
            return Continue(after.WithTemp(target, Unknown(target, Unsupported(IrUnknownReason.UnsupportedStatement,
                $"{maybe.Name} may be an identity column SELECT … INTO copied, which the insert at {at} skips without a column list, so which columns its rows go into is not known.", at))));
        }

        var targets = spec.Columns.Count == 0
            ? [.. Enumerable.Range(0, table.Columns.Count).Where(i => table.Columns[i].Identity != true && !table.Columns[i].IsComputed)]
            : Binder.Written(spec.Columns, [.. table.Columns.Select(c => c.Name)]).ToList();
        if (targets.Any(i => i < 0))
            return Continue(after.WithTemp(target, Unknown(target, Unsupported(IrUnknownReason.UnresolvedColumn, "The insert names a column the table does not have.", at))));

        return Continue(after.WithTemp(target, Written(table, targets, RowsReceived(called.Received, targets.Count, target), at, after, received: true)));
    }

    /// <summary>
    /// The rows <c>INSERT … EXEC</c> puts in <paramref name="target"/> from what the callee returned: every rowset's, by
    /// position (observed: Insert_exec_maps_the_callees_columns_to_the_targets_by_position), one row for each shape a result
    /// set may have. A result set of another width than the insert's <paramref name="width"/> columns fails the insert, so a
    /// successful one never received it.
    /// </summary>
    private static List<IReadOnlyList<Value>> RowsReceived(ResultTrack received, int width, LocalName target)
    {
        var rows = new List<IReadOnlyList<Value>>();
        foreach (var produced in received.All.Where(p => p.Result.Encoding == IrEncoding.Rowset))
        {
            foreach (var shape in produced.Result.Shape is UnionShape union ? union.Variants : [produced.Result.Shape])
            {
                switch (shape)
                {
                    case ArrayShape { Items: ObjectShape row } when row.Fields.Count == width:
                        rows.Add([.. row.Fields.Select((f, n) => Received(f, n, produced.At, target))]);
                        break;
                    case ArrayShape { Items: ObjectShape }:
                        // Of another width: it fails the insert (213), so a successful one never received it.
                        break;
                    default:
                        var unknown = shape as UnknownShape ?? Unsupported(IrUnknownReason.UnsupportedStatement, $"The rows {produced.At} returns into {target} are not of a form modelled.", produced.At);
                        rows.Add([.. Enumerable.Range(0, width).Select(_ => Value.Unknown(unknown))]);
                        break;
                }
            }
        }

        return rows;
    }

    /// <summary>
    /// The value a callee's column puts in the row it inserts: its type and why it may be null. JSON text keeps its content,
    /// which a traced column of the target holds (<see cref="JsonSlot"/>); any other value names the column, for when it is
    /// read as JSON.
    /// </summary>
    /// <param name="field">The callee's column.</param>
    /// <param name="position">Its position in the result set, from 0.</param>
    /// <param name="at">The result set.</param>
    /// <param name="target">The table it goes into.</param>
    private static Value Received(FieldShape field, int position, SourceLocation at, LocalName target)
    {
        var value = Value.Computed(field.Type, field.NullableBecause);
        if (field.Type is JsonTextShape or UnknownShape)
            return value;
        var column = field.Name is { } name
            ? $"{name}, column {position + 1} of the result set at {at},"
            : $"column {position + 1} of the result set at {at}, which has no name,";
        var why = $"{target} receives {column} by INSERT … EXEC, and it is not JSON built there.";
        // A witness only: with keeps every other fact but the digits, which are set again.
        return value with { JsonWhy = Unsupported(IrUnknownReason.JsonShapeUnknown, why, at), Digits = value.Digits };
    }

    /// <summary>
    /// Follows the call <paramref name="execute"/> makes from <paramref name="state"/>. A procedure of the project is walked
    /// from the caller's temporary tables; a procedure whose results are declared gives those; anything else is unknowable.
    /// Result sets the call itself declares (<c>WITH RESULT SETS</c>) are what it gives, whatever the callee.
    /// </summary>
    /// <param name="inserting">Whether its results go into a table (<c>INSERT … EXEC</c>), here or in a caller.</param>
    /// <param name="declared">The result sets the call declares (<see cref="DeclaredSets"/>), or null.</param>
    private Called Call(ExecuteSpecification execute, FlowState state, bool inserting = false, ResultTrack? declared = null)
    {
        // The rows an INSERT … EXEC received go with it when it fails. Those a call inside the procedure it runs sent before an error stay, where a CATCH in
        // that procedure takes the error, as they stay sent to a client (observed: Rows_sent_before_an_error_the_procedure_catches_stay_in_the_table).
        var undone = inserting;
        inserting |= context.Inserting;
        var held = declared is not null || context.Held;
        var target = binder.BindCall(execute);
        var at = target.At;

        // A multi-statement function's body is walked with no procedures to follow. SQL Server creates a function that calls a
        // procedure, and refuses the call when the function runs (557, observed:
        // A_function_that_calls_a_procedure_is_created_and_every_call_of_it_fails), so no call of it returns. It runs an extended
        // stored procedure (xp_…) and a scalar function there (observed: A_function_may_run_a_scalar_function_by_exec), and neither is followed.
        // The walk stops at the call, so the function's table is as declared, which claims nothing a call could contradict.
        if (!followsCalls)
        {
            return new Called(null, ResultTrack.None, target is ProcedureCall { IsSurelyProcedure: true }
                ? new UnknownShape(IrUnknownReason.Refused, $"{Text(execute)} calls a procedure from a function's body, which SQL Server refuses when the function runs (557); it is not followed.", at)
                : new UnknownShape(target is UnknowableCall { Kind: var kind } ? Reason(kind) : IrUnknownReason.SystemProcedure, $"{Text(execute)} is a call from a function's body, and haruspex follows none there.", at));
        }

        var temps = state.Temps;
        var needEscapes = catchEntries.Count > 0 || escapes is not null;

        var (walked, name) = target switch
        {
            ProcedureCall { Procedure: var callee } when CaseVariantTemps(callee, state, at) is { } variants => (new Walked(null, [], variants, []), (ObjectName?)callee.Name),
            ProcedureCall { Procedure: var callee } => (summaries.Follow(callee, new CallContext(temps, needEscapes, inserting, state.ReadUncommitted) { Held = held, Arguments = Passed(execute, callee, state), Unchecked = UncheckedArguments(execute, callee, state) }, at, source, context.Arguments), (ObjectName?)callee.Name),
            UnknowableCall unknowable => (new Walked(null, [], new UnknownShape(Reason(unknowable.Kind), unknowable.Detail, at), []), unknowable.Name),
            SystemProcedureCall { Procedure: var system } => (SystemCalled(system, state, needEscapes, Text(execute), at), (ObjectName?)system.Name),
        };

        if (name is { } declaredFor && summaries.Declared(declaredFor) is { Name: var declaredName })
            summaries.CalledDeclarations.Add(declaredName, direct: !inserting && !held);

        if (walked.Blocker is { } why)
        {
            // Its results cannot be known. The call's own declaration types them, which the server enforces but for some NULLs (DeclaredUnread), and results
            // declared for the procedure stand in for them where the call is direct. What it did to the caller's tables is not known either way.
            if (declared is not null)
            {
                declared = DeclaredUnread(declared, Text(execute), at);
                var forgotten = Forgotten(state, new UnknownShape(why.Reason, $"the call declares its result sets, but what it does to temporary tables is not known: {why.Detail}", why.At), at);
                if (needEscapes)
                    Escaped([forgotten.WithResults(undone ? state.Results : Sent(state, declared.Prefixes()))]);
                return new Called(forgotten, declared, null);
            }

            if (!inserting && !held && name is { } calledProcedure && summaries.Declared(calledProcedure) is var (procedure, results))
            {
                declaredUsed = Walked.Union(declaredUsed, [procedure]);
                var forgotten = Forgotten(state, new UnknownShape(why.Reason, $"{procedure}'s results are declared, but what it does to temporary tables is not known: {why.Detail}", why.At), at);
                var received = Declared(results, procedure, at);
                if (needEscapes)
                    Escaped([forgotten.WithResults(undone ? state.Results : Sent(state, received.Prefixes()))]);
                return new Called(forgotten, received, null);
            }

            var through = target is ProcedureCall ? why with { Detail = $"{name} is called at {at}: {why.Detail}" } : why;
            return new Called(null, ResultTrack.None, through);
        }

        declaredUsed = Walked.Union(declaredUsed, walked.Declared);
        var own = target is ProcedureCall call ? Created(call.Procedure) : [];
        if (declared is not null)
            return CallDeclared(execute, walked, declared, IsPartlyRead(walked), state, own, undone, needEscapes, name?.ToString() ?? Text(execute), at);
        if (needEscapes)
        {
            Escaped([.. walked.Escapes.Select(e =>
            {
                var back = Returned(state, e, own, at);
                return undone ? back : back.WithResults(Sent(state, e.Results));
            })]);
        }
        if (walked.End is not { } end)
            return new Called(null, ResultTrack.None, null, undone ? null : walked.Unread) { RefusedInserting = inserting ? walked.RefusedInserting : InsertingRefusals.None };

        // Under INSERT … EXEC, a call inside the callee that is not followed sends it rows not known here.
        return new Called(Returned(state, end, own, at), end.Results, null, inserting ? walked.Unread : null) { Left = end.Variables };
    }

    /// <summary>
    /// The <c>vector(n)</c> parameters of <paramref name="callee"/> that the call passes a vector not known to hold n numbers
    /// (<see cref="CallContext.Unchecked"/>), and the columns of its table-valued ones that hold such a vector.
    /// </summary>
    private EquatableMap<JsonSlotKey, UnknownShape> UncheckedArguments(ExecuteSpecification execute, Procedure callee, FlowState state)
    {
        if (execute.ExecutableEntity is not ExecutableProcedureReference call)
            return [];
        var scope = Reading(state);
        var found = new Dictionary<JsonSlotKey, UnknownShape>();
        foreach (var (argument, parameter) in ProcedureArguments.Matched(call, callee))
        {
            var name = new LocalName(parameter.Name);
            if (parameter.IsReadOnly && argument is VariableReference table)
            {
                foreach (var (column, held) in typer.UncheckedColumns(Resolved(table).Name, scope))
                    found[new ColumnSlot(name, column)] = held;
            }
            else if (typer.DeclaredShape(parameter.Type, At(execute), name, out _) is var declared && IsVector(declared) && Unchecked(declared, typer.Expression(argument, scope)) is { } why)
            {
                found[new VariableSlot(name)] = why;
            }
        }

        return found.ToEquatableMap(f => f.Key, f => f.Value);
    }

    /// <summary>What an <c>INSERT … EXEC</c> always fails for, as <see cref="FailingStatements"/> says it.</summary>
    private static string Sends(string call, InsertingRefusals why)
    {
        var (what, error) = why switch
        {
            InsertingRefusals.ForJson => ("a FOR JSON query", "13602"),
            InsertingRefusals.Nested => ("an INSERT … EXEC of its own", "8164"),
            _ => ("a FOR JSON query or an INSERT … EXEC of its own", "13602 or 8164"),
        };
        return $"inserts what {call} sends, every path of which comes to {what}, which SQL Server refuses inside INSERT … EXEC {FailingStatements.Error(error)}";
    }

    /// <summary>
    /// What a call of one of SQL Server's own procedures the catalogue lists does (<see cref="SystemProcedures"/>): it changes none
    /// of the caller's tables and returns no result set, or its result sets are unknown, saying why. It may fail, leaving the
    /// state as it was.
    /// </summary>
    private static Walked SystemCalled(SystemProcedure system, FlowState state, bool needEscapes, string call, SourceLocation at)
    {
        if (system.ResultsUnknownBecause is { } unknown)
            return new Walked(null, [], new UnknownShape(IrUnknownReason.SystemProcedure, $"{call} runs {system.Name}, whose result sets are not known: {unknown}.", at), []);
        var unchanged = state.WithResults(ResultTrack.None);
        return new Walked(unchanged, needEscapes ? [unchanged] : [], null, []);
    }

    /// <summary>The caller's results with those of a call after them, sent inside every <c>TRY</c> round the call.</summary>
    private ResultTrack Sent(FlowState caller, ResultTrack callee) => caller.Results.Then(taken ? callee.Taken() : callee);

    /// <summary>States an error inside a call may leave it from: they reach this procedure's CATCH, or leave it too.</summary>
    private void Escaped(IReadOnlyList<FlowState> states)
    {
        if (catchEntries.Count > 0)
            catchEntries.Peek().AddRange(states);
        escapes?.AddRange(states);
    }

    /// <summary>
    /// The caller's state once a callee returns from <paramref name="callee"/>: the caller's variables and results, and each
    /// temporary table as the callee left it. A table the callee created is dropped when it returns (observed), so it never
    /// reaches the caller; but a callee that creates a table of a name its caller has may have written the caller's before,
    /// which is not followed, so the caller's is unknown.
    /// </summary>
    private static FlowState Returned(FlowState caller, FlowState callee, ImmutableHashSet<LocalName> own, SourceLocation at)
    {
        var temps = caller.Temps;
        foreach (var (name, table) in callee.Temps)
        {
            if (own.Contains(name))
            {
                if (caller.Temps.ContainsKey(name))
                {
                    temps = temps.SetItem(name, new UnknownTable(new UnknownShape(
                        IrUnknownReason.UnsupportedStatement,
                        $"The procedure called at {at} creates a temporary table named {name} too, and what it does to the caller's before that is not followed.",
                        at)));
                }

                continue;
            }

            temps = temps.SetItem(name, table);
        }

        return caller.WithTemps(temps);
    }

    /// <summary>
    /// Why a call isn't followed when the callee creates a temporary table whose name differs only in case from one the caller
    /// holds (<c>#T</c> and <c>#t</c>); null when it creates none. A callee reads its caller's temporary tables, matched by the
    /// server's collation: on a case-insensitive server its <c>#t</c> is its own <c>#T</c> (observed:
    /// A_callee_s_temporary_table_hides_its_caller_s_of_a_name_that_differs_only_in_case), on a case-sensitive one the caller's.
    /// Unlike two such names in one body, the pair proves nothing of the collation, so it is no error (decision 0119), and the
    /// call is unknown rather than typed as either.
    /// </summary>
    private static UnknownShape? CaseVariantTemps(Procedure callee, FlowState state, SourceLocation at)
    {
        foreach (var created in Created(callee))
        {
            foreach (var (held, table) in state.Temps)
            {
                if (table is not AbsentTable && held == created && !string.Equals(held.Text, created.Text, StringComparison.Ordinal))
                {
                    return new UnknownShape(
                        IrUnknownReason.UnsupportedStatement,
                        $"{callee.Name} creates the temporary table {created}, whose name differs only in case from the caller's {held}: which of the two each name in it means depends on the server's collation, so the call is not followed.",
                        at);
                }
            }
        }

        return null;
    }

    /// <summary>The temporary tables a procedure creates anywhere in its body: its own, gone when it returns.</summary>
    private static ImmutableHashSet<LocalName> Created(Procedure procedure)
    {
        var finder = new CreateFinder();
        (procedure.Body as SqlBody)?.Statements.Accept(finder);
        return finder.Names.ToImmutable();
    }

    private sealed class CreateFinder : TSqlFragmentVisitor
    {
        public ImmutableHashSet<LocalName>.Builder Names { get; } = ImmutableHashSet.CreateBuilder<LocalName>();

        public override void Visit(CreateTableStatement node) => Add(node.SchemaObjectName);

        public override void Visit(SelectStatement node)
        {
            if (node.Into is not null)
                Add(node.Into);
        }

        private void Add(SchemaObjectName name)
        {
            if (Binder.Temporary(name) is { } created)
                Names.Add(created);
        }
    }

    /// <summary>
    /// The state after the triggers a statement may fire (<see cref="FiredTriggers"/>) have run: each temporary table one of them,
    /// or a procedure it calls, may write, alter or drop is unknown, since a trigger runs in the session that fired it, so its
    /// <c>#t</c> is the procedure's (observed: A_trigger_changes_the_temporary_table_of_the_procedure_whose_write_fires_it).
    /// </summary>
    /// <remarks>
    /// One that may roll back, even to a savepoint, leaves every temporary table unknown, since the rollback undoes what the
    /// procedure did to it. The procedure goes on without an error when the trigger begins a transaction again, and otherwise
    /// reaches a CATCH, its own or a caller's, with the same undone (observed:
    /// A_trigger_that_rolls_back_undoes_what_the_procedure_did_to_its_temporary_table). A CATCH starts from the state after each
    /// statement of its TRY as well as before it, so this state is enough for both.
    /// </remarks>
    private FlowState Triggered(FlowState state, Fired fired, SourceLocation at)
    {
        foreach (var trigger in fired.Reached)
        {
            var written = summaries.TempWrites(trigger);
            foreach (var name in state.Temps.Select(t => t.Key).Where(n => state.Temp(n) is KnownTable && written.Any(w => NameComparison.Server.May(w.Text, n.Text))).ToList())
            {
                state = state.WithTemp(name, new UnknownTable(new UnknownShape(
                    IrUnknownReason.UnsupportedStatement,
                    trigger.Refused is { } refused
                        ? $"{name} is left unknown after the statement at {at}: {refused.Why}. {refused.Fate("the statement")}; but its body may change {name}, {refused.Still}."
                        : $"{name} may be changed by the trigger {trigger.Name}, which the statement at {at} may fire.",
                    at)));
            }
        }

        // A trigger that the source doesn't have may insert into any of them. Only the count of rows takes that in.
        if (fired.Unseen)
            state = state.WithAnyRows();
        if (fired.EndsTransaction)
            state = state.EndedByTrigger();
        return fired.RollsBack is { } rollback
            ? RolledBack(state, at, fired.RollbackRefused is { } refusal
                ? $"The statement at {at} may undo what the procedure did to it: {refusal.Why}. {refusal.Fate("the statement")}; but its body runs the ROLLBACK at {rollback}, {refusal.Still}."
                : $"The statement at {at} may fire a trigger that runs the ROLLBACK at {rollback}, which may undo what the procedure did to it.")
            : state;
    }

    /// <summary>
    /// Every temporary table unknown: after a call nothing is known of, which can create, write, alter or drop any of them
    /// (observed of dynamic SQL), its caller's included.
    /// </summary>
    /// <param name="call">The call, in this procedure, which the detail names.</param>
    private static FlowState Forgotten(FlowState state, UnknownShape why, SourceLocation call)
    {
        var temps = state.Temps;
        foreach (var name in state.Temps.Keys)
            temps = temps.SetItem(name, new UnknownTable(why with { Detail = $"{name} may be changed by the call at {call}, which is not followed: {why.Detail}" }));
        return state.WithTemps(temps);
    }

    /// <summary>
    /// The variables a call sets: its return code (<c>EXEC @rc = …</c>, <see cref="ReturnCode"/>), and each argument passed <c>OUTPUT</c>, which holds what the callee set or what was passed in
    /// (observed), so its declared type, and null as far as is known. A <c>vector(n)</c> one holds the vector the callee left, as it is
    /// (<see cref="Handed"/>).
    /// </summary>
    /// <param name="execute">The call.</param>
    /// <param name="state">The state after it.</param>
    /// <param name="called">What it gave.</param>
    private FlowState Assigned(ExecuteSpecification execute, FlowState state, Called called)
    {
        var at = At(execute);
        if (execute.Variable is { } returned)
            state = Assign(state, Resolved(returned).Name, ReturnCode(execute, Resolved(returned).Name), definitely: variableShapes.TryGetValue(Resolved(returned).Name, out var held) && SqlTypes.HoldsEveryInt(held), at);

        // The REST procedure's @response is what it writes there (Walker.Rest.cs), read in the state its arguments were.
        var before = state;
        var rest = binder.BindCall(execute) is SystemProcedureCall { Procedure: var system } && RestCalls.Is(system) ? system : null;
        var response = rest?.Arguments(execute).GetValueOrDefault("@response");
        foreach (var parameter in execute.ExecutableEntity?.Parameters ?? [])
        {
            if (parameter.IsOutput && parameter.ParameterValue is VariableReference output)
            {
                // The reason names the callee's parameter as the call writes it (@p = @v OUTPUT), or the call.
                var variable = Resolved(output).Name;
                var (value, surely) = rest is not null && ReferenceEquals(parameter, response)
                    ? RestResponse(execute, rest, variable, before)
                    : Handed(execute, parameter, variable, called) is { } passed ? (Value.Unknown(passed), true)
                    : (Nulls(variable, at, [new IrNullReason(IrNullRule.Parameter, FragmentText.OneLine((TSqlFragment?)parameter.Variable ?? execute))]), true);
                state = Assign(state, variable, value, definitely: surely, at);
            }
        }

        return state;
    }

    /// <summary>
    /// What a call assigns a variable, where only why it may be null is known: Assign keeps the variable's declared type, which the value is converted to.
    /// </summary>
    private Value Nulls(LocalName name, SourceLocation at, EquatableArray<IrNullReason> because) =>
        Value.Computed(variableShapes.TryGetValue(name, out var shape) ? SqlTypes.AtMostWherePassedShort(shape) : new NeverShape(at), because);

    /// <summary>
    /// What <c>EXEC @r = …</c> assigns <paramref name="variable"/>. A procedure's return code is never null (observed: The_return_code_is_never_null,
    /// RETURN NULL gives 0). Anything else may be a scalar function, and then it is the function's value, which may be NULL (observed:
    /// An_exec_of_a_scalar_function_assigns_its_value_which_may_be_null), JSON or a vector of any length. Following the function for its value is left out
    /// (docs/decisions/0306-a-return-code-is-never-null-only-where-a-procedure-surely-runs.md).
    /// </summary>
    /// <remarks>
    /// Inside a <c>TRY</c>, a caller's too, one that doesn't fit the variable's type leaves the variable as it was, without an error (observed:
    /// A_return_code_that_does_not_fit_leaves_its_variable_in_a_try_where_an_output_value_is_an_error). So the assignment is sure only where the type holds every
    /// <c>int</c> (<see cref="SqlTypes.HoldsEveryInt"/>). A function's value may not fit such a type either, and what the variable then keeps is of its type or NULL, which is claimed already.
    /// </remarks>
    private Value ReturnCode(ExecuteSpecification execute, LocalName variable)
    {
        var at = At(execute);
        var target = binder.BindCall(execute);
        if (target.IsSurelyProcedure)
            return Nulls(variable, at, []);
        var what = target is UnknowableCall { Function: { } function }
            ? $"{Text(execute)} runs the scalar function {function}, whose value is assigned to {variable} and may be NULL"
            : $"{Text(execute)} isn't known to run a procedure: a scalar function's value, which may be NULL, would be assigned to {variable}";
        if (variableShapes.TryGetValue(variable, out var shape) && IsVector(shape))
            return Value.Unknown(Unsupported(IrUnknownReason.UnsupportedStatement, $"{what}, or be a vector of another length than its type's.", at));
        var value = Nulls(variable, at, [new IrNullReason(IrNullRule.FunctionResult, at.ToString()) { Detail = what }]);
        return value with { JsonWhy = Unsupported(IrUnknownReason.JsonShapeUnknown, $"{what}, and it is not JSON built here.", at), Digits = value.Digits };
    }

    /// <summary>
    /// Why the <c>vector(n)</c> variable <paramref name="variable"/>, passed <c>OUTPUT</c>, isn't known to hold n numbers after the call; null
    /// where it is, or is of another type. A parameter of any other type is converted on the way back, which checks it. A
    /// vector comes back as the callee left it, which isn't known where the callee wasn't followed.
    /// </summary>
    private UnknownShape? Handed(ExecuteSpecification execute, ExecuteParameter argument, LocalName variable, Called called)
    {
        if (!variableShapes.TryGetValue(variable, out var shape) || !IsVector(shape))
            return null;
        var at = At(execute);
        var parameter = binder.BindCall(execute) is ProcedureCall { Procedure: var callee } && execute.ExecutableEntity is ExecutableProcedureReference call
            ? ProcedureArguments.Matched(call, callee).FirstOrDefault(m => ReferenceEquals(m.Value, argument.ParameterValue)).Parameter
            : null;
        if (parameter is not null && !IsVector(typer.DeclaredShape(parameter.Type, at, new LocalName(parameter.Name), out _)))
            return null;
        return parameter is not null && called.Left.TryGetValue(new LocalName(parameter.Name), out var left)
            ? Unchecked(shape, left)
            : Unsupported(IrUnknownReason.UnsupportedStatement, $"{variable} is passed OUTPUT to the call {Text(execute)}, which is not followed, so it may come back as a vector of another length than its type's.", at);
    }

    /// <summary>The result sets a declaration gives, as one path returning each in turn, from the call at <paramref name="at"/>.</summary>
    private static ResultTrack Declared(DeclaredResults declaration, ObjectName name, SourceLocation at)
    {
        var track = ResultTrack.None;
        foreach (var result in declaration.Results)
            track = track.Append(new ResultShape(result.Encoding, IrShapes.ToShape(result.Type, declaration.Types, $"The declared results of {name}", at), result.AbsentBecause, result.Cardinality) { MissingBecause = result.MissingBecause }, at);
        return track.Changed((_, set) => MayLetThrough(set, name.ToString(), at));
    }

    private static IrUnknownReason Reason(UnknowableCallKind kind) => kind switch
    {
        UnknowableCallKind.DynamicSql => IrUnknownReason.DynamicSql,
        UnknowableCallKind.ProcedureVariable => IrUnknownReason.ProcedureVariable,
        UnknowableCallKind.SystemProcedure => IrUnknownReason.SystemProcedure,
        UnknowableCallKind.MissingProcedure => IrUnknownReason.MissingProcedure,
        UnknowableCallKind.AmbiguousProcedure => IrUnknownReason.AmbiguousProcedure,
    };
}
