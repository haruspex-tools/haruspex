using Haruspex.Diagnostics;
using Haruspex.GraphDocument;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Graph;

/// <summary>
/// The edges that no statement writes and a write or a statement sets off: a table's triggers, the rows that refer to a changed one, a history table, an indexed view, a security policy's
/// function. Each has what sets it off in <see cref="GraphSite.On"/>.
/// </summary>
/// <param name="model">The project's model.</param>
/// <param name="names">What names mean in it.</param>
/// <param name="edges">Where each edge goes.</param>
/// <param name="modules">Each module's bodies, by its id.</param>
/// <param name="ddlTriggers">The triggers on the database and the server.</param>
/// <param name="stands">Whether one of them is surely there: one that a string defines may never be.</param>
/// <param name="notifications">The source's event notifications.</param>
internal sealed class UnwrittenEdges(
    DatabaseModel model, ModelNames names, EdgeList edges, ILookup<string, ReadBody> modules, IReadOnlyList<DdlTrigger> ddlTriggers, Func<DdlTrigger, bool> stands, EventNotifications notifications)
{
    private static readonly GraphOperation[] Every = [GraphOperation.Insert, GraphOperation.Update, GraphOperation.Delete, GraphOperation.Truncate];

    // The history table of each table that has one by a name.
    private readonly List<(string Table, SchemaObject History, bool IsSure)> histories = [];

    /// <summary>Adds what each declaration sets off.</summary>
    /// <param name="declarations">The declarations.</param>
    public void Declared(IReadOnlyList<ReadDeclaration> declarations)
    {
        foreach (var declaration in declarations)
        {
            var parts = new Parts();
            declaration.What.Statement.Accept(parts);
            foreach (var key in parts.Keys)
                Key(declaration, key, key.DeleteAction, key.UpdateAction, "foreign-key", fires: true);
            foreach (var edge in parts.Connections)
            {
                // The edge table's triggers don't run (observed).
                foreach (var pair in edge.FromNodeToNodeList)
                    Key(declaration, pair, edge.DeleteAction, DeleteUpdateAction.NotSpecified, "edge-constraint", fires: false);
            }

            foreach (var option in parts.Versioning)
                History(declaration, option);
            foreach (var predicate in parts.Predicates)
                Predicate(declaration, predicate);
            if (declaration.What.Statement is IndexStatement or CreateColumnStoreIndexStatement && ViewNamed(declaration.Name) is { } view)
                Indexed(declaration, view);
        }
    }

    /// <summary>Adds the edges from a table or view to each trigger on it, one that is disabled included, since any statement may enable it.</summary>
    /// <param name="trigger">The trigger.</param>
    /// <param name="stands">Whether it surely is on that table.</param>
    public void Trigger(Trigger trigger, bool stands)
    {
        GraphOperation[] on =
        [
            .. new[] { (DmlEvents.Insert, GraphOperation.Insert), (DmlEvents.Update, GraphOperation.Update), (DmlEvents.Delete, GraphOperation.Delete) }
                .Where(e => trigger.Events.HasFlag(e.Item1)).Select(e => e.Item2),
        ];
        var parent = names.Named(trigger.Parent);
        foreach (var one in parent.Objects)
        {
            edges.Add(NodeIds.Of(one), GraphEdgeKind.Fires, NodeIds.Of(trigger), trigger.Span.Start, new GraphSite(NodeList.Place(trigger.Span.Start), stands && parent.IsSure)
            {
                In = "trigger",
                On = [.. on],
                InsteadOf = trigger.InsteadOf,
            });
        }
    }

    /// <summary>
    /// Adds the edges from a module to the triggers on the database and the server that its statements fire. One whose event isn't known may fire any of them.
    /// </summary>
    /// <param name="body">The module's body.</param>
    /// <param name="statements">Its statements.</param>
    /// <param name="source">Where the module is.</param>
    /// <param name="raisedElsewhere">Where each event that a statement raises in another database is added.</param>
    public void DdlTriggers(ReadBody body, StatementList statements, SourceSpan source, List<RaisedElsewhere> raisedElsewhere)
    {
        foreach (var statement in Statements.In(statements))
        {
            var raised = DdlStatements.RaisedWithCalls(statement);
            if (raised is { Events: DdlEvents.None })
                continue;
            var at = source.At(statement.StartLine, statement.StartColumn);

            // A trigger on a database runs for an event of an object of that database, whichever one the statement is in (observed).
            List<NameParts> about = [.. (raised?.Objects ?? NamesOf.In(statement)).Select(names.Written).OfType<NameParts>()];
            raisedElsewhere.AddRange(about.Where(o => o is { Server: null, Database: not null }).Select(o => new RaisedElsewhere(body, new RaisedEvent(o, raised?.Events), at)).Distinct());
            var isHere = raised is null || about.Count == 0 || about.Any(o => o.Database is null);
            var mayBeHere = isHere || about.Any(o => !names.ObjectNamed(o).IsSure);
            List<DdlTrigger> fired = [.. ddlTriggers.Where(t => (t.OnServer || mayBeHere) && (raised is null || (t.Events & raised.Value.Events) != 0))];
            foreach (var trigger in fired)
                edges.Add(body.Id, GraphEdgeKind.Fires, Id(trigger), at, new GraphSite(NodeList.Place(at), raised is not null && (trigger.OnServer || isHere) && body.Stands && stands(trigger)) { In = "ddl-trigger" });
            if (raised is null && fired.Count > 0)
                edges.Unresolved(body.Id, at, at, UnresolvedReasons.DdlEvent, GraphScope.Names, fired.Select(t => new GraphName(NodeIds.Prefix(Set(t)), null, t.Name)));
            if (notifications.For(raised?.Events, mayBeHere) is not var (queues, mayBeOthers))
                continue;
            foreach (var queue in queues)
            {
                edges.Add(body.Id, GraphEdgeKind.Writes, queue, at, new GraphSite(NodeList.Place(at), false)
                {
                    In = "event-notification",
                    Operations = [GraphOperation.Insert],
                    Fires = false,
                });
            }

            if (mayBeOthers)
                edges.Unresolved(body.Id, at, at, UnresolvedReasons.ServiceBroker, GraphScope.Any, []);
        }
    }

    /// <summary>The triggers on the server, of those that other databases define, that a module's statements fire.</summary>
    /// <param name="body">The module's body.</param>
    /// <param name="statements">Its statements.</param>
    /// <param name="source">Where the module is.</param>
    /// <param name="onServer">Those triggers, with the database each is in.</param>
    public static IEnumerable<FiredElsewhere> Fired(ReadBody body, StatementList statements, SourceSpan source, IReadOnlyList<(string? Database, DdlTrigger Trigger)> onServer)
    {
        if (onServer.Count == 0)
            return [];
        return
        [
            .. from statement in Statements.In(statements)
               let raised = DdlStatements.RaisedWithCalls(statement)
               from one in onServer
               where raised is null || (one.Trigger.Events & raised.Value.Events) != 0
               select new FiredElsewhere(body, one.Database, one.Trigger, source.At(statement.StartLine, statement.StartColumn)),
        ];
    }

    /// <summary>What a query over a table's history reads beside the table: the history of each temporal table that the name is or is made of.</summary>
    /// <param name="body">The body the query is in.</param>
    /// <param name="name">The name.</param>
    /// <param name="meant">What it means.</param>
    /// <param name="isSure">Whether it surely does.</param>
    public void OverTime(ReadBody body, WrittenName name, SchemaObject meant, bool isSure)
    {
        List<SchemaObject> under = [meant, .. Under(meant).Select(u => u.Object)];
        foreach (var (table, history, isNamed) in histories.Where(h => under.Any(u => NodeIds.Of(u) == h.Table)))
            edges.Add(body, name, NodeIds.Of(history), isSure && isNamed, GraphEdgeKind.Reads, through: table);
    }

    /// <summary>The objects a view, an inline function or a synonym is made of, at any depth, and whether each surely is one.</summary>
    /// <param name="named">The object; one of any other kind is made of nothing.</param>
    public IReadOnlyList<(SchemaObject Object, bool IsSure)> Under(SchemaObject named)
    {
        var found = new Dictionary<string, (SchemaObject Object, bool IsSure)>(StringComparer.Ordinal);
        var left = new Queue<(SchemaObject Object, bool IsSure)>([(named, true)]);
        while (left.TryDequeue(out var next))
        {
            foreach (var (one, isSure) in Directly(next.Object))
            {
                if (found.TryAdd(NodeIds.Of(one), (one, isSure && next.IsSure)))
                    left.Enqueue((one, isSure && next.IsSure));
            }
        }

        return [.. found.Values];
    }

    /// <summary>The names a view or an inline function writes that may be its rows' source: what it reads, and any function it calls that isn't known to be of another kind.</summary>
    /// <param name="named">The view or function.</param>
    public IReadOnlyList<WrittenName> Sources(SchemaObject named) =>
    [
        .. modules[NodeIds.Of(named)].SelectMany(b => b.Names.Names)
            .Where(n => n.Use == NameUse.Reads || (n.Use == NameUse.Executes && n.Meaning.Kind != MeaningKind.System && (n.Meaning.Objects.Count == 0 || n.Meaning.Objects.Any(o => o is InlineFunction)))),
    ];

    /// <summary>What a view, an inline function or a synonym names as its rows' source.</summary>
    /// <param name="named">The object.</param>
    public IReadOnlyList<(SchemaObject Object, bool IsSure)> Directly(SchemaObject named) => named switch
    {
        View or InlineFunction =>
        [
            .. from body in modules[NodeIds.Of(named)]
               from name in body.Names.Names
               where name.Use is NameUse.Reads or NameUse.Executes
               from one in name.Meaning.Objects
               where name.Use == NameUse.Reads || one is InlineFunction
               group name.Meaning.IsSure && body.Stands by one into uses
               select (uses.Key, uses.Any(u => u)),
        ],
        Synonym synonym when names.Target(synonym) is var target => [.. target.Meaning.Objects.Select(o => (o, target.Meaning.IsSure))],
        _ => [],
    };

    // One that only a deployment script has is in no list of the model's.
    private View? ViewNamed(ObjectName name) => model.FindReadable(name) as View ?? model.Kept?.Definitions.OfType<View>().FirstOrDefault(v => v.Name.Equals(name));

    private static WantedSet Set(DdlTrigger trigger) => trigger.OnServer ? WantedSet.ServerTriggers : WantedSet.DatabaseTriggers;

    private static string Id(DdlTrigger trigger) => NodeIds.Of(Set(trigger), trigger.Name);

    /// <summary>
    /// What a change of a row that others refer to does to them: what its action says, or else a look for them, which refuses it (observed: 547, and 4712 for a truncate, even of a table
    /// that nothing refers to a row of).
    /// </summary>
    private void Key(ReadDeclaration declaration, TSqlFragment key, DeleteUpdateAction onDelete, DeleteUpdateAction onUpdate, string what, bool fires)
    {
        foreach (var name in names.In(key, declaration.Place).Names)
        {
            foreach (var parent in name.Meaning.Objects.Select(NodeIds.Of))
            {
                var isSure = name.Meaning.IsSure && declaration.Stands;
                Act(parent, GraphOperation.Delete, onDelete, isSure, name.At);
                Act(parent, GraphOperation.Update, onUpdate, isSure, name.At);
                Act(parent, GraphOperation.Truncate, DeleteUpdateAction.NoAction, isSure, name.At);
            }
        }

        void Act(string parent, GraphOperation on, DeleteUpdateAction action, bool isSure, SourceLocation at)
        {
            GraphOperation? done = action switch
            {
                DeleteUpdateAction.Cascade => on,
                DeleteUpdateAction.SetNull or DeleteUpdateAction.SetDefault => GraphOperation.Update,
                _ => null,
            };
            edges.Add(parent, done is null ? GraphEdgeKind.Reads : GraphEdgeKind.Writes, declaration.Id, at, new GraphSite(NodeList.Place(at), isSure)
            {
                In = what,
                IsDynamic = declaration.What.IsDynamic,
                On = [on],
                Operations = done is { } operation ? [operation] : [],
                Fires = fires || done is null,
            });
        }
    }

    private void History(ReadDeclaration declaration, SystemVersioningTableOption option)
    {
        if (option.OptionState != OptionState.On)
            return;
        var at = declaration.What.From.Span.At(option.StartLine, option.StartColumn);
        if (option.HistoryTable is null)
        {
            edges.Unresolved(declaration.Id, at, at, UnresolvedReasons.HistoryNotNamed, GraphScope.Names, []);
            return;
        }

        foreach (var name in names.In(option, declaration.Place).Names)
        {
            foreach (var history in name.Meaning.Objects)
            {
                var isSure = name.Meaning.IsSure && declaration.Stands;
                histories.Add((declaration.Id, history, isSure));
                edges.Add(declaration.Id, GraphEdgeKind.Writes, NodeIds.Of(history), at, new GraphSite(NodeList.Place(name.At), isSure)
                {
                    In = "history",
                    IsDynamic = declaration.What.IsDynamic,
                    On = [GraphOperation.Update, GraphOperation.Delete],
                    Operations = [GraphOperation.Insert],
                    Fires = false,
                });
            }
        }
    }

    /// <summary>A write to a table under an indexed view changes the view's rows, and its unique index can refuse it (observed: 2601).</summary>
    private void Indexed(ReadDeclaration declaration, View view)
    {
        var at = declaration.What.From.Span.At(declaration.What.Statement.StartLine, declaration.What.Statement.StartColumn);
        foreach (var (table, isSure) in Under(view).Where(u => u.Object is Table))
        {
            edges.Add(NodeIds.Of(table), GraphEdgeKind.Writes, NodeIds.Of(view), at, new GraphSite(NodeList.Place(at), isSure && declaration.Stands)
            {
                In = "indexed-view",
                IsDynamic = declaration.What.IsDynamic,
                On = [.. Every],
                Operations = [GraphOperation.Insert, GraphOperation.Update, GraphOperation.Delete],
                Fires = false,
            });
        }
    }

    /// <summary>Every use of a policy's table runs the policy's function.</summary>
    private void Predicate(ReadDeclaration declaration, SecurityPredicateAction predicate)
    {
        var read = names.In(predicate, declaration.Place).Names;
        foreach (var on in read.Where(n => n.Use == NameUse.References && n.Meaning.Objects.Any(o => o is Table or View)))
        {
            foreach (var function in read.Where(n => n.Use == NameUse.Executes))
            {
                foreach (var (table, run) in on.Meaning.Objects.SelectMany(t => function.Meaning.Objects.Select(f => (t, f))))
                {
                    edges.Add(NodeIds.Of(table), GraphEdgeKind.Executes, NodeIds.Of(run), function.Statement, new GraphSite(NodeList.Place(function.At), on.Meaning.IsSure && function.Meaning.IsSure && declaration.Stands)
                    {
                        In = "security-policy",
                        IsDynamic = declaration.What.IsDynamic,
                    });
                }
            }
        }
    }

    /// <summary>The parts of a declaration that set something off.</summary>
    private sealed class Parts : TSqlFragmentVisitor
    {
        public List<ForeignKeyConstraintDefinition> Keys { get; } = [];

        public List<GraphConnectionConstraintDefinition> Connections { get; } = [];

        public List<SystemVersioningTableOption> Versioning { get; } = [];

        public List<SecurityPredicateAction> Predicates { get; } = [];

        public override void Visit(ForeignKeyConstraintDefinition node) => Keys.Add(node);

        public override void Visit(GraphConnectionConstraintDefinition node) => Connections.Add(node);

        public override void Visit(SystemVersioningTableOption node) => Versioning.Add(node);

        // ScriptDom's own visitor passes over them.
        public override void Visit(SecurityPolicyStatement node) => Predicates.AddRange(node.SecurityPredicateActions);
    }

    /// <summary>The names in a statement that isn't known, any of which may be of what it changes.</summary>
    private sealed class NamesOf : TSqlFragmentVisitor
    {
        private readonly List<SchemaObjectName> found = [];

        public static List<SchemaObjectName> In(TSqlStatement statement)
        {
            var names = new NamesOf();
            statement.Accept(names);
            return names.found;
        }

        public override void Visit(SchemaObjectName node) => found.Add(node);
    }

    private sealed class Statements : TSqlFragmentVisitor
    {
        private readonly List<TSqlStatement> found = [];

        /// <summary>Every statement of a list, at any depth, but those in the body of a module that it defines.</summary>
        public static List<TSqlStatement> In(StatementList list)
        {
            if (new RunText(list, null, false).IsDefinition)
                return [list.Statements[0]];
            var finder = new Statements();
            list.Accept(finder);
            return finder.found;
        }

        public override void Visit(TSqlStatement node) => found.Add(node);
    }
}
