using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Sources;

/// <summary>
/// A pass over what the scripts declare, once each script has been played in its own order (<see cref="ScriptDefinitions{T}"/>):
/// which definition of each procedure, function and view the model keeps, and the doubt it records when more than one script
/// defines or changes it.
/// </summary>
/// <remarks>
/// A folder doesn't say the order its scripts run in, so of a definition in one script and an <c>ALTER</c> or <c>DROP</c> in
/// another, which is in effect is unknown. The model records the doubt (<see cref="Redefinition"/>) rather than guess an order.
/// One script's <c>ALTER</c> of a procedure or view no other script names stands: it replaces whatever stood before it, and
/// nothing the project holds runs after it. A function's doesn't: what stood may be of another kind, which the server refuses to
/// change (2010), and an unseen stub's kind is unknown (<c>docs/decisions/0080-the-last-definition-in-a-script-stands.md</c>).
/// </remarks>
internal static class DefinitionsInEffect
{
    /// <summary>
    /// The procedures or functions: one a script defines and another changes keeps its definition for its parameters, with the
    /// first change recorded. One only altered, by one script, is its <c>ALTER</c> when <paramref name="alterAloneStands"/>; by
    /// more, or also dropped, or a function, it is listed with
    /// its first <c>ALTER</c> when that is the first change, so that selecting it can report why its definition is not trusted.
    /// One only dropped is not listed.
    /// </summary>
    /// <param name="created">The definitions scripts make, one per object.</param>
    /// <param name="changes">Each script's change to each object.</param>
    /// <param name="changed">A definition with its change recorded.</param>
    /// <param name="alterAloneStands">Whether one script's <c>ALTER</c> alone stands: for a procedure, not a function.</param>
    /// <param name="replacing">Each <c>CREATE OR ALTER</c>, which replaces a definition whose name may be the one it writes.</param>
    /// <param name="objects">Which object a name written may be.</param>
    public static IEnumerable<T> Modules<T>(
        Dictionary<ObjectName, T> created, Dictionary<ObjectName, List<Change<T>>> changes, Func<T, Redefinition, T> changed, bool alterAloneStands,
        IEnumerable<Redefinition> replacing, ObjectsMeant objects)
        where T : Module
    {
        // A statement that writes another name than the object's, but one that may be its own: an ALTER or a drop of a name nothing
        // creates, or a CREATE OR ALTER, which defines its name and may replace what this one does.
        var otherwise = objects.Otherwise([.. changes.Where(c => !created.ContainsKey(c.Key)).Select(c => (c.Key, c.Value[0].Why)), .. replacing.Select(r => (r.Name, r))]);
        foreach (var (name, definition) in created)
        {
            yield return changes.TryGetValue(name, out var each) ? changed(definition, each[0].Why)
                : otherwise(name) is { } why ? changed(definition, why)
                : definition;
        }

        var made = objects.Otherwise(created.Select(c => (c.Key, new Redefinition(c.Key, RedefiningStatement.CreateProcedure, c.Value.Span.Start))));
        foreach (var (name, each) in changes)
        {
            if (created.ContainsKey(name))
                continue;
            if (alterAloneStands && each is [{ Altered: { } only }] && otherwise(name) is null && made(name) is null)
                yield return only;
            else if (each[0].Altered is { } altered)
                yield return changed(altered, each.Count > 1 ? each[1].Why : otherwise(name) ?? made(name) ?? each[0].Why);
        }
    }

    /// <summary>
    /// The views: one defined by one script keeps the definition that script leaves; one defined by two keeps the first and
    /// records another as its change, since which applies depends on the order the scripts run. The change is the first statement
    /// that isn't a <c>CREATE VIEW</c>, wherever its script sorts, since that is the one to write into the <c>CREATE</c>; or else the
    /// second.
    /// </summary>
    /// <param name="definitions">Each script's definition of each view.</param>
    /// <param name="objects">Which object a name written may be: an <c>ALTER</c> or a <c>CREATE OR ALTER</c> of a name that may be the view's counts too.</param>
    public static IEnumerable<View> Views(Dictionary<ObjectName, List<ViewDefinition>> definitions, ObjectsMeant objects)
    {
        var otherwise = objects.Otherwise(definitions.Values.SelectMany(each => each)
            .Where(d => d.Statement != RedefiningStatement.CreateView)
            .Select(d => (d.View.Name, new Redefinition(d.View.Name, d.Statement, d.View.Span.Start))));
        var made = objects.Otherwise(definitions.Values.Select(each => each[0])
            .Select(d => (d.View.Name, new Redefinition(d.View.Name, d.Statement, d.View.Span.Start))));
        return definitions.Values.Select(each => each is [var only]
            ? (otherwise(only.View.Name) ?? (only.Statement == RedefiningStatement.AlterView ? made(only.View.Name) : null)) is { } why ? only.View with { Redefinition = only.View.Redefinition ?? why } : only.View
            : Several(each));
    }

    /// <summary>A view that several scripts define: the first definition but for the change, so the two are never one script's.</summary>
    private static View Several(List<ViewDefinition> each)
    {
        static bool Changes(ViewDefinition definition) => definition.Statement != RedefiningStatement.CreateView;
        var change = each.Skip(1).FirstOrDefault(Changes) ?? each.FirstOrDefault(Changes) ?? each[1];
        var kept = each.First(definition => definition != change).View;
        return kept with { Redefinition = new Redefinition(kept.Name, change.Statement, change.View.Span.Start) };
    }

    /// <summary>
    /// What a deployment leaves of each procedure, function or view, by name: the first statement of a deployment script that
    /// changes it, or, when none does, the first deployment script that names it and can't be read; null when neither.
    /// </summary>
    /// <param name="deployed">Each module's first change in a deployment script.</param>
    /// <param name="unread">The deployment scripts not read in full.</param>
    /// <param name="objects">Which object a name written may be.</param>
    public static Func<ObjectName, Redefinition?> Deployed(Dictionary<ObjectName, Redefinition> deployed, List<UnreadDeployment> unread, ObjectsMeant objects)
    {
        var otherwise = objects.Otherwise(deployed.Where(d => !objects.Declares(d.Key)).Select(d => (d.Key, d.Value)));
        return name => deployed.TryGetValue(name, out var why) ? why
            : otherwise(name) is { } other ? other
            : unread.FirstOrDefault(u => u.MayName(name, objects.Names)) is { } script ? new Redefinition(name, RedefiningStatement.UnreadScript, script.At)
            : null;
    }

    /// <summary>
    /// The changes to tables that only the whole model settles, for each table no statement changed outright: a dropped period,
    /// when the table has a hidden column the drop makes visible; otherwise a deployment script not read in full that names it.
    /// </summary>
    public static IEnumerable<Redefinition> TablesChangedAfter(
        Dictionary<ObjectName, Table> tables, Dictionary<ObjectName, Redefinition> changed, List<Redefinition> periodDrops, List<UnreadDeployment> unread, ObjectsMeant objects)
    {
        foreach (var (name, table) in tables)
        {
            if (changed.ContainsKey(name))
                continue;
            if (table.Columns.Any(c => c.IsHidden) && periodDrops.FirstOrDefault(d => objects.May(d.Name, true, name)) is { } drop)
                yield return drop with { Name = name };
            else if (unread.FirstOrDefault(u => u.MayName(name, objects.Names)) is { } script)
                yield return new Redefinition(name, RedefiningStatement.UnreadScript, script.At);
        }
    }
}
