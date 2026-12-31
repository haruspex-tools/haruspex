using System.Collections.Immutable;
using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.Ir;
using Haruspex.SqlServer.Inference.Lattice;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// Follows <c>EXEC</c> into the procedures of the project. A callee is walked again at each call, from its caller's
/// temporary tables at that point, so that what it reads of them and does to them is known; its parameters are its declared
/// types, nullable, which holds for every call. Calls that form a cycle are solved as a fixed point. README.md in this
/// folder ("Calls") gives the model and the observations it rests on.
/// The idea, and the alternatives, are in docs/internals/07-summaries-and-recursion.md.
/// </summary>
/// <remarks>
/// <para>
/// <b>Recursion.</b> A call of a procedure that is already being walked (it calls itself, directly or through others) does
/// not walk it again. It gives what is assumed of that procedure: at first that it never returns (the path through the call
/// ends), then the result sets its last walk returned, until a walk returns what was assumed. The walk starts from the join
/// of the temporary tables it was called with and those every recursive call of it starts from (the procedure may have
/// written them first), widened and walked again until no call adds to them, so the assumption holds for each call's tables.
/// A walk that returns what was assumed is a fixed point, which describes every call that returns, by induction on its
/// depth, however it was reached; with monotone steps result sets only grow from one walk to the next, so it is also the
/// least. At most <see cref="FixedPoint.MostPasses"/> walks are taken (<see cref="FixedPoint.Iterate"/>), which is
/// what makes it end; a procedure that returns more result sets at each depth never settles,
/// and is unknown (<c>unresolved-recursion</c>). What the recursive call does to temporary tables is not iterated: every
/// table that the procedures and triggers it can reach may change is unknown after it. SQL Server stops at 32 nested calls (error 217,
/// observed), which fails the call, so it describes no result the IR has to.
/// </para>
/// <para>
/// A call of itself that is held to declared result sets (<see cref="CallContext.Held"/>), where the walk isn't, is walked as a call of another
/// procedure: results declared for what it calls say nothing there. Every call in that walk is held too, so there are at most two walks of one procedure at a time.
/// </para>
/// <para>
/// <b>Cache.</b> The walk of a callee from the same temporary tables, with the same flags, gives the same outcome, unless it
/// rested on an assumption about a procedure further down the stack of calls; those are walked again.
/// </para>
/// </remarks>
/// <param name="model">The model whose procedures these are.</param>
/// <param name="declarations">The results declared for procedures whose results can't be inferred.</param>
internal sealed class ProcedureCalls(DatabaseModel model, IReadOnlyDictionary<ObjectName, DeclaredResults> declarations)
{
    /// <summary>
    /// What a recursive procedure's walk assumes: the result sets its calls of itself return (none: they never return), those they may have sent when an
    /// error ends them, why some of either aren't known (<see cref="Walked.Unread"/>), and the tables it starts from.
    /// </summary>
    private sealed record Assumption(ResultTrack? Results, ResultTrack Sent, UnknownShape? Unread, CallContext Context);

    private sealed class Frame(ObjectName name, CallContext context)
    {
        public ObjectName Name { get; } = name;

        /// <summary>
        /// What its walk starts from: the context it was called with, joined with the temporary tables of every recursive
        /// call of it met, so that what is assumed of those calls holds for the tables they start from.
        /// </summary>
        public CallContext Context { get; set; } = context;

        /// <summary>Whether a recursive call widened <see cref="Context"/> in this pass, so another is needed.</summary>
        public bool Widened { get; set; }

        /// <summary>Whether a call of it was met while it was being walked, in this pass.</summary>
        public bool Recursive { get; set; }

        /// <summary>Whether its walk took an assumption about a procedure below it on the stack, so it cannot be cached.</summary>
        public bool Dependent { get; set; }
    }

    private readonly List<Frame> stack = [];

    /// <summary>The procedures being walked, the outermost first: a callee's callers, which may create the temporary tables it reads.</summary>
    public IReadOnlyList<ObjectName> Walking => [.. stack.Select(f => f.Name)];

