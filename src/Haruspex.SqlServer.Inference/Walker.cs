using System.Globalization;
using System.Runtime.CompilerServices;
using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Inference.Lattice;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using static Haruspex.SqlServer.Inference.Typer;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// The statement semantics of a body: its statements walked in order, carrying a <see cref="FlowState"/> from each to the
/// next, joining the states where paths meet, iterating a loop to a fixed point, and placing result sets where they are
/// returned. What an expression or query gives is the <see cref="Typer"/>'s, asked with the state the statement starts from;
/// what a call does is <see cref="ProcedureCalls"/>'. The guide's chapter <c>docs/internals/06-flow-joins-and-fixed-points.md</c>
/// explains the walk, and <c>docs/internals/04-abstract-interpretation.md</c> its division from the typer.
/// </summary>
/// <remarks>
/// The walk's own state is the paths it is following: the first statement that blocks it, the states at each RETURN, those
/// that reach each CATCH or may leave the body, and how many result sets were placed. It lives for one walk of one body.
/// </remarks>
internal sealed partial class Walker
{
    // How the database compares names, for the targets of writes.
    private readonly NameComparison collation;

    private readonly Binder binder;
    private readonly SourceSpan source;

    /// <summary>What each expression and query of the body gives, read in the state a statement starts from.</summary>
    private readonly Typer typer;

    /// <summary>Where a query file's parameters' uses are kept, while its parameters are being typed; null otherwise.</summary>
    private readonly ParameterUses? uses;

    /// <param name="model">The model the body's references resolve in.</param>
    /// <param name="source">Where the object whose body it is was read; positions in the body are in its file.</param>
    /// <param name="search">Where a name the body writes without a schema is looked for: the module's schema, or a query file's caller's.</param>
    /// <param name="summaries">What each object the body calls or reads does or holds.</param>
    /// <param name="parameters">Inside a function, its parameters' values.</param>
    /// <param name="context">
    /// What a procedure's walk starts from: its caller's temporary tables, and how it is called. Null inside a function, which
    /// follows no call of a procedure and fires no trigger.
    /// </param>
    /// <param name="ansiNullsOff">Whether the body was created with ANSI_NULLS off.</param>
    /// <param name="read">How the body (a function's) reads its tables where it is used.</param>
    /// <param name="uses">
    /// Where a query file's walk with its parameters undeclared keeps what their uses say of their types: each statement and each
    /// query read is handed to it, in its scope. Null for every other walk.
    /// </param>
    /// <param name="keepsText">
    /// Whether a variable shorter than <c>max</c> keeps the text it is assigned (<see cref="Kept"/>): in a procedure that calls a
    /// REST endpoint, itself or through others, whose URL may be built in one; no other walk changes.
    /// </param>
    public Walker(
        DatabaseModel model,
        SourceSpan source,
        SchemaSearch search,
        Summaries summaries,
        EquatableMap<LocalName, Value>? parameters = null,
        CallContext? context = null,
        bool ansiNullsOff = false,
        RowsRead read = default,
        ParameterUses? uses = null,
        bool keepsText = false)
    {
        this.keepsText = keepsText;
        this.model = model;
        collation = model.Names;
        binder = summaries.Bindings.For(source, search);
        this.source = source;
        this.uses = uses;
        given = parameters;
        typer = new Typer(model, source, search, summaries, parameters, ansiNullsOff, read, uses);
        this.summaries = summaries;
        followsCalls = context is not null;
        ofProject = search.Own is not null;
        this.context = context ?? CallContext.Top;
        escapes = this.context.Escapes ? [] : null;
    }

    /// <summary>
    /// Session options known not to change which result sets run or their shape. Anything else is not modelled:
    /// NOEXEC, FMTONLY and PARSEONLY stop the rows from being returned at all, and turning off ANSI_WARNINGS
    /// or CONCAT_NULL_YIELDS_NULL changes where expressions produce null. Those that can only claim less if passed over are
    /// passed over (decision 0038, "A SET in a body"): ANSI_WARNINGS or ARITHABORT on makes an overflow an error, and
    /// NUMERIC_ROUNDABORT off makes a loss of precision silent; NUMERIC_ROUNDABORT on makes it NULL, past any declaration.
    /// </summary>
    private const SetOptions AnyValue = SetOptions.NoCount | SetOptions.XactAbort;

    private const SetOptions OnlyOn =
        SetOptions.AnsiNulls | SetOptions.AnsiPadding | SetOptions.AnsiWarnings | SetOptions.QuotedIdentifier | SetOptions.ArithAbort;

    private const SetOptions OnlyOff = SetOptions.NumericRoundAbort;

    private static bool IsHarmless(PredicateSetStatement set) =>
        (set.Options & ~(set.IsOn ? AnyValue | OnlyOn : AnyValue | OnlyOff)) == SetOptions.None;

    /// <summary>
    /// A <c>SET STATISTICS</c> that returns nothing: <c>OFF</c>, and <c>IO</c> and <c>TIME</c> <c>ON</c>, which send messages. It
    /// writes nothing and lasts until the procedure returns, so the walk and the walk of a NULL's paths both pass over it.
    /// </summary>
    private static bool IsSilent(SetStatisticsStatement set) =>
        !set.IsOn || (set.Options & ~(SetStatisticsOptions.IO | SetStatisticsOptions.Time)) == SetStatisticsOptions.None;

    /// <summary>What a variable reference means in this body: a parameter, a variable it declares, or neither (<see cref="Binder.Resolve(VariableReference, NameEnvironment)"/>).</summary>
    private VariableResolution Resolved(VariableReference variable) => Binder.Resolve(variable, names);

    /// <summary>
    /// The names the body defines that hold for the whole of it: its table variables, as declared. The temporary tables'
    /// columns at a statement are added to them there (<see cref="Reading"/>).
    /// </summary>
    private NameEnvironment names = NameEnvironment.Empty;

    /// <summary>The first statement that makes the results impossible to list, once found.</summary>
    private UnknownShape? blocker;

    /// <summary>Whose result sets a block leaves unlisted, as words: a query file's, whose walk searches its caller's schema, or a module's.</summary>
    private string ResultSets => ofProject ? "the procedure's result sets" : "the file's result sets";

    /// <summary>What a call of a multi-statement function gives each parameter; null for any other body.</summary>
    private readonly EquatableMap<LocalName, Value>? given;

    /// <summary>The procedure's statements, while it is walked.</summary>
    private StatementList? body;

    /// <summary>What ended a path under <c>INSERT … EXEC</c>, itself or in a call.</summary>
    private InsertingRefusals refusedInserting;

    /// <summary>Whether the last statement walked ended its path so, and whether any path ended for something else.</summary>
    private bool endsInserting;
    private bool endsOtherwise;

    /// <summary>A path that ends for what <c>INSERT … EXEC</c> refuses.</summary>
    private Outcome Refused(InsertingRefusals why)
    {
        refusedInserting |= why;
        endsInserting = true;
        return Outcome.Ends;
    }

    /// <summary>For each TRY being walked, innermost on top, every state an error inside it can reach its CATCH with.</summary>
    private readonly Stack<List<FlowState>> catchEntries = new();

    /// <summary>Whether a <c>TRY</c> round the statement being walked may take an error it raises and go on (<see cref="RaisesAgain"/>).</summary>
    private bool taken;

