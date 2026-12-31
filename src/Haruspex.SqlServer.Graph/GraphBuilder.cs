using Haruspex.Diagnostics;
using Haruspex.GraphDocument;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Graph;

/// <summary>
/// Builds <see cref="ObjectGraph"/>. It reads every body first, since what one means may be in another: the temporary tables and cursors a body shares with those it calls,
/// and the objects that only a statement in a body makes.
/// </summary>
/// <param name="model">The project's model.</param>
/// <param name="onServer">The triggers on the server that other databases define, with the database each is in (<see cref="OtherModules.OnServer"/>).</param>
internal sealed class GraphBuilder(DatabaseModel model, IReadOnlyList<(string? Database, DdlTrigger Trigger)> onServer)
{
    private readonly KeptSource kept = model.Kept ?? throw new ArgumentException("The model was read without its statements.", nameof(model));
    private bool? runsStrings;
    private readonly ModelNames names = new(model);
    private readonly NodeList nodes = new();
    private readonly EdgeList edges = new();
    private readonly List<ReadBody> bodies = [];
    private readonly List<(ReadBody Body, StatementList Statements, SourceSpan Span)> texts = [];
    private UnwrittenEdges? unwritten;

    // What bodies make and share by name, and which bodies do.
    private readonly List<(MeaningKind Kind, string Name, string By)> shared = [];

    // What only a statement in a body makes. Its schema is null where the statement gives none, since the caller's isn't known.
    private readonly List<(WantedSet Set, string? Schema, string Name, string Id)> made = [];

    /// <summary>What the bodies name in other databases, once they are read.</summary>
    public List<AwayUse> Away { get; } = [];

    /// <summary>The triggers of <c>onServer</c> that the bodies' statements fire, once they are read.</summary>
    public List<FiredElsewhere> Fired { get; } = [];

    /// <summary>The DDL events that the bodies' statements raise in other databases, once they are read.</summary>
    public List<RaisedElsewhere> Raised { get; } = [];

    /// <summary>The graph, with what the code of the other databases that the project holds does here.</summary>
    public DependencyGraph Build()
    {
        Connect();
        var others = new OtherModules(model);
        foreach (var (body, raised, at) in Raised)
        {
            if (raised.On.Database is { } on && model.Databases.GetValueOrDefault(on) is { Kept: not null } held)
                Fired.AddRange(held.DdlTriggers.Where(raised.Fires).Select(t => new FiredElsewhere(body, on, t, at)));
        }

        foreach (var (body, database, trigger, at) in Fired.Distinct())
        {
            if (database is null)
                continue;
            var id = trigger.OnServer ? NodeIds.Of(WantedSet.ServerTriggers, trigger.Name) : NodeIds.Of(WantedSet.DatabaseTriggers, NodeIds.Written(new NameParts(null, database, null, trigger.Name)));
            nodes.Name(new GraphNode(id, trigger.Name) { Kind = "ddl-trigger", Database = database });
            edges.Add(body.Id, GraphEdgeKind.Fires, id, at, new GraphSite(NodeList.Place(at), false) { In = "ddl-trigger" });
            edges.Unresolved(body.Id, at, at, UnresolvedReasons.OtherDatabase, GraphScope.Outside, []);
            var followed = others.From(database, trigger);
            Back(body, new WrittenName(new NameParts(null, database, null, trigger.Name), NameUse.Executes, WriteOperations.None, new NameMeaning(MeaningKind.Elsewhere), at, at), id, followed);
            if (!followed.IsRead)
                edges.Unresolved(body.Id, at, at, UnresolvedReasons.RunsElsewhere, GraphScope.Any, []);
        }

        // What comes back may name a synonym here for another object there, so the list grows as it is read.
        var seen = new HashSet<(string Body, SourceLocation At, string Name, NameUse Use, WriteOperations Operations, string Through)>();
        for (var i = 0; i < Away.Count; i++)
        {
            var (body, name, through) = Away[i];
            if (!seen.Add((body.Id, name.At, Written(name.Parts), name.Use, name.Operations, through)))
                continue;
            var followed = others.From(name);
            Back(body, name, through, followed);
            if (name.Use == NameUse.Executes && !followed.IsRead)
                edges.Unresolved(body.Id, name.At, name.Statement, UnresolvedReasons.RunsElsewhere, GraphScope.Any, []);
        }

        return Document();
    }

    /// <summary>The graph by itself, for a reader that follows <see cref="Away"/> and <see cref="Fired"/>, which no entry of it says.</summary>
    public DependencyGraph Read()
    {
        Connect();
        return Document();
    }

    private DependencyGraph Document() => new(ObjectGraph.Engine, [.. nodes.All], edges.Edges(nodes), edges.Entries(nodes), [.. Unread()])
    {
        NameCollation = model.CatalogCollation ?? model.DefaultCollation,
    };