    /// <summary>What is assumed of each recursive procedure being solved, apart for a walk that a call's declared result sets hold and one they don't.</summary>
    private readonly Dictionary<(ObjectName Name, bool Held), Assumption> assumed = [];

    /// <summary>
    /// Each walk that depends on nothing but its procedure and context (<see cref="Frame.Dependent"/>): a walk of the same
    /// procedure from an equal context, its temporary tables compared by value, is the same walk, with the same warnings.
    /// </summary>
    private readonly Dictionary<(ObjectName Procedure, CallContext Context), (Walked Walked, IReadOnlyList<WarningLog.Held> Warnings)> cache = [];
    private readonly Dictionary<ObjectName, TempChanges> changes = [];
    private readonly Dictionary<ObjectName, bool> callsRest = [];

    /// <summary>The declaration of a procedure's results, if there is one, with the name it is declared by.</summary>
    public (ObjectName Name, DeclaredResults Results)? Declared(ObjectName name) =>
        declarations.Keys.Where(k => k == name).Select(k => ((ObjectName, DeclaredResults)?)(k, declarations[k])).FirstOrDefault();

    /// <summary>Infers one procedure's results, as the outermost call.</summary>
    /// <param name="procedure">The procedure.</param>
    /// <param name="summaries">What its body may ask of the document's other objects.</param>
    public ProcedureAnalysis Analyse(Procedure procedure, Summaries summaries) =>
        Walk(procedure, summaries) with { ReturnsCode = ReturnCodes.May(procedure) };

    private ProcedureAnalysis Walk(Procedure procedure, Summaries summaries)
    {
        // A parameter declared to hold JSON of a schema says what a caller is to send, whatever the body does with it.
        var parameters = Typer.Parameters(model, procedure)
            .Zip(procedure.Parameters, (shape, parameter) => summaries.DeclaredParameters.Content(parameter) is { } content ? shape with { Content = content } : shape)
            .ToList();
        if ((NotWhatRuns(model, procedure) ?? Unwalkable(procedure)) is { } why)
            return new ProcedureAnalysis([.. parameters.Select(p => Left(p, why, null) is { } left ? p with { Type = left } : p)], null, why, []);

        // Whether a NULL argument fails every call, for each input parameter: a walk of its own (Walker.Refusals.cs), of the
        // procedure as the outermost call, which needs nothing of the result walk below.
        var nulls = new Walker(model, procedure.Span, SchemaSearch.Within(procedure), summaries, ansiNullsOff: procedure.AnsiNullsOff)
            .NullArguments(procedure.Parameters, ((SqlBody)procedure.Body).Statements);
        parameters = [.. parameters.Select(p => nulls.TryGetValue(new LocalName(p.Name), out var found) ? p with { Null = found } : p)];

        // What the body reads of each undeclared input parameter of a string type or json (0.49), and what the procedures and
        // functions it passes one to whole read of it, from the definition that runs.
        var inferred = summaries.ParameterContents.Infer(procedure);

        // Where a parameter's declaration allows a value a read certain to run fails on (decision 0183), or a number it changes
        // (decision 0192), the declaration still types it, and a warning quotes the value. Only a procedure's: whether a function's
        // read runs depends on how it is called.
        foreach (var parameter in procedure.Parameters)
        {
            if (summaries.DeclaredParameters.Declared(parameter) is not { } declared)
                continue;
            foreach (var refusal in ParameterReads.Refusals(summaries.ParameterContents, procedure, declared, summaries.Session).Refusals)
                summaries.Warn((refusal.Changes ? InferenceCodes.DeclaredJsonChanged : InferenceCodes.DeclaredJsonRefused).At(refusal.By.At, refusal.Message));
        }
        parameters = [.. parameters.Select(p => inferred.TryGetValue(new LocalName(p.Name), out var found) ? p with { InferredContent = found.Content, ContentNotInferred = found.NotInferred } : p)];

        var walked = Run(procedure, CallContext.Top, summaries);
        parameters = [.. parameters.Select(p => Left(p, walked.Blocker, walked.End) is { } left ? p with { Type = left } : p)];
        if (walked.Blocker is { } blocker)
            return new ProcedureAnalysis([.. parameters], null, blocker, walked.Declared);
        if (walked.End is null)
            return new ProcedureAnalysis([.. parameters], [], null, walked.Declared);
        var (results, varying) = Walker.Results(walked.End.Results);
        return new ProcedureAnalysis([.. parameters], results is null ? null : [.. results], varying, walked.Declared);
    }

