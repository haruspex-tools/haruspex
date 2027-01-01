using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Haruspex.SqlServer.Syntax;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Graph;

/// <summary>
/// The event notifications of a source. The server sends a message for each event, to the queue of the service that the notification names, and the queue may run a procedure for it: so whatever raises
/// the event runs that procedure, and no statement says so (observed: A_notification_of_an_event_runs_the_queues_procedure).
/// </summary>
internal sealed class EventNotifications : TSqlFragmentVisitor
{
    private readonly DatabaseModel model;
    private readonly ModelNames names;
    private readonly Func<bool> runsUnknown;
    private readonly List<CreateEventNotificationStatement> found = [];
    private readonly List<AlterCreateServiceStatementBase> services = [];
    private readonly List<string> dropped = [];
    private readonly List<(SchemaObjectName? Name, bool Makes)> queues = [];

    /// <summary>Reads the notifications, the services and the queues of a source.</summary>
    /// <param name="model">The project's model.</param>
    /// <param name="names">What names mean in it.</param>
    /// <param name="statements">Every statement of the source.</param>
    /// <param name="runsUnknown">Whether any SQL is run that isn't known, which may change a service or a queue.</param>
    public EventNotifications(DatabaseModel model, ModelNames names, IEnumerable<StatementList> statements, Func<bool> runsUnknown)
    {
        this.model = model;
        this.names = names;
        this.runsUnknown = runsUnknown;
        foreach (var list in statements)
            list.Accept(this);
    }

    /// <summary>The queues that an event sends a message to.</summary>
    /// <param name="events">The events that a statement raises; null for one that isn't known, which may be any.</param>
    /// <param name="isHere">Whether the event is of this database, or may be: otherwise only a notification on the server is sent.</param>
    /// <returns>The ids of the queues, and whether another may be sent one or a queue may run more than the source says; null where no notification is for the event.</returns>
    public (IReadOnlyList<string> Queues, bool MayBeOthers)? For(DdlEvents? events, bool isHere)
    {
        List<CreateEventNotificationStatement> sent =
        [
            .. found.Where(n => n.Scope?.Target == EventNotificationTarget.Server || (isHere && n.Scope?.Target == EventNotificationTarget.Database))
                .Where(n => events is not { } raised || (Events(n) & raised) != 0),
        ];
        if (sent.Count == 0)
            return null;
        List<string> to = [];
        var others = runsUnknown();
        foreach (var notification in sent)
        {
            // Another instance's service may be of this database too, and the source doesn't say.
            List<AlterCreateServiceStatementBase> by = notification is { BrokerService.Value: { } service, BrokerInstanceSpecifier.Value: { } instance } && NameComparison.Folds(instance, "current database")
                ? [.. services.Where(s => model.Names.Compare(s.Name.Value, service) != NameMatch.Different)]
                : [];
            List<NameMeaning> queue = [.. by.Select(s => s.QueueName).OfType<SchemaObjectName>().Select(Queue).OfType<NameMeaning>()];
            to.AddRange(queue.SelectMany(q => q.Objects).Select(NodeIds.Of));
            others |= by is not [CreateServiceStatement { Name.Value: var name }] || dropped.Exists(d => model.Names.Compare(d, name) != NameMatch.Different)
                || queue is not [{ IsSure: true, Objects: [var only] }] || !IsMadeOnce(only);
        }

        return ([.. to.Distinct(StringComparer.Ordinal)], others);
    }

    /// <summary>Whether one statement makes the queue and no other changes or drops it, so that its procedure is the one that statement gives.</summary>
    private bool IsMadeOnce(SchemaObject queue) =>
        queues.Where(q => q.Name is not null && Queue(q.Name) is { } meaning && meaning.Objects.Contains(queue)).ToList() is [{ Makes: true }];

    // A script's name without a schema is taken for dbo's, as the model takes it.
    private NameMeaning? Queue(SchemaObjectName name) => names.Written(name) is { } parts ? names.ObjectNamed(parts with { Schema = parts.Schema ?? "dbo" }) : null;

    private static DdlEvents Events(CreateEventNotificationStatement notification) =>
        notification.EventTypeGroups.Aggregate(DdlEvents.None, (all, one) => all | one switch
        {
            EventTypeContainer named => DdlEventTypes.Covered((int)named.EventType),
            EventGroupContainer group => DdlEventTypes.Covered((int)group.EventGroup),
            _ => DdlEvents.Any,
        });

    public override void Visit(CreateEventNotificationStatement node) => found.Add(node);

    public override void Visit(AlterCreateServiceStatementBase node) => services.Add(node);

    public override void Visit(DropServiceStatement node)
    {
        if (node.Name is { Value: var name })
            dropped.Add(name);
    }

    public override void Visit(QueueStatement node) => queues.Add((node.Name, node is CreateQueueStatement));

    public override void Visit(DropQueueStatement node) => queues.Add((node.Name, false));
}