    private void Connect()
    {
        Objects();
        List<ReadDeclaration> declared = [.. Declared()];
        foreach (var trigger in model.Triggers.Concat(model.TriggersThroughVariable))
            Parent(trigger);
        foreach (var body in bodies)
        {
            foreach (var name in body.Names.Names)
                Named(body, name);
        }

        unwritten = new UnwrittenEdges(model, names, edges, bodies.ToLookup(b => b.Id, StringComparer.Ordinal));
        unwritten.Declared(declared);
        foreach (var trigger in model.Triggers.Concat(model.TriggersThroughVariable))
            unwritten.Trigger(trigger, !model.TriggersThroughVariable.Contains(trigger));
        foreach (var (body, statements, span) in texts)
        {
            unwritten.DdlTriggers(body, statements, span, Raised);
            Fired.AddRange(UnwrittenEdges.Fired(body, statements, span, onServer));
        }

        foreach (var body in bodies)
        {
            foreach (var name in body.Names.Names)
                Use(body, name);
            foreach (var use in body.Names.Unfollowed.Where(u => u.Reason != UnfollowedReason.RunsElsewhere || !body.Names.Names.Any(n => IsAwayCall(n) && n.At == u.At && n.Text == u.What)))
                edges.Unresolved(body.Id, use.At, use.Statement, Reason(use.Reason), use.Reason == UnfollowedReason.ReadsElsewhere ? GraphScope.Outside : GraphScope.Any, []);
        }
    }

    // Whether anything that it runs can't be read is asked of the database it is in (Build).
    private static bool IsAwayCall(WrittenName name) => name is { Use: NameUse.Executes, Meaning.Kind: MeaningKind.Elsewhere };

    /// <summary>What the code of another database does here, by a name that a body gives it.</summary>
    private void Back(ReadBody body, WrittenName by, string through, OtherModules.Followed followed)
    {
        foreach (var trigger in followed.Triggers)
        {
            edges.Add(body.Id, GraphEdgeKind.Fires, NodeIds.Of(WantedSet.ServerTriggers, trigger.Name), by.Statement, new GraphSite(NodeList.Place(by.At), false) { In = "ddl-trigger", Through = through });
        }

        foreach (var trigger in followed.Raised.Where(r => !names.FromElsewhere(r.On).IsSure).SelectMany(r => model.DdlTriggers.Where(r.Fires)).Distinct())
            edges.Add(body.Id, GraphEdgeKind.Fires, NodeIds.Of(WantedSet.DatabaseTriggers, trigger.Name), by.Statement, new GraphSite(NodeList.Place(by.At), false) { In = "ddl-trigger", Through = through });

        foreach (var found in followed.Names)
        {
            var name = found with { At = by.At, Statement = by.Statement, Meaning = names.FromElsewhere(found.Parts) };
            foreach (var one in name.Meaning.Objects)
            {
                edges.Add(body, name, NodeIds.Of(one), isSure: false, through: through, isWritten: true);
                if (name.IsOverTime)
                    unwritten?.OverTime(body, name, one, isSure: false);
                Reached(body, name, one, isSure: false, [NodeIds.Of(one)]);
            }

            foreach (var one in made.Where(m => name.Meaning.Wanted.Any(w => MayBe(m, w))).Select(m => m.Id).Distinct(StringComparer.Ordinal))
                edges.Add(body, name, one, isSure: false, through: through, isWritten: true);
            if (name.Meaning.Wanted.Count > 0 || name.Meaning.MayBeAny)
                edges.Unresolved(body.Id, name.At, name.Statement, Reason(name.Meaning.Kind), Scope(name), name.Meaning.Wanted.Select(w => new GraphName(NodeIds.Prefix(w.Set), w.Schema, w.Name)));
        }
    }

    // ---- The objects, and the bodies of those that have one ----

    private void Objects()
    {
        foreach (var table in model.Tables)
        {
            Define(table, "table");
            if (table.IsPackaged)
                Columns(NodeIds.Of(table), table, stands: true);
        }

        foreach (var view in model.Views)
        {
            Define(view, "view");
            Changed(view, view.Redefinition);
            ReadOne(view, NodeIds.Of(view), view.Redefinition is null);
        }

        foreach (var function in model.Functions)
        {
            Define(function, "function");
            Changed(function, function.Redefinition);
            ReadOne(function, NodeIds.Of(function), function.Redefinition is null);
        }

        foreach (var procedure in model.Procedures)
        {
            Define(procedure, "procedure");
            Changed(procedure, procedure.Redefinition);
            ReadOne(procedure, NodeIds.Of(procedure), procedure.Redefinition is null);
            if (procedure.Numbered)
                Entry(NodeIds.Of(procedure), procedure.Span, UnresolvedReasons.ProcedureNumber);
        }

        OtherDefinitions();
        foreach (var other in kept.Others)
            Define(other, Kind(other.Kind));

        // One whose name or table a variable gives is there once for each table it may be on.
        List<Trigger> triggers = [.. model.Triggers, .. model.TriggersThroughVariable.DistinctBy(t => (t.Name, t.Span))];
        var isOnce = triggers.GroupBy(NodeIds.Of, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count() == 1, StringComparer.Ordinal);
        foreach (var trigger in triggers)
        {
            Define(trigger, "trigger");
            Body(NodeIds.Of(trigger), trigger.Span, trigger.Body, SchemaSearch.Within(trigger), isOnce[NodeIds.Of(trigger)], inDmlTrigger: true);
        }

        foreach (var synonym in model.Synonyms)
        {
            Define(synonym, "synonym");
            var target = names.Target(synonym);
            bodies.Add(new ReadBody(NodeIds.Of(synonym), true, new WrittenNames([target], [])));

            // Every use of it fails (470).
            if (target.Meaning.Objects.Any(o => o is Synonym))
                edges.Unresolved(NodeIds.Of(synonym), synonym.Span.Start, synonym.Span.Start, UnresolvedReasons.SynonymOfSynonym, GraphScope.Names, []);
        }

        foreach (var sequence in model.Sequences)
        {
            Define(sequence, "sequence");
            if (sequence.Type is { } type)
                Types(NodeIds.Of(sequence), true, [(type, sequence.Span.Start)]);
        }

        foreach (var type in model.UserTypes)
        {
            Define(type, "type");
            if (type is ClrType clr)
                Clr(NodeIds.Of(type), type.Span, clr.Assembly, stands: true);
            if (type is TableType { IsPackaged: true } table)
                Rows(NodeIds.Of(type), table, table.Defaults.Select(d => d.Expression), stands: true);
        }

        foreach (var collection in model.XmlSchemaCollections)
            Define(collection, "xml-schema-collection");
        foreach (var assembly in model.Assemblies)
            nodes.Define(NodeIds.Of(WantedSet.Assemblies, assembly.Name), assembly.Name, "assembly", assembly.Span, kept.IsReferred(assembly.Span));
        foreach (var same in model.DdlTriggers.GroupBy(t => NodeIds.Of(t.OnServer ? WantedSet.ServerTriggers : WantedSet.DatabaseTriggers, t.Name), StringComparer.Ordinal))
        {
            foreach (var trigger in same)
            {
                nodes.Define(same.Key, trigger.Name, "ddl-trigger", trigger.Span, kept.IsReferred(trigger.Span));

                // It is in no schema, so what it names without one is looked for as a caller's is: in every schema.
                Body(same.Key, trigger.Span, trigger.Body, SchemaSearch.Caller, same.Count() == 1, inDmlTrigger: false);
            }
        }
    }

