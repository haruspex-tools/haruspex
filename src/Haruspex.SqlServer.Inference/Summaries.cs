using Haruspex.Collections;
using Haruspex.Diagnostics;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Inference;

/// <summary>
/// What every body of a document may ask about the objects it reads or calls, worked out once per document: what each scalar
/// function returns (<see cref="FunctionSummaries"/>), what each view and each call of a table-valued function holds
/// (<see cref="ViewSummaries"/>), what each call of a procedure does (<see cref="ProcedureCalls"/>), and what the triggers a
/// write fires may return (<see cref="FiredTriggers"/>); with the bindings every body shares. The guide's chapter
/// <c>docs/internals/07-summaries-and-recursion.md</c> explains summaries.
/// </summary>
/// <remarks>
/// The one root of them, built by <see cref="IrInference"/>. A function's body may read a view and a view's may call a
/// function, so each summary reads a body through this root, which it is handed with each question rather than holding: no
/// summary knows another, and nothing is wired after it is built.
/// </remarks>
/// <param name="model">The model the document is inferred from.</param>
/// <param name="declarations">The results declared for procedures whose results can't be inferred.</param>
/// <param name="warnings">Where this run of inference adds what could not be checked, once each (<see cref="FiredTriggers"/>); the run returns them.</param>
/// <param name="session">The options the callers' connections are declared to set.</param>
/// <param name="columns">The columns declared to hold JSON of a schema.</param>
/// <param name="endpoints">The external REST endpoints declared to send a response of a schema.</param>
/// <param name="parameters">The procedures' and functions' parameters declared to hold JSON of a schema.</param>
/// <param name="declaredFunctions">The CLR functions' values and table functions' columns declared to return JSON of a schema.</param>
/// <param name="queries">The query files the document types.</param>
/// <param name="assumed">What the config file has haruspex assume.</param>
internal sealed class Summaries(DatabaseModel model, IReadOnlyDictionary<ObjectName, DeclaredResults> declarations, List<Diagnostic> warnings, SessionOptions session, IReadOnlyList<DeclaredColumn> columns, IReadOnlyList<DeclaredEndpoint> endpoints, IReadOnlyList<DeclaredParameter> parameters, IReadOnlyList<DeclaredFunction> declaredFunctions, IReadOnlyList<QueryFile> queries, Assumptions assumed)
{
    /// <summary>What the config file has haruspex assume, for every body alike.</summary>
    public Assumptions Assumed { get; } = assumed;

    /// <summary>Which objects may read a row other than as it is committed now, of which nothing is assumed (<see cref="Assumed"/>).</summary>
    public UncommittedReaders UncommittedReaders { get; } = new(model);

    /// <summary>
    /// The options the callers' connections are declared to set, which every body runs under: a procedure, the procedures it
    /// calls, and the functions, views and triggers they reach all run in the caller's session.
    /// </summary>
    public SessionOptions Session { get; } = session;

    /// <summary>The unknowns assigned to variables of a declared type anywhere in the document, which the IR lists where they reach (<see cref="AssignedUnknowns"/>).</summary>
    public AssignedUnknowns Assigned { get; } = new();

