using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.SqlServer.Semantics;

/// <summary>Which of <c>INSERT</c>, <c>UPDATE</c> and <c>DELETE</c> a <c>MERGE</c> is.</summary>
public static class MergeEvents
{
    /// <summary>The statements a MERGE is, for triggers: one per kind of action it has (observed: Merge_fires_the_trigger_of_each_action_it_has).</summary>
    /// <param name="merge">The MERGE.</param>
    public static DmlEvents Of(MergeSpecification merge)
    {
        ArgumentNullException.ThrowIfNull(merge);
        var events = DmlEvents.None;
        foreach (var clause in merge.ActionClauses)
        {
            events |= clause.Action switch
            {
                InsertMergeAction => DmlEvents.Insert,
                UpdateMergeAction => DmlEvents.Update,
                DeleteMergeAction => DmlEvents.Delete,
                _ => DmlEvents.Insert | DmlEvents.Update | DmlEvents.Delete,
            };
        }

        return events;
    }
}
