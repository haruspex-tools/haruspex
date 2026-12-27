using Haruspex.Collections;
using Haruspex.SqlServer.Model;

namespace Haruspex.SqlServer.Semantics;

// What a trigger's body has in force that no other body does.
public sealed partial class Binder
{
    /// <summary>
    /// <paramref name="names"/> with the rows a DML trigger was fired for, <c>inserted</c> and <c>deleted</c>, each with the columns
    /// of the table or view the trigger is on, whichever statements fire it (observed:
    /// <c>BindingObservationTests.ColumnsNotFoundInTriggers</c>). Their columns are null where the table's aren't known.
    /// </summary>
    /// <param name="trigger">The trigger.</param>
    /// <param name="names">The names its body declares.</param>
    public NameEnvironment WithChangedRows(Trigger trigger, NameEnvironment names)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        ArgumentNullException.ThrowIfNull(names);
        var (columns, written) = InSchema(trigger.Parent, trigger.Span.Start) switch
        {
            TableTarget { Table: var table } => ([.. table.Columns.Select(c => c.Name)], table),
            RelationTarget { Relation: ViewRelation { Columns: var listed } } => (listed, null),
            _ => default((EquatableArray<string>?, Table?)),
        };
        return names
            .WithPseudo(new PseudoTable("inserted", columns) { Written = written })
            .WithPseudo(new PseudoTable("deleted", columns) { Written = written });
    }
}
