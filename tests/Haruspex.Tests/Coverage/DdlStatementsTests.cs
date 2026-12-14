using Haruspex.Ir;
using Haruspex.SqlServer.Inference;
using Haruspex.SqlServer.Model;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Haruspex.Tests.Coverage;

/// <summary>
/// The one list of which DDL event a statement raises (<see cref="DdlStatements"/>), held against every example of a statement the
/// coverage page gives, so that the walk can't go past a statement the list says may fire a DDL trigger.
/// </summary>
public class DdlStatementsTests
{
    private static List<string> Examples => [.. SyntaxInventory.Current.Entries.SelectMany(e => e.Examples).Distinct().Where(e => ScriptDomNodes.In(e).Constructs is not null)];

    private static List<TSqlStatement> Statements(string body)
    {
        var finder = new Finder();
        new TSql170Parser(initialQuotedIdentifiers: true).Parse(new StringReader(body), out _)?.Accept(finder);
        return finder.Statements;
    }

    private sealed class Finder : TSqlFragmentVisitor
    {
        public List<TSqlStatement> Statements { get; } = [];

        public override void Visit(TSqlStatement node) => Statements.Add(node);
    }

    [Fact]
    public void The_walk_goes_past_no_statement_that_may_fire_a_ddl_trigger_that_returns_rows()
    {
        // A trigger for every event returns a row, so an example with a statement that raises one, or may, has unknown results.
        var bodies = Examples.Where(e => Statements(e).Any(s => DdlStatements.Raised(s) is not { Events: DdlEvents.None })).ToList();
        var reasons = CoverageProbe.Run(
            bodies,
            ("seen.sql", "CREATE TRIGGER seen ON DATABASE FOR DDL_DATABASE_LEVEL_EVENTS AS SELECT 1 AS seen;"),
            ("logins.sql", "CREATE TRIGGER logins ON ALL SERVER FOR DDL_LOGIN_EVENTS AS SELECT 1 AS seen;"));

        Assert.True(bodies.Count >= 25, $"{bodies.Count} examples");
        Assert.Equal([], bodies.Where((_, i) => !reasons[i].Any(r => r is IrUnknownReason.TriggerResults or IrUnknownReason.UnsupportedStatement)));
        Assert.Contains(reasons, r => r.Contains(IrUnknownReason.TriggerResults));
    }
}
