using System.Globalization;
using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

// Whether a NULL argument fails every call: the one place that decides it, for each input parameter. README.md in this folder,
// "Parameters a guard refuses NULL", gives the rules, and decision 0158 why; StatementFlowObservationTests.Refusals.cs holds the
// observations. It is a walk of its own, not part of the result walk: that one follows the paths that succeed and drops a path at
// RAISERROR, where this one must follow the path past it, and it stops at the first statement it doesn't model, where this one
// only needs to know what a NULL's paths reach.
internal sealed partial class Walker
{
    /// <summary>
    /// What a NULL argument does to a call, for each input parameter that may be sent one: not an <c>OUTPUT</c> one, whose
    /// caller's value is read only when the body reads it, and not a table-valued one, which can't be NULL.
    /// </summary>
    /// <param name="parameters">The procedure's parameters.</param>
    /// <param name="statements">Its body.</param>
    public IReadOnlyDictionary<LocalName, NullArgument> NullArguments(IReadOnlyList<Parameter> parameters, StatementList statements)
    {
        names = NameEnvironment.Empty.WithDeclarations(binder.Declarations(parameters, statements));
        var scope = Reading(FlowState.Start([]));
        var found = new Dictionary<LocalName, NullArgument>();
        foreach (var parameter in parameters.Where(p => !p.IsOutput && !p.IsReadOnly))
        {
            var name = new LocalName(parameter.Name);
            found[name] = new NullWalk(this, name, scope).Of(statements);
        }

        return found;
    }

    /// <summary>
    /// One path a NULL argument takes, as far as the walk has followed it.
    /// </summary>
    /// <param name="Failed">
    /// Each <c>RAISERROR</c> of severity 11 to 18 that has run on it: the caller is handed the error, so the call fails, but the
    /// procedure goes on (observed: Raiserror_on_a_null_argument_carries_on_into_the_statements_after_it). Empty while it hasn't.
    /// </param>
    /// <param name="Temps">The temporary tables the body created on it: what it does to them is its own.</param>
    /// <param name="Caught">The TRY whose CATCH the path went through, having swallowed an error, if any: what is said of it when it succeeds.</param>
    private sealed record NullPath(EquatableArray<NullError> Failed, EquatableArray<LocalName> Temps, SourceLocation? Caught)
    {
        public static NullPath Start { get; } = new([], [], null);

        /// <summary>Two paths where they meet: failed only if both have, with the temporary tables both created.</summary>
        public static NullPath? Join(NullPath? a, NullPath? b) =>
            a is null ? b
            : b is null ? a
            : new(a.Failed.Count == 0 || b.Failed.Count == 0 ? [] : [.. a.Failed.Concat(b.Failed).Distinct()], [.. a.Temps.Where(b.Temps.Contains)], a.Caught ?? b.Caught);

        /// <summary>This path after it created a temporary table.</summary>
        public NullPath Created(LocalName temp) => Temps.Contains(temp) ? this : this with { Temps = [.. Temps, temp] };
    }

    /// <summary>The walk of one parameter's NULL: its paths, the errors that end them, and the first reason one may succeed.</summary>
    private sealed class NullWalk(Walker walker, LocalName parameter, ReadScope scope)
    {
        private readonly List<NullError> errors = [];
        private readonly Stack<List<NullPath>> catches = new();
        private NullAccepted? accepted;
        private bool tested;

        public NullArgument Of(StatementList statements)
        {
            // Whether any IF of the body tests it with a condition TRUE when it is NULL, whether or not a NULL's path reaches it.
            var conditions = new Conditions();
            statements.Accept(conditions);
            tested = conditions.Found.Any(c => walker.typer.Proves(c, held: false, scope).Proved(parameter));

            var end = Walk(statements.Statements, NullPath.Start);
            if (end is not null)
                Succeeds(end, walker.source.At(walker.source.EndLine, walker.source.EndColumn), "the end of the procedure");
            return new NullArgument(
                accepted is null ? [.. errors.Distinct().OrderBy(e => e.At.Line).ThenBy(e => e.At.Column)] : [],
                accepted,
                tested);
        }

