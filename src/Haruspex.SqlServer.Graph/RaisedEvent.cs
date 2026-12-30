using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;

namespace Haruspex.SqlServer.Graph;

/// <summary>A DDL event raised in another database than the statement's own: the database of the object that the statement makes, changes or drops, whose triggers run (observed).</summary>
/// <param name="On">The object, by a name with a database.</param>
/// <param name="Events">The event; null where it isn't known, so that it may be any.</param>
internal sealed record RaisedEvent(NameParts On, DdlEvents? Events)
{
    /// <summary>Whether a trigger is one on a database, for this event.</summary>
    /// <param name="trigger">The trigger.</param>
    public bool Fires(DdlTrigger trigger) => !trigger.OnServer && (Events is not { } events || (trigger.Events & events) != 0);
}