    /// <summary>The states at each RETURN: paths that end the procedure, successfully, before its last statement.</summary>
    private readonly List<FlowState> returns = [];

    /// <summary>How many result sets have been added to any state, so that a loop can tell whether its body returns any.</summary>
    private int appended;

    /// <summary>Whether a variable shorter than <c>max</c> keeps the text it is assigned (<see cref="Kept"/>).</summary>
    private readonly bool keepsText;

    /// <summary>Each scalar variable's declared type, from every DECLARE in the body.</summary>
    private readonly Dictionary<LocalName, Shape> variableShapes = [];

    /// <summary>Each parameter's and variable's declared type, where it is one that can be read (<see cref="TypeOf(SqlType)"/>): a <c>json</c>'s or a <c>vector</c>'s too, whose shape doesn't say it.</summary>
    private readonly Dictionary<LocalName, ScalarType> variableTypes = [];
    private readonly DatabaseModel model;

    /// <summary>
    /// What a statement leads to, the statement semantics' answer for it: the state where control goes next, and the states
    /// that reach a <c>BREAK</c> or a <c>CONTINUE</c>, which the loop around it joins in at its exit and its head. Each is null
    /// when no path goes there (the bottom, which a join leaves the other side of unchanged).
    /// </summary>
    /// <param name="Next">The state after the statement, for the statement that follows.</param>
    /// <param name="Breaks">The state that reaches a <c>BREAK</c> inside it.</param>
    /// <param name="Continues">The state that reaches a <c>CONTINUE</c> inside it.</param>
    private sealed record Outcome(FlowState? Next, FlowState? Breaks, FlowState? Continues)
    {
        /// <summary>A statement no path leaves: a <c>RETURN</c>, a <c>THROW</c>, or one that stops the walk.</summary>
        public static Outcome Ends { get; } = new(null, null, null);
    }

    /// <summary>
    /// Walks a procedure's body from <see cref="context"/>: the state at its end, joined over the paths that return
    /// successfully, and what stopped the walk, if anything did.
    /// </summary>
    /// <param name="parameters">The procedure's or function's parameters.</param>
    /// <param name="statements">Its body.</param>
    /// <param name="returnTable">
    /// A multi-statement function's return table, a table variable its body fills; null for a procedure.
    /// </param>
    /// <param name="undecided">
    /// A query file's parameters whose types nothing decides, each with why: it holds an unknown value of that reason, where any
    /// other parameter holds a value of its declared type.
    /// </param>
    public Walked Walk(IReadOnlyList<Parameter> parameters, StatementList statements, DeclaredTable? returnTable = null, IReadOnlyDictionary<LocalName, UnknownShape>? undecided = null)
    {
        // A body may be read inside another's: a call's inside its caller's (ViewSummaries says what else finds a chain that is too deep).
        RuntimeHelpers.EnsureSufficientExecutionStack();
        labels = BodyLabels.Of(statements);

        // A GOTO that jumps back makes a loop that is read once at most, so what this walk never finds a later pass may (decision 0282).
        return labels.MayRepeat ? summaries.Warnings.Once(() => WalkBody(parameters, statements, returnTable, undecided)) : WalkBody(parameters, statements, returnTable, undecided);
    }

    /// <summary><see cref="Walk(IReadOnlyList{Parameter}, StatementList, DeclaredTable, IReadOnlyDictionary{LocalName, UnknownShape})"/>, giving every warning it finds.</summary>
    private Walked WalkBody(IReadOnlyList<Parameter> parameters, StatementList statements, DeclaredTable? returnTable, IReadOnlyDictionary<LocalName, UnknownShape>? undecided)
    {
        // Declarations are compiled, not run, so binding reads them from the whole body first (BodyDeclarations).
        var declarations = binder.Declarations(parameters, statements, returnTable);
        var start = new List<KeyValuePair<LocalName, Value>>();
        foreach (var parameter in declarations.Parameters)
        {
            var name = new LocalName(parameter.Name);
            var live = false;
            Typed(name, parameter.Type);
            variableShapes[name] = undecided?.GetValueOrDefault(name) ?? typer.DeclaredShape(parameter.Type, parameter.At, name, out live);

            // A multi-statement function's parameter holds its argument until the body assigns it.
            if (given?.TryGetValue(name, out var argument) == true)
            {
                start.Add(new(name, argument));
                continue;
            }

            // Its text, and whether it may be NULL, when the call passed known text to a procedure that calls a REST endpoint
            // (CallContext.Arguments); otherwise any value of its type, or NULL.
            var passed = context.Arguments.GetValueOrDefault(name);
            var because = passed is { MayBeNull: false } ? [] : Because(IrNullRule.Parameter, name, variableShapes[name]);

            // A parameter declared to hold JSON of a schema holds it, as every caller is claimed to send it, until it is assigned: a
            // json one live JSON, any other a string of its type holding the JSON, as a declared column's
            // (docs/decisions/0143-a-parameter-s-json-may-be-declared.md). NULL stays possible: no declaration rules it out.
            if (undecided?.ContainsKey(name) != true && summaries.DeclaredParameters.Content(parameter, source) is { } content)
            {
                start.Add(new(name, WithDefault(parameter, live
                    ? new Value(content, [.. because], IsLiveJson: true) { IsLongJson = true, IsTypeJson = true }
                    : Value.Computed(new JsonTextShape(content) { Text = SqlTypes.AtMostWherePassedShort(variableShapes[name]) as ScalarShape }, because))));
                continue;
            }

            // A vector the call passes that isn't known to hold its type's numbers (CallContext.Unchecked).
            if (context.Unchecked.TryGetValue(new VariableSlot(name), out var vector))
            {
                start.Add(new(name, Value.Unknown(vector)));
                continue;
            }

            // A call in SQL may give it a short value of its own type, which isn't padded.
            start.Add(new(name, Value.Computed(SqlTypes.AtMostWherePassedShort(variableShapes[name]), because, live) with { Pieces = passed?.Pieces, IsLongJson = live && variableShapes[name] is UnknownShape, IsTypeJson = live ? variableShapes[name] is UnknownShape : null }));
        }

        body = statements;
        foreach (var variable in declarations.Variables)
        {
            var name = variable.Name;
            variableShapes[name] = typer.DeclaredShape(variable.Type, variable.At, name, out var live);
            Typed(name, variable.Type);

            // A variable holds NULL until it is assigned.
            start.Add(new(name, Value.Computed(variableShapes[name], Because(IrNullRule.Variable, name, variableShapes[name]), live) with { IsLongJson = live && variableShapes[name] is UnknownShape, IsTypeJson = live ? variableShapes[name] is UnknownShape : null }));
        }

        var tableVariables = declarations.TableVariables.ToDictionary(t => new LocalName(t.Name), typer.TableVariableValues);
        names = NameEnvironment.Empty.WithDeclarations(declarations);
        var initial = FlowState.Start(start, declarations.Variables.Select(v => v.Name))
            .WithTemps(context.Temps)
            .WithReadUncommitted(context.ReadUncommitted)
            .WithEmpty(declarations.TableVariables.Select(t => new LocalName(t.Name)).Where(t => !declarations.Parameters.Any(p => new LocalName(p.Name) == t)));

        foreach (var (place, why) in context.Unchecked)
        {
            if (place is ColumnSlot column)
                initial = initial.WithStored(column, Value.Unknown(why));
        }

        // What each variable and table variable column of nvarchar(max) holds as JSON: nothing yet. A parameter is
        // the caller's, so it is not traced.
        foreach (var variable in declarations.Variables)
        {
            if (Traced(variableShapes[variable.Name]) && !initial.Json.ContainsKey(new VariableSlot(variable.Name)))
                initial = initial.WithJson(new VariableSlot(variable.Name), JsonSlot.Empty);
        }

        foreach (var (name, table) in tableVariables)
        {
            if (table is not { Names: { } columns, Values: { } values })
                continue;
            foreach (var (column, value) in columns.Zip(values))
            {
                if (Traced(value))
                    initial = initial.WithJson(new ColumnSlot(name, column), JsonSlot.Empty);
            }
        }

        // A variable set beside a column it can't hold, in a table resolved when the body is compiled, refuses the whole body; the
        // caller says so after the walk, as for a repeated CTE name (Walked.NotCreated).
        var refused = NotCreated(statements);

        // A caller's temporary table, or in a query file any name, spelt another way that may be it.
        if (SharedSpelling.In(parameters, statements, context.Temps.Select(t => t.Key), context.Temps.Select(t => t.Value).OfType<KnownTable>().SelectMany(t => t.Columns.Select(c => c.Name))) is { } shared)
            return new Walked(null, [], new UnknownShape(IrUnknownReason.UnsupportedStatement, $"{shared.Why}, and {ResultSets} cannot be listed.", At(shared.At)), declaredUsed) { NotCreated = refused };

        var walked = Walk(statements.Statements, initial);
        if (blocker is not null)
            return new Walked(null, [], blocker, declaredUsed) { NotCreated = refused };

        // Paths that throw end in an error, which the IR does not describe: it describes calls that succeed.
        var end = FlowState.Join(returns.Prepend(walked.Next), source.Start);

        // An error after the last statement's results were sent leaves with all of them.
        if (end is not null)
            escapes?.Add(end);
        return new Walked(end, escapes is null ? [] : [.. escapes], null, declaredUsed) { Unread = unread, NotCreated = refused, RefusedInserting = end is null && !endsOtherwise ? refusedInserting : InsertingRefusals.None };
    }