    /// <summary>
    /// Why an <c>OUTPUT</c> parameter of <c>vector(n)</c> may come back as a vector that doesn't hold n numbers, once its body has run: it was
    /// given one that isn't known to (<see cref="Typer.Unchecked(Shape, Value)"/>), or the body can't be followed to its end. Null for any other
    /// parameter: what a caller sends an input one is text, which SQL Server checks.
    /// </summary>
    private static UnknownShape? Left(ParameterShape parameter, UnknownShape? blocker, FlowState? end)
    {
        if (!parameter.IsOutput || parameter.Type is not JsonTextShape { Content: { } content } || !Typer.IsVector(content))
            return null;
        if (blocker is not null)
            return blocker with { Detail = $"{parameter.Name} may come back as a vector of another length than its type's, since the body is not followed to its end: {blocker.Detail}" };
        return end?.Variables.TryGetValue(new LocalName(parameter.Name), out var left) == true ? Typer.Unchecked(content, left) : null;
    }

    /// <summary>What a call of <paramref name="callee"/> from a caller in <paramref name="context"/> does.</summary>
    /// <param name="callee">The procedure called.</param>
    /// <param name="context">What the caller's walk is at the call.</param>
    /// <param name="at">Where it is called.</param>
    /// <param name="summaries">What its body may ask of the document's other objects.</param>
    public Walked Follow(Procedure callee, CallContext context, SourceLocation at, Summaries summaries)
    {
        if (Unwalkable(callee) is { } why)
            return new Walked(null, [], why, []);

        var index = stack.FindIndex(f => f.Name == callee.Name && f.Context.Held == context.Held);
        if (index < 0)
            return Run(callee, context, summaries);

        // A recursive call: what is assumed of the callee, and every frame above it rests on that assumption.
        var frame = stack[index];
        frame.Recursive = true;
        for (var i = index + 1; i < stack.Count; i++)
            stack[i].Dependent = true;

        // The assumption is the callee's results from the tables its walk starts from. The recursive call may start from
        // others (the procedure has written them), so the walk starts from the join of both, again, until it holds.
        if (context.Inserting != frame.Context.Inserting)
        {
            return new Walked(null, [], new UnknownShape(
                IrUnknownReason.UnresolvedRecursion,
                $"{callee.Name} calls itself under INSERT … EXEC and outside it, which is not modelled.",
                at), []);
        }

        var joined = FlowState.Join(FlowState.Start([]).WithTemps(frame.Context.Temps), FlowState.Start([]).WithTemps(context.Temps), at).Temps;
        var wider = frame.Context with
        {
            Temps = joined,
            ReadUncommitted = frame.Context.ReadUncommitted || context.ReadUncommitted,
            Escapes = frame.Context.Escapes || context.Escapes,
            Unchecked = frame.Context.Unchecked.Concat(context.Unchecked.Where(u => !frame.Context.Unchecked.ContainsKey(u.Key))).ToEquatableMap(u => u.Key, u => u.Value),
            Arguments = frame.Context.Arguments.Where(a => context.Arguments.TryGetValue(a.Key, out var other) && other == a.Value).ToEquatableMap(a => a.Key, a => a.Value),
        };
        if (!wider.Equals(frame.Context))
        {
            frame.Context = wider;
            frame.Widened = true;
        }

        return Assumed(callee, context, at);
    }

    /// <summary>
    /// Why a call of a procedure by its name may run another definition than the one read, so that neither its parameters' types nor its results are
    /// claimed: a script changes it, or its name may mean the server's own procedure. Null where it surely runs this one.
    /// </summary>
    internal static UnknownShape? NotWhatRuns(DatabaseModel model, Procedure procedure) =>
        procedure.Redefinition is { } change ? new UnknownShape(IrUnknownReason.Redefined, Redefinitions.Why(change), change.At)
        : model.ServerNames.Taking(procedure.Name) is { } servers ? new UnknownShape(IrUnknownReason.SystemProcedure, servers.Why(procedure.Name.ToString()), procedure.Span.Start)
        : null;