        private NullPath? Walk(IEnumerable<TSqlStatement> statements, NullPath? path)
        {
            foreach (var statement in statements)
            {
                if (path is null || accepted is not null)
                    return null;

                // Any statement inside TRY may fail, and its CATCH then starts from the path before it.
                if (catches.Count > 0)
                    catches.Peek().Add(path);
                path = Statement(statement, path);
            }

            return accepted is null ? path : null;
        }

        private NullPath? Statement(TSqlStatement statement, NullPath path)
        {
            var at = walker.At(statement);
            if (Assigns(statement))
                return Accept(at, $"{Keyword(statement)} at {at} assigns {parameter.Text} before any test that refuses its NULL");

            switch (statement)
            {
                case IfStatement branch:
                {
                    // An arm whose condition can't take its truth value when the parameter is NULL is not taken: the first arm
                    // needs TRUE, the other FALSE or UNKNOWN (Typer.Proves, the guards' own proof).
                    var thenTaken = !walker.typer.Proves(branch.Predicate, held: true, scope).Proved(parameter);
                    var elseTaken = !walker.typer.Proves(branch.Predicate, held: false, scope).Proved(parameter);
                    var then = thenTaken ? Walk([branch.ThenStatement], path) : null;
                    var otherwise = !elseTaken ? null : branch.ElseStatement is null ? path : Walk([branch.ElseStatement], path);

                    // A condition that may raise an error (a conversion, arithmetic, a subquery of several rows) takes neither arm:
                    // the caller is handed the error and the procedure goes on after the IF, as after RAISERROR (observed:
                    // A_condition_that_raises_an_error_takes_neither_arm_and_the_procedure_goes_on). Only IS NULL tests of
                    // variables can't raise.
                    var raised = NeverRaises(branch.Predicate) ? null : Raised(path, new NullError(at, "an error the IF's condition may raise"), ends: false);
                    return NullPath.Join(NullPath.Join(then, otherwise), raised);
                }

                case BeginEndBlockStatement block:
                    return Walk(block.StatementList.Statements, path);
                case ReturnStatement:
                    Succeeds(path, at, $"the RETURN at {at}");
                    return null;

                // THROW ends the procedure and fails the call at either XACT_ABORT setting (observed:
                // A_throw_on_a_null_argument_fails_the_call_at_either_xact_abort_setting); inside TRY it goes to CATCH. A THROW
                // with no arguments, only allowed in CATCH, throws the error caught again.
                case ThrowStatement thrown:
                    return Raised(path, new NullError(at, thrown.ErrorNumber is IntegerLiteral number ? $"THROW {number.Value}" : "THROW"), ends: true);
                case RaiseErrorStatement raise when Severity(raise) is { } severity:
                    if (severity <= 10)
                        return path;
                    if (severity > 18)
                        return Accept(at, $"the RAISERROR at {at} has severity {severity}, which only a member of sysadmin may raise, WITH LOG, and which is not modelled");
                    return Raised(path, new NullError(at, $"RAISERROR severity {severity}"), ends: false);
                case RaiseErrorStatement:
                    return Accept(at, $"the RAISERROR at {at} has a severity that is not a literal, which may be 10 or less, a message");
                case TryCatchStatement attempt:
                    return Try(attempt, path);

                case WhileStatement:
                case GoToStatement:
                case LabelStatement:
                case BreakStatement:
                case ContinueStatement:
                    return Accept(at, $"the {Keyword(statement)} at {at} changes where the body goes next, which this walk doesn't follow");

                case CreateTableStatement { SelectStatement: null } create when Binder.Temporary(create.SchemaObjectName) is { } created:
                    return path.Created(created);
                case SelectStatement { Into: { } into } when Binder.Temporary(into) is { } made:
                    return Local(statement) ? path.Created(made) : Effect(statement, at, path);
                case DropTableStatement drop when drop.Objects.All(o => Binder.Temporary(o) is { } t && path.Temps.Contains(t)):
                    return path;
                case InsertStatement { InsertSpecification: { InsertSource: not ExecuteInsertSource } insert } when Own(insert.Target, null, path) && Local(statement):
                case UpdateStatement { UpdateSpecification: var update } when Own(update.Target, update.FromClause, path) && Local(statement):
                case DeleteStatement { DeleteSpecification: var delete } when Own(delete.Target, delete.FromClause, path) && Local(statement):
                    return path;

                // What lasts only until the procedure returns, or goes to the caller only as part of the call that fails: a result
                // set or a message before the error reaches no client that calls through the mssql driver (observed:
                // A_call_that_raises_an_error_is_rejected_whatever_it_sent_before_or_after_the_error).
                case SelectStatement { Into: null } when Local(statement):
                case DeclareVariableStatement when Local(statement):
                case SetVariableStatement { CursorDefinition: null } when Local(statement):
                case DeclareTableVariableStatement:
                case PrintStatement when Local(statement):
                case PredicateSetStatement harmless when IsHarmless(harmless):
                case SetTransactionIsolationLevelStatement:
                case SetRowCountStatement { NumberRows: IntegerLiteral }:
                case SetCommandStatement { Commands: var commands } when commands.All(c => c is GeneralSetCommand { CommandType: GeneralSetCommandType.Language or GeneralSetCommandType.DateFirst or GeneralSetCommandType.DateFormat }):
                    return path;

                default:
                    return Effect(statement, at, path);
            }
        }