    // ---- statements ---------------------------------------------------------------------------------------------

    /// <summary>Walks a statement list from <paramref name="state"/>; null for a state no path reaches.</summary>
    private Outcome Walk(IEnumerable<TSqlStatement> statements, FlowState? state)
    {
        FlowState? breaks = null;
        FlowState? continues = null;
        foreach (var statement in statements)
        {
            if (blocker is not null)
                break;

            // A label joins the paths that jump to it with the one from the statement before it, if any reaches it.
            if (statement is LabelStatement label)
                state = Landed(label, state);
            if (state is null)
                continue;

            // A call or TRUNCATE may change a permanent table's rows, which ends what every existence guard found (FoundRow): the
            // row may be gone, by the body's own doing rather than another session's. A write does the same in Modify.
            if (MayWrite(statement))
                state = state.Written();

            // Every statement resets @@ROWCOUNT but the IF that tests it, which must come straight after the SELECT it counts
            // (observed: Any_statement_between_resets_rowcount_so_the_test_proves_nothing).
            if (statement is not IfStatement)
                state = state.Uncounted();

            // Any statement inside TRY may fail before it changes anything (a statement's effects are rolled back with it),
            // and its CATCH then starts from the state before it. Any statement at all may fail with an error that leaves the
            // procedure, to a CATCH of a caller's.
            if (catchEntries.Count > 0)
                catchEntries.Peek().Add(state);
            escapes?.Add(state);

            state = state.WithScans(ScanHint.InStatement(statement));
            uses?.Statement(statement, Reading(state), typer);
            summaries.NotFound.Statement(statement, Reading(state), typer, binder);
            var outcome = Statement(statement, state);
            if (outcome.Next is { } next)
                outcome = outcome with { Next = UsedOtherwise(statement, next) };

            // A path that ends here for anything but what INSERT … EXEC refuses, but for one that returns: then the callee may fail for that instead.
            if (outcome is { Next: null, Breaks: null, Continues: null } && !endsInserting && statement is not (IfStatement or WhileStatement or BeginEndBlockStatement or BeginEndAtomicBlockStatement or TryCatchStatement))
                endsOtherwise = true;
            endsInserting = false;

            // A built-in rowset function the declared level doesn't find defers the statement, which fails when it runs: a call ends
            // there, with nothing of the statement's own, and doesn't reach CATCH (observed:
            // A_view_or_inline_function_over_a_rowset_the_level_lacks_is_refused_and_any_other_module_fails_when_it_reaches_it).
            // The statement is still read, for what is warned of in it. A block's statements are each walked; an IF's or WHILE's
            // own text is its condition.
            if (statement is not (BeginEndBlockStatement or BeginEndAtomicBlockStatement or TryCatchStatement) && NotFound(Own(statement), model).Count > 0)
            {
                outcome = Outcome.Ends;
                endsOtherwise = true;
            }

            breaks = FlowState.Join(breaks, outcome.Breaks, At(statement));
            continues = FlowState.Join(continues, outcome.Continues, At(statement));
            state = outcome.Next?.WithScans(false);
        }

        return blocker is null ? new Outcome(state, breaks, continues) : Outcome.Ends;
    }

    /// <summary>The text a statement runs itself, not its inner statements': an IF's or WHILE's condition, or the whole statement.</summary>
    internal static TSqlFragment Own(TSqlStatement statement) => statement switch
    {
        IfStatement branch => branch.Predicate,
        WhileStatement loop => loop.Predicate,
        _ => statement,
    };

    /// <summary>
    /// The state after a statement, without what was known of each temporary table it names in a place that isn't modelled (<see cref="OtherTemporaryUses"/>).
    /// </summary>
    private FlowState UsedOtherwise(TSqlStatement statement, FlowState state)
    {
        // The statements inside one are walked each on its own, and most bodies have no temporary table at all.
        if (statement is BeginEndBlockStatement or BeginEndAtomicBlockStatement or TryCatchStatement || !state.Temps.Any(t => t.Value is KnownTable))
            return state;
        foreach (var name in OtherTemporaryUses.In(Own(statement)).Where(n => state.Temp(n) is KnownTable))
        {
            state = state.WithTemp(name, Unknown(name, Unsupported(IrUnknownReason.UnsupportedStatement, $"what {Text(statement)} does to it is not modelled yet.", At(statement))));
        }

        return state;
    }