    /// <summary>
    /// Why a procedure cannot be walked at all: a CLR procedure, an encrypted one whose text the source lacks, one changed after its definition, or
    /// one that names a variable or temporary table two ways that may be one (<see cref="SharedSpelling"/>).
    /// </summary>
    private static UnknownShape? Unwalkable(Procedure procedure)
    {
        switch (procedure.Body)
        {
            case SqlBody:
                break;
            case EncryptedBody:
                return new UnknownShape(IrUnknownReason.EncryptedDefinition, $"{procedure.Name} is encrypted, and the source holds a placeholder, not its text: what it returns can only be declared.", procedure.Span.Start);
            case ClrBody or NoBody:
                return new UnknownShape(IrUnknownReason.ExternalCode, $"{procedure.Name} is a CLR procedure: its results come from .NET code, which is not in the project.", procedure.Span.Start);
        }

        // Which body runs depends on the order the scripts run, so the results are withdrawn, as the parameters' types are (Typer.Parameters).
        if (procedure.Redefinition is { } redefinition)
            return new UnknownShape(IrUnknownReason.Redefined, Redefinitions.Why(redefinition), redefinition.At);
        return procedure.Body is SqlBody { Statements: var statements } && SharedSpelling.In(procedure.Parameters, statements, [], []) is { } shared
            ? new UnknownShape(IrUnknownReason.UnsupportedStatement, $"{shared.Why}, and the procedure's result sets cannot be listed.", procedure.Span.At(shared.At))
            : null;
    }

    private Walked Run(Procedure procedure, CallContext context, Summaries summaries)
    {
        if (cache.TryGetValue((procedure.Name, context), out var cached))
        {
            summaries.Warnings.Again(cached.Warnings);
            return cached.Walked;
        }

        // Its caller's temporary tables and arguments may be what a warning rests on. What the body gives for every call, its walk as the outermost gives.
        var (solved, held) = summaries.Warnings.Holding(() => Solve(procedure, context, summaries));
        var warnings = context.Temps.Count > 0 || context.Arguments.Count > 0 ? WarningLog.OfOneCaller(held, ofEveryCall: null) : held;
        summaries.Warnings.Again(warnings);
        if (solved.IsKept)
            cache[(procedure.Name, context)] = (solved.Walked, warnings);
        return solved.Walked;
    }

    /// <summary>Walks a procedure, again while it rests on what its calls of itself are assumed to do; with whether the walk rests on nothing else, so that it may be kept.</summary>
    private (Walked Walked, bool IsKept) Solve(Procedure procedure, CallContext context, Summaries summaries)
    {
        // Only a procedure Unwalkable passes is run.
        var statements = procedure.Body is SqlBody body ? body.Statements : throw new ArgumentException($"{procedure.Name} has no T-SQL body to walk.", nameof(procedure));

        summaries.Failing.Read(procedure);
        var frame = new Frame(procedure.Name, context);
        stack.Add(frame);
        try
        {
            // The least fixed point of a walk, over what the recursive calls are assumed to return and the tables they start
            // from. A walk that meets no call of itself, or can't be listed, is the answer at once.
            // Never null: as read, since FixedPoint.Iterate takes at least one pass, and each sets it first.
            Walked walked = null!;
            var iteration = summaries.Warnings.Settle(
                new Assumption(null, ResultTrack.None, null, context),
                assumption =>
                {
                    assumed[(procedure.Name, context.Held)] = assumption;
                    frame.Context = assumption.Context;
                    frame.Recursive = false;
                    frame.Widened = false;
                    walked = new Walker(model, procedure.Span, SchemaSearch.Within(procedure), summaries, context: frame.Context, ansiNullsOff: procedure.AnsiNullsOff, keepsText: CallsRest(procedure.Name)).Walk(procedure.Parameters, statements);
                    if (!frame.Recursive || walked.Blocker is not null)
                        return Pass<Assumption>.Stop();

                    // A call of itself was met: settled when it returned what the call was assumed to, from tables that cover
                    // the call's. When a call widened the tables, what was assumed was read from narrower ones, so the next
                    // walk assumes nothing again, from the wider ones.
                    return Pass<Assumption>.To(frame.Widened
                        ? new Assumption(null, ResultTrack.None, null, frame.Context)
                        : new Assumption(walked.End?.Results, walked.Escapes.Aggregate(ResultTrack.None, (sent, e) => sent.Join(e.Results)), walked.Unread, frame.Context));
                },
                settles: () => !frame.Recursive);

            if (walked.Blocker is not null || iteration.End == IterationEnd.Unsettled)
                summaries.Failing.Stopped(procedure);
            if (iteration.End != IterationEnd.Unsettled)
            {
                return (NotCreated(procedure, statements, walked, summaries), !frame.Dependent);
            }

            return (new Walked(null, [], new UnknownShape(
                IrUnknownReason.UnresolvedRecursion,
                $"{procedure.Name} calls itself, directly or through other procedures, and the result sets it returns reached no fixed point in {FixedPoint.MostPasses} walks: it may return more at each depth.",
                procedure.Span.Start), []), false);
        }
        finally
        {
            stack.RemoveAt(stack.Count - 1);
            assumed.Remove((procedure.Name, context.Held));
        }
    }