        /// <summary>
        /// An error the NULL's path raises: inside TRY it reaches the CATCH instead; outside, THROW ends the path, and RAISERROR
        /// fails the call but goes on (<see cref="NullPath.Failed"/>).
        /// </summary>
        private NullPath? Raised(NullPath path, NullError error, bool ends)
        {
            if (catches.Count > 0)
            {
                catches.Peek().Add(path);
                return null;
            }

            if (!ends)
                return path with { Failed = [.. path.Failed, error] };
            errors.Add(error);
            return null;
        }

        /// <summary>
        /// TRY … CATCH: an error anywhere in TRY reaches CATCH, from the path before the statement that raised it. A CATCH that
        /// ends without an error lets the path go on after it, the error swallowed.
        /// </summary>
        private NullPath? Try(TryCatchStatement attempt, NullPath path)
        {
            var entries = new List<NullPath>();
            catches.Push(entries);
            NullPath? tried;
            try
            {
                tried = Walk(attempt.TryStatements.Statements, path);
            }
            finally
            {
                catches.Pop();
            }

            var entry = entries.Aggregate((NullPath?)null, NullPath.Join);
            var caught = entry is null ? null : Walk(attempt.CatchStatements.Statements, entry with { Failed = [] });
            return NullPath.Join(tried, caught is null ? null : caught with { Caught = caught.Caught ?? walker.At(attempt) });
        }

        /// <summary>A path that reaches a RETURN or the end: the call fails if a RAISERROR ran on it, and otherwise succeeds.</summary>
        private void Succeeds(NullPath path, SourceLocation at, string where)
        {
            if (path.Failed.Count > 0)
            {
                errors.AddRange(path.Failed);
                return;
            }

            Accept(at, path.Caught is { } caught
                ? $"a NULL {parameter.Text} reaches {where} with no error, the CATCH of the TRY at {caught} having ended without one"
                : $"a NULL {parameter.Text} reaches {where} with no error");
        }

        /// <summary>
        /// A statement that may change something outside the procedure's own variables and temporary objects: a client that
        /// refused the NULL would not have done it, so the NULL is accepted (observed: a write before the error stays,
        /// A_write_before_the_throw_stays_at_either_xact_abort_setting_unless_a_callers_transaction_is_rolled_back).
        /// </summary>
        private NullPath? Effect(TSqlStatement statement, SourceLocation at, NullPath path) =>
            Accept(at, path.Failed.Count > 0
                ? $"{path.Failed[0].Error} at {path.Failed[0].At} lets the procedure go on to the {Keyword(statement)} at {at}, which may change something outside it"
                : $"the {Keyword(statement)} at {at} may change something outside the procedure before any error");

        private NullPath? Accept(SourceLocation at, string detail)
        {
            accepted ??= new NullAccepted(at, detail);
            return null;
        }