    private Outcome Statement(TSqlStatement statement, FlowState state)
    {
        var at = At(statement);
        switch (statement)
        {
            // A WITH whose CTEs have, or may have, one name: the server refuses such a statement, and the procedure with it, so
            // nothing after it is claimed, a SELECT that only assigns variables included.
            case StatementWithCtesAndXmlNamespaces { WithCtesAndXmlNamespaces: var with } when CommonTables.Repeated(with, collation) is not null:
                return Blocked(statement);

            case PredicateSetStatement harmless when IsHarmless(harmless):
                return Continue(state);

            // The isolation level changes no result's shape, only whether a key holds (Cardinality.cs); it lasts until the
            // procedure returns (observed: A_procedures_isolation_level_holds_in_the_procedures_it_calls_and_ends_when_it_returns).
            case SetTransactionIsolationLevelStatement isolation:
                return Continue(state.WithReadUncommitted(isolation.Level == IsolationLevel.ReadUncommitted).WithIsolation(isolation.Level));

            // SET ROWCOUNT caps the rows of each query after it, which only a known limit of 1 makes a claim of (FlowState.RowLimit).
            // A variable's limit is not read: one that is negative or NULL fails the statement and leaves the limit as it was
            // (observed: Set_rowcount_caps_the_rows_of_a_query_and_lasts_until_the_procedure_returns).
            case SetRowCountStatement rowCount:
                return Continue(state.WithRowLimit(rowCount.NumberRows is IntegerLiteral literal && int.TryParse(literal.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var limit) ? limit : null));

            // The language, the first day of the week and the order of a date's parts change what some values are, never a
            // type or a fact haruspex claims of a value, in every language the server has; each lasts until the procedure
            // returns (observed: The_language_changes_values_but_no_type_or_claimed_fact_and_lasts_until_the_procedure_returns).
            case SetCommandStatement { Commands: var commands } when commands.All(c => c is GeneralSetCommand { CommandType: GeneralSetCommandType.Language or GeneralSetCommandType.DateFirst or GeneralSetCommandType.DateFormat }):
                return Continue(state);

            // WAITFOR DELAY and TIME return nothing. WAITFOR (RECEIVE …) returns a result set of the queue's columns, and
            // GET CONVERSATION GROUP assigns a variable, Service Broker's reads, which are not modelled (observed:
            // Waitfor_delay_and_time_return_nothing_and_waitfor_receive_returns_a_result_set).
            case WaitForStatement { WaitForOption: WaitForOption.Delay or WaitForOption.Time }:
                return Continue(state);

            // SET STATISTICS … OFF returns nothing, and IO and TIME ON send their figures as messages, not rows. XML and PROFILE
            // ON add a result set of the plan after each later statement that has one, and none after a constant, so they stay
            // unknown (Blocked), with every path after them (observed:
            // Set_statistics_off_and_io_and_time_on_return_nothing_and_xml_and_profile_on_add_plans).
            case SetStatisticsStatement statistics when IsSilent(statistics):
                return Continue(state);

            // SET IDENTITY_INSERT returns nothing, fires no trigger and lasts until the procedure returns. No claim rests on it
            // being off: an identity column is never a key, and an insert it allows writes the column's value as any other
            // column's. One that fails (8107, 1088) ends the batch or reaches CATCH, as any statement may (observed:
            // Set_identity_insert_returns_nothing_lasts_until_the_procedure_returns_and_a_failure_ends_the_batch).
            case SetIdentityInsertStatement:
                return Continue(state);
            case ExecuteAsStatement impersonate:
                return Impersonated(impersonate, state);
            case RevertStatement:
                return Continue(state);
            case PrintStatement:
            case DeclareTableVariableStatement:
            // A transaction changes what a row an existence guard found is held by (FoundRow), and a rollback undoes what the
            // procedure did to its temporary tables.
            case BeginTransactionStatement:
                return Continue(state.Begun());
            case CommitTransactionStatement:
                return Continue(state.Committed());
            case SaveTransactionStatement:
            case LabelStatement:
                return Continue(state);
            case RollbackTransactionStatement:
                return Continue(RolledBack(state, at, $"The ROLLBACK at {at} may have undone what the procedure did to it.").Written(rolledBack: true));
            case DeclareVariableStatement declare:
                foreach (var element in declare.Declarations.Where(d => d.Value is not null))
                    state = AssignSurely(state, names.Declarations.Declared(element).Name, typer.AssignedValue(AssignmentKind.Equals, null, null, element.Value, Reading(state), element).Value, element.Value, at, element.Value);
                return Continue(state);
            case SetVariableStatement set when set.CursorDefinition is null && set.Identifier is null && set.Expression is not null:
            {
                var (value, assigned) = typer.AssignedValue(set.AssignmentKind, set.Variable, null, set.Expression, Reading(state), set);
                return Continue(AssignSurely(state, Resolved(set.Variable).Name, value, set.Expression, at, assigned));
            }
            case BeginEndBlockStatement block:
                return Walk(block.StatementList.Statements, state);
            case IfStatement branch:
            {
                // Each arm starts knowing what its condition proves: a guard whose arm ends leaves the rest of the body the other's.
                // The IF's own test resets @@ROWCOUNT, so nothing inside it is counted.
                var otherwise = Narrowed(state, branch.Predicate, held: false).Uncounted();
                return Join(
                    Walk([branch.ThenStatement], Narrowed(state, branch.Predicate, held: true).Uncounted()),
                    branch.ElseStatement is null ? Continue(otherwise) : Walk([branch.ElseStatement], otherwise),
                    at);
            }

            case WhileStatement loop:
                return While(loop, state);
            case BreakStatement:
                return new Outcome(null, state, null);
            case ContinueStatement:
                return new Outcome(null, null, state);
            case ReturnStatement:
                returns.Add(state);
                return Outcome.Ends;
            case GoToStatement jump:
                return Jump(jump, state);

            // An error ends the call, or reaches CATCH from the state before it (recorded by Walk). Observed: THROW ends the
            // procedure; RAISERROR of severity 11 or more goes on but the call fails; 10 and below is a message.
            case ThrowStatement:
                return Outcome.Ends;
            case RaiseErrorStatement raise:
                return raise.SecondParameter is IntegerLiteral severity && int.TryParse(severity.Value, out var level) && level >= 11
                    ? Outcome.Ends
                    : Continue(state);
            case TryCatchStatement attempt:
                return Try(attempt, state);

            // Under INSERT … EXEC a FOR JSON query fails when it runs (13602), and so does another INSERT … EXEC (8164), both
            // observed: the path ends there. One that sets variables fails for that first (6819), below.
            case SelectStatement { Into: null, QueryExpression: not QuerySpecification { SelectElements: [SelectSetVariable, ..] } } forJson when context.Inserting && ForOf(forJson.QueryExpression) is JsonForClause:
                return Refused(InsertingRefusals.ForJson);
            case InsertStatement { InsertSpecification.InsertSource: ExecuteInsertSource } when context.Inserting:
                return Refused(InsertingRefusals.Nested);

            // A SELECT that sets variables and ends in FOR XML or FOR JSON is created in a procedure, and every call of it fails, without reaching
            // CATCH (6819). A scalar function's gives the variables their values as if it had none where the server writes the function into the query
            // that calls it (both observed: A_select_that_sets_a_variable_with_a_for_clause_fails_each_call_but_of_an_inlined_function).
            case SelectStatement { Into: null, QueryExpression: QuerySpecification { ForClause: XmlForClause or JsonForClause, SelectElements: [SelectSetVariable, ..] } } when followsCalls:
                return Outcome.Ends;
            case SelectStatement or CreateTableStatement when followsCalls && MakesTwice(statement):
                return Outcome.Ends;
            case SelectStatement select:
                return Continue(Select(select, state));
            // INSERT … SELECT … FROM (DELETE … OUTPUT …) AS d: the nested write fires its own table's triggers, which may return
            // result sets (observed: A_write_nested_in_an_insert_fires_its_tables_triggers). Only the outer write is walked.
            case InsertStatement nesting when NestsAWrite(nesting):
                blocker ??= new UnknownShape(
                    IrUnknownReason.UnsupportedStatement,
                    $"An INSERT whose rows come from a write nested in it is not modelled yet, so {ResultSets} cannot be listed.",
                    At(nesting));
                return Outcome.Ends;
            case InsertStatement { InsertSpecification.InsertSource: ExecuteInsertSource } insert:
                return InsertExecute(insert, state);
            case InsertStatement insert:
                return Modify(insert, insert.InsertSpecification, null, null, insert.WithCtesAndXmlNamespaces, DmlEvents.Insert, state, (target, head) => Insert(insert, target, head));
            case ExecuteStatement execute:
                return Execute(execute, state);
            case UpdateStatement update:
                return Modify(update, update.UpdateSpecification, update.UpdateSpecification.FromClause, update.UpdateSpecification.WhereClause?.SearchCondition, update.WithCtesAndXmlNamespaces, DmlEvents.Update, state, (target, head) => Update(update, target, head));
            case DeleteStatement delete:
                return Modify(delete, delete.DeleteSpecification, delete.DeleteSpecification.FromClause, delete.DeleteSpecification.WhereClause?.SearchCondition, delete.WithCtesAndXmlNamespaces, DmlEvents.Delete, state, (_, head) => head);
            case MergeStatement merge:
                return Modify(merge, merge.MergeSpecification, null, null, merge.WithCtesAndXmlNamespaces, MergeEvents.Of(merge.MergeSpecification), state, (target, head) => Merge(merge, target, head));

            // TRUNCATE fires no trigger (observed: Truncate_does_not_fire_a_delete_trigger) and returns nothing, and removing
            // rows changes nothing a column may hold.
            case TruncateTableStatement:
                return Continue(state);

            // Cursors (observed: Cursor_statements_and_fetch_into_return_nothing_and_fetch_without_into_returns_one_row). A
            // cursor variable's query (SET @c = CURSOR …) is not followed: a FETCH from it reads values not known.
            case DeclareCursorStatement:
            case SetVariableStatement { CursorDefinition: not null }:
            case OpenCursorStatement:
            case CloseCursorStatement:
            case DeallocateCursorStatement:
                return Continue(state);
            case FetchCursorStatement fetch:
                return Fetch(fetch, state);
            case CreateTableStatement { SelectStatement: { } query } create when Binder.Temporary(create.SchemaObjectName) is { } made:
                return Continue(MadeFrom(query, made, state, "CREATE TABLE … AS SELECT"));
            case CreateTableStatement create when Binder.Temporary(create.SchemaObjectName) is { } created:
                return Continue(state.WithTemp(created, Created(create, created)));
            case CreateTableStatement { SelectStatement: null } when followsCalls && ofProject:
            case AlterTableConstraintModificationStatement alter when Binder.Temporary(alter.SchemaObjectName) is null && followsCalls && ofProject:
            case AlterFullTextIndexStatement when followsCalls:
            case DropLoginStatement when followsCalls:
                return Defines(statement, state, at);
            case DropTableStatement drop when drop.Objects.Select(Binder.Temporary).ToList() is var dropped && dropped.All(n => n is not null):
                foreach (var name in dropped.OfType<LocalName>())
                    state = state.WithTemp(name, new AbsentTable(at));
                return Continue(state);
            case AlterTableStatement alter when Binder.Temporary(alter.SchemaObjectName) is { } altered:
                return Continue(Alter(alter, altered, state));
            case CreateIndexStatement index when Binder.Temporary(index.OnName) is { } indexed:
                return Continue(IndexCreated(index, indexed, state));
            case AlterIndexStatement alter when Binder.Temporary(alter.OnName) is { } indexed:
                return Continue(IndexAltered(alter, indexed, state, at));
            case DropIndexStatement drop when SyntaxReader.DroppedIndexes(drop).ToList() is var dropped && dropped.All(d => Binder.Temporary(d.Table) is not null):
                foreach (var (table, index) in dropped)
                {
                    if (Binder.Temporary(table) is { } name && state.Temp(name) is KnownTable known)
                        state = state.WithTemp(name, known.Dropped(index));
                }

                return Continue(state);
            default:
                return Blocked(statement);
        }
    }