    private void Define(SchemaObject named, string kind) =>
        nodes.Define(NodeIds.Of(named), named.Name.ToString(), kind, named.Span, kept.IsReferred(named.Span), named is Module { IsSchemaBound: true });

    /// <summary>
    /// The definitions of a module that the model doesn't hold, where a script has more than one or only a deployment script has it. Which stands isn't known, so what each does is
    /// possible.
    /// </summary>
    private void OtherDefinitions()
    {
        HashSet<SourceSpan> held = [.. model.Views.Select(v => v.Span), .. model.Functions.Select(f => f.Span), .. model.Procedures.Select(p => p.Span)];
        HashSet<string> defined = [.. model.Views.Concat<SchemaObject>(model.Functions).Concat(model.Procedures).Select(NodeIds.Of)];
        foreach (var other in kept.Definitions.Where(d => !held.Contains(d.Span)))
        {
            var id = NodeIds.Of(other);
            Define(other, Kind(other));
            if (!defined.Contains(id))
                made.Add((WantedSet.Objects, other.Name.Schema, other.Name.Name, id));
            ReadOne(other, id, stands: false);
        }
    }

    private static string Kind(Module module) => module switch
    {
        View => "view",
        Function => "function",
        _ => "procedure",
    };

    /// <summary>One definition of a view, a function or a procedure.</summary>
    private void ReadOne(Module module, string id, bool stands)
    {
        Header(module, id, stands);
        switch (module)
        {
            case View { Query: { } query }:
                Query(query);
                break;
            case View { IsEncrypted: var isEncrypted }:
                Entry(id, module.Span, isEncrypted ? UnresolvedReasons.Encrypted : UnresolvedReasons.NoBody);
                break;
            case InlineFunction { Query: var query }:
                Query(query);
                break;
            case TableFunction { Body: var body }:
                Body(id, module.Span, body, SchemaSearch.Within(module), stands, inDmlTrigger: false);
                break;
            case ScalarFunction { Body: var body }:
                Body(id, module.Span, body, SchemaSearch.Within(module), stands, inDmlTrigger: false);
                break;
            case Procedure { Body: var body }:
                Body(id, module.Span, body, SchemaSearch.Within(module), stands, inDmlTrigger: false);
                break;
            case Trigger { Body: var body }:
                Body(id, module.Span, body, SchemaSearch.Within(module), stands, inDmlTrigger: true);
                break;
        }

        void Query(SelectStatement query) => bodies.Add(new ReadBody(id, stands, names.In(query, new NamePlace(module.Span, SchemaSearch.Within(module)))));
    }

    private void Body(string id, SourceSpan span, ModuleBody body, SchemaSearch search, bool stands, bool inDmlTrigger)
    {
        switch (body)
        {
            case SqlBody { Statements: var statements }:
                var read = new ReadBody(id, stands, names.In(statements, new NamePlace(span, search, inDmlTrigger)));
                bodies.Add(read);
                texts.Add((read, statements, span));
                break;
            case EncryptedBody:
                Entry(id, span, UnresolvedReasons.Encrypted);
                break;
            case ClrBody { Assembly: var assembly }:
                Clr(id, span, assembly, stands);
                break;
            default:
                Entry(id, span, UnresolvedReasons.NoBody);
                break;
        }
    }

    /// <summary>That a module's or a type's code is in an assembly, which the source may not name.</summary>
    private void Clr(string id, SourceSpan span, string? assembly, bool stands)
    {
        Entry(id, span, UnresolvedReasons.ClrBody);
        if (assembly is null)
            return;
        var written = new NameParts(null, null, null, assembly);
        bodies.Add(new ReadBody(id, stands, new WrittenNames([new WrittenName(written, NameUse.References, WriteOperations.None, names.Assembly(assembly), span.Start, span.Start)], [])));
    }