    /// <summary>
    /// What a procedure SQL Server refuses to create, or may, gives: SQL Server compiles the whole body at CREATE, after a
    /// <c>RETURN</c> too, so the procedure never exists and its results are unknown, in the words a view's are. The first
    /// refusal in the server's order gives the reason (<see cref="ModuleRefusals"/>, decision 0232); where it isn't sure, the
    /// procedure may be created, and fails when it reaches the statement. Where the walk reached a <c>WITH</c> that repeats a CTE
    /// name, its block already says why, naming the statement (<c>Walker.Blocked</c>), and is kept; so does one that sets a
    /// variable beside a column it can't hold (<see cref="Walked.NotCreated"/>), refused at CREATE whatever block the walk met.
    /// </summary>
    private Walked NotCreated(Procedure procedure, StatementList statements, Walked walked, Summaries summaries)
    {
        var name = procedure.Name.ToString();
        UnknownShape Unknown(string detail) => new(IrUnknownReason.Refused, detail, procedure.Span.Start);
        var found = ModuleRefusals.Of(summaries, procedure);
        if (found is { Why.RepeatsCte: false } || (found is not null && walked.Blocker is null))
            return new Walked(null, [], Unknown(found.Sure ? found.Why.Detail(name, "procedure") : found.Why.Either(name, "procedure", resolvedAtCreate: false)), walked.Declared);
        return found is null && walked.Blocker is null && RepeatedCte.In(statements, model.Names) is { } repeated
            ? new Walked(null, [], Unknown(repeated.Detail(name, "the procedure cannot be created", model.Names)), walked.Declared)
            : walked.NotCreated is { } refused
                ? new Walked(null, [], refused, walked.Declared)
                : walked;
    }

    /// <summary>
    /// A recursive call: the result sets assumed of the callee (none at first, so the path through the call ends), and every
    /// temporary table that it, or a procedure or trigger it can reach, may change made unknown. An error leaves after any number of
    /// the sets it returns or sends on a path that an error ends (observed: What_a_recursive_call_sent_before_an_error_it_catches_has_arrived).
    /// </summary>
    private Walked Assumed(Procedure callee, CallContext context, SourceLocation at)
    {
        if (!changes.TryGetValue(callee.Name, out var changed))
            changes[callee.Name] = changed = Changes((SqlBody)callee.Body, callee.Span, firing: true);
        var temps = context.Temps;
        foreach (var name in temps.Keys.Where(changed.May).ToList())
        {
            temps = temps.SetItem(name, new UnknownTable(new UnknownShape(
                IrUnknownReason.UnresolvedRecursion,
                $"{name} may be changed by the recursive call of {callee.Name} at {at}, which is not followed.",
                at)));
        }

        var state = FlowState.Start([]).WithTemps(temps);
        // Never null: a call is recursive only while the callee is being solved, and each walk of it sets what is assumed first.
        var assumption = assumed[(callee.Name, context.Held)];
        var track = assumption.Results;
        IReadOnlyList<FlowState> escapes = context.Escapes ? [state.WithResults((track ?? ResultTrack.None).Join(assumption.Sent).Prefixes())] : [];
        return new Walked(track is null ? null : state.WithResults(track), [.. escapes], null, []) { Unread = assumption.Unread };
    }

