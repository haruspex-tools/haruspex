using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>
/// Which function a call of <c>STRING_SPLIT</c>, <c>OPENJSON</c>, <c>GENERATE_SERIES</c>, <c>REGEXP_MATCHES</c> or <c>REGEXP_SPLIT_TO_TABLE</c> runs: SQL Server's from the compatibility level that has it
/// (<see cref="RowsetFunctions.LevelOf"/>), and below it whatever object of the project the name finds, as any other name does (observed: OwnRowsetFunctionObservationTests). Why:
/// docs/decisions/0294-a-built-in-rowset-function-s-name-is-the-project-s-below-its-level.md.
/// </summary>
/// <remarks>
/// <para>
/// The parser reads such a call as the built-in's whatever the level. Many rules read the parser's node for an ordinary call, so where the project's object runs, or may, that node takes the built-in's
/// place in the tree, and every rule reads the call as it reads any other. Where which runs isn't known, no rule takes anything from the call (<see cref="AmbiguousCallee"/>).
/// </para>
/// <para>
/// The tree is changed in place, since ScriptDom can't copy one: a copy would have to be parsed again from text, and its places in the source would be lost. The node keeps the one it replaces, so a model
/// with the same trees at another level settles them afresh, and one at the same level changes nothing, so several may be read at once. Two models that share trees and differ in level
/// (<see cref="DatabaseModel.WithSettings"/>, which only a test uses) must be read one after the other.
/// </para>
/// </remarks>
public static class OwnRowsetFunctions
{
    private static readonly Lock Settling = new();

    /// <summary>
    /// Settles each such call in the bodies of <paramref name="model"/> and in <paramref name="queries"/>, and in those of each other database it holds, by that database's own level and objects
    /// (<see cref="LostRows"/> reads them). Whatever reads a model's bodies does this first.
    /// </summary>
    /// <param name="model">The project, whose compatibility level counts for its own bodies and the queries.</param>
    /// <param name="queries">The query files read against it.</param>
    public static void Settle(DatabaseModel model, IEnumerable<QueryFile>? queries = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        lock (Settling)
        {
            foreach (var other in model.Databases.Values)
                Settle(other);

            var objects = Objects(model);
            foreach (var view in model.Views)
                Within(Body(view), view);
            foreach (var function in model.Functions)
                Within(Body(function), function);
            foreach (var procedure in model.Procedures)
                Within(Body(procedure), procedure);
            foreach (var trigger in model.Triggers)
                Within(Body(trigger), trigger);

            // One body for each table the trigger may be on, so in which schema it is isn't known.
            foreach (var trigger in model.TriggersThroughVariable)
                In(Statements(trigger.Body), SchemaSearch.Caller, null);
            foreach (var trigger in model.DdlTriggers)
                In(Statements(trigger.Body), SchemaSearch.Caller, null);
            foreach (var query in queries ?? [])
                In(query.Statements, SchemaSearch.Caller, null);

            // What only a graph of the objects reads. A definition here may be another reading of one of the model's, over the same tree, and gets the same answer.
            foreach (var definition in model.Kept?.Definitions ?? [])
                Within(Body(definition), definition);
            foreach (var statement in model.Kept?.Statements ?? [])
                In(statement.Statements, SchemaSearch.Caller, null);

            void Within(TSqlFragment? body, SchemaObject module) => In(body, SchemaSearch.Within(module), module);

            void In(TSqlFragment? body, SchemaSearch search, SchemaObject? module)
            {
                if (body is not null)
                    Settle(body, model, objects, search, module);
            }
        }
    }

    /// <summary>Settles each such call in SQL that is run from a string, which is in no list of the model's: whoever parses it does this before anything reads it.</summary>
    /// <param name="text">The statements.</param>
    /// <param name="model">The database that they run in.</param>
    internal static void Settle(StatementList text, DatabaseModel model) => Settle(text, model, Objects(model), SchemaSearch.Caller, null);