    /// <summary>The columns read in expressions that are only NULL (<c>Typer.NullColumns.cs</c>), by where each is written.</summary>
    public HashSet<ColumnReferenceExpression> NullColumns { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>Whether a relation read so far has such a column, so that it is worth looking for one.</summary>
    public bool HoldsNullColumns { get; set; }

    /// <summary>The columns SQL Server can't find, wherever a walk binds them, which the warning HAR2110 reports (<see cref="NotFoundColumns"/>).</summary>
    public NotFoundColumns NotFound => field ??= new(model, () => procedures.Walking, Created, Bindings, OperandTypes, new WrittenColumns(this, OperandTypes), Refusal);

    /// <summary>The statements that fail whenever they run, which the warning HAR2113 reports.</summary>
    public FailingStatements Failing => field ??= new(this);

    /// <summary>
    /// A module or a DDL trigger that runs as another user than its caller (<see cref="Module.RunsAsAnother"/>), of this database or
    /// another the source holds, by its name and where it is; null when none does. Its body, and whatever it calls, reads with that user's permissions, so the callers'
    /// <c>UNMASK</c> doesn't decide what it reads.
    /// </summary>
    public (string Name, SourceSpan Span)? RunsAsAnother { get; } =
        (from database in model.Databases.Values.Prepend(model)
         from module in database.Procedures.Cast<Module>().Concat(database.Functions).Concat(database.Triggers)
             .Select(m => (m.RunsAsAnother, Name: m.Name.ToString(), m.Span))
             .Concat(database.DdlTriggers.Select(t => (t.RunsAsAnother, t.Name, t.Span)))
         where module.RunsAsAnother
         select ((string, SourceSpan)?)(module.Name, module.Span)).FirstOrDefault();

    /// <summary>
    /// Whether a masked column gives a caller its mask (<see cref="Value.Masked"/>): unless the callers are declared to hold
    /// <c>UNMASK</c> (<see cref="SessionOptions.MasksAreLifted"/>) and no module runs as another user, whose permissions would
    /// decide instead (<see cref="RunsAsAnother"/>). Which module a walk reaches is not followed, so one anywhere keeps every mask,
    /// which only claims less (docs/decisions/0118-a-masked-column-claims-only-its-type-nullability-and-greatest-length.md).
    /// </summary>
    public bool MasksApply => !Session.MasksAreLifted || RunsAsAnother is not null;

    /// <summary>Which expressions may lose the row they are read for.</summary>
    public LostRows LostRows { get; } = new(model);

    private readonly MaskedReaders maskedReaders = new(model);

    /// <summary>A masked column the scalar function <paramref name="function"/> may read (<see cref="MaskedReaders"/>); null when none.</summary>
    public string? ReadsMasked(Function function) => maskedReaders.Of(function);

    /// <summary>A masked column the view <paramref name="view"/> may read (<see cref="MaskedReaders"/>); null when none.</summary>
    public string? ReadsMasked(View view) => maskedReaders.Of(view);

    /// <summary>Whether any value may be masked: masks apply (<see cref="MasksApply"/>), and a table has a masked column.</summary>
    public bool AnyMask => MasksApply && maskedReaders.Any;

    /// <summary>Which functions, views, tables and synonyms may reach a CLR scalar function's call (<see cref="Inference.ClrCallers"/>).</summary>
    public ClrCallers ClrCallers => field ??= new(this, functions);

    /// <summary>The level each query is optimised at, which its hints may set apart from the database's.</summary>
    public QueryLevels Levels { get; } = new(model, queries);

    private readonly FunctionSummaries functions = new(model, default);

    /// <summary>The scalar functions read in any other way than committed, by the way.</summary>
    private readonly Dictionary<RowsRead, FunctionSummaries> otherwiseRead = [];
    private readonly ViewSummaries views = new(model);
    private readonly ProcedureCalls procedures = new(model, declarations);

    /// <summary>Which declarations of the config file each body reads, and which bodies each reaches.</summary>
    public DeclarationReads Reads { get; } = new();

    /// <summary>The columns declared to hold JSON of a schema.</summary>
    public DeclaredColumns DeclaredColumns => field ??= new(model, columns, Reads);

    /// <summary>The responses declared for external REST endpoints.</summary>
    public DeclaredEndpoints DeclaredEndpoints => field ??= new(endpoints, Reads);

    /// <summary>The procedures' and functions' parameters declared to hold JSON of a schema.</summary>
    public DeclaredParameters DeclaredParameters => field ??= new(model, parameters, Reads);

    /// <summary>What each procedure and function reads of its parameters as JSON (0.49), read once, a callee before its callers.</summary>
    public ParameterReads.Contents ParameterContents => field ??= new(model, p => DeclaredParameters.Content(p) is not null);

    /// <summary>The CLR functions' values and table functions' columns declared to return JSON of a schema.</summary>
    public DeclaredFunctions DeclaredFunctions => field ??= new(model, declaredFunctions, Reads);

    /// <summary>What every body of the model binds to, shared by every body read, so each query is bound once.</summary>
    public Bindings Bindings { get; } = new(model);

    /// <summary>What the triggers a write fires may return, shared by every walk so that each gap is warned of once.</summary>
    public FiredTriggers Triggers => field ??= new(model, warnings, this);

    /// <summary>The project the run infers.</summary>
    public DatabaseModel Model => model;

    /// <summary>
    /// Each module's and query file's first refusal, or null, as <see cref="ModuleRefusals"/> found it, so that it is found once
    /// however many readers ask.
    /// </summary>
    public Dictionary<object, FoundRefusal?> Refusals { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>The first error SQL Server surely refuses each query file with, for those it does (<see cref="RefusedFiles"/>).</summary>
    public Dictionary<QueryFile, ModuleRefusal> RefusedFiles { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>The first refusal of each query file walked, sure or not and its own documents among what may be refused (<see cref="ModuleRefusals.WithItsDocuments"/>), for those with one.</summary>
    public Dictionary<QueryFile, FoundRefusal> FirstInFiles { get; } = new(ReferenceEqualityComparer.Instance);

    /// <summary>The first refusal of a module, or of a query file already walked; null where nothing refuses it.</summary>
    private FoundRefusal? Refusal(object text) => text switch
    {
        SchemaObject module => ModuleRefusals.Of(this, module),
        QueryFile file => FirstInFiles.GetValueOrDefault(file),
        _ => null,
    };

    /// <summary>
    /// The scalar function's body the typer is reading as the server inlines it (<c>Typer.InlinedFunctions.cs</c>); null while it reads
    /// none.
    /// </summary>
    public InlinedBody? Inlined { get; set; }

    private readonly FoldingAnswers folding = new();
    private readonly FoldingAnswers foldingAnsiNullsOff = new();

    /// <summary>
    /// What is worked out of the folding of the expressions being read: the inlined body's own while one is read, and otherwise the
    /// document's, apart for bodies created with <c>ANSI_NULLS</c> off, under which a constant decides less.
    /// </summary>
    /// <param name="ansiNullsOff">Whether the body read was created with <c>ANSI_NULLS</c> off.</param>
    public FoldingAnswers Folding(bool ansiNullsOff) => Inlined?.Folding ?? (ansiNullsOff ? foldingAnsiNullsOff : folding);

    /// <summary>Which views and functions SQL Server surely creates, which a refusal of what reads them waits on.</summary>
    public CreatedModules Created => field ??= new(this);

    /// <summary>The types SQL Server gives expressions as it creates a module, where they are known exactly.</summary>
    public OperandTypes OperandTypes => field ??= new(this);

    /// <summary>The collations of expressions when a module is created, beside their types.</summary>
    public OperandCollations OperandCollations => field ??= new(this, OperandTypes);

    /// <summary>The same, for what only asks whether strings have one collation: a column of the database's has it though nothing names it.</summary>
    public OperandCollations AnyCollations => field ??= Model.DefaultCollation is null ? new(this, OperandTypes, takesAnyDatabase: true) : OperandCollations;

    private readonly Dictionary<SourceLocation, Diagnostic> jsonText = [];

    /// <summary>
    /// Each <c>FOR JSON … WITHOUT_ARRAY_WRAPPER</c> clause over a query that may return more than one row, wherever a walk types it, which the
    /// warning HAR2111 reports (<see cref="SeveralObjects"/>).
    /// </summary>
    public HashSet<SourceLocation> Several { get; } = [];

    /// <summary>
    /// Each call of a rowset function in <c>FROM</c> that SQL Server refuses for the types a walk gives it. No warning HAR2111 is given in its statement, unless another walk
    /// gives it types it takes, or doesn't know them (<see cref="TakenCalls"/>).
    /// </summary>
    public HashSet<SourceLocation> RefusedCalls { get; } = [];

    /// <summary>
    /// Each such call that a walk doesn't know SQL Server refuses. A call may be in both: a caller's temporary table has what types that caller gives it, and refuses the
    /// statement for that caller alone.
    /// </summary>
    public HashSet<SourceLocation> TakenCalls { get; } = [];

    /// <summary>The warnings of what inference finds wrong in a body, once each, however often the body is read.</summary>
    public WarningLog Warnings => field ??= new(warnings);

    /// <summary>Warns of something a value or a path of a body may do (a declared column that cuts a value, <see cref="InferenceCodes.NarrowerDeclaredColumn"/>).</summary>
    public void Warn(Diagnostic warning) => Warnings.Give(warning, ofNone: false);

    /// <summary>
    /// Warns of something no value or no path of a body does (a JSON path that never finds anything, <see cref="InferenceCodes.PathFindsNothing"/>), which
    /// only the reading a solver settles at can say.
    /// </summary>
    /// <param name="warning">The warning, as it is where it holds for every call of the body.</param>
    /// <param name="ofACall">The same said of one call at least, where it may rest on what a caller gives.</param>
    public void WarnOfNone(Diagnostic warning, Diagnostic? ofACall = null) => Warnings.Give(new WarningLog.Held(warning, OfNone: true) { OfACall = ofACall });

    /// <summary>What <paramref name="read"/> reads, and what it says beside that, kept from the document until it is given (<see cref="Give"/>).</summary>
    /// <param name="read">The reading.</param>
    /// <param name="settled">What its warnings are kept as; as they are where null.</param>
    public (LocalRelationValues Rows, ReadingRecords Records) Recorded(Func<LocalRelationValues> read, Func<IReadOnlyList<WarningLog.Held>, IReadOnlyList<WarningLog.Held>>? settled = null)
    {
        var (outer, own) = (Assigned.Reading, new ReadingRecords());
        Assigned.Reading = own;
        try
        {
            var (rows, warnings) = Warnings.Holding(read);
            foreach (var warning in settled is null ? warnings : settled(warnings))
                own.Add(warning);
            return (rows, own);
        }
        finally
        {
            Assigned.Reading = outer;
        }
    }

    /// <summary>Gives what a reading said, with the places of one call, to the reading around the call or to the document.</summary>
    public void Give(ReadingRecords records, Places places)
    {
        foreach (var warning in records.Warnings)
            Warnings.Give(warning with { Warning = places.Of(warning.Warning), OfACall = warning.OfACall is { } ofACall ? places.Of(ofACall) : null });
        foreach (var unknown in records.Assigned)
            Assigned.Record(places.Of(unknown));
    }

    /// <summary>Which calls may share a reading of a table-valued function.</summary>
    public SharedReadings Shared { get; } = new(model);

    /// <summary>
    /// For the tests that hold a shared reading to one made for the call alone: given both, and what each said, for every call of a table-valued function. Null otherwise, and then none is read twice.
    /// </summary>
    internal static AsyncLocal<Action<ReadTwice>?> Twice { get; } = new();

    private ViewSummaries Alone => field ??= new(model, shares: false);

    /// <summary>A call read both ways.</summary>
    internal sealed class ReadTwice((LocalRelationValues Rows, ReadingRecords Records) shared, (LocalRelationValues Rows, ReadingRecords Records) alone)
    {
        public (LocalRelationValues Rows, ReadingRecords Records) Shared { get; } = shared;

        public (LocalRelationValues Rows, ReadingRecords Records) Alone { get; } = alone;
    }

    /// <summary>
    /// The places a body reads JSON assembled as text, one note each (<see cref="JsonTextNotes"/>): those the SQL shows by its
    /// construction are found without typing, but text read through a variable, <c>'[' + @ids + ']'</c>, only by it.
    /// </summary>
    public IReadOnlyCollection<Diagnostic> JsonText => jsonText.Values;

    /// <summary>Records a place JSON assembled as text is read, once, however often its body is walked.</summary>
    /// <param name="at">Where the expression that assembles it starts.</param>
    /// <param name="expression">The expression.</param>
    /// <param name="aggregated">Whether its text holds a <c>string_agg</c>.</param>
    public void Assembled(SourceLocation at, ScalarExpression expression, bool aggregated) =>
        jsonText.TryAdd(at, JsonTextNotes.Note(at, expression, aggregated));

    /// <summary>The object each recursive function's node stands for, settled at the fixed point.</summary>
    public IReadOnlyDictionary<ObjectName, ObjectShape> Nodes => functions.Nodes;

    /// <summary>
    /// What a call of the scalar function <paramref name="name"/> returns, or why it is not known; read uncommitted or by
    /// a scan, the keys of what its body reads don't hold, and a recursive one gives its declared type only.
    /// </summary>
    /// <param name="read">How its body reads its tables where it is called.</param>
    /// <param name="reader">The body that calls it, which reaches the function's.</param>
    public FunctionSummaries.OneOf Function(ObjectName name, SourceLocation at, RowsRead read, SourceSpan reader)
    {
        if (model.FindCalled(name) is { } function)
            Reads.Reached(reader, function.Span);
        if (read == default)
            return functions.Find(name, at, this);
        if (!otherwiseRead.TryGetValue(read, out var found))
            otherwiseRead[read] = found = new FunctionSummaries(model, read);
        return found.Find(name, at, this);
    }

    private readonly Dictionary<(ObjectName Name, bool Uncommitted), KeyedBy> lookedUp = [];

    /// <summary>What a scalar function looks a row up with (<see cref="Cardinality"/>), found once per way of reading it; by a column for one that calls itself.</summary>
    /// <param name="find">Finds it, asking for each function that its body calls.</param>
    public KeyedBy LookedUpBy(ObjectName name, bool uncommitted, Func<KeyedBy> find)
    {
        if (lookedUp.TryGetValue((name, uncommitted), out var found))
            return found;
        lookedUp[(name, uncommitted)] = KeyedBy.Column;
        return lookedUp[(name, uncommitted)] = find();
    }

    /// <summary>What a view holds, read once per way of reading it.</summary>
    /// <param name="read">How it is read.</param>
    /// <param name="reader">The body that reads it, which reaches the view's.</param>
    public LocalRelationValues View(View view, RowsRead read, SourceSpan reader)
    {
        Reads.Reached(reader, view.Span);
        return views.Read(view, read, this);
    }

    /// <summary>What a call of a table-valued function holds, with its parameters holding <paramref name="arguments"/>.</summary>
    /// <param name="read">How it is read.</param>
    /// <param name="reader">The body that calls it, which reaches the function's.</param>
    public LocalRelationValues TableFunction(Function function, EquatableMap<LocalName, Value> arguments, RowsRead read, SourceSpan reader)
    {
        Reads.Reached(reader, function.Span);
        if (Twice.Value is not { } compare)
            return views.Function(function, arguments, read, reader, this);
        var shared = Recorded(() => views.Function(function, arguments, read, reader, this));
        compare(new ReadTwice(shared, Recorded(() => Alone.Function(function, arguments, read, reader, this))));
        Give(shared.Records, Places.AsTheyAre());
        return shared.Rows;
    }

    /// <summary>One procedure's results, as the outermost call.</summary>
    public ProcedureAnalysis Analyse(Procedure procedure) => procedures.Analyse(procedure, this);

    /// <summary>What a call of <paramref name="callee"/> from a caller in <paramref name="context"/> does.</summary>
    /// <param name="reader">The body that calls it, which reaches the callee's.</param>
    /// <param name="arguments">The text the caller's own walk was passed, which tells it apart (<see cref="DeclarationReads.Walk"/>).</param>
    public Walked Follow(Procedure callee, CallContext context, SourceLocation at, SourceSpan reader, EquatableMap<LocalName, CallContext.Passed> arguments)
    {
        Reads.Reached(new DeclarationReads.Walk(reader, arguments), new DeclarationReads.Walk(callee.Span, context.Arguments));
        return procedures.Follow(callee, context, at, this);
    }

    /// <summary>Whether a procedure calls a REST endpoint, itself or through others (<see cref="ProcedureCalls.CallsRest"/>).</summary>
    public bool CallsRest(ObjectName name) => procedures.CallsRest(name);

    /// <summary>The procedures with declared results that the bodies read call.</summary>
    public CalledDeclarations CalledDeclarations { get; init; } = new();

    /// <summary>The declaration of a procedure's results, if there is one, with the name it is declared by.</summary>
    public (ObjectName Name, DeclaredResults Results)? Declared(ObjectName name) => procedures.Declared(name);

    /// <summary>The temporary tables a procedure, or any it calls, may change (<see cref="ProcedureCalls.TempWrites(ObjectName)"/>).</summary>
    public IReadOnlySet<LocalName> TempWrites(ObjectName name) => procedures.TempWrites(name);

    /// <summary>The temporary tables a trigger, or any procedure it calls, may change (<see cref="ProcedureCalls.TempWrites(SqlBody, SourceSpan)"/>).</summary>
    public IReadOnlySet<LocalName> TempWrites(FiredTrigger trigger) =>
        trigger.Body is SqlBody body ? procedures.TempWrites(body, trigger.Span) : [];
}
