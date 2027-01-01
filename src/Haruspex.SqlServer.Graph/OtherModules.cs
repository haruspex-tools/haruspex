using Haruspex.Collections;
using Haruspex.GraphDocument;
using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Graph;

/// <summary>
/// Follows what a body names in another database whose schema the project holds: through that database's own graph, to every name there that may be of this one, and to whatever
/// can't be read. A database's code doesn't say which other is this one, so what it finds is only possible.
/// </summary>
/// <param name="model">The project's model.</param>
internal sealed class OtherModules(DatabaseModel model)
{
    private readonly Dictionary<DatabaseModel, Held> held = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(string Name, Arrival By), Followed> known = [];

    /// <summary>Every trigger on the server but those of one database, with the database it is in: null for this one. It runs for a statement in any database.</summary>
    /// <param name="model">The project's model.</param>
    /// <param name="but">The model of the database left out, which may be the project's own.</param>
    public static IReadOnlyList<(string? Database, DdlTrigger Trigger)> OnServer(DatabaseModel model, DatabaseModel but) =>
    [
        .. model.Databases.Select(d => (Database: (string?)d.Key, Model: d.Value)).Prepend((null, model))
            .Where(d => !ReferenceEquals(d.Model, but))
            .SelectMany(d => d.Model.DdlTriggers.Where(t => t.OnServer).Select(t => (d.Database, t))),
    ];

    /// <summary>What a use of another database's object leads to.</summary>
    /// <param name="use">The name, as a body of this database writes it.</param>
    public Followed From(WrittenName use)
    {
        var by = Arrival.Of(use);
        var key = (NodeIds.Written(use.Parts), by);
        if (!known.TryGetValue(key, out var followed))
        {
            var walk = new Walk(this);
            walk.Name(use.Parts.Database is { } database && use.Parts.Server is null ? In(database) : null, use, by);
            known[key] = followed = walk.Found;
        }

        return followed;
    }

    /// <summary>What a DDL trigger leads to, which another database's project defines.</summary>
    /// <param name="database">The database.</param>
    /// <param name="trigger">The trigger.</param>
    public Followed From(string database, DdlTrigger trigger)
    {
        var walk = new Walk(this);
        walk.Trigger(database, trigger);
        return walk.Found;
    }

    /// <summary>A database by the name this project gives it; null where the project doesn't hold it.</summary>
    private Held? In(string database)
    {
        if (model.Databases.GetValueOrDefault(database) is not { Kept: not null } other)
            return null;
        if (!held.TryGetValue(other, out var known))
            held[other] = known = new Held(other, OnServer(model, other));
        return known;
    }

    /// <summary>What a use leads to.</summary>
    /// <param name="Names">Each name that may be of this database, with what is done to it.</param>
    /// <param name="Triggers">Each of this database's triggers on the server that a statement there fires.</param>
    /// <param name="IsRead">Whether all that it leads to could be read.</param>
    /// <param name="Raised">Each event raised in a database that may be this one.</param>
    internal sealed record Followed(EquatableArray<WrittenName> Names, EquatableArray<DdlTrigger> Triggers, bool IsRead, EquatableArray<RaisedEvent> Raised);

    /// <summary>How an object is come to, which says what it then does.</summary>
    /// <param name="Use">What is done to it.</param>
    /// <param name="Operations">For a write, what it does.</param>
    /// <param name="Fires">Whether a write may fire its triggers.</param>
    /// <param name="IsOverTime">Whether a read is of the rows of an earlier time.</param>
    private readonly record struct Arrival(NameUse Use, WriteOperations Operations, bool Fires, bool IsOverTime = false)
    {
        public static readonly Arrival Run = new(NameUse.Executes, WriteOperations.None, true);

        public static Arrival Of(WrittenName name) => new(name.Use, name.Operations, true, name.IsOverTime);

        /// <summary>Whether it only names the object, or changes its definition, so that none of the object's own code runs.</summary>
        public bool IsStatic => Use == NameUse.References || (Use == NameUse.Writes && (Operations & ~(WriteOperations.Create | WriteOperations.Define)) == 0);
    }

    /// <summary>Another database, with the graph of its own objects.</summary>
    private sealed class Held
    {
        public Held(DatabaseModel model, IReadOnlyList<(string? Database, DdlTrigger Trigger)> onServer)
        {
            var builder = new GraphBuilder(model, onServer, []);
            Graph = builder.Read();
            Names = new ModelNames(model);
            Triggers = builder.DdlTriggers;
            Kinds = Graph.Nodes.ToDictionary(n => n.Id, n => n.Kind, StringComparer.Ordinal);
            Edges = Graph.Edges.ToLookup(e => e.From, StringComparer.Ordinal);
            Unread = [.. Graph.Unresolved.Where(u => u.Scope == GraphScope.Any).Select(u => u.In)];
            Away = builder.Away.ToLookup(a => a.Body.Id, a => a.Name, StringComparer.Ordinal);
            Fired = builder.Fired.ToLookup(f => f.Body.Id, StringComparer.Ordinal);
            Raised = builder.Raised.ToLookup(r => r.Body.Id, r => r.Event, StringComparer.Ordinal);
        }

        public ModelNames Names { get; }

        public IReadOnlyList<DdlTrigger> Triggers { get; }

        public IReadOnlyDictionary<string, string?> Kinds { get; }

        public ILookup<string, GraphEdge> Edges { get; }

        /// <summary>The objects that may do more than the graph shows.</summary>
        public HashSet<string> Unread { get; }

        public ILookup<string, WrittenName> Away { get; }

        public ILookup<string, FiredElsewhere> Fired { get; }