    /// <summary>The types of a module's parameters and of what it returns.</summary>
    private void Header(Module module, string id, bool stands)
    {
        IEnumerable<Parameter> parameters = module switch { Procedure procedure => procedure.Parameters, Function function => function.Parameters, _ => [] };
        Types(id, stands, parameters.Select(p => (p.Type, p.At)));
        if (module is ScalarFunction { Returns: { } returned })
            Types(id, stands, [(returned, module.Span.Start)]);
        else if (module is TableFunction { Returns: var table })
            Rows(id, table, table.Columns.Select(c => c.Default).OfType<ScalarExpression>(), stands);
    }

    private void Types(string id, bool stands, IEnumerable<(SqlType? Type, SourceLocation At)> types)
    {
        List<WrittenName> found = [.. types.SelectMany(t => t.Type is { } type ? names.Of(type, t.At) : [])];
        if (found.Count > 0)
            bodies.Add(new ReadBody(id, stands, new WrittenNames([.. found], [])));
    }

    private void Columns(string id, ITable table, bool stands) => Types(id, stands, table.Columns.Select(c => (c.Type, c.At)));

    /// <summary>What the definition of a table that isn't an object names: its columns' types, and what its checks, defaults and computed columns call.</summary>
    private void Rows(string id, ITable table, IEnumerable<ScalarExpression> defaults, bool stands)
    {
        Columns(id, table, stands);
        var place = new NamePlace(table.Span, SchemaSearch.Caller);
        foreach (var expression in table.Checks.Select(c => (TSqlFragment)c.Expression).Concat(defaults).Concat(table.Columns.Select(c => c.ComputedExpression).OfType<ScalarExpression>()))
            bodies.Add(new ReadBody(id, stands, names.In(expression, place)));
    }

    /// <summary>
    /// What each statement of a script or a body says of an object. One that nothing else defines is made by a statement that may not run, and is there as what a body makes is.
    /// </summary>
    private IEnumerable<ReadDeclaration> Declared()
    {
        var (found, reduced) = Declarations.In(kept, texts.Select(t => (t.Statements, t.Span)), names);
        foreach (var table in model.Tables)
        {
            if (model.FindTableRedefinition(table.Name) is { } why && !(IsOfTable(why) && found.Any(d => !d.InBody && d.Name.Equals(table.Name) && d.From.Span.At(d.Statement.StartLine, d.Statement.StartColumn) == why.At)))
                Entry(NodeIds.Of(table), table.Span, UnresolvedReasons.DefinedTwice);
        }

        // One object that nothing defines may be spelt in several ways, and its id is the first of them in ordinal order.
        var spelt = found.GroupBy(d => (d.IsType, d.Name)).ToDictionary(g => g.Key, g => g.Select(d => d.Name.ToString()).Order(StringComparer.Ordinal).First());
        foreach (var what in found)
        {
            var meaning = what.IsType ? names.TypeNamed(what.Owner) : names.ObjectNamed(what.Owner);

            // An object of a database that the project has beside its own.
            if (meaning is { Kind: MeaningKind.Elsewhere, IsSure: true })
                continue;
            var written = names.In(what.Statement, new NamePlace(what.From.Span, SchemaSearch.Caller));
            List<(string Id, ObjectName Name)> about = [.. meaning.Objects.Select(o => (NodeIds.Of(o), o.Name))];
            if (about.Count == 0 && what.InBody)
                about.AddRange(made.Where(m => meaning.Wanted.Any(w => MayBe(m, w))).Select(m => m.Id).Distinct(StringComparer.Ordinal).Select(id => (id, what.Name)));
            if (about.Count == 0)
                about.Add((Made(what, spelt[(what.IsType, what.Name)]), what.Name));
            foreach (var (id, name) in about)
            {
                var stands = what.Runs && (meaning.IsSure || meaning.Objects.Count == 0) && what.Owner.Database is null
                    && (what.IsType || (!reduced.Contains(name) && model.FindTableRedefinition(name) is null));

                // The object it makes or changes is its own, and a queue's procedure is run by the queue.
                bodies.Add(new ReadBody(id, stands, new WrittenNames([.. written.Names.Where(n => n.Use != NameUse.Writes)], [.. written.Unfollowed.Where(u => u.Reason != UnfollowedReason.ServiceBroker)])));
                yield return new ReadDeclaration(what, id, name, stands);
            }
        }
    }

    /// <summary>The id of an object that no definition of the model's gives: one that a statement makes where it may not run, or only changes.</summary>
    private string Made(Declaration what, string name)
    {
        var set = what.IsType ? WantedSet.Types : WantedSet.Objects;

        // The body's own name of it makes it a statement's (Named), where the statement makes it.
        if (what.InBody)
        {
            var spelt = NodeIds.Of(set, NodeIds.Written(what.Owner));
            nodes.Name(new GraphNode(spelt, NodeIds.Written(what.Owner)) { Kind = what.Kind, Origin = "statement" });
            return spelt;
        }

        var id = NodeIds.Of(set, name);
        if (what.Kind is { } kind)
            nodes.Define(id, name, kind, what.From.Span, kept.IsReferred(what.From.Span));
        else
            nodes.Name(new GraphNode(id, name) { Origin = "statement" });
        made.Add((set, what.Name.Schema, what.Name.Name, id));
        return id;
    }

