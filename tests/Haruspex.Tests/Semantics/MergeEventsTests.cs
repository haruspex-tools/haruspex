using Haruspex.SqlServer.Model;
using Haruspex.SqlServer.Semantics;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.Tests.Semantics;

/// <summary>Each action a MERGE has counts once, whatever clause it is in, and one it lacks doesn't.</summary>
public class MergeEventsTests
{
    [Theory]
    [InlineData("WHEN NOT MATCHED THEN INSERT (id) VALUES (s.id)", DmlEvents.Insert)]
    [InlineData("WHEN MATCHED THEN UPDATE SET n = s.n", DmlEvents.Update)]
    [InlineData("WHEN NOT MATCHED BY SOURCE THEN DELETE", DmlEvents.Delete)]
    [InlineData("WHEN MATCHED AND s.n = 0 THEN DELETE WHEN MATCHED THEN UPDATE SET n = s.n", DmlEvents.Update | DmlEvents.Delete)]
    [InlineData("WHEN NOT MATCHED THEN INSERT (id) VALUES (s.id) WHEN MATCHED THEN UPDATE SET n = s.n WHEN NOT MATCHED BY SOURCE THEN DELETE", DmlEvents.Insert | DmlEvents.Update | DmlEvents.Delete)]
    public void A_merge_is_each_kind_of_action_it_has(string clauses, DmlEvents events)
    {
        var parsed = new TSql170Parser(initialQuotedIdentifiers: true).Parse(
            new StringReader($"MERGE dbo.hive AS t USING dbo.swarm AS s ON t.id = s.id {clauses};"), out var errors);

        Assert.Empty(errors);
        var merge = Assert.IsType<MergeStatement>(Assert.Single(Assert.Single(((TSqlScript)parsed).Batches).Statements));
        Assert.Equal(events, MergeEvents.Of(merge.MergeSpecification));
    }
}