        public ILookup<string, RaisedEvent> Raised { get; }

        /// <summary>Whether all of its source was read.</summary>
        public bool IsRead => Graph.Unread.Count == 0;

        private DependencyGraph Graph { get; }
    }

    private sealed class Walk(OtherModules others)
    {
        private readonly HashSet<(Held In, string Id, Arrival By)> seen = [];
        private readonly List<WrittenName> names = [];
        private readonly List<DdlTrigger> triggers = [];
        private readonly List<RaisedEvent> raised = [];
        private bool isRead = true;

        public Followed Found => new([.. names], [.. triggers.Distinct()], isRead, [.. raised.Distinct()]);

        /// <summary>Goes on from a name that <paramref name="other"/> has; from one that no held database has, nothing runs that is read.</summary>
        public void Name(Held? other, WrittenName name, Arrival by)
        {
            if (other is null)
            {
                isRead &= by.Use != NameUse.Executes;
                return;
            }

            // Without a schema it is the caller's, which isn't known. One that begins sp_ may be the server's own, which the body that calls it says.
            var meaning = other.Names.ObjectNamed(new NameParts(null, null, name.Parts.Schema, name.Parts.Name));
            if (meaning.Kind == MeaningKind.System && by.Use != NameUse.Executes)
                return;
            isRead &= other.IsRead && meaning is { Kind: MeaningKind.Defined, IsSure: true };
            foreach (var one in meaning.Objects)
                Object(other, NodeIds.Of(one), by);
        }

        public void Trigger(string database, DdlTrigger trigger)
        {
            if (others.In(database) is not { } other)
            {
                isRead = false;
                return;
            }

            isRead &= other.IsRead;
            Object(other, NodeIds.Of(trigger.OnServer ? WantedSet.ServerTriggers : WantedSet.DatabaseTriggers, trigger.Name), Arrival.Run);
        }

        private void Object(Held other, string id, Arrival by)
        {
            // A value of a type runs its assembly's code, and a change of a table's definition runs its checks. What only names any other object runs nothing.
            var kind = other.Kinds.GetValueOrDefault(id);
            if (by.IsStatic && kind != (by.Use == NameUse.Writes ? "table" : "type"))
                return;
            if (!seen.Add((other, id, by)))
                return;
            isRead &= !other.Unread.Contains(id);

            // What is done to a synonym is done to its target, and a write to a view, or a read of an earlier time, to what the view is made of.
            var isPassed = kind == "synonym" || ((by.Use == NameUse.Writes || by.IsOverTime) && kind is "view" or "function");
            foreach (var edge in other.Edges[id])
            {
                foreach (var site in edge.Sites.Where(s => IsSetOff(edge, s, by)))
                {
                    Object(other, edge.To, edge.Kind == GraphEdgeKind.Fires ? Arrival.Run : new Arrival(Use(edge.Kind), Operations(site), site.Fires));
                    if (isPassed && edge.Kind is not (GraphEdgeKind.Fires or GraphEdgeKind.Writes))
                        Object(other, edge.To, by);
                }
            }

            foreach (var name in other.Away[id])
            {
                if (kind != "synonym")
                    Away(name, Arrival.Of(name));
                if (isPassed)
                    Away(name with { Use = by.Use, Operations = by.Operations, Made = null, IsOverTime = by.IsOverTime }, by);
            }

            foreach (var one in other.Raised[id])
            {
                raised.Add(one);
                if (Database(one.On) is not { } database)
                    continue;
                foreach (var trigger in database.Triggers.Where(one.Fires))
                    Object(database, NodeIds.Of(WantedSet.DatabaseTriggers, trigger.Name), Arrival.Run);
            }

            foreach (var fired in other.Fired[id])
            {
                if (fired.Database is { } database)
                    Trigger(database, fired.Trigger);
                else
                    triggers.Add(fired.Trigger);
            }
        }

        /// <summary>A name that another database's code gives of a database: this one, perhaps, or one that this project holds by that name.</summary>
        private void Away(WrittenName name, Arrival by)
        {
            names.Add(name);
            Name(Database(name.Parts), name, by);
        }

        /// <summary>The database that this project holds by the name another's code writes; null for one that a variable names, which only that code's project says.</summary>
        private Held? Database(NameParts parts) => parts is { Server: null, Database: { } database } && !ModelNames.IsVariable(database) ? others.In(database) : null;

        private static bool IsSetOff(GraphEdge edge, GraphSite site, Arrival by) =>
            site.On.Count == 0 || (by.Use == NameUse.Writes && (by.Fires || edge.Kind != GraphEdgeKind.Fires) && site.On.Any(o => by.Operations.HasFlag(Operation(o))));

        private static NameUse Use(GraphEdgeKind kind) => kind switch
        {
            GraphEdgeKind.Reads => NameUse.Reads,
            GraphEdgeKind.Writes => NameUse.Writes,
            GraphEdgeKind.Executes or GraphEdgeKind.Fires => NameUse.Executes,
            GraphEdgeKind.References => NameUse.References,
        };

        private static WriteOperations Operations(GraphSite site) => site.Operations.Aggregate(WriteOperations.None, (all, one) => all | Operation(one));

        private static WriteOperations Operation(GraphOperation operation) => operation switch
        {
            GraphOperation.Insert => WriteOperations.Insert,
            GraphOperation.Update => WriteOperations.Update,
            GraphOperation.Delete => WriteOperations.Delete,
            GraphOperation.Truncate => WriteOperations.Truncate,
            GraphOperation.Create => WriteOperations.Create,
            GraphOperation.Define => WriteOperations.Define,
        };
    }
}