    private static bool IsOfTable(Redefinition why) => why.Statement is RedefiningStatement.AlterTable or RedefiningStatement.CreateTable;

    /// <summary>
    /// That another definition or a change of a module may stand. It may do anything, unless what is recorded is a definition or a drop that a script's own statement makes: every
    /// definition is read (<see cref="OtherDefinitions"/>), and what a drop leaves is one of them or nothing.
    /// </summary>
    private void Changed(Module module, Redefinition? redefinition)
    {
        if (redefinition is not null && !IsRead(module, redefinition))
            Entry(NodeIds.Of(module), module.Span, UnresolvedReasons.DefinedTwice);
    }

    private bool IsRead(Module module, Redefinition why) =>
        (IsDefinition(why) ? kept.Definitions.Any(d => d.Span.Start == why.At && d.Name.Equals(module.Name)) : IsDrop(why) && kept.Statements.Any(s => s.Span.Start == why.At))
        && model.Replaced(NameSet.Objects, module.Name) is null
        && !RunsStrings;

    private static bool IsDrop(Redefinition why) => why.Statement is RedefiningStatement.DropProcedure or RedefiningStatement.DropFunction or RedefiningStatement.DropView;

    private static bool IsDefinition(Redefinition why) =>
        why.Statement is RedefiningStatement.CreateProcedure or RedefiningStatement.CreateOrAlterProcedure or RedefiningStatement.AlterProcedure
            or RedefiningStatement.CreateFunction or RedefiningStatement.CreateOrAlterFunction or RedefiningStatement.AlterFunction
            or RedefiningStatement.CreateView or RedefiningStatement.CreateOrAlterView or RedefiningStatement.AlterView;

    // Only the first change of a module is recorded, and what a string holds isn't always known, so any that is run may define one again.
    private bool RunsStrings => runsStrings ??= kept.Statements.Select(s => (s.Span, s.Statements))
        .Concat(kept.Definitions.OfType<Procedure>().Select(p => (p.Span, p.Body)).Concat(model.Triggers.Concat(model.TriggersThroughVariable).Select(t => (t.Span, t.Body)))
            .Concat(model.DdlTriggers.Select(t => (t.Span, t.Body))).Where(m => m.Body is SqlBody).Select(m => (m.Span, ((SqlBody)m.Body).Statements)))
        .Select(text => names.In(text.Statements, new NamePlace(text.Span, SchemaSearch.Caller)))
        .Any(written => written.Unfollowed.Any(u => RunsString(u.Reason, u.What))
            || written.Names.Where(n => n.Use == NameUse.Executes).SelectMany(n => n.Meaning.Objects.OfType<Synonym>()).Select(names.Target)
                .Any(target => names.SystemProcedure(target) is { } reason && RunsString(reason, target.Parts.Name)));

    // Many of the server's own procedures run a string, sp_prepexec among them (observed), and no list has them all: so any but these may.
    private bool RunsString(UnfollowedReason reason, string name) =>
        reason is UnfollowedReason.DynamicSql or UnfollowedReason.ProcedureVariable
        || (reason == UnfollowedReason.SystemProcedure && SystemProcedures.Find(name, model.Names, inSys: false) is null && !RunNothing.Any(n => NameComparison.Folds(n, name)));

    private static readonly string[] RunNothing = ["sp_addextendedproperty", "sp_updateextendedproperty", "sp_dropextendedproperty"];

    /// <summary>That an object may do anything, for a reason that is of the whole of it.</summary>
    private void Entry(string id, SourceSpan span, string reason) => edges.Unresolved(id, span.Start, span.Start, reason, GraphScope.Any, []);

    /// <summary>The table or view a trigger is on, which its definition names.</summary>
    private void Parent(Trigger trigger)
    {
        var on = new WrittenName(new NameParts(null, null, trigger.Parent.Schema, trigger.Parent.Name), NameUse.References, WriteOperations.None, names.Named(trigger.Parent), trigger.Span.Start, trigger.Span.Start);
        bodies.Add(new ReadBody(NodeIds.Of(trigger), !model.TriggersThroughVariable.Contains(trigger), new WrittenNames([on], [])));
    }

    // ---- What the names of every body say before any is followed ----

    private void Named(ReadBody body, WrittenName name)
    {
        name = OfServer(name);
        var (meaning, parts) = (name.Meaning, name.Parts);
        switch (meaning.Kind)
        {
            case MeaningKind.TemporaryTable or MeaningKind.TemporaryProcedure when name.Makes:
            case MeaningKind.Cursor when name.Makes && meaning.Cursor != CursorScope.Local:
                shared.Add((meaning.Kind, parts.Name, body.Id));
                break;
            case MeaningKind.System:
                nodes.Name(new GraphNode(Written(parts), NodeIds.Written(parts)) { Origin = "system" });
                break;
            case MeaningKind.Elsewhere:
                nodes.Name(new GraphNode(Written(parts), NodeIds.Written(parts)) { Kind = KindElsewhere(parts), Database = parts.Database, Server = parts.Server });
                break;
            case MeaningKind.Missing or MeaningKind.KindNotHeld when name.Made is { } kind && meaning.Wanted is [{ Set: var set, Name: not null }, ..]:
                var id = NodeIds.Of(set, IsOnePart(set) ? parts.Name : NodeIds.Written(parts));
                made.Add((set, parts.Schema, parts.Name, id));
                nodes.Name(new GraphNode(id, IsOnePart(set) ? parts.Name : NodeIds.Written(parts)) { Kind = Kind(kind), Origin = "statement" });
                break;
        }
    }