    private static Outcome Continue(FlowState state) => new(state, null, null);

    private Outcome Blocked(TSqlStatement statement)
    {
        var keyword = statement.ScriptTokenStream[statement.FirstTokenIndex].Text.ToUpperInvariant();
        var why = statement switch
        {
            CreateTableStatement { SelectStatement: null } or AlterTableConstraintModificationStatement when followsCalls && !ofProject =>
                $"{keyword} TABLE in a query may make the project's definitions untrue, and a query isn't read for that",
            SetStatisticsStatement => "SET STATISTICS XML or PROFILE ON adds a result set of the plan after each later statement that has one, which is not modelled",
            StatementWithCtesAndXmlNamespaces { WithCtesAndXmlNamespaces: var with } when CommonTables.Repeated(with, collation) is var (_, repeated) =>
                $"{statement switch { SelectStatement => "SELECT", UpdateStatement => "UPDATE", DeleteStatement => "DELETE", InsertStatement => "INSERT", MergeStatement => "MERGE", _ => "The statement" }} is not typed: {repeated}",
            _ => $"{keyword} is not modelled yet",
        };
        var reason = statement is StatementWithCtesAndXmlNamespaces { WithCtesAndXmlNamespaces: var ctes } && CommonTables.Repeated(ctes, collation) is not null
            ? IrUnknownReason.Refused
            : IrUnknownReason.UnsupportedStatement;
        blocker ??= new UnknownShape(reason, $"{why}, so {ResultSets} cannot be listed.", At(statement));
        return Outcome.Ends;
    }

    /// <summary>
    /// A statement that defines something permanent and returns nothing itself. The walk goes on unless a DDL trigger for its event
    /// may return result sets, which would reach the caller here (observed:
    /// A_ddl_statement_of_a_body_fires_a_ddl_trigger_whose_results_reach_the_caller). What it does to the object changes no claim
    /// here: a table a body of the project creates or changes is read by what every one of them may do to it, before any walk. A query
    /// file isn't one of them, so the walk of one stops at a statement that makes a table or disables a check
    /// (<see cref="ofProject"/>).
    /// </summary>
    private Outcome Defines(TSqlStatement statement, FlowState state, SourceLocation at)
    {
        var fired = summaries.Triggers.Check(statement, at);
        if (fired.Why is null)
            return Continue(Triggered(state.Written(), fired, at));
        blocker ??= fired.Why;
        return Outcome.Ends;
    }

    private static Outcome Join(Outcome a, Outcome b, SourceLocation at) => new(
        FlowState.Join(a.Next, b.Next, at),
        FlowState.Join(a.Breaks, b.Breaks, at),
        FlowState.Join(a.Continues, b.Continues, at));