    /// <summary>Settles each such call in the body of a module that a string defines, as <see cref="Settle(DatabaseModel, IEnumerable{QueryFile}?)"/> does in those of the model.</summary>
    /// <param name="definition">The module.</param>
    /// <param name="model">The project.</param>
    public static void Settle(Module definition, DatabaseModel model)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(model);
        if (Body(definition) is { } body)
            Settle(body, model, Objects(model), SchemaSearch.Within(definition), definition);
    }

    private static List<SchemaObject> Objects(DatabaseModel model) => [.. model.Tables, .. model.Readable, .. model.Procedures];

    private static void Settle(TSqlFragment body, DatabaseModel model, List<SchemaObject> objects, SchemaSearch search, SchemaObject? module)
    {
        var finder = new Finder();
        body.Accept(finder);
        foreach (var place in finder.Found)
        {
            // Putting back what is there would still be a change to a list that another reader may be going through.
            if (Settled(place, model, objects, search, module) is var settled && !ReferenceEquals(settled, place.Call))
                place.Put(settled);
        }
    }

    /// <summary>
    /// The built-in rowset function whose name an ordinary object may have below a level, where <paramref name="source"/> calls one: not <c>OPENJSON</c> with a <c>WITH</c> clause, which a level that
    /// lacks the function refuses as it reads the text (observed: 319 or 102).
    /// </summary>
    /// <param name="source">A table source as the parser reads it.</param>
    internal static BuiltInFunction? Called(TableReference? source) => source switch
    {
        OpenJsonTableReference { SchemaDeclarationItems.Count: 0 } => RowsetFunctions.OpenJson,
        GlobalFunctionTableReference { Name.Value: var name } when BuiltInFunctions.Named(name, FunctionForm.Rowset) is { } function && RowsetFunctions.LevelOf(function) is not null => function,
        _ => null,
    };

    /// <summary>The name <see cref="Called"/> finds, as the call writes it: its case counts where the database's collation says so.</summary>
    /// <param name="source">The call.</param>
    internal static string Written(TableReference source) => source is GlobalFunctionTableReference { Name.Value: var name } ? name : source.ScriptTokenStream[source.FirstTokenIndex].Text;

    /// <summary>What stands at <paramref name="place"/> at the model's level: the built-in, or an ordinary call.</summary>
    private static TableReference Settled(Place place, DatabaseModel model, List<SchemaObject> objects, SchemaSearch search, SchemaObject? module)
    {
        var held = place.Call as SchemaObjectFunctionTableReference;
        var builtIn = (held?.SchemaObject as RowsetName)?.BuiltIn ?? place.Call;
        if (Called(builtIn) is not { } function || RowsetFunctions.LevelOf(function) is not { } needs)
            return place.Call;

        if (model.CompatibilityLevel >= needs)
            return builtIn;
        var written = Written(builtIn);
        var arguments = Arguments(builtIn);
        var found = SchemaNames.Resolve(objects, written, search, model.NameChangesIn(NameSet.Objects), model.Names);
        string? unsettled = null;
        if (found is NoObject)
        {
            if (model.Unread.Count == 0)
                return builtIn;
            unsettled = $"below compatibility level {needs} it is a function of the project's, which defines none of that name.{SchemaGaps.MayBeIn(model)}";
        }
        else if (model.CompatibilityLevel is null)
        {
            if (Why(found) is not { } why)
                return builtIn;
            unsettled = why;
        }

        return held is { SchemaObject: RowsetName name } && name.Unsettled == unsettled ? held : Ordinary(builtIn, written, arguments, unsettled);

        // Why the project's may run, or null where a call that succeeds can only be the built-in's.
        string? Why(SchemaNameResolution resolution)
        {
            IReadOnlyList<SchemaObject> candidates = resolution switch
            {
                OneObject { Named: var one } => [one],
                SeveralObjects several => [.. several.Candidates],
                UnsureObjects unsure => [.. unsure.Candidates],
                _ => [],
            };
            if (resolution is not ChangedName && !candidates.Any(c => MayAnswer(c, arguments.Count, module)))
                return null;
            var its = resolution switch
            {
                ChangedName { Changes: var changes } => $"what the project's objects make of the name, and {Redefinitions.Why(written, changes[0])} From it",
                UnsureObjects unsure => $"the project's, and {unsure.Why(written)} From it",
                _ => $"the project's {string.Join(" or ", candidates.Select(c => $"{SchemaNames.Kind(c)} {Full(c)}"))}, and from it",
            };
            var instead = candidates is [var only] ? $", or write {Full(only)} for the project's" : "";
            return $"below compatibility level {needs} it is {its} SQL Server's own; the project doesn't give the level. Declare it as compatibilityLevel in the config file{instead}.";
        }

        // dbo.openjson(…) is refused from the level that has the function (observed: 102), and dbo.[openjson](…) is not.
        string Full(SchemaObject named) => function == RowsetFunctions.OpenJson ? $"{named.Name.Schema}.[{named.Name.Name}]" : named.Name.ToString();
    }

    /// <summary>
    /// Whether a call with so many arguments may succeed by <paramref name="named"/>. SQL Server refuses the module or fails the call where the name finds a table, a view, a scalar function or a procedure,
    /// a function of another number of parameters, or the inline function the call is itself in, which is known by its place, since the model and what it keeps may each have read it.
    /// </summary>
    private static bool MayAnswer(SchemaObject named, int arguments, SchemaObject? module) => named switch
    {
        // Whatever it stands for, which may be in another database.
        Synonym => true,

        // Which definition holds isn't known.
        Function { Redefinition: not null } => true,
        InlineFunction inline => inline.Parameters.Count == arguments && inline.Span != module?.Span,

        // One whose columns the source leaves out may have its parameters left out too.
        TableFunction table => table.Returns.Columns.Count == 0 || table.Parameters.Count == arguments,
        _ => false,
    };

    /// <summary>The arguments of a call of a built-in, as an ordinary call has them.</summary>
    private static List<ScalarExpression> Arguments(TableReference builtIn) => builtIn switch
    {
        OpenJsonTableReference { RowPattern: { } path } json => [json.Variable, path],
        OpenJsonTableReference json => [json.Variable],
        GlobalFunctionTableReference call => [.. call.Parameters],
        _ => [],
    };

    /// <summary>The ordinary call that <paramref name="builtIn"/>'s text would be were its name no built-in's, in the same place.</summary>
    private static SchemaObjectFunctionTableReference Ordinary(TableReference builtIn, string written, List<ScalarExpression> arguments, string? unsettled)
    {
        var identifier = new Identifier { Value = written };
        var name = new RowsetName(builtIn, unsettled);
        name.Identifiers.Add(identifier);
        var call = new SchemaObjectFunctionTableReference { SchemaObject = name };
        if (builtIn is TableReferenceWithAlias aliased)
        {
            call.Alias = aliased.Alias;
            call.ForPath = aliased.ForPath;
        }

        foreach (var argument in arguments)
            call.Parameters.Add(argument);
        foreach (var part in (TSqlFragment[])[identifier, name])
        {
            part.ScriptTokenStream = builtIn.ScriptTokenStream;
            part.FirstTokenIndex = part.LastTokenIndex = builtIn.FirstTokenIndex;
        }

        call.ScriptTokenStream = builtIn.ScriptTokenStream;
        call.FirstTokenIndex = builtIn.FirstTokenIndex;
        call.LastTokenIndex = builtIn.LastTokenIndex;
        return call;
    }

    private static TSqlFragment? Body(Module module) => module switch
    {
        View { Query: var query } => query,
        InlineFunction { Query: var query } => query,
        TableFunction { Body: var body } => Statements(body),
        ScalarFunction { Body: var body } => Statements(body),
        Procedure { Body: var body } => Statements(body),
        Trigger { Body: var body } => Statements(body),
    };

    private static StatementList? Statements(ModuleBody body) => (body as SqlBody)?.Statements;

    /// <summary>A place in a tree that holds a table source.</summary>
    /// <param name="Call">What it holds.</param>
    /// <param name="Put">Puts another in it.</param>
    private sealed record Place(TableReference Call, Action<TableReference> Put);

    /// <summary>
    /// Every place in a fragment that holds one of the calls, as the parser read it or as it was settled before. A write's direct target isn't one: the server never writes through its own function, and
    /// the parser reads the call there as an ordinary one.
    /// </summary>
    private sealed class Finder : TSqlFragmentVisitor
    {
        public List<Place> Found { get; } = [];

        public override void Visit(FromClause node)
        {
            for (var i = 0; i < node.TableReferences.Count; i++)
            {
                var at = i;
                Add(node.TableReferences[at], r => node.TableReferences[at] = r);
            }
        }

        public override void Visit(JoinTableReference node)
        {
            Add(node.FirstTableReference, r => node.FirstTableReference = r);
            Add(node.SecondTableReference, r => node.SecondTableReference = r);
        }

        public override void Visit(JoinParenthesisTableReference node) => Add(node.Join, r => node.Join = r);

        public override void Visit(OdbcQualifiedJoinTableReference node) => Add(node.TableReference, r => node.TableReference = r);

        public override void Visit(PivotedTableReference node) => Add(node.TableReference, r => node.TableReference = r);

        public override void Visit(UnpivotedTableReference node) => Add(node.TableReference, r => node.TableReference = r);

        public override void Visit(PredictTableReference node) => Add(node.DataSource, r => node.DataSource = (TableReferenceWithAlias)r);

        public override void Visit(MergeSpecification node) => Add(node.TableReference, r => node.TableReference = r);

        private void Add(TableReference? held, Action<TableReference> put)
        {
            if (held is not null && (held is SchemaObjectFunctionTableReference { SchemaObject: RowsetName } || Called(held) is not null))
                Found.Add(new Place(held, put));
        }
    }
}