    private static string Written(NameParts parts) => NodeIds.Of(WantedSet.Objects, NodeIds.Written(parts));

    /// <summary>
    /// A name under <c>sys</c> where it surely is one of the server's compatibility views, which SQL Server lists there too: as written, <c>dbo.sysobjects</c> would be the node of a
    /// project's table of that name. A <c>TRUNCATE</c> and what changes a definition mean the project's own.
    /// </summary>
    private WrittenName OfServer(WrittenName name) =>
        name.Meaning.Kind is MeaningKind.System or MeaningKind.Elsewhere && (name.Use != NameUse.Writes || (name.Operations & (WriteOperations.Insert | WriteOperations.Update | WriteOperations.Delete)) != 0)
            && name.Parts.Server is null && model.ServerNames.Taking(name.Parts.Schema, name.Parts.Name) is { IsSure: true, Kind: ServerNameKind.View }
            ? name with { Parts = name.Parts with { Schema = "sys" } }
            : name;

    private static bool IsOnePart(WantedSet set) => set is WantedSet.Assemblies or WantedSet.DatabaseTriggers or WantedSet.ServerTriggers;

    /// <summary>The kind of an object of another database, where the project has the database.</summary>
    private string? KindElsewhere(NameParts parts)
    {
        if (parts is not { Server: null, Database: { } database, Schema: { } schema } || model.Databases.GetValueOrDefault(database) is not { } other)
            return null;
        var name = new ObjectName(schema, parts.Name);
        return other.FindTable(name) is not null ? "table"
            : other.FindProcedure(name) is not null ? "procedure"
            : other.FindReadable(name) switch
            {
                View => "view",
                Function => "function",
                Synonym => "synonym",
                _ => null,
            };
    }

    // ---- What each name gives ----

    private void Use(ReadBody body, WrittenName name)
    {
        name = OfServer(name);
        var meaning = name.Meaning;
        switch (meaning.Kind)
        {
            case MeaningKind.ChangedRows:
                // Rows of the table the trigger is on, which it already names.
                return;
            case MeaningKind.System:
                edges.Add(body, name, Written(name.Parts), isSure: meaning.IsSure);
                return;
            case MeaningKind.TemporaryTable or MeaningKind.TemporaryProcedure or MeaningKind.Cursor:
                if (!name.Makes && !meaning.IsOwn)
                    Shared(body, name);
                return;
            case MeaningKind.Elsewhere:
                edges.Add(body, name, Written(name.Parts), isSure: meaning.IsSure);
                edges.Unresolved(body.Id, name.At, name.Statement, UnresolvedReasons.OtherDatabase, GraphScope.Outside, []);
                Away.Add(new AwayUse(body, name, Written(name.Parts)));
                break;
        }

        foreach (var one in meaning.Objects)
        {
            edges.Add(body, name, NodeIds.Of(one), meaning.IsSure);
            if (name.IsOverTime)
            {
                unwritten?.OverTime(body, name, one, meaning.IsSure);
                AwayOverTime(body, name, one);
            }

            Reached(body, name, one, meaning.IsSure, [NodeIds.Of(one)]);
        }

        foreach (var one in meaning.OneParts)
            edges.Add(body, name, NodeIds.Of(one.Set, one.Name ?? ""), meaning.IsSure);

        // What a statement makes and nothing defines is its own node, sure where it says the schema.
        if (name.Makes && meaning.Kind is MeaningKind.Missing or MeaningKind.KindNotHeld && made.Exists(m => IsMadeBy(m, name)))
        {
            foreach (var one in made.Where(m => IsMadeBy(m, name)).Select(m => m.Id).Distinct(StringComparer.Ordinal))
                edges.Add(body, name, one, isSure: name.Parts.Schema is not null || IsOnePart(meaning.Wanted[0].Set));
            return;
        }

        foreach (var one in made.Where(m => meaning.Wanted.Any(w => MayBe(m, w))).Select(m => m.Id).Distinct(StringComparer.Ordinal))
            edges.Add(body, name, one, isSure: false);
        if (meaning.Wanted.Count > 0 || meaning.MayBeAny)
            edges.Unresolved(body.Id, name.At, name.Statement, Reason(meaning.Kind), Scope(name), meaning.Wanted.Select(w => new GraphName(NodeIds.Prefix(w.Set), w.Schema, w.Name)));
    }