    /// <summary>
    /// A loop: its body walked from the state at its head until another pass changes nothing, the head joining the state
    /// before the loop with the end of each pass and each CONTINUE. It ends at the head (its condition false) or at a BREAK.
    /// </summary>
    private Outcome While(WhileStatement loop, FlowState state)
    {
        var at = At(loop);
        var before = appended;
        var body = Outcome.Ends;
        var iteration = summaries.Warnings.Settle(
            state,
            head =>
            {
                body = Walk([loop.Statement], head);
                if (blocker is not null)
                    return Pass<FlowState>.Stop();

                // How many times the body runs is not known, so neither is how many result sets it returns.
                if (appended != before)
                {
                    blocker = new UnknownShape(IrUnknownReason.VaryingResults, "A result set is returned inside a loop, which may return it any number of times.", at);
                    return Pass<FlowState>.Stop();
                }

                return Pass<FlowState>.To(FlowState.Join(FlowState.Join(state, body.Next, at), body.Continues, at));
            },

            // JSON built from itself grows at every pass (SET @x = (SELECT json_query(@x) AS c FOR JSON PATH)), so after a few its
            // content is widened to unknown, naming the loop, and the loop settles.
            widen: (head, next) => Widened(head, next, at, "at every pass of the loop"));

        switch (iteration.End)
        {
            case IterationEnd.Settled:
                return new Outcome(FlowState.Join(iteration.Last, body.Breaks, at), null, null);
            case IterationEnd.Stopped:
                return Outcome.Ends;
            default:
                blocker = new UnknownShape(IrUnknownReason.UnsupportedStatement, $"What the loop does to the procedure's tables and variables reached no fixed point in {FixedPoint.MostPasses} passes.", at);
                return Outcome.Ends;
        }
    }

    /// <summary>
    /// TRY … CATCH. An error at any point inside TRY reaches CATCH: before any statement, or after the last, since a result
    /// set cut short by an error still arrives with the rows sent before it (observed). An error that ends the call instead
    /// (one TRY does not catch, such as a missing table, observed) is not a call the IR describes.
    /// </summary>
    private Outcome Try(TryCatchStatement attempt, FlowState state)
    {
        var at = At(attempt);
        var entries = new List<FlowState>();
        catchEntries.Push(entries);
        var outer = taken;
        taken |= !RaisesAgain(attempt.CatchStatements);
        Outcome tried;
        try
        {
            tried = Walk(attempt.TryStatements.Statements, state);
            if (tried.Next is not null)
                entries.Add(tried.Next);
        }
        finally
        {
            catchEntries.Pop();
            taken = outer;
        }

        var caught = FlowState.Join(entries, at) is { } entry ? Walk(attempt.CatchStatements.Statements, entry.Uncounted().Caught()) : Outcome.Ends;
        return Join(tried, caught, at);
    }

    /// <summary>
    /// Whether every path through a <c>CATCH</c> surely raises an error again, so that its <c>TRY</c> takes none: it ends in <c>THROW</c>, or in <c>RAISERROR</c> of a
    /// severity from 11 to 19 with nothing after it but a <c>RETURN</c>. It is read from the text, before the <c>TRY</c> is walked, so any doubt says no: a jump or a
    /// <c>RETURN</c> on the way, or an <c>IF</c> with an arm that raises none.
    /// </summary>
    private static bool RaisesAgain(StatementList statements)
    {
        for (var i = 0; i < statements.Statements.Count; i++)
        {
            var last = i == statements.Statements.Count - 1 || statements.Statements[i + 1] is ReturnStatement;
            switch (statements.Statements[i])
            {
                case ThrowStatement:
                case RaiseErrorStatement { SecondParameter: IntegerLiteral severity } when last && int.TryParse(severity.Value, out var level) && level is >= 11 and <= 19:
                case BeginEndBlockStatement block when last && RaisesAgain(block.StatementList):
                case IfStatement { ElseStatement: { } otherwise } branch when last && RaisesAgain(Alone(branch.ThenStatement)) && RaisesAgain(Alone(otherwise)):
                    return true;
            }

            var jumps = new JumpFinder();
            statements.Statements[i].Accept(jumps);
            if (jumps.Found)
                return false;
        }

        return false;

        static StatementList Alone(TSqlStatement statement)
        {
            var list = new StatementList();
            list.Statements.Add(statement);
            return list;
        }
    }

    /// <summary>Finds whether a statement may end the run of the ones after it, or be jumped to.</summary>
    private sealed class JumpFinder : TSqlFragmentVisitor
    {
        public bool Found { get; private set; }

        public override void Visit(ReturnStatement node) => Found = true;

        public override void Visit(GoToStatement node) => Found = true;

        public override void Visit(LabelStatement node) => Found = true;

        public override void Visit(BreakStatement node) => Found = true;

        public override void Visit(ContinueStatement node) => Found = true;
    }

    /// <summary>
    /// A rollback undoes what was done to temporary tables inside the transaction (observed), and the transaction may have
    /// been begun by the caller, so nothing the procedure did to one is known any more. Table variables and variables are
    /// not transactional.
    /// </summary>
    private static FlowState RolledBack(FlowState state, SourceLocation at, string detail)
    {
        var why = new UnknownTable(new UnknownShape(IrUnknownReason.UnsupportedStatement, detail, at));
        return state.WithTemps(state.Temps.ToEquatableMap(t => t.Key, _ => (TempTable)why));
    }

    // ---- variables ------------------------------------------------------------------------------------------------

    /// <summary>
    /// The scope of a statement that starts from <paramref name="state"/>, outside any query: the body's names, with each
    /// temporary table's columns as the state knows them, for <c>SET @v = …</c>, <c>VALUES (…)</c> and every query the
    /// statement reads. The names change only where a temporary table's columns do, so a statement read again from a state
    /// with the same columns is bound again with the same names, which binding keeps (<see cref="Bindings"/>).
    /// </summary>
    private ReadScope Reading(FlowState state) => ReadScope.Statement(
        names.WithTemporaryColumns(state.Temps
            .Where(t => t.Value is KnownTable)
            .Select(t => KeyValuePair.Create(t.Key, (IReadOnlyList<string>)[.. ((KnownTable)t.Value).Columns.Select(c => c.Name)]))),
        state);

    /// <summary>
    /// What <c>SET</c>, or a declaration's value, does: it assigns the variable, unless the expression may lose the row it is read for
    /// (<see cref="LostRows"/>), when the variable may keep what it held, or be NULL where the server runs the function that lost it apart
    /// (observed: A_set_whose_value_loses_its_row_leaves_the_variable_as_it_was).
    /// </summary>
    /// <param name="written">The expression as written, read for what may lose its row.</param>
    /// <param name="assigned">The expression assigned, a compound assignment's operation included; null when it isn't modelled.</param>
    private FlowState AssignSurely(FlowState state, LocalName name, Value value, ScalarExpression written, SourceLocation at, ScalarExpression? assigned)
    {
        if (typer.MayLoseRow(written, Reading(state)) is not { } lost)
            return Assign(state, name, value, definitely: true, at, assigned);
        if (lost.Rule == IrNullRule.FunctionResult && value.Shape is not UnknownShape)
            value = value.WithNullableBecause([.. value.NullableBecause, lost]);
        return Assign(state, name, value, definitely: false, at, assigned);
    }