    /// <summary>
    /// The temporary tables a procedure writes, creates, alters or drops, or any procedure it calls does, at any depth: what
    /// a call of it may change, read from the bodies alone.
    /// </summary>
    public ImmutableHashSet<LocalName> TempWrites(ObjectName name) =>
        model.FindProcedure(name) is { Body: SqlBody body } procedure ? Changes(body, procedure.Span, firing: false).Tables : [];

    /// <summary>
    /// The temporary tables a body (a procedure's or a trigger's) writes, creates, alters or drops, or any procedure it calls does,
    /// at any depth.
    /// </summary>
    /// <param name="body">The body.</param>
    /// <param name="span">Where the body is, which its calls are bound in.</param>
    public ImmutableHashSet<LocalName> TempWrites(SqlBody body, SourceSpan span) => Changes(body, span, firing: false).Tables;

    /// <summary>What running a body may do to its caller's temporary tables.</summary>
    /// <param name="tables">The tables written, created, altered or dropped.</param>
    /// <param name="any">Whether it may change any at all: it may roll back, or call what isn't read.</param>
    private sealed class TempChanges(ImmutableHashSet<LocalName> tables, bool any)
    {
        public ImmutableHashSet<LocalName> Tables => tables;

        public bool May(LocalName name) => any || tables.Contains(name);
    }

    /// <summary>
    /// What a body may do to its caller's temporary tables, with every procedure it calls, at any depth, read from the bodies alone.
    /// Each is read once, so procedures that call each other are read whole, whichever is asked about first.
    /// </summary>
    /// <param name="body">The body.</param>
    /// <param name="span">Where the body is.</param>
    /// <param name="firing">
    /// Whether to count the triggers it may fire. A trigger runs in the session that fires it, so its <c>#t</c> is the caller's, and
    /// its ROLLBACK undoes what was done to it. Which triggers fire is not followed here: a body that writes or defines anything
    /// permanent counts as firing every one of the project's, which claims less.
    /// </param>
    private TempChanges Changes(SqlBody body, SourceSpan span, bool firing)
    {
        var finder = new WriteFinder(model.Names);
        var any = false;
        var followed = new HashSet<ObjectName>();
        var reading = new Queue<(SqlBody Body, SourceSpan Span)>([(body, span)]);
        while (reading.TryDequeue(out var next))
        {
            finder.Calls.Clear();
            next.Body.Statements.Accept(finder);
            finder.Tables.UnionWith(OtherTemporaryUses.In(next.Body.Statements));

            // Only its EXECs are bound, which follow the caller's rule wherever they are written.
            var binder = new Binder(model, next.Span, SchemaSearch.Caller);
            foreach (var call in finder.Calls)
            {
                switch (binder.BindCall(call))
                {
                    case ProcedureCall { Procedure: { Redefinition: null, Body: SqlBody called } callee }:
                        if (followed.Add(callee.Name))
                            reading.Enqueue((called, callee.Span));
                        break;
                    case SystemProcedureCall:
                        break;
                    default:
                        any = true;
                        break;
                }
            }

            if (!firing || !finder.Fires)
                continue;
            firing = false;
            foreach (var (trigger, at) in model.Triggers.Select(t => (t.Body, t.Span)).Concat(model.DdlTriggers.Select(t => (t.Body, t.Span))))
            {
                if (trigger is SqlBody fired)
                    reading.Enqueue((fired, at));
            }
        }

        return new TempChanges([.. finder.Tables], any || finder.RollsBack);
    }