    /// <summary>
    /// What a statement does to more than the object it names: what a synonym stands for, and the tables that a write to a view or an inline function changes. An <c>INSTEAD OF</c> trigger
    /// runs in place of such a write.
    /// </summary>
    private void Reached(ReadBody body, WrittenName name, SchemaObject one, bool isSure, HashSet<string> followed)
    {
        // Dropping a synonym or a view, or a permission on it, does nothing to what is under it.
        if (unwritten is null || IsStatic(name))
            return;
        var through = NodeIds.Of(one);
        if (one is Synonym synonym)
        {
            var target = names.Target(synonym);
            var systems = name.Use == NameUse.Executes ? names.SystemProcedure(target) : null;
            if (systems is { } reason)
                edges.Unresolved(body.Id, name.At, name.Statement, Reason(reason), GraphScope.Any, []);
            foreach (var under in target.Meaning.Objects.Where(o => o is not Synonym))
                Follow(under, isSure && target.Meaning.IsSure && systems is null);
            Outside(body, name, target, through, isSure);
            return;
        }

        const WriteOperations Rows = WriteOperations.Insert | WriteOperations.Update | WriteOperations.Delete;
        if (name.Use != NameUse.Writes || (name.Operations & Rows) == 0 || one is not (View or InlineFunction))
            return;
        var sources = unwritten.Sources(one);
        var isReplaced = model.TriggersOn(one.Name).Concat(model.TriggersThroughVariable.Where(t => t.Parent.Equals(one.Name)))
            .Any(t => t.InsteadOf && (t.Events & Events(name.Operations)) != 0);
        var isOnly = isSure && sources.Count == 1 && !isReplaced;
        foreach (var (under, isMade) in unwritten.Directly(one))
            Follow(under, isOnly && isMade);

        // What it is made of that the project doesn't define: another database's table, or one that only a statement makes.
        foreach (var source in sources.Where(s => s.Meaning.Kind != MeaningKind.System))
            Outside(body, name, source, through, isSure: false);

        void Follow(SchemaObject under, bool isUnder)
        {
            var id = NodeIds.Of(under);
            edges.Add(body, name, id, isUnder, through: through);
            if (name.IsOverTime)
                unwritten.OverTime(body, name, under, isUnder);
            if (!followed.Contains(id))
                Reached(body, name, under, isUnder, [.. followed, id]);
        }
    }

    /// <summary>What a view reads in another database, when it is read as of an earlier time: a view there may be of a temporal table here.</summary>
    private void AwayOverTime(ReadBody body, WrittenName name, SchemaObject one)
    {
        if (unwritten is null || one is not (View or InlineFunction))
            return;
        foreach (var under in unwritten.Under(one).Select(u => u.Object).Prepend(one))
        {
            foreach (var read in (under is Synonym synonym ? [names.Target(synonym)] : unwritten.Sources(under)).Where(s => s.Meaning.Kind == MeaningKind.Elsewhere))
                Away.Add(new AwayUse(body, name with { Parts = read.Parts, Meaning = read.Meaning }, NodeIds.Of(one)));
        }
    }

    private static DmlEvents Events(WriteOperations operations) =>
        (operations.HasFlag(WriteOperations.Insert) ? DmlEvents.Insert : DmlEvents.None)
        | (operations.HasFlag(WriteOperations.Update) ? DmlEvents.Update : DmlEvents.None)
        | (operations.HasFlag(WriteOperations.Delete) ? DmlEvents.Delete : DmlEvents.None);

    private static bool IsStatic(WrittenName name) =>
        name.Use == NameUse.Writes ? (name.Operations & ~WriteOperations.Define) == 0 : name.Use == NameUse.References;

    /// <summary>What a use of a synonym or a view does where what it stands for, or is made of, isn't an object of the project.</summary>
    private void Outside(ReadBody body, WrittenName name, WrittenName target, string through, bool isSure)
    {
        target = OfServer(target);
        var meaning = target.Meaning;
        if (meaning.Kind is MeaningKind.System or MeaningKind.Elsewhere)
            edges.Add(body, name, Written(target.Parts), isSure && meaning.IsSure, through: through);
        if (meaning.Kind == MeaningKind.Elsewhere)
        {
            edges.Unresolved(body.Id, name.At, name.Statement, UnresolvedReasons.OtherDatabase, GraphScope.Outside, []);
            Away.Add(new AwayUse(body, name with { Parts = target.Parts, Meaning = meaning }, through));
        }

        foreach (var one in made.Where(m => meaning.Wanted.Any(w => MayBe(m, w))).Select(m => m.Id).Distinct(StringComparer.Ordinal))
            edges.Add(body, name, one, isSure: false, through: through);
        if (meaning.Wanted.Count > 0 || meaning.MayBeAny)
            edges.Unresolved(body.Id, name.At, name.Statement, Reason(meaning.Kind), Scope(name with { Meaning = meaning }), meaning.Wanted.Select(w => new GraphName(NodeIds.Prefix(w.Set), w.Schema, w.Name)));
    }

    /// <summary>What a body may share with another: each body that makes one of the name, since the source may not show that it calls this one, and any that isn't here.</summary>
    private void Shared(ReadBody body, WrittenName name)
    {
        var kind = name.Meaning.Kind;
        var (what, reason) = kind switch
        {
            MeaningKind.TemporaryTable => ("temporary-table", UnresolvedReasons.CallerTable),
            MeaningKind.TemporaryProcedure => ("temporary-procedure", UnresolvedReasons.CallerProcedure),
            _ => ("cursor", UnresolvedReasons.CallerCursor),
        };

        // A temporary object's name is compared as the server's own collation says, which the source never gives.
        var use = kind == MeaningKind.TemporaryProcedure && name.Use == NameUse.Executes ? GraphEdgeKind.Executes : GraphEdgeKind.References;
        foreach (var by in shared
            .Where(s => s.Kind == kind && (kind == MeaningKind.Cursor ? model.Names.Compare(s.Name, name.Parts.Name) != NameMatch.Different : NameComparison.Server.May(s.Name, name.Parts.Name)))
            .Select(s => s.By).Distinct(StringComparer.Ordinal))
        {
            edges.Add(body, name, by, isSure: false, use, shared: what);
        }

        edges.Unresolved(body.Id, name.At, name.Statement, reason, GraphScope.Any, []);
    }