    /// <summary>
    /// Assigns a variable: its type stays its declared one, which the value is converted to, and it is null when the value
    /// may be. An assignment that may not happen (a SELECT that may match no rows) joins with the value before. A <c>vector(n)</c>
    /// variable given a vector that isn't known to hold n is unknown (<see cref="Unchecked(Shape, Value)"/>).
    /// </summary>
    /// <param name="expression">The expression assigned, when there is one: a JSON literal is read for its content.</param>
    private FlowState Assign(FlowState state, LocalName name, Value value, bool definitely, SourceLocation at, ScalarExpression? expression = null)
    {
        if (!variableShapes.TryGetValue(name, out var shape) || !state.Variables.TryGetValue(name, out var old))
            return state;
        state = state.Assigned(name);

        // The variable keeps its declared type, so an unknown it is assigned reaches a result only as a reason it may be null,
        // which names the unknown's place: the IR lists the unknown where it reaches (decision 0223).
        summaries.Assigned.Record(value.Shape);
        var because = shape is UnknownShape unknown ? NullReasons.Join(value.NullableBecause, [new IrNullReason(IrNullRule.Unknown, unknown.At.ToString())]) : Converting(value, shape, at, summaries.Session, expression);
        var assigned = Unchecked(shape, value) is { } passed
            ? Value.Unknown(passed)
            : Value.Computed(GivenItsOwnType(value, shape), because, old.IsLiveJson || IsVector(shape)) with { IsLongJson = old.IsLongJson, Pieces = keepsText ? Kept(value, shape) : null };
        state = state.WithVariable(name, definitely ? assigned : Value.Join(old, assigned, at, name.Text));
        if (state.Json.TryGetValue(new VariableSlot(name), out var slot))
        {
            var written = JsonWritten(value, expression, at, name.Text);
            state = state.WithJson(new VariableSlot(name), definitely ? written : JsonSlot.Join(slot, written));
        }

        return state;
    }

    /// <summary>
    /// What a variable of a string type shorter than <c>max</c> keeps of the pieces of a value assigned to it: all of them when every
    /// text they may be is literal text and numbers that always fit in its length, which it then holds unchanged; none otherwise,
    /// since a longer text is cut short without an error. A variable of <c>nvarchar(max)</c> keeps its pieces where it keeps its
    /// JSON (<see cref="JsonSlot.Pieces"/>). A <c>char</c> pads its text, and a <c>varchar</c> converts a character that isn't ASCII
    /// to its code page, so neither keeps such text. Only a procedure that calls a REST endpoint keeps it (<see cref="keepsText"/>),
    /// so that what any other reads as JSON assembled as text is unchanged.
    /// </summary>
    private static EquatableArray<TextPiece>? Kept(Value value, Shape shape) =>
        value.Pieces is { } pieces && shape is ScalarShape { BuiltIn: { IsString: true, IsVarying: true, IsMax: false } type }
        && SentText.Expand(pieces, out _) is { } texts
        && texts.All(t => t.MostLength <= type.Length && (type.IsNational || t.Parts.All(p => p is not SentText.Literal literal || literal.Text.All(char.IsAscii))))
            ? pieces
            : null;

    // ---- SELECT ---------------------------------------------------------------------------------------------------

    private FlowState Select(SelectStatement select, FlowState state)
    {
        if (select.Into is not null)
            return SelectInto(select, state);

        if (select.QueryExpression is QuerySpecification { SelectElements: var elements } query && elements.All(e => e is SelectSetVariable))
        {
            FlowState Assigning(FlowState head) => typer.WithCtes(
                select.WithCtesAndXmlNamespaces,
                Reading(head),
                scope => SetVariables(query, head, scope, typer.GroupedByAll(query)?.Detail),
                _ => SetVariables(query, head, Reading(head), "WITH XMLNAMESPACES is not modelled yet."),
                warned: select);

            // One row reads another row's assignments in none: only another assignment of its list may run first.
            var oneRow = typer.WithCtes(select.WithCtesAndXmlNamespaces, Reading(state), scope => OneRow(query, scope), _ => false);
            return Assigning(Settled(select, state, Assigning, oneRow ? ReadsAnotherAssignment(query) : ReadsWhatItAssigns(select)));
        }

        var result = typer.Result(select, Reading(state), context.Inserting)!; // Never null: a SELECT that returns none (INTO, assignments) is read above.
        blocker ??= result.ResultsUnknown;

        // A row limit of 1 leaves at most one row, of a FOR JSON query's too, whose text then holds that one (observed:
        // Set_rowcount_caps_the_rows_of_a_query_and_lasts_until_the_procedure_returns).
        if (state.RowLimit == 1 && result.Cardinality == IrCardinality.Many)
            result = result with { Cardinality = IrCardinality.AtMostOne };
        if (result is { Several: { } several, Cardinality: IrCardinality.Many })
            summaries.Several.Add(several);
        if (result is { RepeatedBy: { } repeated, Cardinality: IrCardinality.Many, Shape: not UnknownShape } && !context.Inserting)
            summaries.Warn(repeated);
        appended++;
        WarnUnnamed(result);
        return state.WithResults(state.Results.Append(result, At(select), taken));
    }

    /// <summary>
    /// Warns of a result's columns without a name (<see cref="ResultShape.Unnamed"/>) where its rows reach a client: under
    /// <c>INSERT … EXEC</c>, here or in a caller, they go into a table by position, and no name is needed.
    /// </summary>
    private void WarnUnnamed(ResultShape result)
    {
        if (result.Unnamed is { } warning && !context.Inserting)
            summaries.Warn(warning);
    }

    /// <summary>
    /// <c>SELECT @a = …, @b = …</c>. A query that always returns exactly one row assigns exactly once: one without FROM or a
    /// filter, an aggregate without GROUP BY or HAVING, or one over an inline function whose body is one (<see cref="Cardinality"/>;
    /// observed: A_select_assigning_from_an_aggregate_without_group_by_assigns_even_over_no_rows,
    /// A_select_assigning_from_an_inline_function_whose_body_is_one_row_assigns_even_over_no_rows). Any other may assign once
    /// per row or not at all (observed: a SELECT that matches nothing leaves the variable as it was). Whether the row is there
    /// is apart from whether its value is null: SUM over no rows is assigned, and is NULL.
    /// </summary>
    /// <param name="query">The SELECT's query.</param>
    /// <param name="state">The state the assignments change.</param>
    /// <param name="at">The statement's scope, its WITH's CTEs included.</param>
    /// <param name="unknown">Why every value is unknown (its WITH, or its grouping, is not modelled); null when they are read.</param>
    private FlowState SetVariables(QuerySpecification query, FlowState state, ReadScope at, string? unknown = null)
    {
        var entered = typer.Enter(query, at);
        var once = unknown is null && typer.Rows(query, entered, inFunction: !followsCalls) == IrCardinality.One;
        var scope = entered.Assigning(query);
        var before = state;
        var read = new List<KeyValuePair<LocalName, Value>>();
        var assigned = new HashSet<LocalName>();
        foreach (var assignment in query.SelectElements.Cast<SelectSetVariable>())
        {
            var (value, expression) = unknown is not null
                ? (Value.Unknown(Unsupported(IrUnknownReason.UnsupportedQuery, unknown, At(assignment))), null)
                : typer.AssignedValue(assignment.AssignmentKind, assignment.Variable, null, assignment.Expression, scope, assignment);
            var name = Resolved(assignment.Variable).Name;

            // A variable the list assigns twice holds either value: no order of the list is assumed (decision 0219).
            var first = assigned.Add(name);

            // What the variable holds if the SELECT reads a row, kept for a guard that proves it did.
            if (!once && Assign(state, name, value, definitely: first, At(assignment), expression).Variables.TryGetValue(name, out var held))
            {
                read.RemoveAll(r => r.Key == name);
                read.Add(new(name, held));
            }

            state = Assign(state, name, value, once && first, At(assignment), expression);
        }

        return once ? state : Remembered(before, state, read);
    }

