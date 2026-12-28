using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// The statements that fail whenever they run, in a module the server creates, and the warning HAR2113 for each: a procedure whose every path meets one lists no result
/// set, and nothing else says why (docs/decisions/0263-a-statement-that-always-fails-is-warned-of.md).
/// </summary>
/// <remarks>
/// <para>
/// The bodies are those of the procedures walked and the triggers their writes may fire. Most of the statements are found in the text, so one no path reaches is among them; what rests
/// on the types a walk follows, or on what a call sends, is noted by the walk (<see cref="Visited"/>).
/// </para>
/// <para>
/// A statement the server compiles before anything runs fails every call, reached or not. Where it waits for a name, only a call that reaches it fails, which is true of
/// both, so that is what is said unless every name is surely there (observed: <c>FailingStatementObservationTests</c>).
/// </para>
/// </remarks>
/// <param name="summaries">The run's summaries.</param>
internal sealed class FailingStatements(Summaries summaries)
{
    private readonly DatabaseModel model = summaries.Model;
    private readonly Dictionary<Module, StatementList> bodies = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SourceLocation, (string Why, bool Caught)?> visited = [];
    private readonly HashSet<Module> stopped = new(ReferenceEqualityComparer.Instance);

    /// <summary>Notes a procedure walked, or a trigger a walked statement may fire, whose body is then read.</summary>
    /// <param name="module">The procedure or trigger.</param>
    public void Read(Module module)
    {
        if (module is Procedure { Redefinition: null, Body: SqlBody { Statements: var walked } })
            bodies[module] = walked;
        else if (module is Trigger { Body: SqlBody { Statements: var fired } })
            bodies[module] = fired;
    }

    /// <summary>
    /// Notes a visit of the walk to a statement: whether it fails there. A loop, or another caller, may visit it again from another state, in which it runs, so
    /// it is said to fail only where every visit found so.
    /// </summary>
    /// <param name="at">Where it is.</param>
    /// <param name="why">What it does, and the error, as a clause after <c>it</c>; null where it may run.</param>
    /// <param name="caught">Whether a <c>CATCH</c> of its own module's takes the error, so that the call may go on.</param>
    public void Visited(SourceLocation at, string? why, bool caught)
    {
        if (why is null)
            visited[at] = null;
        else
            visited.TryAdd(at, (why, caught));
    }

    /// <summary>Notes a module whose walk stopped before it had followed every path, so that a statement of it may be reached from a state no visit saw.</summary>
    /// <param name="module">The procedure.</param>
    public void Stopped(Module module) => stopped.Add(module);

    /// <summary>The warning for each statement, one each, in the order of the files and the positions in them.</summary>
    /// <param name="notCreated">The names of the modules another warning says are refused at CREATE.</param>
    public IEnumerable<Diagnostic> Warnings(IReadOnlySet<string> notCreated)
    {
        ArgumentNullException.ThrowIfNull(notCreated);
        return bodies
            .Where(b => !notCreated.Contains(b.Key.Name.ToString()) && ModuleRefusals.Of(summaries, b.Key) is not { Sure: true })
            .SelectMany(b => Of(b.Key, b.Value))
            .OrderBy(w => w.At.File, StringComparer.Ordinal).ThenBy(w => w.At.Line).ThenBy(w => w.At.Column)
            .Select(w => InferenceCodes.FailingStatement.At(w.At, w.Message));
    }

    private IEnumerable<(SourceLocation At, string Message)> Of(Module module, StatementList body)
    {
        var finder = new Statements();
        body.Accept(finder);
        var walker = new Walker(model, module.Span, SchemaSearch.Within(module), summaries);
        foreach (var statement in finder.Found)
        {
            var at = module.Span.At(statement);
            if (AsItIsCompiled(statement) is { } compiled)
                yield return (at, Message(module, compiled, everyCall: statement is CreateTableStatement || NamesOnlyWhatIsThere(statement, module)));
            else if ((walker.NamesTwice(statement) ?? BelowItsLevel(statement)) is { } found)
                yield return (at, Message(module, found, everyCall: false));
            else if (!stopped.Contains(module) && visited.GetValueOrDefault(at) is { } noted)
                yield return (at, noted.Caught ? $"This statement of {module.Name} fails whenever it runs: it {noted.Why}." : Message(module, noted.Why, everyCall: false));
        }
    }