    private static bool IsMadeBy((WantedSet Set, string? Schema, string Name, string Id) one, WrittenName name) =>
        one.Set == name.Meaning.Wanted[0].Set && one.Schema == name.Parts.Schema && one.Name == name.Parts.Name;

    private bool MayBe((WantedSet Set, string? Schema, string Name, string Id) one, WantedName wanted) =>
        one.Set == wanted.Set
        && (one.Schema is null || wanted.Schema is null || model.Names.Compare(one.Schema, wanted.Schema) != NameMatch.Different)
        && (wanted.Name is null || model.Names.Compare(one.Name, wanted.Name) != NameMatch.Different);

    /// <summary>
    /// How far a name that may mean something the project doesn't define goes. What is read, written or run may do more, as a view or a table's trigger does, so any object may be
    /// concerned. So may a value of a type, which may be a CLR one. What is only named does nothing.
    /// </summary>
    private static GraphScope Scope(WrittenName name) =>
        name.Meaning.MayBeAny || name.MayBePart || name.MayRun ? GraphScope.Any
        : name.Meaning.Kind is MeaningKind.Elsewhere or MeaningKind.WholeSchema || name.Use == NameUse.References
            || name.Meaning.Wanted.All(w => w.Set is WantedSet.Types or WantedSet.XmlSchemaCollections or WantedSet.Assemblies) ? GraphScope.Names
        : GraphScope.Any;

    private IEnumerable<GraphUnread> Unread() =>
    [
        .. kept.NotRead.Select(n => new GraphUnread("element", GraphScope.Any) { Name = n.Type, At = NodeList.Place(n.At) }),
        .. model.Unread.Select(u => new GraphUnread("package", GraphScope.Any) { Name = u.Name }),
        .. model.UnreadScripts.Select(s => new GraphUnread(s.IsString ? "string" : "script", s.Names is null ? GraphScope.Any : GraphScope.Names)
        {
            At = NodeList.Place(s.At),
            Names = [.. (s.Names ?? []).Select(n => new GraphName(null, null, n))],
        }),
    ];

    private static string Kind(OtherObjectKind kind) => kind switch
    {
        OtherObjectKind.Aggregate => "aggregate",
        OtherObjectKind.Queue => "queue",
        OtherObjectKind.Rule => "rule",
        OtherObjectKind.Default => "default",
        OtherObjectKind.SecurityPolicy => "security-policy",
    };

    private static string? Kind(MadeKind kind) => kind switch
    {
        MadeKind.Table => "table",
        MadeKind.View => "view",
        MadeKind.Procedure => "procedure",
        MadeKind.Function => "function",
        MadeKind.Trigger => "trigger",
        MadeKind.Synonym => "synonym",
        MadeKind.Sequence => "sequence",
        MadeKind.Type => "type",
        MadeKind.XmlSchemaCollection => "xml-schema-collection",
        MadeKind.Assembly => "assembly",
        MadeKind.Aggregate => "aggregate",
        MadeKind.Default => "default",
        MadeKind.Rule => "rule",
        MadeKind.SecurityPolicy => "security-policy",
        MadeKind.Queue => "queue",
        _ => null,
    };

    private static string Reason(MeaningKind kind) => kind switch
    {
        MeaningKind.Missing => UnresolvedReasons.MissingObject,
        MeaningKind.KindNotHeld => UnresolvedReasons.KindNotHeld,
        MeaningKind.WholeSchema => UnresolvedReasons.WholeSchema,
        MeaningKind.Elsewhere => UnresolvedReasons.MaybeThisDatabase,
        _ => UnresolvedReasons.NameMayChange,
    };

    private static string Reason(UnfollowedReason reason) => reason switch
    {
        UnfollowedReason.StatementNotHandled => UnresolvedReasons.StatementNotHandled,
        UnfollowedReason.NameNotHandled => UnresolvedReasons.NameNotHandled,
        UnfollowedReason.DynamicSql => UnresolvedReasons.DynamicSql,
        UnfollowedReason.ProcedureVariable => UnresolvedReasons.ProcedureVariable,
        UnfollowedReason.SystemProcedure => UnresolvedReasons.SystemProcedure,
        UnfollowedReason.ProcedureNumber => UnresolvedReasons.ProcedureNumber,
        UnfollowedReason.FunctionTakesName => UnresolvedReasons.FunctionTakesName,
        UnfollowedReason.TypeMethod => UnresolvedReasons.TypeMethod,
        UnfollowedReason.RunsElsewhere => UnresolvedReasons.RunsElsewhere,
        UnfollowedReason.ReadsElsewhere => UnresolvedReasons.ReadsElsewhere,
        UnfollowedReason.ServiceBroker => UnresolvedReasons.ServiceBroker,
        UnfollowedReason.PartitionFunction => UnresolvedReasons.PartitionFunction,
    };
}