    /// <summary>Whether a SELECT that assigns always returns exactly one row, and so assigns exactly once (<see cref="SetVariables"/>).</summary>
    private bool OneRow(QuerySpecification query, ReadScope at) =>
        typer.GroupedByAll(query) is null && typer.Rows(query, typer.Enter(query, at), inFunction: !followsCalls) == IrCardinality.One;

    // ---- the results ----------------------------------------------------------------------------------------------

    /// <summary>
    /// The result sets of the paths that succeed. The i-th a client receives is the i-th of its path, so each position is
    /// the union of what any path returns there, and may be missing (<c>not-run</c>) when some path returns fewer.
    /// </summary>
    public static (List<ResultShape>? Results, UnknownShape? Varying) Results(ResultTrack track)
    {
        // A set refused by the declaration of a call further in doesn't arrive, so a client's positions aren't the track's (ResultTrack.Received).
        var (positions, always) = track.Received();
        var refused = track.Positions.SelectMany(p => p).Select(p => p.RefusedBecause).Aggregate(NullReasons.None, NullReasons.Join);
        var results = new List<ResultShape>();
        for (var i = 0; i < positions.Count; i++)
        {
            var produced = positions[i];
            if (produced.Select(p => p.Result.Encoding).Distinct().Count() > 1)
                return (null, new UnknownShape(IrUnknownReason.VaryingResults, $"Result set {i + 1} is a rowset on some paths and JSON on others.", produced[0].At));

            var shapes = new List<Shape>();
            foreach (var shape in produced.Select(p => p.Result.Shape))
            {
                // A shape another path returns too keeps only the descriptions both give: its fields may hold either's values.
                var same = shapes.IndexOf(shape);
                if (same < 0)
                    shapes.Add(shape);
                else
                    shapes[same] = CommonDescriptions.Of(shapes[same], shape);
            }

            var encoding = produced[0].Result.Encoding;
            // Absent if any statement here is; missing if any statement here may be, and, past the positions every path reaches,
            // because a statement may not run.
            var absent = produced.Select(p => p.Result.AbsentBecause).Aggregate(NullReasons.None, NullReasons.Join);
            var missing = produced.Select(p => p.Result.MissingBecause).Aggregate(NullReasons.None, NullReasons.Join);
            if (i >= always)
                missing = NullReasons.Join(missing, refused);
            if (i >= track.Counts.Min)
                missing = produced.Aggregate(missing, (all, p) => NullReasons.Join(all, [new IrNullReason(IrNullRule.NotRun, p.At.ToString())]));
            // The fewest rows any statement here proves at most: a statement that may return many makes the position many.
            var cardinality = produced.Select(p => p.Result.Cardinality).Aggregate(Cardinalities.Join);
            results.Add(new ResultShape(encoding, Union(shapes), absent, cardinality) { MissingBecause = missing });
        }

        return (results, null);
    }

    /// <summary>
    /// The union of what several statements return at one position: one of their shapes whole, so a rowset is a union of
    /// arrays, every row of one result set from the same statement.
    /// </summary>
    private static Shape Union(List<Shape> shapes)
    {
        if (shapes.Count == 1)
            return shapes[0];
        // A value of one path's shape may match another's, so no variant's field says for certain which column it holds.
        return shapes.FirstOrDefault(s => s is UnknownShape) ?? new UnionShape([.. shapes.Select(CommonDescriptions.None)]);
    }

    /// <summary>
    /// A multi-statement function's rows: its declared return table, whatever its body inserts. The table enforces its
    /// declaration (observed: A_multi_statement_functions_return_table_enforces_its_constraints): every value is converted to
    /// its column's type, a NULL into a NOT NULL column fails the call, and so does a row that breaks a PRIMARY KEY, a UNIQUE
    /// constraint or a CHECK. So its columns are the declared ones, with their CHECK facets, and its keys are its declared
    /// keys. How many rows it returns is not read.
    /// </summary>
    public LocalRelationValues ReadReturnTable(TableFunction function)
    {
        ArgumentNullException.ThrowIfNull(function);
        var name = function.Name.ToString();
        var refused = function.Body is SqlBody { Statements: var statements } ? typer.NotCreated(function, statements, resolvedAtCreate: false) : null;
        if (refused is not null && !typer.IsReadAllTheSame(function))
            return refused;

        var table = function.Returns;
        var values = table.Columns.Select(c => typer.DeclaredValue(table, c, name, temporary: false)).ToList();
        var keys = typer.TableKeys(table).ToList();

        // What its nvarchar(max) columns hold as JSON is what its body writes to them: the body is walked as a
        // procedure's is, the return table a table variable, and its traced columns read as they stand where it returns. A body
        // the walk cannot follow, or that the source lacks, leaves them as declared, but for a vector(n) column, which the body may have given
        // a vector of another length.
        var walked = function.Body is SqlBody body ? Walk(function.Parameters, body.Statements, table) : null;
        if (refused is not null)
            return refused;
        if (walked is { Blocker: null, End: { } end })
        {
            var variable = new LocalName(table.Name);
            values = [.. values.Select((v, i) => new ColumnSlot(variable, table.Columns[i].Name) is var key && end.Json.TryGetValue(key, out var slot) ? slot.Read(v)
                : end.Stored.TryGetValue(key, out var stored) && Unchecked(v.Shape, stored) is { } why ? Value.Unknown(why)
                : v)];
        }
        else if ((walked is { } stopped ? stopped.Blocker : NotInSource(function)) is { } unfollowed)
        {
            values = [.. values.Select(v => IsVector(v.Shape) ? Value.Unknown(unfollowed) : v)];
        }

        return new LocalRelationValues([.. table.Columns.Select(c => c.Name)], [.. values], null) { Keys = [.. keys], Widths = [.. table.Columns.Select(c => typer.DeclaredWidths(c, typer.DatabaseWidths))] };
    }

    /// <summary>Why the body of <paramref name="function"/>, which holds no SQL, isn't followed.</summary>
    private static UnknownShape NotInSource(TableFunction function) => function.Body is EncryptedBody
        ? new(IrUnknownReason.EncryptedDefinition, $"{function.Name} is encrypted, and the source holds a placeholder, not its text: what its vector columns hold is not known.", function.Span.Start)
        : new(IrUnknownReason.ExternalCode, $"{function.Name} is a CLR function: its rows come from .NET code, which is not in the project, so what its vector columns hold is not known.", function.Span.Start);

    private SourceLocation At(TSqlFragment fragment) => source.At(fragment);
}