    private static string Message(Module module, string why, bool everyCall)
    {
        var (each, every) = module is Trigger ? ($"Each write that fires {module.Name}", $"Every write that fires {module.Name}") : ($"Each call of {module.Name}", $"Every call of {module.Name}");
        return everyCall ? $"{every} fails, whether or not it reaches this statement: it {why}." : $"{each}{(module is Trigger ? " and" : " that")} reaches this statement fails: it {why}.";
    }

    /// <summary>An error the server gives, as a message ends with it.</summary>
    /// <param name="number">Its number.</param>
    public static string Error(string number) => $"(error {number}, unless it finds another error first)";

    /// <summary>What a statement does that the server refuses as it compiles it: a table made with a column twice (2705), and variables set by a query with FOR XML or FOR JSON (6819).</summary>
    private string? AsItIsCompiled(TSqlStatement statement) => statement switch
    {
        SelectStatement { Into: null, QueryExpression: QuerySpecification { ForClause: (XmlForClause or JsonForClause) and var clause, SelectElements: [SelectSetVariable, ..] } } =>
            $"sets a variable by a query with {(clause is XmlForClause ? "FOR XML" : "FOR JSON")}, which SQL Server refuses {Error("6819")}",
        _ => MadeTables.WithAColumnTwice(statement, model.Names) is var (table, column) ? $"makes {table} with two columns named {column}, which SQL Server refuses {Error("2705")}" : null,
    };

    /// <summary>What a statement reads that the declared level doesn't have (208): in an <c>IF</c> or a <c>WHILE</c>, its condition.</summary>
    private string? BelowItsLevel(TSqlStatement statement) =>
        statement is not (BeginEndBlockStatement or BeginEndAtomicBlockStatement or TryCatchStatement) && Typer.NotFound(Walker.Own(statement), model) is [var (_, name, needs), ..]
            ? $"reads {name}, which needs compatibility level {needs.Level} and which SQL Server doesn't find at {Typer.LevelSource(model)}, {model.CompatibilityLevel} {Error(needs.Errors)}"
            : null;

    /// <summary>
    /// Whether every table, view and function a statement names, one in a CTE nothing reads included, is one of the project's that the server surely creates before the module,
    /// so that the server compiles the statement before anything runs. Any other name may have it wait: a temporary table, a table variable, a synonym, a sequence, a rowset function.
    /// So does <c>OPTION (RECOMPILE)</c>, whatever the statement names.
    /// </summary>
    private bool NamesOnlyWhatIsThere(TSqlStatement statement, Module module)
    {
        var finder = new Waiting();
        statement.Accept(finder);
        return !finder.Found && StatementNames.InBindingOrder(statement, model, module.Name.Schema)
            .All(n => n is { Kind: WrittenObjectKind.Found, Found: (Table or View or Function) and var found } && summaries.Created.Before(found, module));
    }

    private sealed class Statements : TSqlFragmentVisitor
    {
        public List<TSqlStatement> Found { get; } = [];

        public override void Visit(TSqlStatement node) => Found.Add(node);
    }

    private sealed class Waiting : TSqlFragmentVisitor
    {
        public bool Found { get; private set; }

        public override void Visit(TableReference node) =>
            Found |= node is not (NamedTableReference or SchemaObjectFunctionTableReference or QueryDerivedTable or InlineDerivedTable or JoinTableReference or JoinParenthesisTableReference);

        public override void Visit(NextValueForExpression node) => Found = true;

        public override void Visit(OptimizerHint node) => Found |= node.HintKind == OptimizerHintKind.Recompile; // cspell:disable-line (ScriptDom's name for a hint)
    }
}