    /// <summary>
    /// Whether the procedure <paramref name="name"/> calls <c>sys.sp_invoke_external_rest_endpoint</c>, itself or through a procedure
    /// it calls, at any depth: whether its walk may read its parameters' text as a URL, a method or headers, so that a call of it
    /// passes the text of its arguments (<see cref="CallContext.Arguments"/>).
    /// </summary>
    public bool CallsRest(ObjectName name)
    {
        if (callsRest.TryGetValue(name, out var known))
            return known;
        callsRest[name] = false;
        var calls = false;
        if (model.FindProcedure(name) is { Body: SqlBody { Statements: var body } } procedure)
        {
            var finder = new WriteFinder(model.Names);
            body.Accept(finder);
            var binder = new Binder(model, procedure.Span, SchemaSearch.Within(procedure));
            calls = finder.Calls.Any(call => binder.BindCall(call) switch
            {
                SystemProcedureCall { Procedure: var system } => RestCalls.Is(system),
                ProcedureCall { Procedure: var callee } => CallsRest(callee.Name),
                _ => false,
            });
        }

        callsRest[name] = calls;
        return calls;
    }

    private sealed class WriteFinder(NameComparison names) : TSqlFragmentVisitor
    {
        public HashSet<LocalName> Tables { get; } = [];

        public List<ExecuteSpecification> Calls { get; } = [];

        /// <summary>Whether a statement read may roll back.</summary>
        public bool RollsBack { get; private set; }

        /// <summary>Whether a statement read may fire a trigger: it writes a permanent table, or raises a DDL event.</summary>
        public bool Fires { get; private set; }

        public override void Visit(TSqlStatement node) => Fires |= DdlStatements.Raised(node) is not { Events: DdlEvents.None };

        public override void Visit(RollbackTransactionStatement node) => RollsBack = true;

        public override void Visit(DeleteStatement node) => Add(DmlTarget.Of(node.DeleteSpecification.Target, node.DeleteSpecification.FromClause, node.WithCtesAndXmlNamespaces, names), changes: false);

        // A write's target as DmlTarget resolves it: directly, or through an alias, a CTE or a derived table.
        public override void Visit(InsertStatement node) => Add(DmlTarget.Of(node.InsertSpecification.Target, null, node.WithCtesAndXmlNamespaces, names));

        public override void Visit(UpdateStatement node) => Add(DmlTarget.Of(node.UpdateSpecification.Target, node.UpdateSpecification.FromClause, node.WithCtesAndXmlNamespaces, names));

        public override void Visit(MergeStatement node) => Add(DmlTarget.Of(node.MergeSpecification.Target, null, node.WithCtesAndXmlNamespaces, names));

        public override void Visit(OutputIntoClause node) => Add(node.IntoTable);

        public override void Visit(CreateTableStatement node) => Add(node.SchemaObjectName);

        public override void Visit(AlterTableStatement node) => Add(node.SchemaObjectName);

        // An index statement changes the table's keys (KnownTable.Keys).
        public override void Visit(CreateIndexStatement node) => Add(node.OnName);

        public override void Visit(AlterIndexStatement node) => Add(node.OnName);

        public override void Visit(DropIndexStatement node)
        {
            foreach (var (table, _) in SyntaxReader.DroppedIndexes(node))
                Add(table);
        }

        public override void Visit(DropTableStatement node)
        {
            foreach (var name in node.Objects)
                Add(name);
        }

        public override void Visit(SelectStatement node)
        {
            if (node.Into is not null)
                Add(node.Into);
        }

        public override void Visit(ExecuteSpecification node) => Calls.Add(node);

        /// <param name="changes">Whether the write may change what is known of a temporary table: deleting rows doesn't.</param>
        private void Add(DmlTarget target, bool changes = true)
        {
            Fires |= target.Objects.Count > 0 || target.Unmodelled is not null;
            if (!changes)
                return;
            foreach (var name in target.Temps)
                Tables.Add(name);
            if (target.Direct is { IsTemporary: true } direct)
                Tables.Add(direct);
        }

        private void Add(TableReference target)
        {
            foreach (var name in DmlTarget.NamesRead(target))
                Add(name);
        }

        private void Add(SchemaObjectName name)
        {
            // A caller's state keys only local temporary tables, so only those can be written there.
            if (Binder.Temporary(name) is { } temporary)
                Tables.Add(temporary);
        }
    }
}