        /// <summary>
        /// Whether a write's target is the body's own: a table variable, or a temporary table it created on this path, named by a write
        /// with no FROM clause, whose alias might take the name for another table.
        /// </summary>
        private static bool Own(TableReference? target, FromClause? from, NullPath path) =>
            target is VariableTableReference || (from is null && Binder.TemporaryTarget(target) is { } temp && path.Temps.Contains(temp));

        /// <summary>
        /// Whether a statement the walk lets pass changes nothing outside the procedure on its own account: no <c>NEXT VALUE
        /// FOR</c>, which advances a sequence, and no <c>OUTPUT … INTO</c> a table not the body's own.
        /// </summary>
        private static bool Local(TSqlStatement statement)
        {
            var finder = new Effects();
            statement.Accept(finder);
            return !finder.Found;
        }

        /// <summary>Whether a statement assigns the parameter, so a test after it reads another value than the caller's.</summary>
        private bool Assigns(TSqlStatement statement)
        {
            // An IF, a block or a TRY assigns only in the statements inside it, which the walk reaches one by one.
            if (statement is IfStatement or BeginEndBlockStatement or TryCatchStatement or WhileStatement)
                return false;
            var finder = new Assignments(parameter, walker.Resolved);
            statement.Accept(finder);
            return finder.Found;
        }

        /// <summary>
        /// Whether a condition can't raise an error: NOT, AND and OR over <c>IS NULL</c> and <c>IS NOT NULL</c> tests of variables and
        /// parameters. Anything else may convert, divide or read a subquery, and so fail.
        /// </summary>
        private static bool NeverRaises(BooleanExpression condition) => condition switch
        {
            BooleanParenthesisExpression parenthesis => NeverRaises(parenthesis.Expression),
            BooleanNotExpression not => NeverRaises(not.Expression),
            BooleanBinaryExpression binary => NeverRaises(binary.FirstExpression) && NeverRaises(binary.SecondExpression),
            BooleanIsNullExpression isNull => Typer.Strip(isNull.Expression) is VariableReference,
            _ => false,
        };

        private static int? Severity(RaiseErrorStatement raise) =>
            raise.SecondParameter is IntegerLiteral literal && int.TryParse(literal.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var severity) ? severity : null;

        private static string Keyword(TSqlStatement statement) => statement.ScriptTokenStream[statement.FirstTokenIndex].Text.ToUpperInvariant();
    }

    /// <summary>Finds every IF's condition in a body, at any depth.</summary>
    private sealed class Conditions : TSqlFragmentVisitor
    {
        public List<BooleanExpression> Found { get; } = [];

        public override void Visit(IfStatement node) => Found.Add(node.Predicate);
    }

    /// <summary>Finds what a statement may change outside the procedure that its kind doesn't show: a sequence, or an OUTPUT INTO.</summary>
    private sealed class Effects : TSqlFragmentVisitor
    {
        public bool Found { get; private set; }

        public override void Visit(NextValueForExpression node) => Found = true;

        public override void Visit(OutputIntoClause node) => Found |= node.IntoTable is not VariableTableReference;
    }

    /// <summary>
    /// Finds an assignment to one parameter, each variable as the binder resolves it: SET, SELECT @p =, an UPDATE's SET @p =, FETCH
    /// INTO, or an OUTPUT argument.
    /// </summary>
    private sealed class Assignments(LocalName parameter, Func<VariableReference, VariableResolution> resolve) : TSqlFragmentVisitor
    {
        public bool Found { get; private set; }

        private void Check(VariableReference? variable) => Found |= variable is not null && resolve(variable).Name == parameter;

        public override void Visit(SetVariableStatement node) => Check(node.Variable);

        public override void Visit(SelectSetVariable node) => Check(node.Variable);

        public override void Visit(AssignmentSetClause node) => Check(node.Variable);

        public override void Visit(FetchCursorStatement node)
        {
            foreach (var variable in node.IntoVariables)
                Check(variable);
        }

        public override void Visit(ExecuteParameter node)
        {
            if (node.IsOutput)
                Check(node.ParameterValue as VariableReference);
        }
    }
}
